using TaskbarStatus.UI;

namespace TaskbarStatus.Services;

// NOTE: minimal appearance fields added with the TaskbarWindow / lava lamp work.
// Merge into the real settings model (JSON, startup option, image paths) when it lands.
public sealed class AppearanceSettings
{
    public ThemeStyle Theme { get; set; } = ThemeStyle.Win11;
    public GraphStyle Graph { get; set; } = GraphStyle.AreaLine;
    public LavaPalette LavaPalette { get; set; } = LavaPalette.IceToFire;
}
