using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using TaskbarStatus.Models;
using TaskbarStatus.Services;
using Windows.Foundation;
using Windows.UI;
using Color = Windows.UI.Color;
using Panel = Microsoft.UI.Xaml.Controls.Panel;
using Size = Windows.Foundation.Size;

namespace TaskbarStatus.UI;

/// <summary>Soft = Win11 look (blurred edge + outer glow). Hard = Win10 look (crisp, solid).</summary>
public enum LavaStyle { Soft, Hard }

/// <summary>One sample of the readings that drive the lamp. Null means the sensor is unavailable.</summary>
public readonly record struct LavaFrameInput(
    double? CpuUsage,   // 0..100  -> speed / turbulence
    double? CpuTempC,
    double? GpuTempC,
    double? RamUsage,   // 0..100  -> blob size
    double? GpuUsage);  // any of these (or the volume) can drive the color

/// <summary>
/// Metaball lava lamp drawn with Win2D on a CanvasAnimatedControl (~30 FPS).
/// Pipeline: blurred blobs -> alpha threshold via LinearTransferEffect (-> glow for Soft).
/// Owns its control: attach to a host Grid, Pause when hidden, Dispose on exit.
/// </summary>
public sealed class LavaLampRenderer : IDisposable
{
    private const int BlobCount = 11;

    private readonly Panel _host;
    private CanvasAnimatedControl? _canvas;
    private CanvasRenderTarget? _blobs;
    private Size _blobsSize;

    // Effect graph and clip are built once and reused every frame (they used to be rebuilt and never disposed, 30x a second).
    private GaussianBlurEffect? _blur, _glow;
    private LinearTransferEffect? _threshold;
    private Microsoft.Graphics.Canvas.Geometry.CanvasGeometry? _clip;
    private (double W, double H, float Radius, object? Device) _clipKey;

    // Frames are drawn on the canvas' own thread while Dispose runs on the UI thread.
    private readonly object _drawGate = new();
    private bool _disposed;

    private LavaFrameInput _target;
    private LavaStyle _style = LavaStyle.Soft;

    // one color change per blob, as positions on the color bar
    private readonly (double From, double To, double Start, double Seconds)[] _changes = new (double, double, double, double)[BlobCount];
    private readonly Random _random = new();
    private bool _beatReady;
    private double _clock;

    // Beat mode: each blob has a position on the color bar, a direction and its own starting momentum.
    private readonly double[] _beatPos = new double[BlobCount];
    private readonly double[] _beatDir = new double[BlobCount];
    private readonly double[] _beatMomentum = new double[BlobCount];
    private double _frameDt, _frameBeat;
    private bool _frameHasMusic;

    // Smoothed values so 1 Hz sensor updates never make the lamp jump.
    private double _speed = 0.5, _turb = 0.5, _size = 1;
    private double _time;

    public LavaLampRenderer(Panel host)
    {
        _host = host;
        _canvas = new CanvasAnimatedControl
        {
            IsFixedTimeStep = true,
            TargetElapsedTime = TimeSpan.FromMilliseconds(33),
            ClearColor = Colors.Transparent,
        };
        _canvas.Draw += OnDraw;
        _host.Children.Add(_canvas);
    }

    /// <summary>Stop animating while the lamp is not visible (hidden module / minimized).</summary>
    public bool Paused
    {
        get => _canvas?.Paused ?? true;
        set { if (_canvas != null) _canvas.Paused = value; }
    }

    /// <summary>Color drawn behind the blobs (the frame fill). Transparent lets the frame show through.</summary>
    public Color Backdrop { get; set; } = Colors.Transparent;

    /// <summary>Inner corner radius of the frame; blobs and glow are clipped to it so nothing leaks out.</summary>
    public float CornerRadius { get; set; }

    /// <summary>While set and returning a level, the music drives the motion; hardware still drives color.</summary>
    public Func<AudioLevel?>? Audio { get; set; }

    public LavaColorBar ColorBar { get; set; } = LavaColorBar.Default;
    public LavaColorVariation Variation { get; set; } = new();

    /// <summary>Multiplier on every blob's starting size (1 = default). RAM usage and the beat still grow and shrink them on top.</summary>
    public double BubbleScale { get; set; } = 1;

    /// <summary>False: ignore the system audio and move with the hardware readings only.</summary>
    public bool FollowMusic { get; set; } = true;

    public void Apply(LavaFrameInput input, LavaStyle style)
    {
        _target = input;
        _style = style;
    }

