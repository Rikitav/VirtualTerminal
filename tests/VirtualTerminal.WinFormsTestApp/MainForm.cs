using VirtualTerminal.Cursors;
using VirtualTerminal.Session;
using VirtualTerminal.WinFormsTestApp.Effects;

namespace VirtualTerminal.WinFormsTestApp;

public partial class MainForm : Form
{
    public MainForm()
    {
        InitializeComponent();
        terminalControl1.Session = new CommandLineSession("cmd.exe");
        terminalControl1.CursorRenderer = new AnimatedTerminalCursorRenderer()
        {
            FrameInterval = TimeSpan.MinValue
        };

        // Optional and entirely outside the control: the same effects the WPF demo uses.
        BellFlashbang.Attach(terminalControl1, new BellFlashbangOptions
        {
            SoundFilePath = Path.Combine(AppContext.BaseDirectory, "Effects", "Bellbang", "sfx", "lobotomy-sound-effect.wav"),
            FlashHold = TimeSpan.FromSeconds(0.5),
            FlashDuration = TimeSpan.FromSeconds(15),
        });
        PowerMode.Attach(terminalControl1);
    }
}
