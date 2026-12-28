using System.Text;
using Microsoft.UI.Xaml;
using MultiPlayer.App.Views;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Services;

namespace MultiPlayer.App;

public partial class App : Application
{
    private Window? _mainWindow;
    public static IAppLogger Logger { get; private set; } = null!;
    public static string DataDirectory { get; private set; } = null!;

    public App()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        InitializeComponent();

        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MultiPlayer");
        Directory.CreateDirectory(DataDirectory);

        Logger = new RollingFileLogger(Path.Combine(DataDirectory, "logs"));
        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Logger.Error("AppDomain", "Unhandled domain exception", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Logger.Error("TaskScheduler", "Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Logger.Info("App", "Launching MultiPlayer...");
        _mainWindow = new MainWindow();
        _mainWindow.Closed += (_, _) => Logger.Dispose();
        _mainWindow.Activate();

        // Support opening one or more local media files passed via Explorer file association / command line.
        string[] cmdArgs = Environment.GetCommandLineArgs();
        var initialFiles = cmdArgs.Skip(1).Where(File.Exists).ToList();
        if (initialFiles.Count > 0 && _mainWindow is MainWindow mw)
        {
            _ = mw.OpenInitialFilesAsync(initialFiles);
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Logger.Error("WinUI", $"Unhandled UI exception: {e.Message}", e.Exception);
        // Prevent non-fatal UI exceptions from hard-crashing active playback whenever possible.
        e.Handled = true;
    }
}
