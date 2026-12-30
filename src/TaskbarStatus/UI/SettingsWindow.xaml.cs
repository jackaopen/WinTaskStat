using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TaskbarStatus.Models;
using TaskbarStatus.Services;
using Color = Windows.UI.Color;

namespace TaskbarStatus.UI;

/// <summary>Settings window. Every change is saved at once. Create it on the WinUI thread.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly SettingsService _service;
    private string? _imagePath;
    private bool _loading = true; // ignore change events until the saved values are shown

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public SettingsWindow(SettingsService service, string version, string iconPath)
    {
        InitializeComponent();
        _service = service;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.IconSource = new ImageIconSource { ImageSource = new BitmapImage(new Uri(iconPath)) };
        AppWindow.SetIcon(iconPath);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;
        VersionText.Text = $"v{version}";

        // Centered, 800 x 700 at 100% scaling, never larger than the screen.
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        int w = Math.Min((int)(800 * scale), area.Width), h = Math.Min((int)(700 * scale), area.Height);
        AppWindow.MoveAndResize(new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));

        Nav.SelectedItem = Nav.MenuItems[0];
        Load(_service.Current);
    }

    public static string Percent(double value) => $"{value:0}%";

    private void OnPageSelected(NavigationView sender, NavigationViewSelectionChangedEventArgs e)
    {
        int index = Nav.MenuItems.IndexOf(e.SelectedItem);
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    // ---------------------------------------------------------------- settings <-> controls

    private void Load(UserSettings s)
    {
        _loading = true;

        ModuleBox.SelectedIndex = (int)s.RightFrameModule;
        ThemeBox.SelectedIndex = (int)s.ThemeStyle;
        GraphBox.SelectedIndex = (int)s.GraphStyle;
        RefreshBox.Value = s.RefreshMs;
        StartupCheck.IsChecked = s.StartWithWindows;

        CpuTempCheck.IsChecked = s.ShowTemp.Cpu;
        GpuTempCheck.IsChecked = s.ShowTemp.Gpu;
        GraphsCheck.IsChecked = s.ShowMiniGraphs;
        CpuColor.Hex = s.Colors.GraphCpu;
        GpuColor.Hex = s.Colors.GraphGpu;
        WarningColor.Hex = s.Colors.Warning;
        CpuWarnBox.Value = s.WarningTempC.Cpu;
        GpuWarnBox.Value = s.WarningTempC.Gpu;

        LavaSourceBox.SelectedIndex = (int)s.LavaColorSource;
        LoadLavaRange(s);
        ColorBar.SetStops(s.LavaColorStops);
        SpreadSlider.Value = s.LavaSizeSpread * 100;
        FollowMusicCheck.IsChecked = s.LavaFollowMusic;
        BlobSlider.Value = s.LavaBubbleScale * 100;

        CoverCheck.IsChecked = s.MediaShowCover;
        ButtonsCheck.IsChecked = s.MediaShowButtons;
        LampBackCheck.IsChecked = s.MediaLampBackground;
        OpacitySlider.Value = s.MediaLampOpacity * 100;
        ScrollSpeedBox.Value = s.MediaTitleScrollSpeed;
        ScrollPauseBox.Value = s.MediaTitleScrollPauseSeconds;
        ShowImage(s.ImageGif.FilePath);
        FitBox.SelectedIndex = (int)s.ImageGif.FitMode;

        _loading = false;
    }

    /// <summary>Temperatures use -20..150 °C, everything else 0..100 %.</summary>
    private void LoadLavaRange(UserSettings s)
    {
        bool isTemp = s.LavaColorSource is LavaColorSource.MaxTemp or LavaColorSource.CpuTemp or LavaColorSource.GpuTemp;
        LavaMinBox.Minimum = LavaMaxBox.Minimum = isTemp ? -20 : 0;
        LavaMinBox.Maximum = LavaMaxBox.Maximum = isTemp ? 150 : 100;
        LavaMinBox.Value = s.LavaColorMin;
        LavaMaxBox.Value = s.LavaColorMax;
        LavaUnit.Text = isTemp ? "°C" : "%";
    }

    private UserSettings Read() => _service.Current with
    {
        RightFrameModule = (RightModule)ModuleBox.SelectedIndex,
        ThemeStyle = (ThemeStyle)ThemeBox.SelectedIndex,
        GraphStyle = (GraphStyle)GraphBox.SelectedIndex,
        RefreshMs = (int)RefreshBox.Value,
        StartWithWindows = StartupCheck.IsChecked == true,
        ShowTemp = new(CpuTempCheck.IsChecked == true, GpuTempCheck.IsChecked == true),
        ShowMiniGraphs = GraphsCheck.IsChecked == true,
        Colors = new(CpuColor.Hex, GpuColor.Hex, WarningColor.Hex!),
        WarningTempC = new((int)CpuWarnBox.Value, (int)GpuWarnBox.Value),
        LavaColorSource = (LavaColorSource)LavaSourceBox.SelectedIndex,
        LavaColorMin = LavaMinBox.Value,
        LavaColorMax = LavaMaxBox.Value,
        LavaColorStops = ColorBar.GetStops(),
        LavaSizeSpread = SpreadSlider.Value / 100,
        LavaFollowMusic = FollowMusicCheck.IsChecked == true,
        LavaBubbleScale = BlobSlider.Value / 100,
        MediaShowCover = CoverCheck.IsChecked == true,
        MediaShowButtons = ButtonsCheck.IsChecked == true,
        MediaLampBackground = LampBackCheck.IsChecked == true,
        MediaLampOpacity = OpacitySlider.Value / 100,
        MediaTitleScrollSpeed = ScrollSpeedBox.Value,
        MediaTitleScrollPauseSeconds = ScrollPauseBox.Value,
        ImageGif = new(_imagePath, (ImageFitMode)FitBox.SelectedIndex)
    };

    private void Save()
    {
        try
        {
            _service.Save(Read());
            ErrorBar.IsOpen = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError($"Could not save settings: {ex.Message}");
            Load(_service.Current);
        }
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    // ---------------------------------------------------------------- events

    /// <summary>Shared by every control that only needs saving.</summary>
    private void OnChanged(object sender, object e)
    {
        if (_loading) return;

        // An emptied number box reports NaN: put the previous number back.
        if (e is NumberBoxValueChangedEventArgs n && double.IsNaN(n.NewValue))
        {
            ((NumberBox)sender).Value = n.OldValue;
            return;
        }

        // Keep min below max by pushing the other end along.
        if (ReferenceEquals(sender, LavaMinBox) && LavaMinBox.Value >= LavaMaxBox.Value) LavaMaxBox.Value = LavaMinBox.Value + 1;
        if (ReferenceEquals(sender, LavaMaxBox) && LavaMaxBox.Value <= LavaMinBox.Value) LavaMinBox.Value = LavaMaxBox.Value - 1;

        Save();

        // Saving may have corrected the range (new source, or both ends at the limit).
        if (ReferenceEquals(sender, LavaSourceBox) || ReferenceEquals(sender, LavaMinBox) || ReferenceEquals(sender, LavaMaxBox))
        {
            _loading = true;
            LoadLavaRange(_service.Current);
            _loading = false;
        }
    }

    private void OnDefaultGraphColors(object sender, RoutedEventArgs e)
    {
        CpuColor.Hex = GpuColor.Hex = null;
        Save();
    }

    private void OnStopSelected(object? sender, EventArgs e)
    {
        StopColor.Hex = ColorBar.SelectedHex;
        RemoveStopButton.IsEnabled = ColorBar.CanRemove;
    }

    private void OnStopColorChanged(object? sender, EventArgs e) => ColorBar.SetSelectedColor(StopColor.Hex!);

    private void OnRemoveStop(object sender, RoutedEventArgs e) => ColorBar.RemoveSelected();

    private async void OnChooseImage(object sender, RoutedEventArgs e)
    {
        try
        {
            // This picker also works when the app runs as administrator.
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
            foreach (var ext in new[] { ".gif", ".png", ".jpg", ".jpeg" }) picker.FileTypeFilter.Add(ext);
            if (await picker.PickSingleFileAsync() is not { } file) return;

            ShowImage(_service.ImportImage(file.Path));
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            ShowError($"Could not use that image: {ex.Message}");
        }
    }

    private void OnClearImage(object sender, RoutedEventArgs e)
    {
        ShowImage(null);
        Save();
    }

    private void ShowImage(string? path)
    {
        _imagePath = path;
        ImageName.Text = path is null ? "(none)" : Path.GetFileName(path);
    }
}

/// <summary>Button that shows a color and opens a color picker. Hex null means "Default".</summary>
public sealed partial class ColorButton : Microsoft.UI.Xaml.Controls.Button
{
    private readonly Border _swatch = new() { Width = 16, Height = 16, CornerRadius = new CornerRadius(3) };
    private readonly TextBlock _text = new();
    private string? _hex;

    /// <summary>Raised when the user picked another color, once the picker closes.</summary>
    public event EventHandler? ColorChanged;

    public ColorButton()
    {
        var content = new StackPanel { Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(_swatch);
        content.Children.Add(_text);
        Content = content;

        var picker = new ColorPicker { IsMoreButtonVisible = true };
        var flyout = new Flyout { Content = picker };
        string? before = null;
        flyout.Opening += (_, _) => { picker.Color = Parse(_hex) ?? Microsoft.UI.Colors.White; before = ToHex(picker.Color); };
        flyout.Closed += (_, _) =>
        {
            if (ToHex(picker.Color) == before) return;
            Hex = ToHex(picker.Color);
            ColorChanged?.Invoke(this, EventArgs.Empty);
        };
        Flyout = flyout;
    }

    public string? Hex
    {
        get => _hex;
        set
        {
            _hex = value;
            _text.Text = value ?? "Default";
            _swatch.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            if (Parse(value) is { } c) _swatch.Background = new SolidColorBrush(c);
        }
    }

    /// <summary>Null when the text is not a color.</summary>
    internal static Color? Parse(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return (Color)XamlBindingHelper.ConvertValue(typeof(Color), hex); }
        catch (Exception) { return null; }
    }

    internal static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}

/// <summary>Gradient bar: drag a handle to move it, click the bar to add one (up to 8), right-click a handle to remove it.</summary>
public sealed partial class ColorBarEditor : Grid
{
    private const int MaxStops = 8;
    private const double Pad = 8, HandleWidth = 10;

    private readonly Border _bar = new() { Margin = new Thickness(Pad, 7, Pad, 7), CornerRadius = new CornerRadius(3) };
    private readonly Canvas _handles = new();
    private List<ColorStop> _stops = [];
    private int _selected;
    private bool _dragging;
    private double _grabOffset; // pointer minus handle center, so a handle does not jump when clicked off-center

    public event EventHandler? SelectionChanged;
    public event EventHandler? StopsChanged;

    public ColorBarEditor()
    {
        Height = 38;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // receive clicks everywhere
        Children.Add(_bar);
        Children.Add(_handles);
        SizeChanged += (_, _) => Draw();
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => EndDrag();
    }

    public bool CanRemove => _stops.Count > 2;
    public string SelectedHex => ColorButton.ToHex(_stops[_selected].Color);

    public IReadOnlyList<LavaColorStop> GetStops() =>
        _stops.OrderBy(s => s.Position).Select(s => new LavaColorStop(Math.Round(s.Position, 4), ColorButton.ToHex(s.Color))).ToArray();

    /// <summary>Stops come from SettingsService: sorted, 2 to 8 of them, valid colors.</summary>
    public void SetStops(IReadOnlyList<LavaColorStop> stops)
    {
        _stops = stops.Select(s => new ColorStop(s.Position, ColorButton.Parse(s.Color) ?? Microsoft.UI.Colors.White)).ToList();
        Select(Math.Min(_selected, _stops.Count - 1));
    }

    public void SetSelectedColor(string hex)
    {
        _stops[_selected] = _stops[_selected] with { Color = ColorButton.Parse(hex)!.Value };
        Draw();
        StopsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveSelected()
    {
        if (!CanRemove) return;
        _stops.RemoveAt(_selected);
        Select(Math.Min(_selected, _stops.Count - 1));
        StopsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Select(int index)
    {
        _selected = index;
        Draw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private double BarWidth => Math.Max(1, ActualWidth - Pad * 2);
    private double ToPosition(double x) => Math.Clamp((x - Pad) / BarWidth, 0, 1);

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        double x = point.Position.X;
        int hit = Enumerable.Range(0, _stops.Count)
            .Where(i => Math.Abs(x - Pad - _stops[i].Position * BarWidth) <= HandleWidth)
            .OrderBy(i => Math.Abs(x - Pad - _stops[i].Position * BarWidth))
            .DefaultIfEmpty(-1).First();

        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            if (hit < 0) return;
            Select(hit);
            RemoveSelected();
            return;
        }

        if (hit < 0)
        {
            if (_stops.Count >= MaxStops) return;
            var sorted = _stops.OrderBy(s => s.Position).ToList();
            double position = ToPosition(x);
            _stops.Add(new ColorStop(position, new LavaColorBar(default, 0, 1, sorted).At(position)));
            hit = _stops.Count - 1;
        }
        _grabOffset = x - Pad - _stops[hit].Position * BarWidth;
        _dragging = CapturePointer(e.Pointer);
        Select(hit);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _stops[_selected] = _stops[_selected] with { Position = ToPosition(e.GetCurrentPoint(this).Position.X - _grabOffset) };
        Draw();
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        OnMoved(sender, e);                // a fast drag can skip the last move
        ReleasePointerCapture(e.Pointer);  // raises PointerCaptureLost, which ends the drag
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        var moved = _stops[_selected];
        _stops = _stops.OrderBy(s => s.Position).ToList();
        Select(_stops.IndexOf(moved));
        StopsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Draw()
    {
        var gradient = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) };
        foreach (var s in _stops.OrderBy(s => s.Position))
            gradient.GradientStops.Add(new GradientStop { Offset = s.Position, Color = s.Color });
        _bar.Background = gradient;

        _handles.Children.Clear();
        for (int i = 0; i < _stops.Count; i++)
        {
            bool selected = i == _selected;
            var handle = new Border
            {
                Width = HandleWidth,
                Height = Height - 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(_stops[i].Color),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources[selected ? "AccentFillColorDefaultBrush" : "TextFillColorPrimaryBrush"],
                BorderThickness = new Thickness(selected ? 2.5 : 1.5)
            };
            Canvas.SetLeft(handle, Pad + _stops[i].Position * BarWidth - HandleWidth / 2);
            Canvas.SetTop(handle, 3);
            Canvas.SetZIndex(handle, selected ? 1 : 0);
            _handles.Children.Add(handle);
        }
    }
}
