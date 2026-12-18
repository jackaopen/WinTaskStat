using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TaskbarStatus.Services;
using TaskbarStatus.Models;

namespace TaskbarStatus.UI;

/// <summary>
/// WinForms settings window: a left navigation list and one page per category.
/// Edits a clone of the current settings; Save persists + applies, Cancel discards.
/// Everything inside the window is painted with opaque colors (GDI text on a see-through surface gets halos);
/// on Windows 11 only the title bar uses the Mica backdrop. Must be created and shown on an STA thread.
/// </summary>
public sealed class SettingsForm : Form
{
    // ───────── dwmapi ─────────
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_MAINWINDOW = 2;        // Mica
    private const int DWMWCP_ROUND = 2;

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subApp, string? subIdList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ───────── colors ─────────
    private static readonly Color PageBack = Color.FromArgb(32, 32, 32);
    private static readonly Color NavBack = Color.FromArgb(27, 27, 27);
    private static readonly Color CardBack = Color.FromArgb(43, 43, 43);
    private static readonly Color InputBack = Color.FromArgb(51, 51, 51);
    private static readonly Color Line = Color.FromArgb(70, 70, 74);
    private static readonly Color Accent = Color.FromArgb(96, 205, 255);
    private static readonly Color AccentBack = Color.FromArgb(0, 95, 184);
    private static readonly Color TextNormal = Color.White;
    private static readonly Color TextMuted = Color.FromArgb(170, 170, 176);
    // Text of an inactive row. Light gray on purpose: a really disabled WinForms control is drawn in system
    // gray (~#6D6D6D), which is unreadable on the dark cards.
    private static readonly Color TextDisabled = Color.FromArgb(135, 135, 142);

