using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace ErpPrintInterceptor;

public partial class App : Application
{
    private Mutex? instance;
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs args)
    {
        base.OnStartup(args);
        instance = new Mutex(true, @"Local\ErpPrintInterceptor", out ownsInstance);
        if (!ownsInstance)
        {
            MessageBox.Show("工具已開啟。請從工作列切回主視窗。", "ERP 調出單櫃位比對工具");
            Shutdown();
            return;
        }

        ApplicationAccentColorManager.Apply(Color.FromRgb(15, 118, 110), ApplicationTheme.Light);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ErpPrintInterceptor");
        var window = new MainWindow(new LocalStore(root));
        MainWindow = window;
        window.Start();
    }

    protected override void OnExit(ExitEventArgs args)
    {
        if (ownsInstance)
            instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(args);
    }
}
