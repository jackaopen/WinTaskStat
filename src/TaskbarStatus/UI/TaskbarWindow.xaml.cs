using Microsoft.UI.Dispatching;
using TaskbarStatus.Services;

namespace TaskbarStatus.UI;

public sealed partial class TaskbarWindow : Microsoft.UI.Xaml.Window
{
    private readonly HardwareMonitorService _hms;
    private readonly DispatcherQueueTimer _uiTimer;

    internal Microsoft.UI.Xaml.FrameworkElement TaskbarContent => RootGrid;

    public TaskbarWindow(HardwareMonitorService hms)
    {
        InitializeComponent();
        _hms = hms;

        // UI loop: every 1 s, copy hms.Latest onto the screen (cheap, never touches sensors).
        _uiTimer = DispatcherQueue.CreateTimer();
        _uiTimer.Interval = TimeSpan.FromSeconds(1);
        _uiTimer.Tick += (_, _) => ShowReadings(_hms.Latest);
        _uiTimer.Start();

        Closed += (_, _) => _uiTimer.Stop();
    }

    private void ShowReadings(HardwareReadings r)
    {
        TopText.Text = $"CPU {r.CpuLoad:0}% {r.CpuTemp:0}°C  RAM {r.RamUsedGb:0.0}/{r.RamTotalGb:0.0}GB";
        BottomText.Text = $"GPU {r.GpuLoad:0}%  VRAM {r.VramUsedMb / 1024:0.0}/{r.VramTotalMb / 1024:0.0}GB";
    }

    private void buttonsayhiandexit(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        MessageBox.Show("hi and bye", "WTS");
        Close();
    }
}
