using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace ErpPrintInterceptor;

internal enum ExportFormat { Csv, Excel }

internal static class TransferExport
{
    private static readonly string[] DetailHeadings = ["項次", "國際條碼", "品名規格", "調出量", "單價", "金額", "櫃位"];

    public static string Save(TransferOrder order, string folder, ExportFormat format)
    {
        folder = LocalPaths.RequireLocal(folder);
        Directory.CreateDirectory(folder);
        var number = string.Concat(order.Number.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        var extension = format == ExportFormat.Csv ? "csv" : "xlsx";
        var path = Path.Combine(folder, $"調出單_{number}.{extension}");
        LocalPaths.WriteAtomically(path, stream =>
        {
            if (format == ExportFormat.Csv)
                WriteCsv(stream, order);
            else
                WriteExcel(stream, order, number);
        });
        return path;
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
        var report = sheet.Range("A1:B1").Merge();
        report.FirstCell().Value = $"<< {TransferOrder.ReportCode} >>";
        report.Style.Font.Bold = true;
        var title = sheet.Range("C1:E1").Merge();
        title.FirstCell().Value = "【調出單】";
        title.Style.Font.Bold = true;
        title.Style.Font.FontSize = 15;
        title.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Row(1).Height = 24;

        sheet.Range("A2:B2").Merge().FirstCell().Value = $"調出單號  {order.Number}";
        sheet.Range("C2:E2").Merge().FirstCell().Value = $"調入店別  {order.Store}";
        sheet.Range("F2:G2").Merge().FirstCell().Value = $"調出日期  {order.Date}";
        sheet.Row(2).Height = 22;

        for (var index = 0; index < DetailHeadings.Length; index++)
            sheet.Cell(3, index + 1).Value = DetailHeadings[index];
        var header = sheet.Range("A3:G3");
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#E6F1EF");
        header.Style.Font.Bold = true;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Row(3).Height = 21;

        double[] widths = [8, 22, 46, 10, 14, 14, 22];
        for (var index = 0; index < widths.Length; index++)
            sheet.Column(index + 1).Width = widths[index];
        sheet.Column(2).Style.NumberFormat.Format = "@";

        for (var index = 0; index < order.Lines.Length; index++)
        {
            var row = index + 4;
            var line = order.Lines[index];
            sheet.Cell(row, 1).Value = line.Item;
            sheet.Cell(row, 2).Value = line.Barcode;
            sheet.Cell(row, 3).Value = line.Description;
            WriteNumber(sheet.Cell(row, 4), line.Quantity);
            WriteNumber(sheet.Cell(row, 5), line.Price);
            WriteNumber(sheet.Cell(row, 6), line.Amount);
            sheet.Cell(row, 7).Value = line.LocationText;
            if (line.Location is null)
                sheet.Cell(row, 7).Style.Font.FontColor = XLColor.FromHtml("#9A3412");
        }

        var lastRow = order.Lines.Length + 3;
        var table = sheet.Range(3, 1, lastRow, 7);
        table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        table.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Range(4, 1, lastRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Range(4, 3, lastRow, 3).Style.Alignment.WrapText = true;
        sheet.Range(4, 7, lastRow, 7).Style.Alignment.WrapText = true;
        sheet.SheetView.FreezeRows(3);
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.PrintAreas.Add($"A1:G{lastRow}");
        sheet.PageSetup.SetRowsToRepeatAtTop(1, 3);
        workbook.SaveAs(output);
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
