using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ErpPrintInterceptor;

internal sealed record InventorySnapshot(
    DateTimeOffset ImportedAt, int RowCount, Dictionary<string, string[]> Locations)
{
    public bool HasSameContents(InventorySnapshot other) =>
        RowCount == other.RowCount && Locations.Count == other.Locations.Count &&
        Locations.All(pair => other.Locations.TryGetValue(pair.Key, out var values) &&
                              pair.Value.SequenceEqual(values));
}

internal sealed record TransferLine(
    string Item, string Barcode, string Description, string Quantity, string Price, string Amount)
{
    public string? Location { get; init; }
    public string LocationText => Location ?? "無櫃位";
}

internal sealed record TransferOrder(string Number, string Store, string Date, TransferLine[] Lines)
{
    public const string ReportCode = "ITR82A";

    public string? Department { get; init; }
    public string? PrintDate { get; init; }
    public string? PrintTime { get; init; }
    public string? Note { get; init; }
    public string? PrintPage { get; init; }

    public TransferOrder Match(InventorySnapshot inventory) => this with
    {
        Lines = Lines.Select(line =>
            inventory.Locations.TryGetValue(BarcodeKey.Normalize(line.Barcode), out var locations)
                ? line with { Location = string.Join(" / ", locations) }
                : line).ToArray()
    };
}

internal sealed record ProcessedTransfer(string SourceName, DateTimeOffset ProcessedAt, TransferOrder Order)
{
    public string TimeText => ProcessedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public int LineCount => Order.Lines.Length;
    public int MissingCount => Order.Lines.Count(line => line.Location is null);
}

internal static partial class BarcodeKey
{
    public static string Normalize(string barcode)
    {
        var value = barcode.Normalize(NormalizationForm.FormKC);
        value = string.Concat(value.Where(character => !char.IsWhiteSpace(character)));
        // Strip box sizes and trailing Chinese status text in either order.
        return Suffixes().Replace(value, "");
    }

    [GeneratedRegex(@"(?:\*[0-9]+|[\u3400-\u9fff])+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Suffixes();
}
