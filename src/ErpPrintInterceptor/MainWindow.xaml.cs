using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ErpPrintInterceptor;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly LocalStore store;
    private readonly ObservableCollection<ProcessedTransfer> history = [];
    private readonly List<NoticeWindow> notices = [];
    private AppSettings settings;
    private InventorySnapshot? inventory;
    private InventoryCsv? pendingCsv;
    private PdfFolderWatcher? watcher;
    private Forms.NotifyIcon? tray;
    private Forms.ToolStripMenuItem? trayPause;
    private DateOnly historyDate = DateOnly.FromDateTime(DateTime.Today);
    private DispatcherTimer? clock;
    private bool ready;
    private bool importBusy;
    private bool exiting;
    private bool arrangingNotices;

    internal MainWindow(LocalStore store)
    {
        this.store = store;
        settings = store.DefaultSettings;
        InitializeComponent();
        HistoryGrid.ItemsSource = history;
        ready = true;
    }

    internal void Start()
    {
        CreateTray();
        try
        {
            settings = store.LoadSettings() ?? settings;
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            SettingsStatus.Text = "讀不到上次的路徑設定，請確認後重新套用。";
        }

        try
        {
            inventory = store.LoadInventory();
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            ImportStatus.Text = "讀不到本機庫存快取，請重新匯入庫存 CSV。";
        }
        WatchFolderBox.Text = settings.WatchFolder;
        OutputFolderBox.Text = settings.OutputFolder;
        UpdateCache();
        LoadHistory();
        clock = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background,
            (_, _) => RefreshHistoryDay(), Dispatcher);

        if (inventory is not null)
            StartWatching();
        UpdateWatchStatus();
        if (watcher is null)
        {
            if (inventory is not null)
                MainTabs.SelectedIndex = 1;
            ShowMain();
        }
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("開啟主視窗", null, (_, _) => ShowMain());
        trayPause = new Forms.ToolStripMenuItem("暫停監看", null, (_, _) => TogglePause());
        menu.Items.Add(trayPause);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("結束程式", null, (_, _) => Exit());
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "ERP 單據攔截小幫手",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => ShowMain();
    }

    private void ShowMain()
    {
        RefreshHistoryDay();
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (exiting)
            return;
        args.Cancel = true;
        Hide();
    }

    private void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (WindowState == WindowState.Minimized)
            Hide();
    }

    private void Exit()
    {
        exiting = true;
        clock?.Stop();
        watcher?.Dispose();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        Application.Current.Shutdown();
    }

    private async void OnChooseCsv(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Title = "選擇庫存總表", Filter = "CSV 檔案 (*.csv)|*.csv", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
            await LoadCsvAsync(dialog.FileName);
    }

    private void OnInventoryDragOver(object sender, DragEventArgs args)
    {
        args.Effects = !importBusy && DroppedCsv(args) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private async void OnInventoryDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        if (DroppedCsv(args) is { } path)
            await LoadCsvAsync(path);
    }

    private static string? DroppedCsv(DragEventArgs args) =>
        args.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files &&
        Path.GetExtension(files[0]).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? files[0]
            : null;

    private async Task LoadCsvAsync(string path)
    {
        if (importBusy)
            return;

        SetImportBusy(true);
        pendingCsv = null;
        CsvName.Text = Path.GetFileName(path);
        UpdatePreview();
        ImportStatus.Text = "正在讀取 CSV…";
        try
        {
            pendingCsv = await Task.Run(() => InventoryCsv.Open(path));
            if (pendingCsv.RowCount == 0)
                throw new InvalidDataException("庫存 CSV 沒有資料，請重新下載。");
            ImportStatus.Text = "";
        }
        catch (Exception error) when (IsLocalDataError(error) || error is DecoderFallbackException)
        {
            pendingCsv = null;
            ImportStatus.Text = error is InvalidDataException ? error.Message : "無法開啟 CSV，請確認檔案已下載到本機並採用 UTF-8 編碼。";
        }
        finally
        {
            SetImportBusy(false);
            UpdatePreview();
        }
    }

    private void OnPreviewControlChanged(object sender, RoutedEventArgs args)
    {
        if (!ready)
            return;
        if (sender == HasHeader && HasHeader.IsChecked == false)
            ManualColumns.IsChecked = true;
        if (pendingCsv is not null)
            ImportStatus.Text = "";
        UpdatePreview();
    }

    private int StartIndex() =>
        int.TryParse(HeaderIndex.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? start : -1;

    private (int Barcode, int Location) ChosenColumns(int index) =>
        ManualColumns.IsChecked == true || HasHeader.IsChecked == false
            ? (InventoryCsv.ReadColumn(BarcodeColumn.Text), InventoryCsv.ReadColumn(LocationColumn.Text))
            : pendingCsv?.DetectColumns(index) ?? (-1, -1);

    private void UpdatePreview()
    {
        var hasHeader = HasHeader.IsChecked == true;
        StartLabel.Content = hasHeader ? "標題列索引" : "起始列索引";
        ManualControls.Visibility = ManualColumns.IsChecked == true || !hasHeader ? Visibility.Visible : Visibility.Collapsed;
        InventoryPreview.ItemsSource = null;
        InventoryPreview.Columns.Clear();
        PreviewEmpty.Visibility = Visibility.Visible;
        PreviewEmpty.Text = "選擇 CSV 後會顯示欄位預覽";
        SaveInventoryButton.IsEnabled = false;
        if (pendingCsv is null)
            return;

        var index = StartIndex();
        if (index < 0 || index >= pendingCsv.RowCount)
        {
            ImportStatus.Text = $"索引從 0 開始，請輸入 0 到 {pendingCsv.RowCount - 1}。";
            return;
        }

        var header = hasHeader ? pendingCsv.Row(index) : [];
        var firstRow = index + (hasHeader ? 1 : 0);
        var rows = Enumerable.Range(firstRow, Math.Min(8, pendingCsv.RowCount - firstRow))
            .Select(pendingCsv.Row).ToArray();
        var width = Math.Max(header.Length, rows.Select(row => row.Length).DefaultIfEmpty().Max());
        var (barcode, location) = ChosenColumns(index);
        var visible = Enumerable.Range(0, Math.Min(14, width))
            .Concat(new[] { barcode, location }.Where(column => column >= 0 && column < width))
            .Distinct().Order().ToArray();
        var table = new DataTable { Locale = CultureInfo.InvariantCulture };
        var cellStyle = new Style(typeof(TextBlock));
        cellStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.NoWrap));
        cellStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cellStyle.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
        foreach (var column in visible)
        {
            var identifier = InventoryCsv.ColumnName(column);
            var caption = InventoryCsv.Cell(header, column);
            table.Columns.Add(identifier, typeof(string));
            InventoryPreview.Columns.Add(new DataGridTextColumn
            {
                Header = caption.Length == 0 ? identifier : $"{identifier} · {caption}",
                Binding = new Binding($"[{identifier}]"),
                ElementStyle = cellStyle,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = column == barcode ? 126 : 90
            });
        }
        foreach (var row in rows)
            table.Rows.Add(visible.Select(column => (object)InventoryCsv.Cell(row, column)).ToArray());
        InventoryPreview.ItemsSource = table.DefaultView;
        PreviewEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewEmpty.Text = rows.Length == 0 ? "此索引之後沒有資料列" : "";

        var validColumns = barcode >= 0 && location >= 0 && barcode != location;
        if (string.IsNullOrEmpty(ImportStatus.Text))
            ImportStatus.Text = validColumns
                ? $"條碼欄 {InventoryCsv.ColumnName(barcode)}　櫃位欄 {InventoryCsv.ColumnName(location)}"
                : "找不到條碼或櫃位欄，請調整標題列或手動指定。";
        SaveInventoryButton.IsEnabled = validColumns && rows.Length != 0 && !importBusy;
    }

    private async void OnImportInventory(object sender, RoutedEventArgs args)
    {
        if (pendingCsv is not { } csv || importBusy)
            return;

        var start = StartIndex();
        var hasHeader = HasHeader.IsChecked == true;
        var (barcode, location) = ChosenColumns(start);
        var current = inventory;
        SetImportBusy(true);
        ImportStatus.Text = "正在更新本機快取…";
        try
        {
            var imported = await Task.Run(() =>
            {
                var snapshot = csv.ToInventory(start, hasHeader, barcode, location);
                if (current?.HasSameContents(snapshot) == true)
                    return null;
                store.SaveInventory(snapshot);
                return snapshot;
            });
            if (imported is null)
            {
                ImportStatus.Text = "庫存總表內容沒有變更，無需更新。";
                return;
            }

            Volatile.Write(ref inventory, imported);
            UpdateCache();
            ImportStatus.Text = $"已匯入 {imported.RowCount:N0} 筆庫存資料。";
            if (watcher is null)
                StartWatching();
            UpdateWatchStatus();
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            ImportStatus.Text = error is InvalidDataException ? error.Message : "無法更新本機快取，請確認本機磁碟空間及寫入權限，再重新匯入。";
        }
        finally
        {
            SetImportBusy(false);
            UpdatePreview();
        }
    }

    private void SetImportBusy(bool value)
    {
        importBusy = value;
        ChooseCsvButton.IsEnabled = !value;
        HeaderIndex.IsEnabled = !value;
        HasHeader.IsEnabled = !value;
        ManualColumns.IsEnabled = !value;
        ManualControls.IsEnabled = !value;
        if (value)
            SaveInventoryButton.IsEnabled = false;
    }

    private void UpdateCache()
    {
        CacheCount.Text = inventory is null ? "尚未匯入" : $"{inventory.RowCount:N0} 筆";
        CacheUpdated.Text = inventory is null ? "請先選擇庫存 CSV。" : $"更新於 {inventory.ImportedAt.ToLocalTime():yyyy/MM/dd HH:mm}";
    }

    private void OnBrowseWatch(object sender, RoutedEventArgs args) => BrowseFolder(WatchFolderBox, "選擇熱資料夾");
    private void OnBrowseOutput(object sender, RoutedEventArgs args) => BrowseFolder(OutputFolderBox, "選擇輸出資料夾");

    private void BrowseFolder(TextBox input, string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (dialog.ShowDialog(this) == true)
            input.Text = dialog.FolderName;
    }

    private void OnSaveSettings(object sender, RoutedEventArgs args)
    {
        PdfFolderWatcher? replacement = null;
        try
        {
            var newSettings = new AppSettings(
                Path.TrimEndingDirectorySeparator(LocalPaths.RequireLocal(WatchFolderBox.Text.Trim())),
                Path.TrimEndingDirectorySeparator(LocalPaths.RequireLocal(OutputFolderBox.Text.Trim())));
            Directory.CreateDirectory(newSettings.WatchFolder);
            Directory.CreateDirectory(newSettings.OutputFolder);
            var restart = watcher is not { IsHealthy: true } ||
                          !newSettings.WatchFolder.Equals(settings.WatchFolder, StringComparison.OrdinalIgnoreCase);
            if (restart && inventory is not null)
            {
                replacement = MakeWatcher(newSettings.WatchFolder);
                replacement.SetPaused(watcher?.IsPaused == true);
            }
            store.SaveSettings(newSettings);
            settings = newSettings;
            if (replacement is not null)
            {
                watcher?.Dispose();
                watcher = replacement;
                replacement = null;
            }
            SettingsStatus.Text = "已儲存監看及輸出資料夾設定。";
            UpdateWatchStatus();
        }
        catch (Exception error) when (IsLocalDataError(error) || error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            SettingsStatus.Text = "無法套用。請選擇有讀寫權限的本機資料夾。";
        }
        finally
        {
            replacement?.Dispose();
        }
    }

    private void StartWatching()
    {
        try
        {
            Directory.CreateDirectory(LocalPaths.RequireLocal(settings.WatchFolder));
            watcher = MakeWatcher(settings.WatchFolder);
        }
        catch (Exception error) when (IsLocalDataError(error) || error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            SettingsStatus.Text = "無法開啟預設或上次使用的熱資料夾，請選擇有讀取權限的本機資料夾。";
            MainTabs.SelectedIndex = 1;
        }
    }

    private PdfFolderWatcher MakeWatcher(string folder) => new(folder, ProcessPdf, ReportWatchError);

    private void OnTogglePause(object sender, RoutedEventArgs args) => TogglePause();

    private void TogglePause()
    {
        if (watcher is not { } current)
            return;
        current.SetPaused(!current.IsPaused);
        UpdateWatchStatus();
    }

    private void UpdateWatchStatus()
    {
        var monitoring = watcher is { IsPaused: false };
        WatchStatus.Text = inventory is null ? "待匯入庫存" :
            watcher is null ? "待設定監看" : monitoring ? "監看中" : "已暫停";
        StatusDot.Fill = (Brush)FindResource(monitoring ? "AccentBrush" : "WarningBrush");
        PauseButton.IsEnabled = watcher is not null;
        PauseButton.Content = monitoring ? "暫停監看" : "恢復監看";
        if (trayPause is not null)
        {
            trayPause.Enabled = PauseButton.IsEnabled;
            trayPause.Text = (string)PauseButton.Content;
        }
        FooterStatus.Text = watcher is null ? "本機離線作業" : $"熱資料夾　{settings.WatchFolder}";
    }

    private void ProcessPdf(string path, Stream stream)
    {
        if (Volatile.Read(ref inventory) is not { } snapshot)
            return;

        var fileName = Path.GetFileName(path);
        ProcessedTransfer result;
        try
        {
            result = new ProcessedTransfer(fileName, DateTimeOffset.Now, TransferPdf.Read(stream).Match(snapshot));
        }
        catch (InvalidDataException error)
        {
            ReportWatchError(fileName, error.Message);
            return;
        }
        catch (Exception)
        {
            ReportWatchError(fileName, "無法讀取這份 PDF。請確認檔案能開啟，再從 ERP 重新匯出。");
            return;
        }

        try
        {
            store.AddHistory(result);
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            ReportWatchError(fileName, "已完成比對，但無法儲存處理紀錄。請先從攔截完成視窗匯出。");
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (exiting)
                return;
            RefreshHistoryDay();
            if (!history.Any(entry => entry.ProcessedAt == result.ProcessedAt && entry.SourceName == result.SourceName))
                history.Insert(0, result);
            HistoryEmpty.Visibility = Visibility.Collapsed;
            ShowTransfer(result);
        });
    }

    private void ReportWatchError(string file, string message) => Dispatcher.BeginInvoke(() =>
    {
        if (!exiting)
            ShowNotice(new NoticeWindow(file, message));
    });

    private void RefreshHistoryDay()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (today == historyDate)
            return;
        historyDate = today;
        LoadHistory();
    }

    private void LoadHistory()
    {
        try
        {
            var entries = store.LoadToday();
            history.Clear();
            foreach (var entry in entries)
                history.Add(entry);
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            ReportWatchError("處理紀錄", "讀不到今日的處理紀錄，請確認本機資料夾可讀取。");
        }
        HistoryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHistorySelection(object sender, SelectionChangedEventArgs args)
    {
        if (ready)
            ReexportButton.IsEnabled = HistoryGrid.SelectedItem is ProcessedTransfer;
    }

    private void OnReexport(object sender, RoutedEventArgs args)
    {
        if (HistoryGrid.SelectedItem is ProcessedTransfer entry)
            ShowTransfer(entry);
    }

    private void ShowTransfer(ProcessedTransfer result) => ShowNotice(new NoticeWindow(result, format =>
    {
        var output = settings.OutputFolder;
        return Task.Run(() => TransferExport.Save(result.Order, output, format));
    }));

    private void ShowNotice(NoticeWindow notice)
    {
        notices.Add(notice);
        notice.Closed += (_, _) =>
        {
            notices.Remove(notice);
            ArrangeNotices();
        };
        notice.SizeChanged += (_, _) => ArrangeNotices();
        ArrangeNotices();
    }

    private void ArrangeNotices()
    {
        if (arrangingNotices || exiting)
            return;

        arrangingNotices = true;
        try
        {
            var area = SystemParameters.WorkArea;
            var bottom = area.Bottom - 14;
            foreach (var notice in notices)
            {
                notice.Left = area.Right - notice.Width - 14;
                notice.MeasureForStack();
                if (bottom - notice.StackHeight < area.Top + 10)
                {
                    if (notice.IsVisible)
                        notice.Hide();
                    continue;
                }

                notice.Top = bottom - notice.StackHeight;
                if (!notice.IsVisible)
                    notice.Show();
                bottom = notice.Top - 10;
            }
        }
        finally
        {
            arrangingNotices = false;
        }
    }

    private static bool IsLocalDataError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;
}
