using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace ErpPrintInterceptor;

internal static partial class TransferPdf
{
    private const string DateToken = @"([0-9]{2,4} *(?:[.／/\-年]) *[0-9]{1,2} *(?:[.／/\-月]) *[0-9]{1,2}日?)";

    private static readonly string[][] HeadingLabels =
    [
        ["項次", "序號"], ["國際條碼", "條碼"], ["品名規格", "品名／規格", "品名/規格", "品名", "商品名稱"],
        ["調出量", "調出數量", "數量"], ["單價"], ["金額"]
    ];

    public static TransferOrder Read(Stream stream)
    {
        using var pdf = PdfDocument.Open(stream);
        var details = new List<TransferLine>();
        var metadata = new List<string>();
        Columns? layout = null;
        string? department = null;
        var hasReportCode = false;
        var hasTable = false;

        foreach (var page in pdf.GetPages())
        {
            var lines = GetLines(page.Letters);
            var header = FindHeader(lines);
            var firstDataLine = header?.NextLine ?? 0;
            hasReportCode |= lines.Any(line => Tight(line).Contains(TransferOrder.ReportCode, StringComparison.OrdinalIgnoreCase));
            if (header is not null)
            {
                hasTable = true;
                layout = header.Value.Layout;
                var headerLines = lines.Take(firstDataLine).ToArray();
                department ??= FindDepartment(headerLines);
                metadata.AddRange(headerLines.Select(line => ReadText(line, separateFields: true)));
            }
            if (layout is null)
                continue;

            var previousItemOnPage = false;
            foreach (var line in lines.Skip(firstDataLine))
            {
                var compact = Tight(line);
                if (compact.Contains("簽收", StringComparison.Ordinal))
                    break;
                if (Footer().IsMatch(compact))
                {
                    previousItemOnPage = false;
                    continue;
                }

                var tokens = SplitTokens(line);
                if (TryReadDetail(line, tokens, layout, out var detail))
                {
                    details.Add(detail);
                    previousItemOnPage = true;
                }
                else if (LooksLikeItem(tokens[0], layout))
                {
                    throw new InvalidDataException($"無法辨識項次 {tokens[0].Text} 的明細欄位，請由 ERP 重新輸出調出單 PDF。");
                }
                else if (previousItemOnPage && tokens[0].Left >= layout.Description.Left - 4 &&
                         tokens[^1].Right < layout.Quantity.Left)
                {
                    var previous = details[^1];
                    details[^1] = previous with { Description = $"{previous.Description} {ReadText(line)}" };
                }
            }
        }

        if (!hasReportCode || !hasTable)
            throw new InvalidDataException("此 PDF 不是有文字層的 ITR82A 調出單，請從 ERP 列印預覽重新匯出。");
        if (details.Count == 0)
            throw new InvalidDataException("調出單找不到明細，請確認 PDF 包含完整的單據頁面。");

        var documentHeader = SpacedChinese().Replace(string.Join('\n', metadata), "");
        var number = OrderNumber().Match(documentHeader).Groups[1].Value;
        var store = StoreName().Match(documentHeader).Groups[1].Value.Trim();
        var date = OrderDate().Match(documentHeader).Groups[1].Value;
        if (date.Length == 0)
            date = UnqualifiedDate().Match(documentHeader).Groups[1].Value;
        if (number.Length == 0 || store.Length == 0 || date.Length == 0)
            throw new InvalidDataException("無法辨識調出單的單號、店別或日期，請確認原單含完整表頭。");

        var rawPrintTime = WithoutSpaces(PrintTimeValue().Match(documentHeader).Groups[1].Value).Replace('：', ':');
        var printTime = TimeOnly.TryParseExact(rawPrintTime, ["H:mm:ss", "HH:mm:ss"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime)
            ? parsedTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : null;
        return new TransferOrder(number, store, WithoutSpaces(date), details.ToArray())
        {
            Department = department,
            PrintDate = WithoutSpaces(PrintDateValue().Match(documentHeader).Groups[1].Value),
            PrintTime = printTime,
            Note = NoteValue().Match(documentHeader).Groups[1].Value.Trim(),
            PrintPage = PrintPageValue().Match(documentHeader).Groups[1].Value
        };
    }

    private static string? FindDepartment(Glyph[][] headerLines)
    {
        for (var index = 1; index < headerLines.Length; index++)
        {
            var title = headerLines[index];
            if (Tight(title).Trim('【', '】', '[', ']') != "調出單")
                continue;

            var previousLine = headerLines[index - 1];
            if (previousLine[0].Baseline - title[0].Baseline > 45)
                continue;

            // The department is above the title. The report code is at the far left on the same line.
            var department = ReadText(previousLine.Where(glyph =>
                glyph.Left >= title[0].Left - 24 && glyph.Right <= title[^1].Right + 24)).Trim();
            if (department.Length != 0)
                return department;
        }
        return null;
    }

    private static List<Glyph[]> GetLines(IReadOnlyList<Letter> letters)
    {
        var glyphs = letters.Where(letter => !string.IsNullOrWhiteSpace(letter.Value))
            .Select(letter => new Glyph(letter.Value, letter.StartBaseLine.X,
                Math.Max(letter.EndBaseLine.X, letter.BoundingBox.BottomRight.X), letter.StartBaseLine.Y))
            .OrderByDescending(glyph => glyph.Baseline);
        var rows = new List<Glyph[]>();
        var current = new List<Glyph>();
        var baseline = double.NaN;
        foreach (var glyph in glyphs)
        {
            if (current.Count == 0 || baseline - glyph.Baseline > 2.5)
            {
                FinishLine();
                baseline = glyph.Baseline;
            }
            current.Add(glyph);
        }
        FinishLine();
        return rows;

        void FinishLine()
        {
            if (current.Count == 0)
                return;
            rows.Add(current.OrderBy(glyph => glyph.Left).Distinct().ToArray());
            current.Clear();
        }
    }

    private static (int NextLine, Columns Layout)? FindHeader(List<Glyph[]> lines)
    {
        for (var start = 0; start < lines.Count; start++)
        {
            if (FindSpan(lines[start], HeadingLabels[0]) is null)
                continue;

            for (var end = start; end < Math.Min(lines.Count, start + 3); end++)
            {
                if (lines[start][0].Baseline - lines[end][0].Baseline > 30)
                    break;

                var anchors = HeadingLabels.Select(labels => lines.Skip(start).Take(end - start + 1)
                    .Select(line => FindSpan(line, labels)).FirstOrDefault(span => span is not null)).ToArray();
                if (anchors.Any(span => span is null))
                    continue;

                var cells = anchors.Select(span => span!).ToArray();
                if (cells.Zip(cells.Skip(1)).All(pair => pair.First.Left < pair.Second.Left))
                    return (end + 1, new Columns(cells[0], cells[1], cells[2], cells[3], cells[4], cells[5]));
            }
        }
        return null;
    }

    private static Span? FindSpan(Glyph[] line, string[] labels)
    {
        var text = Tight(line);
        foreach (var label in labels)
        {
            var index = text.IndexOf(label, StringComparison.Ordinal);
            if (index < 0)
                continue;

            var offset = 0;
            var left = double.NaN;
            foreach (var glyph in line)
            {
                offset += glyph.Text.Length;
                if (offset > index && double.IsNaN(left))
                    left = glyph.Left;
                if (offset >= index + label.Length)
                    return new Span(label, left, glyph.Right);
            }
        }
        return null;
    }

    private static bool TryReadDetail(Glyph[] line, List<Span> tokens, Columns layout, out TransferLine detail)
    {
        detail = null!;
        if (tokens.Count < 6 || !LooksLikeItem(tokens[0], layout))
            return false;

        var quantity = tokens[^3];
        var price = tokens[^2];
        var amount = tokens[^1];
        if (quantity.Right < layout.Quantity.Left - 10 ||
            quantity.Right > (layout.Quantity.Right + layout.Price.Right) / 2 ||
            price.Right > (layout.Price.Right + layout.Amount.Right) / 2 ||
            price.Right <= (layout.Quantity.Right + layout.Price.Right) / 2 ||
            amount.Right <= (layout.Price.Right + layout.Amount.Right) / 2 ||
            !NumberCell().IsMatch(quantity.Text) || !NumberCell().IsMatch(price.Text) || !NumberCell().IsMatch(amount.Text))
            return false;

        var barcode = tokens[1].Text;
        var descriptionStart = 2;
        while (descriptionStart < tokens.Count - 4 && tokens[descriptionStart].Right < layout.Description.Left - 2 &&
               BarcodeSuffix().IsMatch(tokens[descriptionStart].Text))
        {
            barcode += tokens[descriptionStart].Text;
            descriptionStart++;
        }
        if (!BarcodeCell().IsMatch(barcode))
            return false;

        var descriptionLeft = tokens[descriptionStart].Left;
        var description = ReadText(line.Where(glyph => glyph.Left >= descriptionLeft && glyph.Left < quantity.Left));
        detail = new TransferLine(tokens[0].Text, barcode, description, quantity.Text, price.Text, amount.Text);
        return description.Length != 0;
    }

    private static bool LooksLikeItem(Span token, Columns layout) =>
        token.Right < (layout.Item.Right + layout.Barcode.Left) / 2 && ItemNumber().IsMatch(token.Text);

    private static List<Span> SplitTokens(Glyph[] line)
    {
        var result = new List<Span>();
        var value = new StringBuilder();
        var start = line[0].Left;
        var previous = line[0];
        foreach (var glyph in line)
        {
            if (value.Length != 0 && glyph.Left - previous.Right > Math.Max(2.2, Math.Min(previous.Width, glyph.Width) * 0.65))
            {
                result.Add(new Span(value.ToString(), start, previous.Right));
                value.Clear();
                start = glyph.Left;
            }
            value.Append(glyph.Text);
            previous = glyph;
        }
        result.Add(new Span(value.ToString(), start, previous.Right));
        return result;
    }

    private static string ReadText(IEnumerable<Glyph> glyphs, bool separateFields = false)
    {
        var value = new StringBuilder();
        Glyph? previous = null;
        foreach (var glyph in glyphs)
        {
            if (previous is { } before)
            {
                var gap = glyph.Left - before.Right;
                if (separateFields && gap > 14)
                    value.Append('\t');
                else if (gap > Math.Max(1.1, Math.Min(before.Width, glyph.Width) * 0.24))
                    value.Append(' ');
            }
            value.Append(glyph.Text);
            previous = glyph;
        }
        return value.ToString();
    }

    private static string Tight(IEnumerable<Glyph> glyphs) => string.Concat(glyphs.Select(glyph => glyph.Text));

    private static string WithoutSpaces(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

    private readonly record struct Glyph(string Text, double Left, double Right, double Baseline)
    {
        public double Width => Right - Left;
    }

    private sealed record Span(string Text, double Left, double Right);
    private sealed record Columns(Span Item, Span Barcode, Span Description, Span Quantity, Span Price, Span Amount);

    [GeneratedRegex(@"^(?:本頁)?(?:小計|合計|總計|總金額|調出合計|製表|備註)")]
    private static partial Regex Footer();

    [GeneratedRegex(@"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])")]
    private static partial Regex SpacedChinese();

    [GeneratedRegex(@"(?:調出單號|調撥單號|調出單據號碼|單據號碼|單號)[：:\t ]*([A-Z0-9][A-Z0-9-]{3,})", RegexOptions.IgnoreCase)]
    private static partial Regex OrderNumber();

    [GeneratedRegex(@"(?:調入店別|調入分店|調入門市|調入店家|調入店|店別)[：:\t ]*([^\r\n\t]+?)(?=\s*(?:調出日期|調撥日期|調出單號|調撥單號|調出店|出貨店|列印日期|列印時間|店別)\s*[：:]|\t|\r?$)", RegexOptions.Multiline)]
    private static partial Regex StoreName();

    [GeneratedRegex(@"(?:調出日期|調撥日期|單據日期)[：:\t ]*" + DateToken)]
    private static partial Regex OrderDate();

    [GeneratedRegex(@"(?<![\u3400-\u9fff])日期[：:\t ]*" + DateToken)]
    private static partial Regex UnqualifiedDate();

    [GeneratedRegex(@"列印日期[：:\t ]*" + DateToken)]
    private static partial Regex PrintDateValue();

    [GeneratedRegex(@"列印時間[：:\t ]*([0-9]{1,2}[\t ]*[:：][\t ]*[0-9]{2}[\t ]*[:：][\t ]*[0-9]{2})")]
    private static partial Regex PrintTimeValue();

    [GeneratedRegex(@"備[\t ]*註[\t ]*[：:][\t ]*([^\r\n\t]*?)(?=[\t ]*列印頁次[\t ]*[：:]|\t|\r?$)", RegexOptions.Multiline)]
    private static partial Regex NoteValue();

    [GeneratedRegex(@"列印頁次[：:\t ]*第[\t ]*([0-9]+)[\t ]*頁")]
    private static partial Regex PrintPageValue();

    [GeneratedRegex(@"^[0-9]{1,5}$")]
    private static partial Regex ItemNumber();

    [GeneratedRegex(@"^[0-9]{5,}(?:[＊*][0-9]+|[\u3400-\u9fff])*$")]
    private static partial Regex BarcodeCell();

    [GeneratedRegex(@"^(?:[＊*][0-9]+|[\u3400-\u9fff])+$")]
    private static partial Regex BarcodeSuffix();

    [GeneratedRegex(@"^[+\-−]?(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)(?:\.[0-9]+)?$")]
    private static partial Regex NumberCell();
}
