using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ErpPrintInterceptor;

public partial class TransferResultView : UserControl
{
    private TransferOrder? order;
    private ExportFormat lastFormat;
    private string? savedPath;

    public TransferResultView() => InitializeComponent();

    internal Func<TransferOrder, ExportFormat, Task<string>>? SaveOrder { get; set; }
    internal bool IsExporting { get; private set; }
    internal event Action? ExportStateChanged;

    internal void ClearResult()
    {
        order = null;
        Visibility = Visibility.Collapsed;
    }

    internal void ShowResult(ProcessedTransfer result)
    {
        order = result.Order;
        OrderNumber.Text = order.Number;
        StoreName.Text = order.Store;
        ItemCount.Text = $"{result.LineCount} 項";
        MissingCount.Text = $"{result.MissingCount} 筆";
        var hasMissing = result.MissingCount > 0;
        MissingCount.Foreground = (Brush)FindResource(hasMissing ? "WarningBrush" : "AccentBrush");
        MissingDetails.IsExpanded = false;
        MissingDetails.Visibility = hasMissing ? Visibility.Visible : Visibility.Collapsed;
        MissingItems.ItemsSource = order.Lines.Where(line => line.Location is null)
            .Select(line => $"{line.Item}. {line.Description}　{line.Barcode}").ToArray();
        savedPath = null;
        Message.Visibility = Visibility.Collapsed;
        SavedActions.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    private async void OnCsv(object sender, RoutedEventArgs args) => await SaveAsync(ExportFormat.Csv);
    private async void OnExcel(object sender, RoutedEventArgs args) => await SaveAsync(ExportFormat.Excel);
    private async void OnRetry(object sender, RoutedEventArgs args) => await SaveAsync(lastFormat);

    private async Task SaveAsync(ExportFormat format)
    {
        if (SaveOrder is not { } save || order is not { } current || IsExporting)
            return;

        SetExporting(true);
        lastFormat = format;
        Message.Visibility = Visibility.Visible;
        SavedActions.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        Message.Foreground = (Brush)FindResource("MutedBrush");
        Message.Text = "正在儲存…";
        try
        {
            savedPath = await save(current, format);
            Message.Text = $"已儲存 {Path.GetFileName(savedPath)}";
            Message.Foreground = (Brush)FindResource("AccentBrush");
            SavedActions.Visibility = Visibility.Visible;
        }
        catch (InvalidDataException error)
        {
            Message.Text = $"{error.Message} 請在「輸出設定」調整檔名範本。";
            Message.Foreground = (Brush)FindResource("WarningBrush");
            RetryButton.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Message.Text = "無法儲存檔案。請關閉已開啟的同名檔，或在「輸出設定」選擇可寫入的資料夾。";
            Message.Foreground = (Brush)FindResource("WarningBrush");
            RetryButton.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            Message.Text = "無法完成匯出。請按「重試」，或從處理紀錄重新匯出。";
            Message.Foreground = (Brush)FindResource("WarningBrush");
            RetryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            SetExporting(false);
        }
    }

    private void SetExporting(bool exporting)
    {
        IsExporting = exporting;
        CsvButton.IsEnabled = !exporting;
        ExcelButton.IsEnabled = !exporting;
        ExportStateChanged?.Invoke();
    }

    private void OnOpenFile(object sender, RoutedEventArgs args) => OpenLocal(savedPath);
    private void OnOpenFolder(object sender, RoutedEventArgs args) => OpenLocal(Path.GetDirectoryName(savedPath));

    private void OpenLocal(string? path)
    {
        if (path is null)
            return;

        try
        {
            using var process = Process.Start(new ProcessStartInfo(LocalPaths.RequireLocal(path)) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Message.Text = "無法開啟。請從輸出資料夾找到已儲存的檔案。";
            Message.Foreground = (Brush)FindResource("WarningBrush");
        }
    }

    private async void OnShortcut(object sender, KeyEventArgs args)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && args.Key is Key.C or Key.E)
        {
            args.Handled = true;
            await SaveAsync(args.Key == Key.C ? ExportFormat.Csv : ExportFormat.Excel);
        }
    }
}
