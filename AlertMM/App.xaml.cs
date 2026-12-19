using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using AlertMM.Core;

namespace AlertMM;

public partial class App : Application
{
    private MainWindow? _window;
    private AppInstance? _instance;

    public App()
    {
        UnhandledException += (_, args) =>
        {
            try
            {
                var error = args.Exception;
                new DiagnosticLog(MainWindow.GetLocalFolder()).Write("ERROR", "app.unhandled",
                    $"{error.GetType().Name} (0x{error.HResult:X8}): {error.Message}");
            }
            catch
            {
                // Logging is best effort while the application is failing.
            }
        };
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _instance = AppInstance.FindOrRegisterForKey("main");
        }
        catch (Exception exception)
        {
            LogActivationFailure(exception);
        }

        if (_instance is { IsCurrent: false } existing)
        {
            try
            {
                await existing.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            }
            catch (Exception exception)
            {
                LogActivationFailure(exception);
            }

            Exit();
            return;
        }

        if (_instance is not null)
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            _instance.Activated += (_, _) => dispatcher.TryEnqueue(() => _window?.RestoreMainWindow());
        }

        _window = new MainWindow();
        _window.Activate();
    }

    private static void LogActivationFailure(Exception exception) =>
        new DiagnosticLog(MainWindow.GetLocalFolder()).Write("WARN", "app.activation",
            $"{exception.GetType().Name} (0x{exception.HResult:X8}): {exception.Message}");
}
