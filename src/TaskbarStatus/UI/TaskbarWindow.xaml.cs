using System.Diagnostics;
using Microsoft.UI.Dispatching;
using TaskbarStatus.Services;

namespace TaskbarStatus.UI;

public sealed partial class TaskbarWindow : Microsoft.UI.Xaml.Window
{
    private readonly HardwareMonitorService _hms;
    private readonly DispatcherQueueTimer _uiTimer;

    // TEMP (testing SettingsForm / SettingsService)
    private readonly SettingsService _settings = new();
    private volatile bool _settingsOpen;

    internal Microsoft.UI.Xaml.FrameworkElement TaskbarContent => RootGrid;

    public TaskbarWindow(HardwareMonitorService hms)
    {
        InitializeComponent();
        _hms = hms;

        _settings.Load();
        // Changed is raised on the WinForms thread; hop to the WinUI thread before touching anything here.
        _settings.Changed += s => DispatcherQueue.TryEnqueue(() => OnSettingsChanged(s));

        // UI loop: every 1 s, copy hms.Latest onto the screen (cheap, never touches sensors).
        _uiTimer = DispatcherQueue.CreateTimer();
        _uiTimer.Interval = TimeSpan.FromSeconds(1);
        _uiTimer.Tick += (_, _) => ShowReadings(_hms.Latest);
        _uiTimer.Start();

        Closed += (_, _) => _uiTimer.Stop();
    }

    private void ShowReadings(HardwareReadings r)
    {
        CpuTempText.Text = r.CpuTempC is float t ? $"CPU {t:0}°C" : "CPU —";
    }

    private void OnSettingsChanged(UserSettings s)
    {
        // Visible proof that Save -> Changed works: look at the Output window (Debug) in Visual Studio.
        Debug.WriteLine($"[Settings] saved: module={s.RightFrameModule}, refreshMs={s.RefreshMs}, " +
                        $"cpuWarn={s.WarningTempC.Cpu}, graph={s.Colors.Graph}, file={SettingsService.SettingsPath}");
    }

    private void OpenSettings_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        if (_settingsOpen) return;          // one settings window at a time
        _settingsOpen = true;

        // WinForms needs its own STA thread with a message loop; ShowDialog provides it.
        var thread = new Thread(() =>
        {
            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                using var form = new SettingsForm(_settings);
                form.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(ex.ToString(), "SettingsForm failed");
            }
            finally
            {
                _settingsOpen = false;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
    }

    private void Exit_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        Close();
    }
}
