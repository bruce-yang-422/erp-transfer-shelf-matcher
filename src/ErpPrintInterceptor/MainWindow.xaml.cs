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
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ErpPrintInterceptor;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly Uri LogoResource = new("/ErpPrintInterceptor;component/Assets/logo.ico", UriKind.Relative);
    private static readonly TransferOrder SampleOrder = new("20261214005", "範例門市", "2026.12.14", []);
    private static readonly FileNamePreset PickMyPreset = new("選擇我的範本", "");
    private readonly LocalStore store;
    private readonly ObservableCollection<ProcessedTransfer> history = [];
    private readonly ObservableCollection<FileNamePreset> myPresets = [PickMyPreset];
    private AppSettings settings;
    private InventorySnapshot? inventory;
    private bool inventoryReadFailed;
    private InventoryCsv? pendingCsv;
    private string? pendingPdf;
    private TransferOrder? previewOrder;
    private DateOnly historyDate = DateOnly.FromDateTime(DateTime.Today);
    private DispatcherTimer? clock;
    private bool ready;
    private bool importBusy;
    private bool comparingPdf;
    private bool closeAfterWork;

    private bool IsBusy => importBusy || comparingPdf || PdfResult.IsExporting;
    private bool CanClearInventory => !IsBusy && !closeAfterWork && (inventory is not null || inventoryReadFailed);

    internal MainWindow(LocalStore store)
    {
        this.store = store;
        settings = store.DefaultSettings;
        InitializeComponent();
        using var logo = OpenLogo();
        var iconFrames = new IconBitmapDecoder(logo, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var artwork = iconFrames.Frames.MaxBy(frame => frame.PixelWidth);
        Icon = artwork;
        TitleLogo.Source = artwork;
        HeaderLogo.Source = artwork;
        HistoryGrid.ItemsSource = history;
        FileNameFields.ItemsSource = ExportFileNaming.Fields.Select(field => field[1..^1]);
        MyPresetsBox.ItemsSource = myPresets;
        MyPresetsBox.SelectedIndex = 0;
        FileNameEditor.TemplateChanged += OnTemplateChanged;
        PdfResult.SaveOrder = SaveOrderAsync;
        PdfResult.ExportStateChanged += FinishFileOperation;
        ready = true;
    }

    internal void Start()
    {
        var settingsMessage = "";
        try
        {
            settings = store.LoadSettings() ?? settings;
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            settingsMessage = "讀不到上次的輸出設定，請確認後重新套用。";
        }

        try
        {
            inventory = store.LoadInventory();
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            inventoryReadFailed = true;
            ImportStatus.Text = "讀不到本機庫存快取，請重新匯入庫存 CSV。";
        }
        OutputFolderBox.Text = settings.OutputFolder;
        FileNameEditor.LoadTemplate(settings.FileNameTemplate);
        ConflictModeBox.SelectedValue = settings.ConflictMode.ToString();
        foreach (var preset in settings.MyPresets ?? [])
            myPresets.Add(preset);
        SettingsStatus.Text = settingsMessage;
        UpdateFileNamePreview();
        if (string.Equals(settings.OutputFolder, store.DefaultSettings.OutputFolder, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(LocalPaths.RequireLocal(settings.OutputFolder));
            }
            catch (Exception error) when (IsLocalDataError(error) || error is ArgumentException)
            {
                SettingsStatus.Text = "無法建立預設輸出資料夾，請選擇可寫入的本機資料夾。";
            }
        }

        UpdateCache();
        LoadHistory();
        clock = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background,
            (_, _) => RefreshHistoryDay(), Dispatcher);

        UpdatePdfActions();
        Show();
    }

    private static Stream OpenLogo() =>
        Application.GetResourceStream(LogoResource)?.Stream ?? throw new InvalidOperationException("找不到程式圖示。");

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (IsBusy)
        {
            closeAfterWork = true;
            MainTabs.IsEnabled = false;
            args.Cancel = true;
            UpdatePdfActions();
        }
    }

    private void FinishFileOperation()
    {
        if (closeAfterWork && !IsBusy)
            Close();
        else
            UpdatePdfActions();
    }

    protected override void OnClosed(EventArgs args)
    {
        clock?.Stop();
        base.OnClosed(args);
    }

    private async void OnChoosePdf(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Title = "選擇調出單 PDF", Filter = "PDF 檔案 (*.pdf)|*.pdf", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
            await SelectPdfAsync(dialog.FileName);
    }

    private void OnPdfDragOver(object sender, DragEventArgs args)
    {
        if (DroppedFile(args, ".pdf") is null)
            return;
        args.Effects = IsBusy || closeAfterWork ? DragDropEffects.None : DragDropEffects.Copy;
        args.Handled = true;
    }

    private async void OnPdfDrop(object sender, DragEventArgs args)
    {
        if (DroppedFile(args, ".pdf") is { } path)
        {
            args.Handled = true;
            await SelectPdfAsync(path);
        }
    }

    private async Task SelectPdfAsync(string path)
    {
        if (IsBusy || closeAfterWork)
            return;

        pendingPdf = path;
        MainTabs.SelectedItem = PdfTab;
        PdfResult.ClearResult();
        previewOrder = null;
        PdfName.Text = Path.GetFileName(path);
        ChoosePdfButton.Content = "選擇 PDF";
        if (inventory is null)
        {
            SetPdfStatus("已選取調出單。請先匯入庫存 CSV，工具會接著比對這份 PDF。");
            OpenInventoryButton.Visibility = Visibility.Visible;
            return;
        }

        await ComparePendingPdfAsync();
    }

    private void OnOpenInventory(object sender, RoutedEventArgs args) => MainTabs.SelectedItem = InventoryTab;

    private async Task ComparePendingPdfAsync()
    {
        if (closeAfterWork || pendingPdf is not { } path || inventory is not { } snapshot)
            return;

        pendingPdf = null;
        comparingPdf = true;
        MainTabs.SelectedItem = PdfTab;
        OpenInventoryButton.Visibility = Visibility.Collapsed;
        SetPdfStatus("正在解析 PDF 並比對櫃位…");
        UpdatePdfActions();
        try
        {
            var result = await Task.Run(() =>
            {
                using var pdf = File.OpenRead(LocalPaths.RequireLocal(path));
                var order = TransferPdf.Read(pdf).Match(snapshot);
                return new ProcessedTransfer(Path.GetFileName(path), DateTimeOffset.Now, order);
            });

            var historySaved = true;
            try
            {
                await Task.Run(() => store.AddHistory(result));
            }
            catch (Exception error) when (IsLocalDataError(error))
            {
                historySaved = false;
            }

            RefreshHistoryDay();
            if (DateOnly.FromDateTime(result.ProcessedAt.LocalDateTime) == historyDate &&
                !history.Any(entry => entry.ProcessedAt == result.ProcessedAt && entry.SourceName == result.SourceName))
                history.Insert(0, result);
            HistoryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetPdfStatus(historySaved ? "" : "比對已完成，處理紀錄無法儲存。可直接匯出本次結果。", !historySaved);
            ShowTransfer(result);
        }
        catch (InvalidDataException error)
        {
            SetPdfStatus(error.Message, warning: true);
        }
        catch (Exception)
        {
            SetPdfStatus("無法開啟這份 PDF。請確認檔案可正常開啟，並複製到本機資料夾再選取。", warning: true);
        }
        finally
        {
            comparingPdf = false;
            FinishFileOperation();
        }
    }

    private void SetPdfStatus(string message, bool warning = false)
    {
        PdfStatus.Text = message;
        PdfStatus.Foreground = (Brush)FindResource(warning ? "WarningBrush" : "MutedBrush");
        PdfStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdatePdfActions()
    {
        var canSelect = !IsBusy && !closeAfterWork;
        ChoosePdfButton.IsEnabled = canSelect;
        ClearCacheButton.IsEnabled = CanClearInventory;
        ReexportButton.IsEnabled = canSelect && HistoryGrid.SelectedItem is ProcessedTransfer;
        FooterStatus.Text = closeAfterWork
            ? "正在完成檔案作業，完成後會自動關閉。"
            : $"輸出資料夾　{settings.OutputFolder}";
    }

    private async void OnChooseCsv(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Title = "選擇庫存總表", Filter = "CSV 檔案 (*.csv)|*.csv", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
            await LoadCsvAsync(dialog.FileName);
    }

    private void OnInventoryDragOver(object sender, DragEventArgs args)
    {
        args.Effects = !importBusy && DroppedFile(args, ".csv") is not null ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private async void OnInventoryDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        if (DroppedFile(args, ".csv") is { } path)
            await LoadCsvAsync(path);
    }

    private static string? DroppedFile(DragEventArgs args, string extension) =>
        args.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files &&
        Path.GetExtension(files[0]).Equals(extension, StringComparison.OrdinalIgnoreCase)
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
            FinishFileOperation();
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

            inventory = imported;
            inventoryReadFailed = false;
            UpdateCache();
            CacheActionStatus.Visibility = Visibility.Collapsed;
            ImportStatus.Text = $"已匯入 {imported.RowCount:N0} 筆庫存資料。";
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            ImportStatus.Text = error is InvalidDataException ? error.Message : "無法更新本機快取，請確認本機磁碟空間及寫入權限，再重新匯入。";
        }
        finally
        {
            SetImportBusy(false);
            UpdatePreview();
            FinishFileOperation();
        }

        await ComparePendingPdfAsync();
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
        UpdatePdfActions();
    }

    private async void OnClearCache(object sender, RoutedEventArgs args)
    {
        if (!CanClearInventory)
            return;

        var choice = MessageBox.Show(this,
            "確定要清除本機庫存快取？清除後需重新匯入庫存 CSV，才能比對新的調出單。",
            "清除庫存快取", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (choice != MessageBoxResult.Yes)
            return;

        SetImportBusy(true);
        MainTabs.IsEnabled = false;
        CacheActionStatus.Visibility = Visibility.Collapsed;
        try
        {
            await Task.Run(store.ClearInventory);
            inventory = null;
            inventoryReadFailed = false;
            UpdateCache();
            ImportStatus.Text = "";
            ShowCacheActionStatus("已清除快取。");
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            ShowCacheActionStatus("無法清除快取。請確認本機庫存快取檔可刪除後再試。", warning: true);
        }
        finally
        {
            SetImportBusy(false);
            MainTabs.IsEnabled = !closeAfterWork;
            UpdatePreview();
            FinishFileOperation();
        }
    }

    private void ShowCacheActionStatus(string message, bool warning = false)
    {
        CacheActionStatus.Text = message;
        CacheActionStatus.Foreground = (Brush)FindResource(warning ? "WarningBrush" : "AccentBrush");
        CacheActionStatus.Visibility = Visibility.Visible;
    }

    private void UpdateCache()
    {
        if (inventory is { } snapshot)
        {
            CacheCount.Text = $"{snapshot.RowCount:N0} 筆";
            CacheUpdated.Text = $"更新於 {snapshot.ImportedAt.ToLocalTime():yyyy/MM/dd HH:mm}";
            InventoryStatus.Text = "庫存快取已載入";
        }
        else
        {
            CacheCount.Text = inventoryReadFailed ? "讀取失敗" : "尚未匯入";
            CacheUpdated.Text = "請先選擇庫存 CSV。";
            InventoryStatus.Text = inventoryReadFailed ? "庫存快取讀取失敗" : "尚無庫存快取";
        }
        StatusDot.Fill = (Brush)FindResource(inventory is null ? "WarningBrush" : "AccentBrush");
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = "選擇輸出資料夾" };
        if (dialog.ShowDialog(this) == true)
            OutputFolderBox.Text = dialog.FolderName;
    }

    private void OnMainTabChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ready && ReferenceEquals(args.Source, MainTabs) && MainTabs.SelectedItem == OutputTab)
            UpdateFileNamePreview();
    }

    private void OnOutputSettingChanged(object sender, RoutedEventArgs args) => OnTemplateChanged();

    private void OnTemplateChanged()
    {
        if (!ready)
            return;

        SettingsStatus.Text = "";
        UpdateFileNamePreview();
    }

    private void OnFileNamePreset(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string template })
        {
            MyPresetsBox.SelectedIndex = 0;
            FileNameEditor.LoadTemplate(template);
        }
    }

    private void OnInsertFileNamePart(object sender, RoutedEventArgs args)
    {
        if (sender is not ContentControl { Content: string caption } button)
            return;

        var part = button.Tag switch
        {
            "空白" => " ",
            string separator => separator,
            _ => $"{{{caption}}}"
        };
        FileNameEditor.InsertAtSelection(part);
    }

    private void OnSelectMyPreset(object sender, SelectionChangedEventArgs args)
    {
        if (!ready)
            return;

        var chosen = MyPresetsBox.SelectedItem as FileNamePreset;
        DeletePresetButton.IsEnabled = chosen is { Template.Length: > 0 };
        if (chosen is { Template.Length: > 0 })
            FileNameEditor.LoadTemplate(chosen.Template);
    }

    private void OnShowSavePreset(object sender, RoutedEventArgs args)
    {
        SavePresetPanel.Visibility = Visibility.Visible;
        PresetNameBox.Focus();
    }

    private void OnSavePreset(object sender, RoutedEventArgs args)
    {
        var name = PresetNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || myPresets.Any(preset => preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            SettingsStatus.Text = name.Length == 0 ? "請輸入範本名稱。" : "已有同名範本，請輸入另一個名稱。";
            return;
        }

        try
        {
            var template = FileNameEditor.TemplateText.Trim();
            ExportFileNaming.CreateName(template, previewOrder ?? SampleOrder, DateTimeOffset.Now, SelectedConflictMode());
            var saved = new FileNamePreset(name, template);
            SaveMyPresets([.. myPresets.Skip(1), saved]);
            myPresets.Add(saved);
            MyPresetsBox.SelectedItem = saved;
            PresetNameBox.Clear();
            SavePresetPanel.Visibility = Visibility.Collapsed;
            SettingsStatus.Text = "已儲存自訂範本。";
        }
        catch (InvalidDataException error)
        {
            SettingsStatus.Text = error.Message;
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            SettingsStatus.Text = "無法儲存範本，請確認本機設定資料夾可寫入。";
        }
    }

    private void OnDeletePreset(object sender, RoutedEventArgs args)
    {
        if (MyPresetsBox.SelectedItem is not FileNamePreset { Template.Length: > 0 } chosen)
            return;

        try
        {
            SaveMyPresets(myPresets.Skip(1).Where(preset => preset != chosen).ToArray());
            myPresets.Remove(chosen);
            MyPresetsBox.SelectedIndex = 0;
            SettingsStatus.Text = "已刪除選取的範本。";
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            SettingsStatus.Text = "無法刪除範本，請確認本機設定資料夾可寫入。";
        }
    }

    private void SaveMyPresets(FileNamePreset[] presets)
    {
        var updated = settings with { MyPresets = presets };
        store.SaveSettings(updated);
        settings = updated;
    }

    private FileConflictMode SelectedConflictMode() =>
        Enum.TryParse<FileConflictMode>(ConflictModeBox.SelectedValue as string, out var mode)
            ? mode
            : FileConflictMode.Timestamp;

    private void UpdateFileNamePreview()
    {
        FileNamePreviewTitle.Text = previewOrder is null ? "範例單據預覽" : "目前單據預覽";
        var template = FileNameEditor.TemplateText;
        var order = previewOrder ?? SampleOrder;
        var now = DateTimeOffset.Now;
        var mode = SelectedConflictMode();
        var collisionSuffix = ExportFileNaming.ConflictSuffix(mode, now)?.Invoke(1);
        ConflictPreview.Text = collisionSuffix is null ? "覆蓋後，同名的原有檔案會被取代。" : "";
        ConflictPreview.Foreground = (Brush)FindResource(collisionSuffix is null ? "WarningBrush" : "MutedBrush");
        MissingStorePreview.Visibility = Visibility.Collapsed;
        FileNameWarning.Visibility = Visibility.Collapsed;
        try
        {
            var name = ExportFileNaming.CreateName(template, order, now, mode);
            var stem = name.Stem;
            FileNamePreview.Text = $"{stem}.csv\n{stem}.xlsx";
            FileNamePreview.Foreground = (Brush)FindResource("MutedBrush");
            var length = stem.Length + ".xlsx".Length;
            FileNameLength.Text = $"Excel 檔名 {length} 字元";
            if (collisionSuffix is not null)
                ConflictPreview.Text = $"重名範例　{stem}{collisionSuffix}.xlsx";

            var collisionLength = length + (collisionSuffix?.Length ?? 0);
            if (name.UsedSafeCharacters || collisionLength > 200)
            {
                var warnings = new List<string>();
                if (name.UsedSafeCharacters)
                    warnings.Add("檔名中的不允許字元或保留名稱會用底線調整。");
                if (length > 200)
                    warnings.Add("檔名超過 200 字元，可縮短固定文字或減少欄位。");
                else if (collisionLength > 200)
                    warnings.Add("加上重名尾碼後會超過 200 字元，可縮短範本。");
                FileNameWarning.Text = string.Join("\n", warnings);
                FileNameWarning.Visibility = Visibility.Visible;
            }
            if (template.Contains(ExportFileNaming.StoreField, StringComparison.Ordinal))
                ShowMissingStorePreview(template, order, now, mode);
            ApplyOutputSettingsButton.IsEnabled = true;
        }
        catch (InvalidDataException error)
        {
            FileNamePreview.Text = error.Message;
            FileNamePreview.Foreground = (Brush)FindResource("WarningBrush");
            FileNameLength.Text = "";
            ApplyOutputSettingsButton.IsEnabled = false;
        }
    }

    private void ShowMissingStorePreview(string template, TransferOrder order, DateTimeOffset now, FileConflictMode mode)
    {
        try
        {
            var name = ExportFileNaming.CreateName(template, order with { Store = "" }, now, mode);
            MissingStoreName.Text = $"{name.Stem}.xlsx";
        }
        catch (InvalidDataException)
        {
            MissingStoreName.Text = "請加入單號或固定文字，以便在店別空白時產生檔名。";
        }
        MissingStorePreview.Visibility = Visibility.Visible;
    }

    private void OnSaveSettings(object sender, RoutedEventArgs args)
    {
        try
        {
            var template = FileNameEditor.TemplateText.Trim();
            var mode = SelectedConflictMode();
            ExportFileNaming.CreateName(template, previewOrder ?? SampleOrder, DateTimeOffset.Now, mode);
            var newSettings = settings with
            {
                OutputFolder = Path.TrimEndingDirectorySeparator(LocalPaths.RequireLocal(OutputFolderBox.Text.Trim())),
                FileNameTemplate = template,
                ConflictMode = mode
            };
            Directory.CreateDirectory(newSettings.OutputFolder);
            store.SaveSettings(newSettings);
            settings = newSettings;
            SettingsStatus.Text = "已儲存輸出設定。";
            UpdatePdfActions();
        }
        catch (InvalidDataException error)
        {
            SettingsStatus.Text = error.Message;
        }
        catch (Exception error) when (IsLocalDataError(error) || error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            SettingsStatus.Text = "無法套用。請選擇有讀寫權限的本機資料夾。";
        }
    }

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
        HistoryStatus.Visibility = Visibility.Collapsed;
        try
        {
            var entries = store.LoadToday();
            history.Clear();
            foreach (var entry in entries)
                history.Add(entry);
        }
        catch (Exception error) when (IsLocalDataError(error))
        {
            history.Clear();
            HistoryStatus.Text = "讀不到今日的處理紀錄，請確認本機資料夾可讀取。";
            HistoryStatus.Visibility = Visibility.Visible;
        }
        HistoryEmpty.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHistorySelection(object sender, SelectionChangedEventArgs args)
    {
        if (ready)
            UpdatePdfActions();
    }

    private void OnReexport(object sender, RoutedEventArgs args)
    {
        if (!IsBusy && HistoryGrid.SelectedItem is ProcessedTransfer entry)
        {
            pendingPdf = null;
            OpenInventoryButton.Visibility = Visibility.Collapsed;
            SetPdfStatus("");
            ShowTransfer(entry);
        }
    }

    private void ShowTransfer(ProcessedTransfer result)
    {
        MainTabs.SelectedItem = PdfTab;
        previewOrder = result.Order;
        PdfName.Text = result.SourceName;
        ChoosePdfButton.Content = "選擇下一份 PDF";
        PdfResult.ShowResult(result);
        PdfResult.Focus();
    }

    private Task<string> SaveOrderAsync(TransferOrder order, ExportFormat format)
    {
        var outputSettings = settings;
        return Task.Run(() => TransferExport.Save(order, outputSettings, format));
    }

    private static bool IsLocalDataError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;
}
