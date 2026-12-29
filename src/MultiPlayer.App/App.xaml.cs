using System.Text;
using Microsoft.UI.Xaml;
using MultiPlayer.App.Interop;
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
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] cmdArgs = Environment.GetCommandLineArgs();
        var passedArgs = cmdArgs.Skip(1).ToList();

        // Single-Instance check: if another MultiPlayer window is already open (and AllowMultipleInstances == false),
        // forward the double-clicked media file path(s) to the existing window and exit immediately without file lock contention.
        if (!SingleInstanceCoordinator.TryAcquirePrimaryOrForward(DataDirectory, passedArgs))
        {
            Environment.Exit(0);
            return;
        }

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

        Logger.Info("App", "Launching MultiPlayer...");
        var mw = new MainWindow();
        _mainWindow = mw;

        SingleInstanceCoordinator.StartPipeListener(forwardedArgs =>
        {
            mw.DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    WindowHelper.BringToForeground(mw);
                    var validFiles = forwardedArgs.Where(File.Exists).ToList();
                    if (validFiles.Count > 0)
                    {
                        await mw.OpenInitialFilesAsync(validFiles);
                    }
                }
                catch (Exception ex)
                {
                    Logger?.Error("SingleInstance", "Failed to open forwarded media files", ex);
                }
            });
        });

        mw.Closed += (_, _) =>
        {
            SingleInstanceCoordinator.Shutdown();
            Logger.Dispose();
        };
        mw.Activate();

        var initialFiles = passedArgs.Where(File.Exists).ToList();
        if (initialFiles.Count > 0)
        {
            _ = mw.OpenInitialFilesAsync(initialFiles);
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Logger?.Error("WinUI", $"Unhandled UI exception: {e.Message}", e.Exception);
        e.Handled = true;
    }
}