    private void InitBeatState()
    {
        for (int i = 0; i < BlobCount; i++)
        {
            _beatPos[i] = _random.NextDouble();
            _beatDir[i] = _random.Next(2) == 0 ? -1 : 1;
            _beatMomentum[i] = 0.4 + 1.2 * _random.NextDouble();   // different starting momentum per blob
        }
    }

    public void Dispose()
    {
        if (_canvas == null) return;
        _canvas.Draw -= OnDraw;
        lock (_drawGate) // waits for a frame in progress; freeing its effects under it crashes the app
        {
            _disposed = true;
            _blobs?.Dispose();
            _blobs = null;
            _glow?.Dispose(); _threshold?.Dispose(); _blur?.Dispose(); _clip?.Dispose();
            _glow = null; _threshold = null; _blur = null; _clip = null;
        }
        _host.Children.Remove(_canvas);
        _canvas.RemoveFromVisualTree(); // Win2D: release the swap chain / device
        _canvas = null;
    }

    // ------------------------------------------------------------------ drawing

    private void OnDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        lock (_drawGate)
        {
            if (!_disposed) DrawFrame(sender, args);
        }
    }

    private void DrawFrame(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        double w = sender.Size.Width, h = sender.Size.Height;
        if (w < 4 || h < 4) return;
        double dt = args.Timing.ElapsedTime.TotalSeconds;

        // Readings -> motion parameters (eased).
        double cpu = Math.Clamp((_target.CpuUsage ?? 20) / 100, 0, 1);
        double ram = Math.Clamp((_target.RamUsage ?? 50) / 100, 0, 1);
        double ease = 1 - Math.Exp(-dt * 2.0);
        var music = FollowMusic ? Audio?.Invoke() : null;
        double volume = music?.Volume ?? 0, beat = music?.Beat ?? 0;
        double speed = music is null ? 0.35 + 1.65 * cpu : 0.25 + 2.0 * volume + 2.5 * beat;
        double turb = music is null ? 0.5 + 1.0 * cpu : 0.4 + 1.1 * volume;
        double motionEase = music is null ? ease : 1 - Math.Exp(-dt * 10.0); // music needs a quick response
        _speed += (speed - _speed) * motionEase;
        _turb += (turb - _turb) * motionEase;
        _size += (0.8 + 0.5 * ram - _size) * ease;
        _time += dt * _speed;

        _clock += dt;
        _frameDt = dt; _frameBeat = beat; _frameHasMusic = music is not null;
        var bar = ColorBar;
        var variation = Variation;
        double? reading = Reading(bar.Source, music);

        if (_blobs == null || _blobsSize.Width != w || _blobsSize.Height != h)
        {
            _blobs?.Dispose();
            _blobs = new CanvasRenderTarget(sender, (float)w, (float)h, 96, Windows.Graphics.DirectX.DirectXPixelFormat.R16G16B16A16Float, CanvasAlphaMode.Premultiplied); // float: 8-bit blur banding turns edges white
            _blobsSize = new Size(w, h);
            if (_blur != null) _blur.Source = _blobs; // effect keeps pointing at the live target
        }

        // 1) blobs, each in a slightly different shade of the current color
        using (var s = _blobs.CreateDrawingSession())
        {
            s.Clear(Colors.Transparent);
            for (int i = 0; i < BlobCount; i++)
            {
                double r = (5.5 + ((i * 5) % 4) * 0.8) * 1.3 * BubbleScale * _size * (h / 42.0) * (1 + 0.35 * beat * (i % 2 == 0 ? 1 : 0.6));
                double x = w * (i + 0.5) / BlobCount + 14 * _turb * Math.Sin(_time * 0.9 + i * 1.7);
                double y = h * 0.5 + h * 0.34 * Math.Sin(_time * 0.7 + i * 2.3) * Math.Min(1.0, 0.6 + _turb * 0.4);
                s.FillCircle((float)x, (float)y, (float)r, Shade(bar, variation, reading, i));
            }
        }

        // 2) blur, then push alpha through a steep ramp = metaball surface
        bool soft = _style == LavaStyle.Soft;
        float blurAmount = (float)(h * 0.16), glowAmount = (float)(h * 0.12);
        float slope = soft ? 10f : 40f, offset = soft ? -4f : -19f;
        if (_blur == null)
        {
            _blur = new GaussianBlurEffect { Source = _blobs, BlurAmount = blurAmount, BorderMode = EffectBorderMode.Soft };
            // LinearTransferEffect un/re-premultiplies internally, so it can take the blur directly.
            _threshold = new LinearTransferEffect { Source = _blur, AlphaSlope = slope, AlphaOffset = offset, ClampOutput = true };
            // outer glow: a wider blur of the same shape, drawn underneath (Soft only)
            _glow = new GaussianBlurEffect { Source = _threshold, BlurAmount = glowAmount };
        }
        else
        {
            if (_blur.BlurAmount != blurAmount) _blur.BlurAmount = blurAmount;
            if (_threshold!.AlphaSlope != slope) _threshold.AlphaSlope = slope;
            if (_threshold.AlphaOffset != offset) _threshold.AlphaOffset = offset;
            if (_glow!.BlurAmount != glowAmount) _glow.BlurAmount = glowAmount;
        }

        var ds = args.DrawingSession;
        ds.Clear(Backdrop);
        var clipKey = (w, h, CornerRadius, (object?)sender.Device);
        if (_clip == null || _clipKey != clipKey)
        {
            _clip?.Dispose();
            _clip = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, (float)w, (float)h, CornerRadius, CornerRadius);
            _clipKey = clipKey;
        }
        using var layer = ds.CreateLayer(1f, _clip);
        if (soft) ds.DrawImage(_glow, 0, 0, new Rect(0, 0, w, h), 0.4f);
        ds.DrawImage(_threshold);
    }

    // ------------------------------------------------------------------ color

    /// <summary>Null when the sensor is unavailable.</summary>
    private double? Reading(ColorSource source, AudioLevel? music) => source switch
    {
        ColorSource.CpuTemp => _target.CpuTempC,
        ColorSource.GpuTemp => _target.GpuTempC,
        ColorSource.CpuUsage => _target.CpuUsage,
        ColorSource.GpuUsage => _target.GpuUsage,
        ColorSource.RamUsage => _target.RamUsage,
        ColorSource.Volume => (music?.Volume ?? 0) * 100, // nothing playing counts as silent
        _ => _target.CpuTempC is double c ? Math.Max(c, _target.GpuTempC ?? c) : _target.GpuTempC,
    };

    private Color Shade(LavaColorBar bar, LavaColorVariation variation, double? reading, int blobIndex)
    {
        // Where this blob's color wants to be: from a reading, or from the Wave / Beat motion.
        // Either way the blob glides there over a random time (Change time, alpha, beta), so blobs never change in sync.
        double target;
        if (variation.Motion != LavaColorMotion.Reading) target = MotionPosition(variation, blobIndex);
        else if (reading is null) return Color.FromArgb(255, 0x8F, 0xA3, 0xB8); // neutral: sensor unavailable
        else target = bar.PositionOf(reading.Value);

        ref var change = ref _changes[blobIndex];
        double progress = change.Seconds > 0 ? Math.Min(1, (_clock - change.Start) / change.Seconds) : 1;
        double current = change.Seconds > 0 ? change.From + (change.To - change.From) * progress : target;
        double moved = Math.Abs(target - change.To);
        // a new change starts when the last one finished, or at once after a big jump
        if (change.Seconds <= 0 || (moved > 0.02 && (progress >= 1 || moved > 0.25)))
            change = (current, target, _clock, variation.DrawSeconds(_random));

        return bar.At(Math.Clamp(Spread(variation, current, blobIndex), 0, 1));
    }

    /// <summary>Blob-to-blob difference: big blobs sit further right on the bar, small ones further left.</summary>
    private static double Spread(LavaColorVariation variation, double current, int blobIndex)
    {
        double size = ((blobIndex * 5) % 4) / 3.0; // matches the radius: 0 smallest .. 1 largest
        return current * (1 - variation.SizeSpread) + size * variation.SizeSpread + (blobIndex % 3 - 1) * 0.04;
    }

    /// <summary>Position (0..1) on the color bar for the Wave and Beat modes; ignores the sensor.</summary>
    private double MotionPosition(LavaColorVariation variation, int i)
    {
        if (variation.Motion == LavaColorMotion.Beat && _frameHasMusic)
        {
            if (!_beatReady) { InitBeatState(); _beatReady = true; }
            // The louder the beat, the bigger the push; at either end of the bar the direction flips.
            double push = _beatDir[i] * _beatMomentum[i] * variation.BeatStep * _frameBeat * _frameDt * 10;
            double p = _beatPos[i] + push;
            if (p >= 1) { p = 1; _beatDir[i] = -1; }
            else if (p <= 0) { p = 0; _beatDir[i] = 1; }
            _beatPos[i] = p;
            return p;
        }
        // Wave (and Beat while nothing is playing): a steady sine sweep over the whole bar.
        double period = Math.Max(variation.WavePeriodSeconds, 0.5);
        return 0.5 + 0.5 * Math.Sin(2 * Math.PI * _clock / period + i * 0.35);
    }
}
