using System.Diagnostics;
using System.Threading.Channels;

namespace ErpPrintInterceptor;

internal sealed class PdfFolderWatcher : IDisposable
{
    private readonly string folder;
    private readonly FileSystemWatcher watcher;
    private readonly CancellationTokenSource cancellation = new();
    private readonly Channel<bool> signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite
    });
    private readonly Dictionary<string, Fingerprint> handled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingFile> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string, Stream> process;
    private readonly Action<string, string> reportError;
    private readonly Task worker;
    private volatile bool paused;
    private volatile bool healthy = true;
    private bool readFailed;

    public PdfFolderWatcher(string folder, Action<string, Stream> process, Action<string, string> reportError)
    {
        this.folder = LocalPaths.RequireLocal(folder);
        this.process = process;
        this.reportError = reportError;
        watcher = new FileSystemWatcher(this.folder, "*.pdf")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite |
                           NotifyFilters.Size | NotifyFilters.CreationTime
        };
        try
        {
            foreach (var file in ListPdfs())
                handled[file.FullName] = Fingerprint.Read(file);
            watcher.Created += Signal;
            watcher.Changed += Signal;
            watcher.Deleted += Signal;
            watcher.Renamed += Signal;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
        }
        catch
        {
            watcher.Dispose();
            cancellation.Dispose();
            throw;
        }

        worker = Task.Run(() => RunAsync(cancellation.Token));
        signals.Writer.TryWrite(true);
    }

    public bool IsPaused => paused;
    public bool IsHealthy => healthy;

    public void SetPaused(bool value)
    {
        paused = value;
        if (!paused)
            signals.Writer.TryWrite(true);
    }

    private void Signal(object sender, FileSystemEventArgs args) => signals.Writer.TryWrite(true);

    private void OnWatcherError(object sender, ErrorEventArgs args)
    {
        signals.Writer.TryWrite(true);
        if (args.GetException() is not InternalBufferOverflowException)
        {
            healthy = false;
            reportError(Path.GetFileName(folder), "監看資料夾已無法使用，請在「監看設定」重新選擇並套用。");
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        try
        {
            // Reconcile periodically to recover from dropped file system notifications.
            while (await WaitForSignalAsync(token))
            {
                if (!paused)
                    Reconcile(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> WaitForSignalAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(pending.Count == 0 || paused ? 3500 : 450);
        try
        {
            return await signals.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return true;
        }
    }

    private void Reconcile(CancellationToken token)
    {
        FileInfo[] files;
        try
        {
            files = ListPdfs().ToArray();
            readFailed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            healthy = false;
            if (!readFailed)
                reportError(Path.GetFileName(folder), "讀不到監看資料夾，請確認資料夾存在且有讀取權限。");
            readFailed = true;
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (paused)
                return;

            if (!file.Exists)
                continue;

            var path = file.FullName;
            seen.Add(path);
            var fingerprint = Fingerprint.Read(file);
            if (handled.TryGetValue(path, out var previous) && previous == fingerprint)
                continue;

            var now = Stopwatch.GetTimestamp();
            if (!pending.TryGetValue(path, out var candidate) || candidate.Fingerprint != fingerprint)
            {
                pending[path] = new PendingFile(fingerprint, now);
                continue;
            }
            if (Stopwatch.GetElapsedTime(candidate.StableSince, now).TotalMilliseconds < 350)
                continue;

            var stream = OpenReadyFile(path, candidate, out var retry);
            if (retry)
                continue;

            handled[path] = fingerprint;
            pending.Remove(path);
            using (stream)
            {
                if (stream is not null)
                    process(path, stream);
            }
        }

        foreach (var missing in handled.Keys.Where(key => !seen.Contains(key)).ToArray())
            handled.Remove(missing);
        foreach (var missing in pending.Keys.Where(key => !seen.Contains(key)).ToArray())
            pending.Remove(missing);
    }

    private FileStream? OpenReadyFile(string path, PendingFile candidate, out bool retry)
    {
        retry = false;
        try
        {
            LocalPaths.RequireLocal(path);
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var info = new FileInfo(path);
            if (!info.Exists || Fingerprint.Read(info) != candidate.Fingerprint)
            {
                stream.Dispose();
                retry = true;
                return null;
            }
            return stream;
        }
        catch (IOException) when (Stopwatch.GetElapsedTime(candidate.StableSince).TotalSeconds < 20)
        {
            retry = true;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            reportError(Path.GetFileName(path), "PDF 仍在寫入、被其他程式使用或無法讀取。請關閉檔案後重新匯出到本機監看資料夾。");
            return null;
        }
    }

    private IEnumerable<FileInfo> ListPdfs() => new DirectoryInfo(LocalPaths.RequireLocal(folder))
        .EnumerateFiles("*.pdf", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
        .Where(file => file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        cancellation.Cancel();
        signals.Writer.TryComplete();
        watcher.Dispose();
        _ = worker.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private readonly record struct Fingerprint(long Length, DateTime Modified, DateTime Created)
    {
        public static Fingerprint Read(FileInfo file) => new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
    }

    private sealed record PendingFile(Fingerprint Fingerprint, long StableSince);
}
