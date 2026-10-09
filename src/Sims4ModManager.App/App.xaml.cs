using System.IO;
using System.Windows;
using System.Windows.Threading;
using Sims4ModManager.Core.Localization;
using Velopack;

namespace Sims4ModManager.App;

public partial class App : Application
{
    /// <summary>%AppData%\Sims4ModManager\error.log - unexpected errors end up here instead of vanishing silently.</summary>
    public static string ErrorLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sims4ModManager", "error.log");

    /// <summary>
    /// Replaces the WPF-generated Main(): Velopack needs first say on startup (it handles install/update/
    /// uninstall hooks and exits early for them) before any window is created. App.xaml is a Page, not an
    /// ApplicationDefinition (see the .csproj), so the SDK no longer generates its own Main().
    /// </summary>
    private const string InstanceMutexName = @"LocalSims4ModManager.SingleInstance";

    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        // Single instance. A restart (Process.Start before Shutdown) briefly overlaps with the old process,
        // so wait a few seconds for its mutex before giving up.
        using var instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out bool createdNew);
        bool owned = createdNew;
        if (!owned)
        {
            try { owned = instanceMutex.WaitOne(TimeSpan.FromSeconds(8)); }
            catch (AbandonedMutexException) { owned = true; } // previous instance crashed: we own it now
        }
        if (!owned)
            return; // already running
        try
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
        finally
        {
            try { instanceMutex.ReleaseMutex(); }
            catch (ApplicationException) { /* not owned */ }
        }
    }

    private SplashWindow? _splash;

    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { Log(args.Exception); args.SetObserved(); };

        try
        {
            await StartAsync(e);
        }
        catch (Exception ex)
        {
            Log(ex);
            try { _splash?.Close(); } catch (InvalidOperationException) { }
            MessageBox.Show(
                L.F("An unexpected error occurred:{0}{1}{2}{3}", Environment.NewLine, ex.Message, Environment.NewLine, Environment.NewLine) +
                L.F("Details: {0}", ErrorLogPath),
                L.T("Sims 4 Mod Manager"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private async Task StartAsync(StartupEventArgs e)
    {
        // Fallback for broken graphics drivers: S4MM_SOFTWARE_RENDERING=1 renders without the GPU.
        if (Environment.GetEnvironmentVariable("S4MM_SOFTWARE_RENDERING") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        // Language (restart required to switch): view models translate their texts, the translator the XAML ones.
        Core.Localization.L.Use(new Core.AppSettingsStore().Load().Language);
        System.Threading.Thread.CurrentThread.CurrentCulture = Core.Localization.L.Culture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = Core.Localization.L.Culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(Core.Localization.L.Culture.IetfLanguageTag)));
        Services.UiTranslator.Enable();

        base.OnStartup(e);

        // A brief splash covers the moment before MainWindow can appear (its own resources loading,
        // etc.); the mod scan itself runs on a background thread (MainViewModel.RescanModsForStartupAsync)
        // rather than blocking this construction, so MainWindow shows almost immediately.
        var splash = _splash = new SplashWindow();
        splash.Show();
        await Dispatcher.Yield(DispatcherPriority.Render);

        var main = new MainWindow();
        MainWindow = main; // splash was shown first and would otherwise become the app's MainWindow
        main.Show();
        splash.Close();
        _splash = null;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        MessageBox.Show(
            L.F("An unexpected error occurred:{0}{1}{2}{3}", Environment.NewLine, e.Exception.Message, Environment.NewLine, Environment.NewLine) +
            L.F("Details: {0}", ErrorLogPath),
            L.T("Sims 4 Mod Manager"), MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    internal static void Log(Exception? exception)
    {
        if (exception is null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath)!);
            RotateLogIfLarge();
            File.AppendAllText(ErrorLogPath, $"[{DateTime.Now:u}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing sensible left to do.
        }
    }

    /// <summary>Keeps error.log from growing without bound: above 1 MB it becomes error.log.1 (one generation).</summary>
    private static void RotateLogIfLarge()
    {
        var info = new FileInfo(ErrorLogPath);
        if (!info.Exists || info.Length <= 1024 * 1024)
            return;
        string old = ErrorLogPath + ".1";
        if (File.Exists(old))
            File.Delete(old);
        File.Move(ErrorLogPath, old);
    }
}
