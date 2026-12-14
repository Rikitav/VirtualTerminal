using VirtualTerminal.Cursors;
using VirtualTerminal.Session;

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
    }
}
