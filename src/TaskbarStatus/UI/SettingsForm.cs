using System.Windows.Forms;
using TaskbarStatus.Services;

namespace TaskbarStatus.UI;

// NOTE: minimal "Appearance" block added with the TaskbarWindow / lava lamp work.
// It is a self-contained UserControl so it can be dropped into the real SettingsForm
// (e.g. one tab or group box) once that form exists:
//
//   var panel = new AppearancePanel(settings.Appearance);
//   panel.Changed += (_, _) => /* persist + push to TaskbarWindow.ApplyTheme(...) */;
public sealed class AppearancePanel : UserControl
{
    private readonly AppearanceSettings _value;
    private readonly ComboBox _theme = NewCombo("Windows 11 (rounded, soft glow)", "Windows 10 (square, solid)");
    private readonly ComboBox _graph = NewCombo("Line + fill", "Line", "Bars");
    private readonly ComboBox _palette = NewCombo("Ice blue to orange-red", "Rainbow");
    private bool _loading;

    /// <summary>Raised after the user changes any option; <see cref="Value"/> is already updated.</summary>
    public event EventHandler? Changed;

    public AppearanceSettings Value => _value;

    public AppearancePanel(AppearanceSettings value)
    {
        _value = value;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Padding = new Padding(8) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(grid, "Theme style", _theme);
        AddRow(grid, "Mini graph", _graph);
        AddRow(grid, "Lava lamp colors", _palette);
        Controls.Add(grid);
        AutoSize = true;

        _loading = true;
        _theme.SelectedIndex = (int)value.Theme;
        _graph.SelectedIndex = (int)value.Graph;
        _palette.SelectedIndex = (int)value.LavaPalette;
        _loading = false;

        EventHandler onChange = (_, _) =>
        {
            if (_loading) return;
            _value.Theme = (ThemeStyle)_theme.SelectedIndex;
            _value.Graph = (GraphStyle)_graph.SelectedIndex;
            _value.LavaPalette = (LavaPalette)_palette.SelectedIndex;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _theme.SelectedIndexChanged += onChange;
        _graph.SelectedIndexChanged += onChange;
        _palette.SelectedIndexChanged += onChange;
    }

    private static ComboBox NewCombo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(3, 3, 3, 6) };
        c.Items.AddRange(items);
        return c;
    }

    private static void AddRow(TableLayoutPanel grid, string label, Control editor)
    {
        grid.RowCount++;
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
        grid.Controls.Add(editor);
    }
}
