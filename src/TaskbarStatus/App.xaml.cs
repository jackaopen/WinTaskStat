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
                _settingsWindow = new SettingsWindow(_SettingSer, version, iconpath) { RestartRequested = Restart };
                _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            }
            _settingsWindow.Activate();
        });
    }
    /// <summary>Starts a fresh copy a moment later, then closes this one (so two copies never share the taskbar).</summary>
    private void Restart()
    {
        if (Environment.ProcessPath is { } exe)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c ping -n 3 127.0.0.1 >nul & start \"\" \"{exe}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return;   // could not schedule the new copy; keep running instead of quitting with nothing to replace us
            }
        }
        onExit();
    }

    private void onExit()
    {
        //queue to UI thread
        _window?.DispatcherQueue.TryEnqueue(() =>
        {
            _window.Close();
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
        _hms.Start(TimeSpan.FromSeconds(1));
        _MSS.Start(TimeSpan.FromSeconds(1));
        _TS.ApplyonSetting(OpenSetting);
        _TS.ApplyonExit(onExit);
        _TS.ApplyonRestart(Restart);

        _TS.Start();
        _SettingSer.Load();
        _window = new TaskbarWindow(_hms, _MSS);
        _window.ApplySettings(_SettingSer.Current);
        // Changed can fire on the WinForms thread; hop to the window's UI thread.
        _SettingSer.Changed += s => _window?.DispatcherQueue.TryEnqueue(() => _window?.ApplySettings(s));
        _window.Closed += (_, _) => _hms.Dispose();
        await TaskbarHost.AttachAsync(_window, _window.TaskbarContent);
        _window.Activate();
    }
}
