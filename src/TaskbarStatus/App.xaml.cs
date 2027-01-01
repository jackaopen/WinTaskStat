using TaskbarStatus.Platform;
using TaskbarStatus.Services;
using TaskbarStatus.UI;

namespace TaskbarStatus;

public partial class App : Microsoft.UI.Xaml.Application
{
    private static string iconpath = Path.Combine(AppContext.BaseDirectory, "Assets", "WTS.ico");
    private TaskbarWindow? _window;
    private string version = "1.0b";
    private readonly HardwareMonitorService _hms = new();
    private readonly MediaSessionService _MSS = new();
    private readonly TrayService _TS = new(iconpath);
    private readonly SettingsService _SettingSer = new();
    private SettingsWindow? _settingsWindow;

    private void OpenSetting()
    {
        // The tray calls this on its own thread; a WinUI window must be created on the UI thread.
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            if (_settingsWindow is null)
            {
                _settingsWindow = new SettingsWindow(_SettingSer, version, iconpath);
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            }
            _settingsWindow.Activate();
        });
    }
    private void onExit()
    {
        //queue to UI thread
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            _window.Close();
            _hms.Dispose();
            Exit();
        }
        );
    }
    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        
        _TS.ApplyonSetting(OpenSetting);
        _TS.ApplyonExit(onExit);

        _TS.Start();
        _SettingSer.Load();

        _hms.UpdateTimeSpan(_SettingSer.Current);
        _MSS.UpdateTimeSpan(_SettingSer.Current);

        _hms.Start();
        _MSS.Start();

        // The taskbar window is replaced at times, so only Exit ends the app, not a window closing.
        DispatcherShutdownMode = Microsoft.UI.Xaml.DispatcherShutdownMode.OnExplicitShutdown;
        // Changed can fire on the WinForms thread; hop to the window's UI thread.
        _SettingSer.Changed += s => _window?.DispatcherQueue.TryEnqueue(() => _window?.ApplySettings(s));
        _SettingSer.Changed += s => _hms?.UpdateTimeSpan(s);
        _SettingSer.Changed += s => _MSS?.UpdateTimeSpan(s);
        
        await ShowTaskbarAsync();
    }
    
    private async Task ShowTaskbarAsync()
    {
        var window = new TaskbarWindow(_hms, _MSS);
        window.ApplySettings(_SettingSer.Current);
        _window = window;
        await TaskbarHost.AttachAsync(window, window.TaskbarContent, RecreateTaskbar);
        window.Activate();
    }

    /// <summary>A new window on the new taskbar, e.g. after the display scale changed.</summary>
    private async void RecreateTaskbar()
    {
        var old = _window;
        while (true)
        {
            await Task.Delay(1000); // give the taskbar time to come back
            try
            {
                await ShowTaskbarAsync();
                break;
            }
            catch (InvalidOperationException) // Explorer is still restarting: there is no taskbar yet
            {
                if (_window != old) _window?.Close();
                _window = old; // keep a window around, the tray works through its dispatcher
            }
        }
        old?.Close();
    }
}
