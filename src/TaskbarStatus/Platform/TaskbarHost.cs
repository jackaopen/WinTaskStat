using Deskband11Lib.Core;
using Deskband11Lib.WinUI;
using Microsoft.UI.Xaml;

namespace TaskbarStatus.Platform;

internal static class TaskbarHost
{
    /// <summary>What the widget asks for; a crowded taskbar gives less.</summary>
    public const double PreferredWidth = 440;

    /// <param name="recreate">
    /// Called when the window is no longer usable on the taskbar: the display scale changed, the monitor went away
    /// or Explorer restarted. The library has hidden the window by then, so the caller must attach a new one.
    /// </param>
    public static async Task AttachAsync(Window window, FrameworkElement root, Action recreate)
    {
        var host = new TaskbarContentHost(window, root, new TaskbarContentHostOptions
        {
            PreferredWidth = PreferredWidth,
            PreferredHeight = 50
        });

        window.Closed += (_, _) => host.Dispose();
        bool lost = false;
        host.TaskbarWindowRecreationRequired += (_, _) =>
        {
            if (lost) return; // one new window is enough, however many reasons are reported
            lost = true;
            host.Dispose();
            recreate();
        };
        await host.AttachWhenLayoutReadyAsync();
    }
}
