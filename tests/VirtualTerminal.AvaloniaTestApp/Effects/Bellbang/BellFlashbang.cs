using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using VirtualTerminal;

namespace VirtualTerminal.AvaloniaTestApp.Effects;

/// <summary>
/// Optional "BEL flashbang" for the Avalonia <see cref="TerminalControl"/>: every BEL (0x07) paints
/// a white flash over the terminal from an <see cref="AdornerLayer"/> child and plays a WAV sting.
/// Nothing in the control refers to this class - it is opt-in and can be detached at any time.
/// </summary>
/// <example>
/// <code>
/// BellFlashbang.Attach(terminal, new BellFlashbangOptions { SoundFilePath = "sfx/lobotomy-sound-effect.wav" });
/// </code>
/// </example>
public sealed class BellFlashbang : IDisposable
{
    private readonly TerminalControl _control;
    private readonly BellFlashbangOptions _options;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;

    private OverlayLayer? _layer;
    private FlashOverlay? _overlay;
    private bool _flashing;
    private bool _detached;

    private BellFlashbang(TerminalControl control, BellFlashbangOptions options)
    {
        _control = control;
        _options = options;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => OnTick());
    }

    /// <summary>
    /// Attaches the effect to <paramref name="control"/> and returns the handle used to detach it.
    /// </summary>
    /// <param name="control">The terminal to flashbang.</param>
    /// <param name="options">Optional tuning; <see langword="null"/> uses every default.</param>
    /// <returns>The attached effect.</returns>
    public static BellFlashbang Attach(TerminalControl control, BellFlashbangOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(control);

        BellFlashbang flashbang = new(control, options ?? new BellFlashbangOptions());
        flashbang.Hook();
        return flashbang;
    }

    /// <summary>
    /// Gets a value indicating whether the effect is still attached to its control.
    /// </summary>
    public bool IsAttached => !_detached;

    /// <summary>
    /// Plays the flash and the sting, which is what BEL triggers. Safe to call from any thread.
    /// </summary>
    public void Ring()
    {
        if (_detached)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Ring);
            return;
        }

        StartFlash();
        PlaySting();
    }

    /// <summary>
    /// Plays the flash without the sting. Safe to call from any thread.
    /// </summary>
    public void Flash()
    {
        if (_detached)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Flash);
            return;
        }

        StartFlash();
    }

    /// <summary>
    /// Stops listening, removes the flash and stops the timer. Idempotent.
    /// </summary>
    public void Detach()
    {
        if (_detached)
            return;

        _detached = true;
        _control.Bell -= OnBell;
        _control.LayoutUpdated -= OnLayoutUpdated;
        _timer.Stop();
        RemoveOverlay();
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void Hook()
    {
        _control.Bell += OnBell;
        _control.LayoutUpdated += OnLayoutUpdated;
        AddOverlay();
    }

    private void OnBell(object? sender, EventArgs e) => Ring();

    private void StartFlash()
    {
        AddOverlay();
        if (_overlay is null)
            return;

        _clock.Restart();
        _flashing = true;
        _overlay.Show(_options.FlashColor);
        _timer.Start();
        UpdateOpacity();
    }

    private void OnTick()
    {
        if (!_flashing)
        {
            _timer.Stop();
            return;
        }

        UpdateOpacity();
    }

    private void UpdateOpacity()
    {
        if (_overlay is null)
            return;

        double elapsed = _clock.Elapsed.TotalSeconds;
        double hold = _options.FlashHold.TotalSeconds;
        double fade = Math.Max(_options.FlashDuration.TotalSeconds, 0.001);
        double knee = hold + (fade * 0.3);
        double end = hold + fade;
        double opacity;

        if (elapsed <= hold)
        {
            opacity = _options.PeakOpacity;
        }
        else if (elapsed <= knee)
        {
            double t = (elapsed - hold) / Math.Max(knee - hold, 0.001);
            opacity = _options.PeakOpacity * (1.0 - (0.68 * t));
        }
        else if (elapsed < end)
        {
            double t = (elapsed - knee) / Math.Max(end - knee, 0.001);
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            opacity = _options.PeakOpacity * 0.32 * (1.0 - eased);
        }
        else
        {
            opacity = 0.0;
            _flashing = false;
            _timer.Stop();
        }

        _overlay.SetOpacity(Math.Clamp(opacity, 0.0, 1.0));
    }

    private void PlaySting()
    {
        if (!_options.SoundEnabled || string.IsNullOrEmpty(_options.SoundFilePath))
            return;

        WavSound.Play(_options.SoundFilePath);
    }

    private void AddOverlay()
    {
        if (_overlay is not null)
            return;

        _layer = OverlayLayer.GetOverlayLayer(_control);
        if (_layer is null)
            return;

        _overlay = new FlashOverlay(_control);
        _layer.Children.Add(_overlay);
        PositionOverlay();
    }

    private void RemoveOverlay()
    {
        if (_overlay is null)
            return;

        _layer?.Children.Remove(_overlay);
        _overlay = null;
        _layer = null;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_overlay is null)
            AddOverlay();

        PositionOverlay();
    }

    private void PositionOverlay()
    {
        if (_overlay is null || _layer is null)
            return;

        Size size = _control.Bounds.Size;
        Point offset = _control.TranslatePoint(default, _layer) ?? default;

        if (_overlay.Width != size.Width)
            _overlay.Width = size.Width;
        if (_overlay.Height != size.Height)
            _overlay.Height = size.Height;

        Canvas.SetLeft(_overlay, offset.X);
        Canvas.SetTop(_overlay, offset.Y);
    }

    private sealed class FlashOverlay : Control
    {
        private readonly TerminalControl _control;
        private Color _color = Colors.White;
        private double _opacity;

        public FlashOverlay(TerminalControl control)
        {
            _control = control;
            IsHitTestVisible = false;
        }

        public void Show(Color color)
        {
            _color = color;
            _opacity = 0.0;
            InvalidateVisual();
        }

        public void SetOpacity(double opacity)
        {
            if (Math.Abs(_opacity - opacity) < 0.001)
                return;

            _opacity = opacity;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);

            if (_opacity <= 0.001)
                return;

            context.DrawRectangle(new SolidColorBrush(_color, _opacity), null, new Rect(_control.Bounds.Size));
        }
    }

    private static class WavSound
    {
        private const uint SndAsync = 0x0001;
        private const uint SndNoDefault = 0x0002;
        private const uint SndFilename = 0x20000;

        [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool PlaySound(string? sound, IntPtr module, uint flags);

        public static void Play(string path)
        {
            if (!OperatingSystem.IsWindows())
                return;

            try
            {
                PlaySound(path, IntPtr.Zero, SndAsync | SndFilename | SndNoDefault);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[BellFlashbang] sting playback failed: {ex.Message}");
            }
        }
    }
}