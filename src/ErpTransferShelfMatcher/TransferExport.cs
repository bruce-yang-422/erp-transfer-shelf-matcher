using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace ErpPrintInterceptor;

internal enum ExportFormat { Csv, Excel }

internal static class TransferExport
{
    private static readonly string[] DetailHeadings = ["項次", "國際條碼", "品名規格", "調出量", "單價", "金額", "櫃位"];
    private const int ExcelHeadingRow = 6;
    private const int ExcelFirstDetailRow = ExcelHeadingRow + 1;
    private const double ExcelSingleLineHeight = 20.25;

    public static string Save(TransferOrder order, AppSettings settings, ExportFormat format)
    {
        var exportedAt = DateTimeOffset.Now;
        var stem = ExportFileNaming.CreateName(settings.FileNameTemplate, order, exportedAt, settings.ConflictMode).Stem;
        var folder = LocalPaths.RequireLocal(settings.OutputFolder);
        Directory.CreateDirectory(folder);
        var number = string.Concat(order.Number.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        var extension = format == ExportFormat.Csv ? "csv" : "xlsx";
        var path = Path.Combine(folder, $"{stem}.{extension}");
        return LocalPaths.WriteAtomically(path, stream =>
        {
            if (format == ExportFormat.Csv)
                WriteCsv(stream, order);
            else
                WriteExcel(stream, order, number);
        }, ExportFileNaming.ConflictSuffix(settings.ConflictMode, exportedAt));
    }

    private static void WriteCsv(Stream output, TransferOrder order)
    {
        using var writer = new StreamWriter(output, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" };
        WriteRow(["調出單號", "調入店別", "調出日期", .. DetailHeadings]);
        foreach (var line in order.Lines)
            WriteRow([order.Number, order.Store, order.Date, line.Item, line.Barcode, line.Description,
                line.Quantity, line.Price, line.Amount, line.LocationText]);

        void WriteRow(string[] fields) =>
            writer.WriteLine(string.Join(',', fields.Select(field => $"\"{field.Replace("\"", "\"\"")}\"")));
    }

    private static void WriteExcel(Stream output, TransferOrder order, string sheetName)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(sheetName[..Math.Min(sheetName.Length, 31)]);
        sheet.Style.Font.FontName = "PMingLiU";
        sheet.Style.Font.FontSize = 12;
        sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;

        double[] widths = [6.83203125, 5.83203125, 17.33203125, 57.1640625, 12.6640625, 11.5, 10.5, 9.33203125];
        for (var index = 0; index < widths.Length; index++)
            sheet.Column(index + 1).Width = widths[index];
        sheet.Column(2).Style.NumberFormat.Format = "@";

        WriteExcelHeader(sheet, order);

        for (var index = 0; index < order.Lines.Length; index++)
        {
            var row = index + ExcelFirstDetailRow;
            var line = order.Lines[index];
            sheet.Row(row).Height = ExcelSingleLineHeight;
            sheet.Cell(row, 1).Value = line.Item;
            sheet.Range(row, 2, row, 3).Merge().FirstCell().Value = line.Barcode;
            sheet.Cell(row, 4).Value = OnOneLine(line.Description);
            WriteNumber(sheet.Cell(row, 5), line.Quantity);
            WriteNumber(sheet.Cell(row, 6), line.Price);
            WriteNumber(sheet.Cell(row, 7), line.Amount);
            sheet.Cell(row, 8).Value = OnOneLine(line.LocationText);
            if (line.Location is null)
                sheet.Cell(row, 8).Style.Font.FontColor = XLColor.FromHtml("#9A3412");
        }

        var lastRow = order.Lines.Length + ExcelHeadingRow;
        var table = sheet.Range(ExcelHeadingRow, 1, lastRow, 8);
        table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        var details = sheet.Range(ExcelFirstDetailRow, 1, lastRow, 8);
        details.Style.Alignment.WrapText = false;
        details.Style.Alignment.ShrinkToFit = true;
        sheet.Range(ExcelFirstDetailRow, 1, lastRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Range(ExcelFirstDetailRow, 5, lastRow, 8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.SheetView.FreezeRows(ExcelHeadingRow);
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.PrintAreas.Add($"A1:H{lastRow}");
        sheet.PageSetup.SetRowsToRepeatAtTop(1, ExcelHeadingRow);
        workbook.SaveAs(output);
    }

    private static string OnOneLine(string value) =>
        value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');

    private static void WriteExcelHeader(IXLWorksheet sheet, TransferOrder order)
    {
        double[] heights = [30.75, 30.75, ExcelSingleLineHeight, ExcelSingleLineHeight, ExcelSingleLineHeight, ExcelSingleLineHeight];
        for (var index = 0; index < heights.Length; index++)
            sheet.Row(index + 1).Height = heights[index];

        var report = sheet.Range("A1:C1").Merge();
        report.FirstCell().Value = $"<< {TransferOrder.ReportCode} >>";
        report.Style.Font.FontName = "Times New Roman";
        sheet.Cell("D1").Value = order.Department ?? "";
        sheet.Cell("D2").Value = "【調出單】";
        var titles = sheet.Range("D1:D2");
        titles.Style.Font.FontSize = 18;
        titles.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Range("E1:G2").Merge();

        sheet.Range("A3:B3").Merge().FirstCell().Value = "調出單號：";
        sheet.Cell("C3").Style.NumberFormat.Format = "@";
        sheet.Cell("C3").Value = order.Number;
        sheet.Cell("D3").Value = $"調出日期：{order.Date}";
        sheet.Range("E3:G3").Merge().FirstCell().Value = $"列印日期：{order.PrintDate}";

        sheet.Range("A4:B4").Merge().FirstCell().Value = "調入店別：";
        sheet.Cell("C4").Value = order.Store;
        var printTime = sheet.Range("D4:G4").Merge();
        printTime.FirstCell().Value = $"列印時間：{order.PrintTime}";
        printTime.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        sheet.Range("A5:C5").Merge().FirstCell().Value = "備註：";
        sheet.Cell("D5").Value = order.Note ?? "";
        var page = string.IsNullOrEmpty(order.PrintPage) ? "" : $"第 {order.PrintPage} 頁";
        sheet.Range("E5:G5").Merge().FirstCell().Value = $"列印頁次：{page}";

        sheet.Range("B6:C6").Merge();
        int[] headingColumns = [1, 2, 4, 5, 6, 7, 8];
        for (var index = 0; index < DetailHeadings.Length; index++)
            sheet.Cell(ExcelHeadingRow, headingColumns[index]).Value = DetailHeadings[index];
        sheet.Range("E6:H6").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell("H6").Style.Fill.BackgroundColor = XLColor.Yellow;
    }

    private static void WriteNumber(IXLCell cell, string value)
    {
        if (!decimal.TryParse(value.Replace('−', '-'), NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            cell.Value = value;
            return;
        }

        cell.Value = number;
        var digits = value.IndexOf('.');
        var integerFormat = value.Contains(',') ? "#,##0" : "0";
        cell.Style.NumberFormat.Format = digits < 0
            ? integerFormat
            : $"{integerFormat}.{new string('0', value.Length - digits - 1)}";
    }
}
