using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace ErpPrintInterceptor;

public partial class NoticeWindow : Window
{
    private readonly Func<ExportFormat, Task<string>>? export;
    private ExportFormat lastFormat;
    private string? savedPath;
    private bool busy;

    internal NoticeWindow(ProcessedTransfer result, Func<ExportFormat, Task<string>> export)
    {
        this.export = export;
        InitializeComponent();
        Title = "攔截完成";
        SourceName.Text = result.SourceName;
        OrderNumber.Text = result.Order.Number;
        StoreName.Text = result.Order.Store;
        ItemCount.Text = $"{result.LineCount} 項";
        MissingCount.Text = $"{result.MissingCount} 筆";
        var hasMissing = result.MissingCount > 0;
        MissingCount.Foreground = (Brush)FindResource(hasMissing ? "WarningBrush" : "AccentBrush");
        if (hasMissing)
        {
            MissingDetails.Visibility = Visibility.Visible;
            MissingItems.ItemsSource = result.Order.Lines.Where(line => line.Location is null)
                .Select(line => $"{line.Item}. {line.Description}　{line.Barcode}").ToArray();
        }
    }

    internal NoticeWindow(string source, string message)
    {
        InitializeComponent();
        Title = "需要確認";
        NoticeTitle.Text = Title;
        NoticeIcon.Symbol = SymbolRegular.Warning24;
        NoticeIcon.Foreground = (Brush)FindResource("WarningBrush");
        NoticeIconBackground.Background = new SolidColorBrush(Color.FromRgb(254, 240, 225));
        SourceName.Text = source;
        Message.Text = message;
        Message.Visibility = Visibility.Visible;
        ResultPanel.Visibility = Visibility.Collapsed;
        OkayButton.Visibility = Visibility.Visible;
    }

    internal double StackHeight { get; private set; }

    internal void MeasureForStack()
    {
        var content = (FrameworkElement)Content;
        content.Measure(new Size(Width, MaxHeight));
        StackHeight = Math.Min(MaxHeight, content.DesiredSize.Height);
    }

    private async void OnCsv(object sender, RoutedEventArgs args) => await SaveAsync(ExportFormat.Csv);
    private async void OnExcel(object sender, RoutedEventArgs args) => await SaveAsync(ExportFormat.Excel);
    private async void OnRetry(object sender, RoutedEventArgs args) => await SaveAsync(lastFormat);

    private async Task SaveAsync(ExportFormat format)
    {
        if (export is null || busy)
            return;

        busy = true;
        CsvButton.IsEnabled = false;
        ExcelButton.IsEnabled = false;
        lastFormat = format;
        Message.Visibility = Visibility.Visible;
        SavedActions.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        Message.Foreground = (Brush)FindResource("MutedBrush");
        Message.Text = "正在儲存…";
        try
        {
            savedPath = await export(format);
            Message.Text = $"已儲存 {Path.GetFileName(savedPath)}";
            Message.Foreground = (Brush)FindResource("AccentBrush");
            SavedActions.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Message.Text = "無法儲存檔案。請關閉 Excel 中的同名檔，或在「監看設定」選擇有寫入權限的輸出資料夾。";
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
            busy = false;
            CsvButton.IsEnabled = true;
            ExcelButton.IsEnabled = true;
        }
    }

    private void OnOpenFile(object sender, RoutedEventArgs args) => OpenLocal(savedPath);
    private void OnOpenFolder(object sender, RoutedEventArgs args) => OpenLocal(Path.GetDirectoryName(savedPath));
    private void OnClose(object sender, RoutedEventArgs args) => Close();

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
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Close();
        }
        else if (export is not null && Keyboard.Modifiers == ModifierKeys.None && args.Key is Key.C or Key.E)
        {
            args.Handled = true;
            await SaveAsync(args.Key == Key.C ? ExportFormat.Csv : ExportFormat.Excel);
        }
    }
}
