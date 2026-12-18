using System.Windows;
using System.Windows.Threading;
using SnatchIt.App.Shell;

namespace SnatchIt.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    /// <summary>Lets the installer and uninstaller see that SnatchIt is running (Inno Setup AppMutex).</summary>
    private Mutex? _setupMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Draw the interface in software. On some PCs WPF's GPU presentation leaves normal windows blank
        // (tooltips and the toolbar still paint). Capture and recording use their own GPU path.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        base.OnStartup(e);
        _instance = new SingleInstance(AppController.AppId);
        if (!_instance.IsFirst)
        {
            // SnatchIt is already running: hand our arguments to it (e.g. "--capture region") and quit.
            SingleInstance.Send(AppController.AppId, e.Args);
            Shutdown();
            return;
        }
        if (e.Args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
        {
            // Asked to close a SnatchIt that isn't running (installer/uninstaller): nothing to do.
            Shutdown();
            return;
        }

        _setupMutex = new Mutex(false, "SnatchItAppMutex");
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Unhandled exception", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Unobserved task exception", ev.Exception); ev.SetObserved(); };

        try
        {
            AppController.Start(e.Args);
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed", ex);
            MessageBox.Show("SnatchIt couldn't start:\n\n" + ex.Message, "SnatchIt", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _instance.ArgumentsReceived += args => Dispatcher.BeginInvoke(() => AppController.HandleArgs(args));
        _instance.StartListening();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the tray app alive: log the problem and tell the user once, instead of disappearing.
        Log.Error("Unhandled UI exception", e.Exception);
        Notifier.Error("Something went wrong", e.Exception.Message);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        _setupMutex?.Dispose();
        base.OnExit(e);
    }
}