    // ───────── state ─────────
    private readonly SettingsService _service;
    private string? _imagePath;
    private bool _loading;

    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = PageBack };
    private readonly FlowLayoutPanel _nav = new()
    {
        Dock = DockStyle.Left, Width = 176, BackColor = NavBack, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, Padding = new Padding(8, 12, 8, 8)
    };
    private readonly List<Panel> _pages = new();
    private readonly List<NavButton> _navButtons = new();
    private TableLayoutPanel _pageTable = null!;   // the page currently receiving cards
    private TableLayoutPanel _card = null!;        // the card currently receiving rows
    private readonly List<Control> _lavaControls = new();
    private readonly List<Control> _mediaControls = new();
    private readonly List<Control> _imageControls = new();

    // General
    private DarkCombo _cboModule = null!, _cboTheme = null!, _cboGraph = null!;
    private NumericUpDown _numRefresh = null!;
    private CheckBox _chkStartup = null!;
    // Hardware
    private CheckBox _chkCpuUsage = null!, _chkGpuUsage = null!, _chkCpuTemp = null!, _chkGpuTemp = null!, _chkGraphs = null!;
    private NumericUpDown _numWarnCpu = null!, _numWarnGpu = null!;
    private ColorButton _btnText = null!, _btnGraphCpu = null!, _btnGraphGpu = null!, _btnWarning = null!;
    // Lava lamp
    private DarkCombo _cboColorSrc = null!, _cboMotion = null!;
    private NumericUpDown _numColorMin = null!, _numColorMax = null!, _numChangeMean = null!, _numAlpha = null!, _numBeta = null!, _numFps = null!;
    private Label _lblUnit = null!;
    private GradientBar _gradient = null!;
    private TrackBar _trkSpread = null!, _trkBubble = null!, _trkIntensity = null!;
    private CheckBox _chkRamSize = null!, _chkMusic = null!;
    // Media & image
    private CheckBox _chkCover = null!, _chkButtons = null!, _chkLampBack = null!;
    private TrackBar _trkLampOpacity = null!;
    private NumericUpDown _numScrollSpeed = null!, _numScrollPause = null!;
    private Label _lblImage = null!;
    private DarkCombo _cboFit = null!;
    private Button _saveButton = null!;

    private Button _btnStartup = null!;
    private DarkCombo _cboColorMotion = null!;
    private NumericUpDown _numWavePeriod = null!, _numBeatStep = null!;
    private readonly List<Control> _readingRows = new(), _waveRows = new(), _beatRows = new();
    private DistributionPlot _plot = null!;

    /// <summary>Set by the app; invoked when the user confirms "Restart app".</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden), Browsable(false)]
    public Action? RestartRequested { get; init; }

    private bool _startupAtOpen;
    private Button _cancelButton = null!;
    private Label _savedLabel = null!;
    private System.Windows.Forms.Timer _savedTimer = null!;

    private string _baseline = "";

    private string Snapshot() => System.Text.Json.JsonSerializer.Serialize(ReadFromUi());

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel && Snapshot() != _baseline)
        {
            var answer = MessageBox.Show(this, "You have unsaved changes. Save them before closing?", "WinTaskStat",
                                         MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel || (answer == DialogResult.Yes && !TrySave())) e.Cancel = true;
        }
        // Auto-start is applied the moment its button is clicked; anything but Save puts it back.
        if (!e.Cancel && SettingsService.IsStartupEnabled() != _startupAtOpen)
            SettingsService.ApplyStartup(_startupAtOpen);
    }

    private void UpdateStartupButton() =>
        _btnStartup.Text = _chkStartup.Checked ? "Auto-start: On" : "Auto-start: Off";

    public SettingsForm(SettingsService service)
    {
        _service = service;

        // Scale all hard-coded sizes with the monitor DPI (design units are 96 dpi).
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "WinTaskStat Settings";
        Font = new Font("Segoe UI", 9f);
        ForeColor = TextNormal;
        BackColor = PageBack;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(780, 620);
        ShowInTaskbar = true;

        BuildUi();
        LoadToUi(_service.Current);
        SelectPage(0);
        _baseline = Snapshot();
        Shown += (_, _) => ActiveControl = _saveButton;   // keeps the first control from opening with a focus box
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // At high DPI the scaled window can be taller than the screen; each page scrolls, so just cap it.
        var area = Screen.FromControl(this).WorkingArea;
        if (Height > area.Height)
        {
            Height = area.Height;
            CenterToScreen();
        }
    }

    // ───────── Title bar (Mica on Windows 11, plain dark elsewhere) ─────────
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621)) return;   // Windows 10: stay solid
        int corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        int mica = DWMSBT_MAINWINDOW;
        DwmSetWindowAttribute(Handle, DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int));
    }

    // ───────── UI construction ─────────
    private void BuildUi()
    {
        // — General —
        NewPage("General");
        Section("Taskbar");
        _cboModule = Combo(("RAM + VRAM", RightModule.RamVram),
                           ("SMTC / Now playing", RightModule.Smtc),
                           ("Live lava lamp", RightModule.LavaLamp),
                           ("Image / GIF", RightModule.ImageGif));
        _cboModule.SelectedIndexChanged += (_, _) => UpdateEnabledState();
        Row("Right frame:", _cboModule);
        _cboTheme = Combo(("Win11 (rounded, translucent)", ThemeStyle.Win11), ("Win10 (square, solid)", ThemeStyle.Win10));
        Row("Theme:", _cboTheme);
        _cboGraph = Combo(("Area + line", GraphStyle.AreaLine), ("Line", GraphStyle.Line), ("Bars", GraphStyle.Bars));
        Row("Graph style:", _cboGraph);

        Section("System");
        _numRefresh = Num(250, 5000, 250, 90);
        Row("Refresh (ms):", Flow(_numRefresh, Hint("250 – 5000")));
        _chkStartup = Check("Start with Windows");
        _btnStartup = SmallButton("Auto-start: Off", (_, _) =>
        {
            _chkStartup.Checked = !_chkStartup.Checked;
            SettingsService.ApplyStartup(_chkStartup.Checked);   // takes effect now, not only on Save
            UpdateStartupButton();
        });
        Row("Auto-start:", Flow(_btnStartup, Hint("Click to toggle")));
        Row("Restart:", Flow(SmallButton("Restart app", (_, _) =>
        {
            if (RestartRequested is null) return;
            if (MessageBox.Show(this, "Restart WinTaskStat now?", "Restart", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                RestartRequested();
        }), Hint("Relaunches the taskbar")));

        // — Hardware —
        NewPage("Hardware");
        Section("Show");
        _chkCpuUsage = Check("CPU"); _chkGpuUsage = Check("GPU");
        Row("Usage:", Flow(_chkCpuUsage, _chkGpuUsage));
        _chkCpuTemp = Check("CPU"); _chkGpuTemp = Check("GPU");
        Row("Temperature:", Flow(_chkCpuTemp, _chkGpuTemp));
        _chkGraphs = Check("Show mini graphs");
        Row("Graphs:", _chkGraphs);
        _numWarnCpu = Num(40, 120, 1, 70); _numWarnGpu = Num(40, 120, 1, 70);
        Row("Warning at (°C):", Flow(Caption("CPU"), _numWarnCpu, Caption("GPU"), _numWarnGpu));

        Section("Colors");
        _btnText = new ColorButton(allowNull: true);
        Row("Text:", Flow(_btnText, SmallButton("Reset", (_, _) => _btnText.Value = null)));
        _btnGraphCpu = new ColorButton(allowNull: true);
        _btnGraphGpu = new ColorButton(allowNull: true);
        Row("Graphs:", Flow(Caption("CPU"), _btnGraphCpu, Caption("GPU"), _btnGraphGpu,
                            SmallButton("Reset", (_, _) => { _btnGraphCpu.Value = null; _btnGraphGpu.Value = null; })));
        _btnWarning = new ColorButton();
        Row("Warning:", _btnWarning);

        // — Lava lamp —
        NewPage("Lava lamp");
        PageHint("These apply when the right frame is Live lava lamp or Now playing.");
        Section("Color");
        _cboColorMotion = Combo(("Follow a reading", LavaColorMotion.Reading),
                           ("Wave (steady cycle)", LavaColorMotion.Wave),
                           ("Beat (music pushes)", LavaColorMotion.Beat));
        _cboColorMotion.SelectedIndexChanged += (_, _) => UpdateEnabledState();
        _lavaControls.Add(Row("Color changes by:", _cboColorMotion));
        _numWavePeriod = NumD(2, 120, 1, 0, 70);
        _waveRows.Add(Row("Wave period (s):", Flow(_numWavePeriod, Hint("one full sweep"))));
        _numBeatStep = NumD(0.01m, 0.3m, 0.01m, 2, 70);
        _beatRows.Add(Row("Beat push:", Flow(_numBeatStep, Hint("bigger = colors travel faster per beat"))));
        _cboColorSrc = Combo(("Max temperature", LavaColorSource.MaxTemp),
                             ("CPU temperature", LavaColorSource.CpuTemp),
                             ("GPU temperature", LavaColorSource.GpuTemp),
                             ("CPU usage", LavaColorSource.CpuUsage),
                             ("GPU usage", LavaColorSource.GpuUsage),
                             ("RAM usage", LavaColorSource.RamUsage),
                             ("Volume", LavaColorSource.Volume));
        _cboColorSrc.SelectedIndexChanged += (_, _) => OnColorSourceChanged();
        _readingRows.Add(Row("Color follows:", _cboColorSrc));
        _numColorMin = NumD(-20, 150, 1, 0, 70); _numColorMax = NumD(-20, 150, 1, 0, 70);
        _lblUnit = Hint("°C");
        _readingRows.Add(Row("Range:", Flow(Caption("Min"), _numColorMin, Caption("Max"), _numColorMax, _lblUnit)));
        _gradient = new GradientBar();
        var removeStop = SmallButton("Remove stop", (_, _) => _gradient.RemoveSelected());
        var pickStop = SmallButton("Stop color…", (_, _) => _gradient.ChooseSelectedColor());
        var gradientBox = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, BackColor = CardBack, Margin = Padding.Empty
        };
        gradientBox.Controls.Add(_gradient);
        gradientBox.Controls.Add(Flow(pickStop, removeStop));
        var gradientHint = Hint("Drag to move · click to add · right-click to remove");
        gradientHint.Margin = new Padding(0, 0, 0, 2);
        gradientBox.Controls.Add(gradientHint);
        _lavaControls.Add(Row("Color bar:", gradientBox));
        (_trkSpread, var lblSpread) = Slider(0, 100, 200, v => $"{v}%");
        _lavaControls.Add(Row("Blob difference:", Flow(_trkSpread, lblSpread)));
        _numChangeMean = NumD(0.2m, 5m, 0.1m, 1, 70);
        _lavaControls.Add(Row("Change time (s):", Flow(_numChangeMean, Hint("mean per blob, 0.2 – 5"))));
        _numAlpha = NumD(0.05m, 5m, 0.05m, 2, 70); _numBeta = NumD(0.5m, 5m, 0.1m, 1, 70);
        _lavaControls.Add(Row("Spread / shape:", Flow(Caption("α"), _numAlpha, Caption("β"), _numBeta)));
        _plot = new DistributionPlot { Margin = new Padding(0, 4, 0, 4) };
        void RefreshPlot() => _plot.SetParams((double)_numChangeMean.Value, (double)_numAlpha.Value, (double)_numBeta.Value);
        _numChangeMean.ValueChanged += (_, _) => RefreshPlot();
        _numAlpha.ValueChanged += (_, _) => RefreshPlot();
        _numBeta.ValueChanged += (_, _) => RefreshPlot();
        RefreshPlot();
        _lavaControls.Add(Row("Time spread:", _plot));

        Section("Motion & size");
        _cboMotion = Combo(("CPU usage", MotionSource.CpuUsage), ("GPU usage", MotionSource.GpuUsage));
        _lavaControls.Add(Row("Motion follows:", _cboMotion));
        (_trkBubble, var lblBubble) = Slider(50, 200, 200, v => $"{v}%");
        _lavaControls.Add(Row("Bubble size:", Flow(_trkBubble, lblBubble)));
        (_trkIntensity, var lblIntensity) = Slider(20, 200, 200, v => (v / 100.0).ToString("0.00"));
        _lavaControls.Add(Row("Intensity:", Flow(_trkIntensity, lblIntensity)));
        _numFps = Num(15, 60, 5, 70);
        _lavaControls.Add(Row("FPS:", _numFps));
        _chkRamSize = Check("RAM usage controls blob size");
        _lavaControls.Add(Row("RAM mapping:", _chkRamSize));
        _chkMusic = Check("Follow the system volume and beat");
        _lavaControls.Add(Row("Music:", _chkMusic));

        // — Media & image —
        NewPage("Media & Image");
        Section("Now playing");
        _chkCover = Check("Show album art");
        _mediaControls.Add(Row("Album art:", _chkCover));
        _chkButtons = Check("Show previous / play / next");
        _mediaControls.Add(Row("Buttons:", _chkButtons));
        _chkLampBack = Check("Show the lava lamp behind the title");
        _mediaControls.Add(Row("Lamp background:", _chkLampBack));
        (_trkLampOpacity, var lblOpacity) = Slider(10, 100, 200, v => $"{v}%");
        _mediaControls.Add(Row("Lamp opacity:", Flow(_trkLampOpacity, lblOpacity)));
        _numScrollSpeed = Num(10, 100, 5, 70); _numScrollPause = NumD(0, 5, 0.5m, 1, 70);
        _mediaControls.Add(Row("Title scroll:", Flow(Caption("Speed"), _numScrollSpeed, Hint("px/s"), Caption("Pause"), _numScrollPause, Hint("s"))));

        Section("Image / GIF");
        _lblImage = new Label
        {
            AutoSize = false, AutoEllipsis = true, Width = 220, Height = 24, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = TextMuted, BackColor = CardBack, Margin = new Padding(8, 3, 0, 3), Tag = "muted"
        };
        _imageControls.Add(Row("File:", Flow(SmallButton("Choose file…", (_, _) => ChooseImage()),
                                             SmallButton("Clear", (_, _) => SetImagePath(null)), _lblImage)));
        _cboFit = Combo(("Fit", ImageFitMode.Fit), ("Fill", ImageFitMode.Fill));
        _imageControls.Add(Row("Fit:", _cboFit));

        // — Save / Cancel bar —
        var save = new LockableButton { Text = "Save", DialogResult = DialogResult.None, Width = 96, Height = 30 };
        var cancel = new LockableButton { Text = "Cancel", Width = 96, Height = 30 };
        cancel.Click += (_, _) => Close();   // FormClosing below undoes anything applied immediately
        StyleButton(save); StyleButton(cancel);
        save.BackColor = AccentBack; save.FlatAppearance.BorderColor = AccentBack;
        _saveButton = save;
        save.Click += OnSave;
        CancelButton = cancel;

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(18, 12, 18, 0), BackColor = NavBack
        };
        _cancelButton = cancel;
        _savedLabel = new Label
        {
            Text = "Saved ✓", AutoSize = true, UseMnemonic = false, ForeColor = Accent, BackColor = NavBack,
            Margin = new Padding(0, 8, 14, 0), Visible = false
        };
        _savedTimer = new System.Windows.Forms.Timer { Interval = 2500 };
        _savedTimer.Tick += (_, _) => { _savedTimer.Stop(); _savedLabel.Visible = false; };
        bar.Controls.Add(cancel);
        bar.Controls.Add(save);
        bar.Controls.Add(_savedLabel);

        Controls.Add(_content);   // Fill first, then edge-docked controls
        Controls.Add(_nav);
        Controls.Add(bar);
    }

    // ───────── Pages ─────────
    private void NewPage(string name)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = PageBack, Visible = false };
        _pageTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
            Padding = new Padding(22, 14, 22, 8), BackColor = PageBack
        };
        _pageTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _pageTable.Controls.Add(new Label
        {
            Text = name, AutoSize = true, UseMnemonic = false, ForeColor = TextNormal, BackColor = PageBack,
            Font = new Font("Segoe UI Semibold", 16f), Margin = new Padding(0, 0, 0, 10)
        });
        scroll.Controls.Add(_pageTable);
        _content.Controls.Add(scroll);

        int index = _pages.Count;
        _pages.Add(scroll);
        var button = new NavButton(name) { Width = 158, Height = 38, Margin = new Padding(0, 0, 0, 2) };
        button.Click += (_, _) => SelectPage(index);
        _navButtons.Add(button);
        _nav.Controls.Add(button);
    }

    public void SelectPage(int index)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Visible = i == index;
            _navButtons[i].Selected = i == index;
        }
    }

    private void PageHint(string text)
    {
        _pageTable.Controls.Add(new Label
        {
            Text = text, AutoSize = true, UseMnemonic = false, ForeColor = TextMuted, BackColor = PageBack, Margin = new Padding(0, 0, 0, 10)
        });
    }

    // ───────── Layout helpers ─────────
    /// <summary>Starts a new card (opaque panel) with a small accent title; following Row() calls fill it.</summary>
    private void Section(string title)
    {
        _card = new CardPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2,
            Padding = new Padding(16, 10, 16, 12), Margin = new Padding(0, 0, 0, 12), BackColor = CardBack
        };
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        _card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _pageTable.Controls.Add(_card);

        var l = new Label
        {
            Text = title.ToUpperInvariant(), AutoSize = true, UseMnemonic = false, ForeColor = Accent, BackColor = CardBack,
            Font = new Font("Segoe UI Semibold", 8.5f), Margin = new Padding(0, 2, 0, 8)
        };
        _card.Controls.Add(l);
        _card.SetColumnSpan(l, 2);
    }

    /// <summary>Adds "label | control" and returns a handle that enables/disables both.</summary>
    private Control Row(string label, Control control)
    {
        var l = new Label
        {
            Text = label, AutoSize = true, UseMnemonic = false, ForeColor = TextNormal, BackColor = CardBack,
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6)
        };
        control.Margin = new Padding(0, 3, 0, 3);
        control.Anchor = AnchorStyles.Left;
        _card.Controls.Add(l);
        _card.Controls.Add(control);
        return new RowHandle(l, control);
    }

    /// <summary>Shows a control as active/inactive without WinForms' unreadable disabled text color.</summary>
    private static void SetLook(Control c, bool on)
    {
        switch (c)
        {
            case Label l:
                l.ForeColor = !on ? TextDisabled : (l.Tag as string == "muted" ? TextMuted : TextNormal);
                break;
            case CheckBox cb:
                cb.AutoCheck = on;                       // Enabled stays true; AutoCheck=false blocks toggling
                cb.ForeColor = on ? TextNormal : TextDisabled;
                break;
            case DarkCombo combo:
                combo.Locked = !on;
                break;
            case ColorButton cbtn:
                cbtn.Locked = !on;                       // keep the swatch color; just ignore clicks
                break;
            case LockableButton b:
                b.Locked = !on;
                b.ForeColor = on ? TextNormal : TextDisabled;
                break;
            case FlowLayoutPanel f:
                foreach (Control child in f.Controls) SetLook(child, on);
                break;
            default:
                c.Enabled = on;                          // ComboBox, NumericUpDown, TrackBar, GradientBar
                break;
        }
    }

    /// <summary>Zero-size marker that carries a label+control pair; Enabled is forwarded to both (see SetLook).</summary>
    private sealed class RowHandle : Control
    {
        private readonly Control _a, _b;
        public RowHandle(Control a, Control b) { _a = a; _b = b; Visible = false; }
        public void SetRowVisible(bool visible) { _a.Visible = visible; _b.Visible = visible; }
        protected override void OnEnabledChanged(EventArgs e)
        {
            SetLook(_a, Enabled);
            SetLook(_b, Enabled);
            base.OnEnabledChanged(e);
        }
    }

    private FlowLayoutPanel Flow(params Control[] children)
    {
        var f = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight, BackColor = CardBack, Margin = Padding.Empty
        };
        f.Controls.AddRange(children);
        // A leading caption or hint sits flush with the row's left edge, like the other controls.
        if (children.Length > 0 && children[0] is Label first)
            first.Margin = new Padding(0, first.Margin.Top, first.Margin.Right, first.Margin.Bottom);
        return f;
    }

    private Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, UseMnemonic = false, ForeColor = TextNormal, BackColor = CardBack, Margin = new Padding(12, 7, 6, 0)
    };

    private Label Hint(string text) => new()
    {
        Text = text, AutoSize = true, UseMnemonic = false, ForeColor = TextMuted, BackColor = CardBack, Margin = new Padding(8, 7, 6, 0), Tag = "muted"
    };

    private CheckBox Check(string text) => new RoundCheck
    {
        Text = text, AutoSize = true, UseMnemonic = false, ForeColor = TextNormal, BackColor = CardBack, Margin = new Padding(0, 3, 18, 3)
    };

    private NumericUpDown Num(int min, int max, int step, int width) => NumD(min, max, step, 0, width);

    private NumericUpDown NumD(decimal min, decimal max, decimal step, int decimals, int width)
    {
        var n = new NumericUpDown
        {
            Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = width,
            BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 3, 12, 3)
        };   // colors come from the dark color mode set by the app
        n.HandleCreated += (_, _) =>
        {
            SetWindowTheme(n.Controls[1].Handle, "DarkMode_CFD", null);        // text box
            SetWindowTheme(n.Controls[0].Handle, "DarkMode_Explorer", null);   // spin buttons
        };
        return n;
    }

    /// <summary>A slider plus a value label that follows it.</summary>
    private (TrackBar, Label) Slider(int min, int max, int width, Func<int, string> format)
    {
        var track = new TrackBar
        {
            Minimum = min, Maximum = max, TickStyle = TickStyle.None, AutoSize = false, Width = width, Height = 26,
            BackColor = CardBack, Margin = new Padding(0, 2, 0, 2)
        };
        var label = new Label
        {
            AutoSize = false, Width = 52, Height = 24, TextAlign = ContentAlignment.MiddleRight, ForeColor = TextMuted,
            BackColor = CardBack, Margin = new Padding(6, 4, 0, 0), Tag = "muted"
        };
        track.ValueChanged += (_, _) => label.Text = format(track.Value);
        label.Text = format(track.Value);
        return (track, label);
    }

    private Button SmallButton(string text, EventHandler onClick)
    {
        int textWidth = TextRenderer.MeasureText(text, Font).Width;   // fixed height so every button in a row matches
        var b = new LockableButton { Text = text, AutoSize = false, Size = new Size(Math.Max(80, textWidth + 28), 28), Margin = new Padding(0, 1, 8, 1) };
        StyleButton(b);
        b.Click += onClick;
        return b;
    }

    private static void StyleButton(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = InputBack;
        b.ForeColor = TextNormal;
        b.UseVisualStyleBackColor = false;
        b.FlatAppearance.BorderColor = Color.FromArgb(110, 110, 115);
    }

    private sealed record Choice<T>(string Text, T Value)
    {
        public override string ToString() => Text;
    }

    private DarkCombo Combo<T>(params (string text, T value)[] items)
    {
        var c = new DarkCombo
        {
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, Width = 230,
            BackColor = InputBack, ForeColor = TextNormal
        };
        foreach (var (text, value) in items) c.Items.Add(new Choice<T>(text, value));
        c.SelectedIndex = 0;
        // Owner-drawn so the box and list match the dark cards instead of the system's white.
        c.DrawMode = DrawMode.OwnerDrawFixed;
        c.ItemHeight = 22;
        c.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool hot = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using var back = new SolidBrush(hot ? Color.FromArgb(0, 95, 184) : InputBack);
            e.Graphics.FillRectangle(back, e.Bounds);
            var color = c.Locked ? TextDisabled : TextNormal;
            TextRenderer.DrawText(e.Graphics, c.Items[e.Index]!.ToString(), c.Font,
                new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        };
        return c;
    }

    /// <summary>
    /// Drop-down that can be "locked": it ignores mouse and keyboard but stays Enabled, because a really disabled
    /// ComboBox is painted by the system in light gray no matter what colors are set.
    /// </summary>
    private sealed class DarkCombo : ComboBox
    {
        private bool _locked;

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Locked { get => _locked; set { _locked = value; Invalidate(); } }

        protected override void WndProc(ref Message m)
        {
            // WM_KEYDOWN, WM_CHAR, WM_LBUTTONDOWN, WM_LBUTTONDBLCLK, WM_MOUSEWHEEL
            if (_locked && m.Msg is 0x100 or 0x102 or 0x201 or 0x203 or 0x20A) return;
            base.WndProc(ref m);
        }
    }

    private static T Selected<T>(ComboBox c) => ((Choice<T>)c.SelectedItem!).Value;

    private static void Select<T>(ComboBox c, T value)
    {
        foreach (Choice<T> item in c.Items)
        {
            if (EqualityComparer<T>.Default.Equals(item.Value, value)) { c.SelectedItem = item; return; }
        }
        c.SelectedIndex = 0;
    }

    // ───────── Navigation button ─────────
    private sealed class NavButton : Control
    {
        private bool _selected, _hot;

        public NavButton(string text)
        {
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            Cursor = Cursors.Hand;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(NavBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_selected || _hot)
            {
                using var back = new SolidBrush(_selected ? Color.FromArgb(48, 48, 50) : Color.FromArgb(38, 38, 40));
                using var path = RoundRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 1), 6);
                g.FillPath(back, path);
            }
            if (_selected)
            {
                using var bar = new SolidBrush(Accent);
                using var path = RoundRect(new RectangleF(5, 10, 3, Height - 20), 1.5f);
                g.FillPath(bar, path);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(16, 0, Width - 16, Height), TextNormal,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            if (Focused && !_selected)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(1, 1, Width - 3, Height - 3), TextNormal, NavBack);
        }
    }

    // ───────── Gradient (color bar) editor ─────────
    /// <summary>
    /// Gradient bar like in a slide editor: drag a stop to move it, click the bar to add one (up to 8),
    /// double-click or "Stop color…" to recolor it, right-click to remove it (at least 2 stay).
    /// </summary>
    private sealed class GradientBar : Control
    {
        private const int MaxStops = 8, MinStops = 2, Margin8 = 10, BarTop = 8, BarHeight = 22;
        private sealed class Stop { public double Pos; public Color Color; }
        private readonly List<Stop> _stops = new();
        private Stop? _selected, _drag;
        private int _limitSide;   // -1 / +1 while a drag is pushing against the left / right end, else 0

        public event EventHandler? Changed;

        public GradientBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                     | ControlStyles.Selectable, true);
            Size = new Size(330, 44);   // must fit the card's control column, scrollbar included
            BackColor = CardBack;
            TabStop = true;
        }

        public void SetStops(IEnumerable<(double Pos, Color Color)> stops)
        {
            _stops.Clear();
            foreach (var (pos, color) in stops.Take(MaxStops)) _stops.Add(new Stop { Pos = Math.Clamp(pos, 0, 1), Color = color });
            while (_stops.Count < MinStops) _stops.Add(new Stop { Pos = _stops.Count == 0 ? 0 : 1, Color = Color.White });
            _stops.Sort((a, b) => a.Pos.CompareTo(b.Pos));
            _selected = _stops[0];
            Invalidate();
        }

        public IReadOnlyList<(double Pos, string Hex)> GetStops() =>
            _stops.OrderBy(s => s.Pos).Select(s => (Math.Round(s.Pos, 3), $"#{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}")).ToList();

        private Rectangle BarRect => new(Margin8, BarTop, Width - 2 * Margin8, BarHeight);
        private int XOf(Stop s) => BarRect.Left + (int)Math.Round(s.Pos * BarRect.Width);

        private Color ColorAt(double pos)
        {
            var sorted = _stops.OrderBy(s => s.Pos).ToList();
            if (pos <= sorted[0].Pos) return sorted[0].Color;
            for (int i = 1; i < sorted.Count; i++)
            {
                if (pos > sorted[i].Pos) continue;
                var a = sorted[i - 1]; var b = sorted[i];
                double t = b.Pos - a.Pos < 1e-6 ? 1 : (pos - a.Pos) / (b.Pos - a.Pos);
                return Color.FromArgb((int)(a.Color.R + (b.Color.R - a.Color.R) * t),
                                      (int)(a.Color.G + (b.Color.G - a.Color.G) * t),
                                      (int)(a.Color.B + (b.Color.B - a.Color.B) * t));
            }
            return sorted[^1].Color;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(CardBack);
            var bar = BarRect;
            var sorted = _stops.OrderBy(s => s.Pos).ToList();
            var positions = new List<float>(); var colors = new List<Color>();
            if (sorted[0].Pos > 0) { positions.Add(0); colors.Add(sorted[0].Color); }
            foreach (var s in sorted) { positions.Add((float)s.Pos); colors.Add(s.Color); }
            if (sorted[^1].Pos < 1) { positions.Add(1); colors.Add(sorted[^1].Color); }
            using (var brush = new LinearGradientBrush(bar, Color.Black, Color.White, LinearGradientMode.Horizontal))
            {
                brush.InterpolationColors = new ColorBlend { Positions = positions.ToArray(), Colors = colors.ToArray() };
                g.FillRectangle(brush, bar);
            }
            using (var border = new Pen(Color.FromArgb(120, 120, 125))) g.DrawRectangle(border, bar.X, bar.Y, bar.Width - 1, bar.Height - 1);

            if (_limitSide != 0)
            {
                // the dragged stop hit the end of the bar: light up that end like a wall
                int wallX = _limitSide < 0 ? bar.Left : bar.Right - 1;
                using var wall = new Pen(Color.FromArgb(255, 170, 60), 3f);
                g.DrawLine(wall, wallX, bar.Top - 6, wallX, bar.Bottom + 6);
            }
            foreach (var s in _stops)
            {
                int x = XOf(s);
                var marker = new Rectangle(x - 5, bar.Top - 5, 10, bar.Height + 10);
                using var fill = new SolidBrush(s.Color);
                g.FillRectangle(fill, marker);
                bool stuck = s == _drag && _limitSide != 0;
                using var outer = new Pen(stuck ? Color.FromArgb(255, 170, 60) : s == _selected ? Accent : Color.White, s == _selected ? 2.5f : 1.5f);
                g.DrawRectangle(outer, marker);
            }
            if (!Enabled)
            {
                using var veil = new SolidBrush(Color.FromArgb(150, CardBack));
                g.FillRectangle(veil, ClientRectangle);
            }
        }

        private Stop? HitStop(Point p)
        {
            foreach (var s in _stops.OrderByDescending(s => s == _selected))
                if (Math.Abs(p.X - XOf(s)) <= 7 && p.Y >= BarTop - 6 && p.Y <= BarTop + BarHeight + 6) return s;
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            base.OnMouseDown(e);
            var hit = HitStop(e.Location);
            if (e.Button == MouseButtons.Right)
            {
                if (hit != null) Remove(hit);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (hit == null && BarRect.Contains(e.Location) && _stops.Count < MaxStops)
            {
                double pos = Math.Clamp((e.X - BarRect.Left) / (double)BarRect.Width, 0, 1);
                hit = new Stop { Pos = pos, Color = ColorAt(pos) };
                _stops.Add(hit);
                Changed?.Invoke(this, EventArgs.Empty);
            }
            if (hit != null) { _selected = hit; _drag = hit; }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag != null)
            {
                double raw = (e.X - BarRect.Left) / (double)BarRect.Width;
                _drag.Pos = Math.Round(Math.Clamp(raw, 0, 1), 2);
                _limitSide = raw <= 0 ? -1 : raw >= 1 ? 1 : 0;
                Invalidate();
            }
            Cursor = HitStop(e.Location) != null ? Cursors.SizeWE : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_drag != null) { _drag = null; _limitSide = 0; Invalidate(); Changed?.Invoke(this, EventArgs.Empty); }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && HitStop(e.Location) is { } hit) { _selected = hit; ChooseSelectedColor(); }
        }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Delete or Keys.Left or Keys.Right || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_selected == null) return;
            if (e.KeyCode == Keys.Delete) RemoveSelected();
            else if (e.KeyCode is Keys.Left or Keys.Right)
            {
                double next = _selected.Pos + (e.KeyCode == Keys.Left ? -0.01 : 0.01);
                _selected.Pos = Math.Round(Math.Clamp(next, 0, 1), 2);
                Changed?.Invoke(this, EventArgs.Empty);
                Invalidate();
            }
        }

        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        public void ChooseSelectedColor()
        {
            if (_selected == null) return;
            using var dlg = new ColorDialog { FullOpen = true, Color = _selected.Color };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            _selected.Color = dlg.Color;
            Changed?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }

        public void RemoveSelected() { if (_selected != null) Remove(_selected); }

        private void Remove(Stop stop)
        {
            if (_stops.Count <= MinStops) return;
            _stops.Remove(stop);
            if (_selected == stop) _selected = _stops.OrderBy(s => s.Pos).First();
            Changed?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }
    }

    // ───────── Color button ─────────
    /// <summary>Button that can be "locked": it ignores clicks but keeps its readable colors.</summary>
    private class LockableButton : Button
    {
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Locked { get; set; }

        private bool _hot, _down;

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs mevent) { _down = true; Invalidate(); base.OnMouseDown(mevent); }
        protected override void OnMouseUp(MouseEventArgs mevent) { _down = false; Invalidate(); base.OnMouseUp(mevent); }

        protected override void OnClick(EventArgs e)
        {
            if (Locked) return;
            base.OnClick(e);
        }

        /// <summary>Rounded (6 px) button in the Fluent style: soft border, lighter on hover.</summary>
        protected override void OnPaint(PaintEventArgs pevent)
        {
            var g = pevent.Graphics;
            g.Clear(Parent?.BackColor ?? PageBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = BackColor;
            if (!Locked) fill = _down ? Darken(fill, 0.85) : _hot ? Lighten(fill, 0.12) : fill;
            using var path = RoundRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 6);
            using var brush = new SolidBrush(fill);
            using var pen = new Pen(Color.FromArgb(70, 255, 255, 255));
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    private static Color Lighten(Color c, double f) =>
        Color.FromArgb(c.A, (int)(c.R + (255 - c.R) * f), (int)(c.G + (255 - c.G) * f), (int)(c.B + (255 - c.B) * f));

    private static Color Darken(Color c, double f) => Color.FromArgb(c.A, (int)(c.R * f), (int)(c.G * f), (int)(c.B * f));

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// Live preview of how long a blob's color change takes: the generalized normal curve (mean, α = width, β = shape)
    /// with the part below the 0.2 s minimum greyed out (those draws are repeated, so the real mean shifts right).
    /// </summary>
    private sealed class DistributionPlot : Control
    {
        private const double Shortest = 0.2;
        private double _mean = 0.5, _alpha = 1.25, _beta = 1.5;

        public DistributionPlot()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(360, 96);
            BackColor = CardBack;
            Tag = "plot";
        }

        public void SetParams(double mean, double alpha, double beta)
        {
            _mean = mean; _alpha = Math.Max(alpha, 0.01); _beta = Math.Max(beta, 0.1);
            Invalidate();
        }

        private double Density(double x) => Math.Exp(-Math.Pow(Math.Abs(x - _mean) / _alpha, _beta));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(CardBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            double xMax = Math.Clamp(_mean + _alpha * Math.Pow(5, 1 / _beta), 1, 20);
            const int n = 200;
            var xs = new double[n + 1];
            var ys = new double[n + 1];
            double total = 0, weighted = 0, peak = 0;
            for (int i = 0; i <= n; i++)
            {
                xs[i] = xMax * i / n;
                ys[i] = Density(xs[i]);
                peak = Math.Max(peak, ys[i]);
                if (xs[i] >= Shortest) { total += ys[i]; weighted += ys[i] * xs[i]; }
            }
            double realMean = total > 0 ? weighted / total : _mean;

            var plot = new RectangleF(30, 8, Width - 40, Height - 30);
            float X(double v) => plot.Left + (float)(v / xMax) * plot.Width;
            float Y(double d) => plot.Bottom - (float)(d / (peak <= 0 ? 1 : peak)) * plot.Height * 0.92f;

            using var axis = new Pen(Color.FromArgb(80, 80, 84));
            g.DrawLine(axis, plot.Left, plot.Bottom, plot.Right, plot.Bottom);

            double step = xMax <= 4 ? 0.5 : xMax <= 8 ? 1 : xMax <= 12 ? 2 : 5;
            for (double t = 0; t <= xMax + 1e-9; t += step)
            {
                g.DrawLine(axis, X(t), plot.Bottom, X(t), plot.Bottom + 3);
                TextRenderer.DrawText(g, t.ToString(step < 1 ? "0.0" : "0"), Font, new Rectangle((int)X(t) - 14, (int)plot.Bottom + 3, 28, 16),
                    TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }

            // Area and line, grey before the minimum, accent after it.
            for (int pass = 0; pass < 2; pass++)
            {
                var pts = new List<PointF>();
                for (int i = 0; i <= n; i++)
                {
                    bool keep = pass == 0 ? xs[i] <= Shortest : xs[i] >= Shortest;
                    if (keep) pts.Add(new PointF(X(xs[i]), Y(ys[i])));
                }
                if (pts.Count < 2) continue;
                var area = new List<PointF>(pts) { new PointF(pts[^1].X, plot.Bottom), new PointF(pts[0].X, plot.Bottom) };
                using var fill = new SolidBrush(pass == 0 ? Color.FromArgb(60, 140, 140, 145) : Color.FromArgb(70, Accent));
                using var line = new Pen(pass == 0 ? Color.FromArgb(150, 150, 155) : Accent, 2f);
                g.FillPolygon(fill, area.ToArray());
                g.DrawLines(line, pts.ToArray());
            }

            using var meanPen = new Pen(Color.FromArgb(200, 255, 255, 255), 1f) { DashStyle = DashStyle.Dash };
            g.DrawLine(meanPen, X(realMean), plot.Top, X(realMean), plot.Bottom);
            TextRenderer.DrawText(g, $"avg {realMean:0.00} s", Font, new Rectangle((int)plot.Right - 110, 0, 110, 20), TextNormal,
                TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Card with rounded corners and a hairline border (anti-aliased, unlike a clipping Region).</summary>
    private sealed class CardPanel : TableLayoutPanel
    {
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(PageBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 8);
            using var brush = new SolidBrush(CardBack);
            using var pen = new Pen(Color.FromArgb(54, 54, 54));
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
    }

    /// <summary>Check box with a rounded box that fills with the accent color when checked.</summary>
    private sealed class RoundCheck : CheckBox
    {
        private const int Box = 18, Gap = 8;

        public RoundCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var t = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix);
            return new Size(Box + Gap + t.Width + 2, Math.Max(Box, t.Height) + 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int y = (Height - Box) / 2;
            using var path = RoundRect(new RectangleF(1, y + 0.5f, Box - 2, Box - 2), 4);
            if (Checked)
            {
                using var fill = new SolidBrush(Enabled ? Accent : Color.FromArgb(70, 110, 130));
                g.FillPath(fill, path);
                using var tick = new Pen(Color.FromArgb(0, 40, 64), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLines(tick, new[] { new PointF(5, y + 9.5f), new PointF(8, y + 12.5f), new PointF(13.5f, y + 5.5f) });
            }
            else
            {
                using var pen = new Pen(Color.FromArgb(Enabled ? 150 : 90, 150, 150, 155), 1.5f);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Box + Gap, 0, Width - Box - Gap, Height),
                Enabled ? ForeColor : TextDisabled, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        }
    }

    private sealed class ColorButton : LockableButton
    {
        private readonly bool _allowNull;
        private Color? _value;

        public ColorButton(bool allowNull = false)
        {
            _allowNull = allowNull;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            FlatAppearance.BorderColor = Color.FromArgb(150, 150, 155);
            AutoSize = false; Width = 80; Height = 28;
            Margin = new Padding(0, 1, 8, 1);
            Sync();
        }

        // Not a designer-editable property: keeps the WinForms designer from serializing it (WFO1000).
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color? Value
        {
            get => _value;
            set { _value = _allowNull ? value : (value ?? Color.White); Sync(); }
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string? Hex => _value is Color c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;

        public void SetHex(string? hex)
        {
            try { Value = string.IsNullOrWhiteSpace(hex) ? null : ColorTranslator.FromHtml(hex); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { Value = null; }
        }

        protected override void OnClick(EventArgs e)
        {
            if (Locked) return;
            using var dlg = new ColorDialog { FullOpen = true, Color = _value ?? Color.White };
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Value = dlg.Color;
            base.OnClick(e);
        }

        private void Sync()
        {
            if (_value is Color c)
            {
                BackColor = c;
                ForeColor = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 140 ? Color.Black : Color.White;
                Text = Hex;
            }
            else
            {
                BackColor = InputBack;
                ForeColor = Color.Silver;
                Text = "Default";
            }
        }
    }

    // ───────── Image picking ─────────
    private void ChooseImage()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose image or GIF",
            Filter = "Images (*.gif;*.png;*.jpg;*.jpeg)|*.gif;*.png;*.jpg;*.jpeg|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) SetImagePath(dlg.FileName);
    }

    private void SetImagePath(string? path)
    {
        _imagePath = path;
        _lblImage.Text = string.IsNullOrEmpty(path) ? "(none)" : path;
    }

    // ───────── Settings <-> UI ─────────
    private static bool IsTempSource(LavaColorSource s) => s is LavaColorSource.MaxTemp or LavaColorSource.CpuTemp or LavaColorSource.GpuTemp;

    /// <summary>Temperatures are °C, everything else is percent: switch the unit and (when the kind changes) the default range.</summary>
    private void OnColorSourceChanged()
    {
        bool temp = IsTempSource(Selected<LavaColorSource>(_cboColorSrc));
        _lblUnit.Text = temp ? "°C" : "%";
        _numColorMin.Minimum = _numColorMax.Minimum = temp ? -20 : 0;
        _numColorMax.Maximum = _numColorMin.Maximum = temp ? 150 : 100;
        if (_loading) return;
        _numColorMin.Value = temp ? 35 : 0;
        _numColorMax.Value = temp ? 90 : 100;
    }

    private static Color ParseColor(string hex)
    {
        try { return ColorTranslator.FromHtml(hex); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return Color.White; }
    }

    private static decimal Clamp(NumericUpDown n, double value) => Math.Clamp((decimal)value, n.Minimum, n.Maximum);

    private void LoadToUi(UserSettings s)
    {
        _loading = true;
        Select(_cboModule, s.RightFrameModule);
        Select(_cboTheme, s.ThemeStyle);
        Select(_cboGraph, s.GraphStyle);
        _numRefresh.Value = Math.Clamp(s.RefreshMs, (int)_numRefresh.Minimum, (int)_numRefresh.Maximum);
        _chkStartup.Checked = s.StartWithWindows || SettingsService.IsStartupEnabled();
        _startupAtOpen = SettingsService.IsStartupEnabled();
        UpdateStartupButton();

        _chkCpuUsage.Checked = s.ShowUsage.Cpu;
        _chkGpuUsage.Checked = s.ShowUsage.Gpu;
        _chkCpuTemp.Checked = s.ShowTemp.Cpu;
        _chkGpuTemp.Checked = s.ShowTemp.Gpu;
        _chkGraphs.Checked = s.ShowMiniGraphs;
        _numWarnCpu.Value = Math.Clamp(s.WarningTempC.Cpu, (int)_numWarnCpu.Minimum, (int)_numWarnCpu.Maximum);
        _numWarnGpu.Value = Math.Clamp(s.WarningTempC.Gpu, (int)_numWarnGpu.Minimum, (int)_numWarnGpu.Maximum);
        _btnText.SetHex(s.Colors.Text);
        _btnGraphCpu.SetHex(s.Colors.GraphCpu);
        _btnGraphGpu.SetHex(s.Colors.GraphGpu);
        _btnWarning.SetHex(s.Colors.Warning);

        Select(_cboColorSrc, s.LavaColorSource);
        OnColorSourceChanged();                          // sets the limits before the values go in
        _numColorMin.Value = Clamp(_numColorMin, s.LavaColorMin);
        _numColorMax.Value = Clamp(_numColorMax, s.LavaColorMax);
        _gradient.SetStops(s.LavaColorStops.Select(x => (x.Position, ParseColor(x.Color))));
        Select(_cboColorMotion, s.LavaColorMotion);
        _numWavePeriod.Value = Clamp(_numWavePeriod, s.LavaWavePeriodSeconds);
        _numBeatStep.Value = Clamp(_numBeatStep, s.LavaBeatStep);
        _trkSpread.Value = Math.Clamp((int)Math.Round(s.LavaSizeSpread * 100), _trkSpread.Minimum, _trkSpread.Maximum);
        _numChangeMean.Value = Clamp(_numChangeMean, s.LavaChangeMeanSeconds);
        _numAlpha.Value = Clamp(_numAlpha, s.LavaChangeAlpha);
        _numBeta.Value = Clamp(_numBeta, s.LavaChangeBeta);
        Select(_cboMotion, s.LavaLamp.MotionSource);
        _trkBubble.Value = Math.Clamp((int)Math.Round(s.LavaBubbleScale * 100), _trkBubble.Minimum, _trkBubble.Maximum);
        _trkIntensity.Value = Math.Clamp((int)Math.Round(s.LavaLamp.Intensity * 100), _trkIntensity.Minimum, _trkIntensity.Maximum);
        _numFps.Value = Math.Clamp(s.LavaLamp.Fps, (int)_numFps.Minimum, (int)_numFps.Maximum);
        _chkRamSize.Checked = s.LavaLamp.UseRamForBlobSize;
        _chkMusic.Checked = s.LavaFollowMusic;

        _chkCover.Checked = s.MediaShowCover;
        _chkButtons.Checked = s.MediaShowButtons;
        _chkLampBack.Checked = s.MediaLampBackground;
        _trkLampOpacity.Value = Math.Clamp((int)Math.Round(s.MediaLampOpacity * 100), _trkLampOpacity.Minimum, _trkLampOpacity.Maximum);
        _numScrollSpeed.Value = Clamp(_numScrollSpeed, s.MediaTitleScrollSpeed);
        _numScrollPause.Value = Clamp(_numScrollPause, s.MediaTitleScrollPauseSeconds);

        SetImagePath(s.ImageGif.FilePath);
        Select(_cboFit, s.ImageGif.FitMode);

        _loading = false;
        UpdateEnabledState();
    }

    private UserSettings ReadFromUi() => _service.Current with
    {
        RightFrameModule = Selected<RightModule>(_cboModule),
        ThemeStyle = Selected<ThemeStyle>(_cboTheme),
        GraphStyle = Selected<GraphStyle>(_cboGraph),
        RefreshMs = (int)_numRefresh.Value,
        StartWithWindows = _chkStartup.Checked,
        ShowUsage = new CpuGpu<bool>(_chkCpuUsage.Checked, _chkGpuUsage.Checked),
        ShowTemp = new CpuGpu<bool>(_chkCpuTemp.Checked, _chkGpuTemp.Checked),
        ShowMiniGraphs = _chkGraphs.Checked,
        WarningTempC = new CpuGpu<int>((int)_numWarnCpu.Value, (int)_numWarnGpu.Value),
        Colors = new ColorSettings(
            Text: _btnText.Hex,
            GraphCpu: _btnGraphCpu.Hex,
            GraphGpu: _btnGraphGpu.Hex,
            Warning: _btnWarning.Hex ?? "#DC2626"),
        LavaColorSource = Selected<LavaColorSource>(_cboColorSrc),
        LavaColorMin = (double)_numColorMin.Value,
        LavaColorMax = (double)_numColorMax.Value,
        LavaColorStops = _gradient.GetStops().Select(x => new LavaColorStop(x.Pos, x.Hex)).ToList(),
        LavaColorMotion = Selected<LavaColorMotion>(_cboColorMotion),
        LavaWavePeriodSeconds = (double)_numWavePeriod.Value,
        LavaBeatStep = (double)_numBeatStep.Value,
        LavaSizeSpread = _trkSpread.Value / 100.0,
        LavaChangeMeanSeconds = (double)_numChangeMean.Value,
        LavaChangeAlpha = (double)_numAlpha.Value,
        LavaChangeBeta = (double)_numBeta.Value,
        LavaBubbleScale = _trkBubble.Value / 100.0,
        LavaFollowMusic = _chkMusic.Checked,
        LavaLamp = new LavaLampSettings(
            MotionSource: Selected<MotionSource>(_cboMotion),
            UseRamForBlobSize: _chkRamSize.Checked,
            Intensity: _trkIntensity.Value / 100.0,
            Fps: (int)_numFps.Value),
        MediaShowCover = _chkCover.Checked,
        MediaShowButtons = _chkButtons.Checked,
        MediaLampBackground = _chkLampBack.Checked,
        MediaLampOpacity = _trkLampOpacity.Value / 100.0,
        MediaTitleScrollSpeed = (double)_numScrollSpeed.Value,
        MediaTitleScrollPauseSeconds = (double)_numScrollPause.Value,
        ImageGif = new ImageGifSettings(
            FilePath: _imagePath,
            FitMode: Selected<ImageFitMode>(_cboFit))
    };

    private static void ShowRow(Control handle, bool visible, bool enabled)
    {
        ((RowHandle)handle).SetRowVisible(visible);
        handle.Enabled = enabled;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Runs a batch of visibility changes with painting and layout paused, so the page redraws once instead of per row.</summary>
    private void BatchUpdate(Action change)
    {
        const int WM_SETREDRAW = 0x000B;
        var cards = _content.Controls.Cast<Control>().SelectMany(AllControls).OfType<TableLayoutPanel>().ToList();
        if (_content.IsHandleCreated) SendMessage(_content.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        foreach (var c in cards) c.SuspendLayout();
        try { change(); }
        finally
        {
            foreach (var c in cards) c.ResumeLayout(true);
            if (_content.IsHandleCreated) SendMessage(_content.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
            _content.Invalidate(true);
        }
    }

    private static IEnumerable<Control> AllControls(Control c) => c.Controls.Cast<Control>().SelectMany(AllControls).Prepend(c);

    private void UpdateEnabledState() => BatchUpdate(ApplyEnabledState);

    private void ApplyEnabledState()
    {
        var module = Selected<RightModule>(_cboModule);
        bool lavaOn = module is RightModule.LavaLamp or RightModule.Smtc;
        var motion = Selected<LavaColorMotion>(_cboColorMotion);
        foreach (var c in _lavaControls) c.Enabled = lavaOn;
        // Rows that do not apply to the chosen way of changing color are hidden, not greyed out.
        foreach (var c in _readingRows) ShowRow(c, motion == LavaColorMotion.Reading, lavaOn);
        foreach (var c in _waveRows) ShowRow(c, motion == LavaColorMotion.Wave, lavaOn);
        foreach (var c in _beatRows) ShowRow(c, motion == LavaColorMotion.Beat, lavaOn);
        foreach (var c in _mediaControls) c.Enabled = module == RightModule.Smtc;
        foreach (var c in _imageControls) c.Enabled = module == RightModule.ImageGif;
    }

    // ───────── Save ─────────
    private void OnSave(object? sender, EventArgs e) => TrySave();

    private bool TrySave()
    {
        if (Selected<LavaColorMotion>(_cboColorMotion) == LavaColorMotion.Reading && _numColorMin.Value >= _numColorMax.Value)
        {
            SelectPage(_pages.Count > 2 ? 2 : 0);
            MessageBox.Show(this, "The color range's minimum must be smaller than its maximum.", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var s = ReadFromUi();   // immutable: changes below replace parts of it with "with"

        if (!string.IsNullOrEmpty(s.ImageGif.FilePath))
        {
            if (!File.Exists(s.ImageGif.FilePath))
            {
                MessageBox.Show(this, "The selected image file no longer exists.", "WinTaskStat",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            try { s = s with { ImageGif = s.ImageGif with { FilePath = _service.ImportImage(s.ImageGif.FilePath) } }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not copy the image:\n{ex.Message}", "WinTaskStat",
                                MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        try { _service.Save(s); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save settings:\n{ex.Message}", "WinTaskStat",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // Stay open: the saved state becomes the baseline that Cancel/close falls back to.
        _startupAtOpen = SettingsService.IsStartupEnabled();
        _cancelButton.Text = "Close";
        _savedLabel.Visible = true;
        _savedTimer.Stop(); _savedTimer.Start();
        _baseline = Snapshot();
        return true;
    }
}
