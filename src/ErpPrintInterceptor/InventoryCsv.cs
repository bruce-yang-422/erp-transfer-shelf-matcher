using System.Text;

namespace ErpPrintInterceptor;

internal sealed class InventoryCsv(IReadOnlyList<string[]> rows)
{
    public int RowCount => rows.Count;

    public string[] Row(int index) => index >= 0 && index < rows.Count ? rows[index] : [];

    public (int Barcode, int Location) DetectColumns(int headerIndex)
    {
        var header = Row(headerIndex);
        return (FindColumn(header, "barcode"), FindColumn(header, "loc"));
    }

    public InventorySnapshot ToInventory(int startIndex, bool hasHeader, int barcodeIndex, int locationIndex)
    {
        if (startIndex < 0 || startIndex >= rows.Count)
            throw new InvalidDataException("請選擇 CSV 範圍內的標題列或資料起始列。");
        if (barcodeIndex < 0 || locationIndex < 0 || barcodeIndex == locationIndex)
            throw new InvalidDataException("找不到條碼或櫃位欄，請調整標題列或手動指定不同欄位。");

        var locations = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        for (int index = startIndex + (hasHeader ? 1 : 0); index < rows.Count; index++)
        {
            var row = rows[index];
            var barcode = BarcodeKey.Normalize(Cell(row, barcodeIndex));
            var location = Cell(row, locationIndex);
            if (barcode.Length == 0 || location.Length == 0)
                continue;

            if (!locations.TryGetValue(barcode, out var values))
                locations[barcode] = values = [];
            if (!values.Contains(location, StringComparer.Ordinal))
                values.Add(location);
            count++;
        }

        if (count == 0)
            throw new InvalidDataException("找不到同時有條碼和櫃位的資料，請檢查欄位與起始列。");

        return new InventorySnapshot(DateTimeOffset.Now, count,
            locations.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase));
    }

    public static InventoryCsv Open(string path)
    {
        using var reader = new StreamReader(LocalPaths.RequireLocal(path), new UTF8Encoding(false, true));
        var rows = new List<string[]>();
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        var afterQuote = false;
        while (reader.Read() is var code && code != -1)
        {
            var character = (char)code;
            if (quoted)
            {
                if (character != '"')
                    value.Append(character);
                else if (reader.Peek() == '"')
                {
                    reader.Read();
                    value.Append('"');
                }
                else
                {
                    quoted = false;
                    afterQuote = true;
                }
                continue;
            }

            switch (character)
            {
                case '"' when value.Length == 0 && !afterQuote:
                    quoted = true;
                    break;
                case ',':
                    FinishField();
                    break;
                case '\r':
                case '\n':
                    if (character == '\r' && reader.Peek() == '\n')
                        reader.Read();
                    FinishRow();
                    break;
                default:
                    if (afterQuote || character == '"')
                        throw new InvalidDataException("CSV 引號格式有誤，請重新下載庫存總表。");
                    value.Append(character);
                    break;
            }
        }

        if (quoted)
            throw new InvalidDataException("CSV 有未結束的引號，請重新下載庫存總表。");
        if (value.Length != 0 || fields.Count != 0 || afterQuote)
            FinishRow();
        return new InventoryCsv(rows);

        void FinishField()
        {
            fields.Add(value.ToString());
            value.Clear();
            afterQuote = false;
        }

        void FinishRow()
        {
            FinishField();
            rows.Add(fields.ToArray());
            fields.Clear();
        }
    }

    public static string Cell(string[] row, int column) =>
        column >= 0 && column < row.Length ? row[column].Trim() : "";

    public static int ReadColumn(string text)
    {
        var column = 0;
        foreach (var letter in text.Trim().ToUpperInvariant())
        {
            if (letter is < 'A' or > 'Z' || column > 16384)
                return -1;
            column = column * 26 + letter - 'A' + 1;
        }
        return column <= 16384 ? column - 1 : -1;
    }

    public static string ColumnName(int index)
    {
        var result = "";
        for (int column = index + 1; column > 0; column = (column - 1) / 26)
            result = (char)('A' + (column - 1) % 26) + result;
        return result;
    }

    private static int FindColumn(string[] columns, string name) =>
        Array.FindIndex(columns, column => column.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
}
