using System.Text.Json;

namespace ErpPrintInterceptor;

internal sealed record AppSettings(string WatchFolder, string OutputFolder);

internal sealed class LocalStore(string root)
{
    public AppSettings DefaultSettings => new(@"C:\ERP_Watch", Path.Combine(root, "Exports"));

    public AppSettings? LoadSettings() => Read<AppSettings>(Path.Combine(root, "settings.json"));

    public void SaveSettings(AppSettings settings) => Save(Path.Combine(root, "settings.json"), settings);

    public InventorySnapshot? LoadInventory() => Read<InventorySnapshot>(Path.Combine(root, "inventory.json"));

    public void SaveInventory(InventorySnapshot inventory) => Save(Path.Combine(root, "inventory.json"), inventory);

    public ProcessedTransfer[] LoadToday()
    {
        var folder = LocalPaths.RequireLocal(HistoryFolder(DateTimeOffset.Now));
        if (!Directory.Exists(folder))
            return [];

        return Directory.EnumerateFiles(folder, "*.json")
            .Select(Read<ProcessedTransfer>)
            .OfType<ProcessedTransfer>()
            .OrderByDescending(entry => entry.ProcessedAt)
            .ToArray();
    }

    public void AddHistory(ProcessedTransfer result) =>
        Save(Path.Combine(HistoryFolder(result.ProcessedAt), $"{Guid.NewGuid():N}.json"), result);

    private string HistoryFolder(DateTimeOffset timestamp) =>
        Path.Combine(root, "History", FormattableString.Invariant($"{timestamp.ToLocalTime():yyyy-MM-dd}"));

    private static T? Read<T>(string path) where T : class
    {
        LocalPaths.RequireLocal(path);
        if (!File.Exists(path))
            return null;

        using var input = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(input) ?? throw new InvalidDataException("本機資料內容為空。");
    }

    private static void Save<T>(string path, T value)
    {
        var folder = Path.GetDirectoryName(path)!;
        LocalPaths.RequireLocal(folder);
        Directory.CreateDirectory(folder);
        LocalPaths.WriteAtomically(path, stream => JsonSerializer.Serialize(stream, value));
    }
}

internal static class LocalPaths
{
    public static string RequireLocal(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new IOException("請選擇本機磁碟上的完整路徑。");

        var fullPath = Path.GetFullPath(path);
        var drive = Path.GetPathRoot(fullPath)!;
        if (drive.Length != 3 || drive[1] != ':' || !char.IsAsciiLetter(drive[0]) ||
            new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new IOException("請選擇本機磁碟上的資料夾或檔案。");

        // Reject junctions and placeholders before opening a file that could resolve off disk.
        var current = drive;
        foreach (var part in fullPath[drive.Length..].Split(Path.DirectorySeparatorChar,
                                                           StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                break;
            }
            catch (DirectoryNotFoundException)
            {
                break;
            }

            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("請選擇本機實體資料夾或先將檔案複製到本機。");
        }

        return fullPath;
    }

    public static void WriteAtomically(string path, Action<Stream> write)
    {
        path = RequireLocal(path);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
