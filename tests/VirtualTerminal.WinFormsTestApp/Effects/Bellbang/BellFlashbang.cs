using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using VirtualTerminal;

namespace VirtualTerminal.WinFormsTestApp.Effects;

/// <summary>
/// Optional "BEL flashbang" for the WinForms <see cref="TerminalControl"/>: every BEL (0x07) paints
/// a white flash over the terminal through <see cref="TerminalControl.OverlayPaint"/> and plays a
/// WAV sting. Nothing in the control refers to this class - it is opt-in and can be detached at any
/// time.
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
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    private readonly SolidBrush _brush;

    private double _opacity;
    private bool _flashing;
    private bool _detached;

    private BellFlashbang(TerminalControl control, BellFlashbangOptions options)
    {
        _control = control;
        _options = options;
        _brush = new SolidBrush(options.FlashColor);
        _timer.Tick += OnTick;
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

        if (_control.InvokeRequired)
        {
            _control.BeginInvoke((Ring));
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

        if (_control.InvokeRequired)
        {
            _control.BeginInvoke((Flash));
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
        _control.OverlayPaint -= OnOverlayPaint;
        _timer.Stop();
        _timer.Dispose();
        _brush.Dispose();
        _control.Invalidate();
    }

    /// <inheritdoc />
    public void Dispose() => Detach();

    private void Hook()
    {
        _control.Bell += OnBell;
        _control.OverlayPaint += OnOverlayPaint;
    }

    private void OnBell(object? sender, EventArgs e) => Ring();

    private void StartFlash()
    {
        _clock.Restart();
        _flashing = true;
        _timer.Start();
        UpdateOpacity();
        _control.Invalidate();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_flashing)
        {
            _timer.Stop();
            return;
        }

        UpdateOpacity();
        _control.Invalidate();
    }

    private void UpdateOpacity()
    {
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

        _opacity = Math.Clamp(opacity, 0.0, 1.0);
    }

    private void OnOverlayPaint(object? sender, PaintEventArgs e)
    {
        if (_opacity <= 0.001)
            return;

        _brush.Color = Color.FromArgb((int)(_opacity * 255), _options.FlashColor);
        e.Graphics.FillRectangle(_brush, _control.ClientRectangle);
    }

    private void PlaySting()
    {
        if (!_options.SoundEnabled || string.IsNullOrEmpty(_options.SoundFilePath))
            return;

        WavSound.Play(_options.SoundFilePath);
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