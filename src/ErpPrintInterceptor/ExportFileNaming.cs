using System.Globalization;
using System.Text.RegularExpressions;

namespace ErpPrintInterceptor;

internal enum FileConflictMode { Timestamp, Overwrite, Numbered, Legacy }

internal sealed record ExportName(string Stem, bool UsedSafeCharacters);

internal static partial class ExportFileNaming
{
    private const string OrderNumber = "{單號}";
    private const string Store = "{調入店別}";
    private const string OrderDate = "{調出日期}";
    private const string ExportDate = "{匯出日期}";
    private const string ExportTime = "{匯出時間}";
    private static readonly char[] InvalidCharacters = Path.GetInvalidFileNameChars();

    public const string DefaultTemplate = "調出單_" + OrderNumber;
    public const string StoreField = Store;
    public static IReadOnlyList<string> Fields { get; } = [OrderNumber, Store, OrderDate, ExportDate, ExportTime];

    public static ExportName CreateName(
        string? template, TransferOrder order, DateTimeOffset exportedAt, FileConflictMode conflict)
    {
        template = template?.Trim() ?? "";
        if (template.Length == 0)
            throw new InvalidDataException("請輸入檔案名稱範本。");
        if (template.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
            template.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("請移除範本中的 .csv 或 .xlsx。程式會依匯出格式加入副檔名。");
        var adjusted = false;
        var expanded = TemplateField().Replace(SafeText(template), match => match.Value switch
        {
            OrderNumber => FieldValue(order.Number),
            Store => FieldValue(order.Store),
            OrderDate => FieldValue(CompactOrderDate(order.Date)),
            ExportDate => exportedAt.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            ExportTime => exportedAt.ToString("HHmmss", CultureInfo.InvariantCulture),
            _ => throw new InvalidDataException($"無法辨識欄位 {match.Value}，請使用下方的插入欄位按鈕。")
        });
        var stem = EmptyFields().Replace(expanded, match =>
        {
            if (match.Index == 0 || match.Index + match.Length == expanded.Length)
                return "";

            var left = match.Groups[1].Value;
            return left.Length == 0 ? match.Groups[2].Value : left;
        }).Trim().TrimEnd('.', ' ');

        if (stem.Length == 0)
            throw new InvalidDataException("這個範本產生空白檔名，請加入文字或欄位。");

        if (ReservedDevice().IsMatch(stem.Split('.', 2)[0].TrimEnd()))
        {
            stem = "_" + stem;
            adjusted = true;
        }

        // Keep room for .xlsx and the longest possible suffix for the selected strategy.
        var suffixLength = conflict switch
        {
            FileConflictMode.Overwrite => 0,
            FileConflictMode.Numbered => 11,
            FileConflictMode.Legacy => 13,
            _ => 27
        };
        var limit = 255 - 5 - suffixLength;
        if (stem.Length > limit)
            throw new InvalidDataException($"檔名主體為 {stem.Length} 字元，此策略最多 {limit} 字元。請縮短範本。");

        return new ExportName(stem, adjusted);

        string FieldValue(string value) => string.IsNullOrWhiteSpace(value) ? "\0" : SafeText(value.Trim());

        string SafeText(string value)
        {
            if (value.IndexOfAny(InvalidCharacters) < 0)
                return value;
            adjusted = true;
            return string.Concat(value.Select(character => InvalidCharacters.Contains(character) ? '_' : character));
        }
    }

    public static Func<int, string>? ConflictSuffix(FileConflictMode conflict, DateTimeOffset exportedAt)
    {
        var stamp = exportedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        return conflict switch
        {
            FileConflictMode.Overwrite => null,
            FileConflictMode.Numbered => sequence => FormattableString.Invariant($"_{sequence:D3}"),
            FileConflictMode.Legacy => sequence => FormattableString.Invariant($" ({sequence + 1})"),
            _ => sequence => sequence == 1 ? $"_{stamp}" : FormattableString.Invariant($"_{stamp}_{sequence - 1:D3}")
        };
    }

    private static string CompactOrderDate(string date)
    {
        var parts = DatePart().Matches(date);
        return parts.Count == 3
            ? parts[0].Value + parts[1].Value.PadLeft(2, '0') + parts[2].Value.PadLeft(2, '0')
            : date;
    }

    [GeneratedRegex(@"\{[^{}]+\}|[{}]")]
    private static partial Regex TemplateField();

    [GeneratedRegex(@"[0-9]+")]
    private static partial Regex DatePart();

    [GeneratedRegex(@"([ _-]*)\x00([ _-]*)(?:\x00[ _-]*)*")]
    private static partial Regex EmptyFields();

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedDevice();
}
