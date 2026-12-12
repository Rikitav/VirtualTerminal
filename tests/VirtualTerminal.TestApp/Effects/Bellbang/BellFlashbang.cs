using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VirtualTerminal.Rendering;

/// <summary>
/// Optional "BEL flashbang" for a <see cref="TerminalControl"/>: every time the terminal rings the
/// bell (BEL, <c>0x07</c>) it paints a full-control white flash over the terminal and plays an
/// impact sting. Nothing in the control refers to this class - it is opt-in, can be detached at any
/// time, and the host may also trigger it directly through <see cref="Flash"/> and <see cref="Ring"/>.
/// </summary>
/// <remarks>
/// The flash is an <see cref="Adorner"/> of the control, so it draws above the terminal content
/// without touching the control's own rendering, layout or <see cref="UIElement.Effect"/> (the post
/// process shaders can stay attached). It therefore needs an <see cref="AdornerDecorator"/> above the
/// control, which every <see cref="Window"/> provides; when there is none the flash is skipped and
/// only the sting is played. BEL arrives on whatever thread decoded the output, so the effect always
/// marshals itself onto the control's dispatcher.
/// </remarks>
/// <example>
/// <code>
/// BellFlashbang.Attach(terminal);
/// BellFlashbang.Attach(terminal, new BellFlashbangOptions { SoundFilePath = "lobotomy.wav" });
/// </code>
/// </example>
public sealed class BellFlashbang : IDisposable
{
    private static readonly byte[] BuiltInSting = BellSting.Create();

    private readonly TerminalControl _control;
    private readonly BellFlashbangOptions _options;
    private readonly MemoryStream? _stingStream;

    private SoundPlayer? _player;
    private FlashAdorner? _adorner;
    private bool _detached;

    private BellFlashbang(TerminalControl control, BellFlashbangOptions options)
    {
        _control = control;
        _options = options;
        _stingStream = options.SoundFilePath is { Length: > 0 } ? null : new MemoryStream(BuiltInSting, writable: false);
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
    /// Plays the flash. Safe to call from any thread.
    /// </summary>
    public void Flash()
    {
        if (_detached)
            return;

        if (!_control.Dispatcher.CheckAccess())
        {
            _control.Dispatcher.BeginInvoke(Flash);
            return;
        }

        RenderFlash();
    }

    /// <summary>
    /// Plays the flash and the sting, which is what BEL triggers. Safe to call from any thread.
    /// </summary>
    public void Ring()
    {
        if (_detached)
            return;

        if (!_control.Dispatcher.CheckAccess())
        {
            _control.Dispatcher.BeginInvoke(Ring);
            return;
        }

        RenderFlash();
        PlaySting();
    }

    /// <summary>
    /// Stops listening, removes the flash and releases the audio player. Idempotent.
    /// </summary>
    public void Detach()
    {
        if (_detached)
            return;

        _detached = true;

        _control.Bell -= OnBell;
        _control.Loaded -= OnLoaded;
        _control.Unloaded -= OnUnloaded;
        RemoveFlash();

        _player?.Dispose();
        _player = null;
        _stingStream?.Dispose();
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void Hook()
    {
        _control.Bell += OnBell;
        _control.Loaded += OnLoaded;
        _control.Unloaded += OnUnloaded;

        if (_control.IsLoaded)
            AddFlash();
    }

    private void OnBell(object? sender, EventArgs e) => Ring();

    private void OnLoaded(object sender, RoutedEventArgs e) => AddFlash();

    private void OnUnloaded(object sender, RoutedEventArgs e) => RemoveFlash();

    private void RenderFlash()
    {
        AddFlash();
        _adorner?.Flash(_options);
    }

    private void AddFlash()
    {
        if (_adorner is not null)
            return;

        AdornerLayer? layer = AdornerLayer.GetAdornerLayer(_control);
        if (layer is null)
            return;

        _adorner = new FlashAdorner(_control, _options.FlashColor);
        layer.Add(_adorner);
    }

    private void RemoveFlash()
    {
        if (_adorner is null)
            return;

        AdornerLayer.GetAdornerLayer(_control)?.Remove(_adorner);
        _adorner = null;
    }

    private void PlaySting()
    {
        if (!_options.SoundEnabled)
            return;

        try
        {
            _player ??= CreatePlayer();
            _player.Play();
        }
        catch (Exception ex)
        {
            // Audio is best-effort: no device and a bad WAV must not take the terminal down.
            Debug.WriteLine($"[BellFlashbang] sting playback failed: {ex.Message}");
        }
    }

    private SoundPlayer CreatePlayer()
    {
        SoundPlayer player = _options.SoundFilePath is { Length: > 0 } path
            ? new SoundPlayer(path)
            : new SoundPlayer(_stingStream!);

        player.Load();
        return player;
    }

    private sealed class FlashAdorner : Adorner
    {
        private readonly SolidColorBrush _brush;

        public FlashAdorner(UIElement adornedElement, Color color)
            : base(adornedElement)
        {
            _brush = new SolidColorBrush(color);
            _brush.Freeze();
            IsHitTestVisible = false;
            Opacity = 0.0;
        }

        public void Flash(BellFlashbangOptions options)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 0.0;

            // Hard hit, then the brightness drops to a knee and only the afterglow fades out.
            const double Knee = 0.32;

            TimeSpan hold = options.FlashHold;
            TimeSpan fade = options.FlashDuration;
            TimeSpan knee = TimeSpan.FromTicks(hold.Ticks + (long)(fade.Ticks * 0.3));

            DoubleAnimationUsingKeyFrames animation = new();
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(options.PeakOpacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));

            if (hold > TimeSpan.Zero)
                animation.KeyFrames.Add(new LinearDoubleKeyFrame(options.PeakOpacity, KeyTime.FromTimeSpan(hold)));

            animation.KeyFrames.Add(new LinearDoubleKeyFrame(options.PeakOpacity * Knee, KeyTime.FromTimeSpan(knee)));
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(
                0.0,
                KeyTime.FromTimeSpan(hold + fade),
                new CubicEase { EasingMode = EasingMode.EaseOut }));

            BeginAnimation(OpacityProperty, animation);
        }

        protected override void OnRender(DrawingContext drawingContext)
            => drawingContext.DrawRectangle(_brush, null, new Rect(AdornedElement.RenderSize));
    }
}
