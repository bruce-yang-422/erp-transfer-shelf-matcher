using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace ErpPrintInterceptor;

internal sealed record FileNamePreset(string Name, string Template);

internal sealed record AppSettings(
    string OutputFolder, int Version = 0, string FileNameTemplate = ExportFileNaming.DefaultTemplate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? KeepBoth = null,
    FileConflictMode ConflictMode = FileConflictMode.Timestamp, FileNamePreset[]? MyPresets = null);

internal sealed class LocalStore(string root)
{
    private const int CurrentSettingsVersion = 2;

    private string InventoryPath => Path.Combine(root, "inventory.json");

    public AppSettings DefaultSettings { get; } = new(GetDefaultOutputFolder(), CurrentSettingsVersion);

    public AppSettings? LoadSettings()
    {
        var saved = Read<AppSettings>(Path.Combine(root, "settings.json"));
        if (saved is { Version: 0, OutputFolder: { } folder } &&
            folder.TrimEnd('\\', '/').Equals(Path.Combine(root, "Exports"), StringComparison.OrdinalIgnoreCase))
        {
            saved = saved with { OutputFolder = DefaultSettings.OutputFolder };
        }
        if (saved is { Version: < CurrentSettingsVersion })
            saved = saved with { ConflictMode = saved.KeepBoth == true ? FileConflictMode.Legacy : FileConflictMode.Timestamp };

        return saved;
    }

    public void SaveSettings(AppSettings settings) =>
        Save(Path.Combine(root, "settings.json"), settings with { Version = CurrentSettingsVersion, KeepBoth = null });

    private static string GetDefaultOutputFolder()
    {
        const string UserShellFolders = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        const string DownloadsId = "{374DE290-123F-4565-9164-39C4925E467B}";
        var downloads = Registry.GetValue(UserShellFolders, DownloadsId, null) as string;
        if (string.IsNullOrWhiteSpace(downloads))
            downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        return Path.Combine(Environment.ExpandEnvironmentVariables(downloads), "ErpPrintInterceptor");
    }

    public InventorySnapshot? LoadInventory() => Read<InventorySnapshot>(InventoryPath);

    public void SaveInventory(InventorySnapshot inventory) => Save(InventoryPath, inventory);

    public void ClearInventory() => File.Delete(LocalPaths.RequireLocal(InventoryPath));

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

    public static string WriteAtomically(string path, Action<Stream> write, Func<int, string>? conflictSuffix = null)
    {
        path = RequireLocal(path);
        var folder = Path.GetDirectoryName(path)!;
        var temporaryPath = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            if (conflictSuffix is null)
            {
                File.Move(temporaryPath, path, overwrite: true);
                return path;
            }

            var stem = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            for (var sequence = 0; sequence < int.MaxValue; sequence++)
            {
                var candidate = sequence == 0 ? path : Path.Combine(folder, stem + conflictSuffix(sequence) + extension);
                try
                {
                    File.Move(temporaryPath, candidate);
                    return candidate;
                }
                catch (IOException) when (Path.Exists(candidate))
                {
                    // Another export may have reserved this name before the move.
                }
            }
            throw new IOException("無法分配可用的檔案名稱。");
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
