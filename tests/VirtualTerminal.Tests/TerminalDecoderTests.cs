using System.Text;
using VirtualTerminal.Model;
using VirtualTerminal.Vt;

namespace VirtualTerminal.Tests;

public class TerminalDecoderTests
{
    private static TerminalDecoder CreateDecoder(int columns = 80, int rows = 24)
    {
        TerminalScreenBuffer buffer = new(columns, rows);
        return new TerminalDecoder(buffer);
    }

    [Fact]
    public void Print_PlacesNormalCharacterAtCursor()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write("A"u8);

        Assert.Equal('A', decoder.Buffer.GetCell(0, 0).Character.Value);
        Assert.Equal(1, decoder.State.CursorX);
        Assert.False(decoder.Buffer.GetCell(0, 0).Style.Wide);
    }

    [Fact]
    public void Print_WideCharacter_MarksFirstCellWideAndSecondContinuation()
    {
        TerminalDecoder decoder = CreateDecoder();

        // U+4E00 (CJK ideograph) is wide.
        decoder.Write(Encoding.UTF8.GetBytes("\u4e00"));

        Assert.True(decoder.Buffer.GetCell(0, 0).Style.Wide);
        Assert.True(decoder.Buffer.GetCell(0, 1).Style.Continuation);
        Assert.Equal(2, decoder.State.CursorX);
    }

    [Fact]
    public void Csi_Cup_MovesCursor()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[5;10H"));

        Assert.Equal(9, decoder.State.CursorX);
        Assert.Equal(4, decoder.State.CursorY);
    }

    [Fact]
    public void Csi_EraseDisplay_ClearsScreen()
    {
        TerminalDecoder decoder = CreateDecoder();
        decoder.Write(Encoding.UTF8.GetBytes("hello\x1b[2J"));

        Span<TerminalCellInfo> row = decoder.Buffer.GetRow(0);
        foreach (ref readonly TerminalCellInfo cell in row)
            Assert.Equal(' ', cell.Character.Value);
    }

    [Fact]
    public void Sgr_Reset_ClearsAttributes()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[1;31mA\x1b[0mB"));

        Assert.True(decoder.Buffer.GetCell(0, 0).Style.Bold);
        Assert.False(decoder.Buffer.GetCell(0, 1).Style.Bold);
    }

    [Fact]
    public void Sgr_ForegroundTrueColor_AppliesColor()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[38;2;255;128;64mA"));

        CellRenderStyle style = decoder.Buffer.GetCell(0, 0).Style;
        Assert.Equal(255, style.Foreground.R);
        Assert.Equal(128, style.Foreground.G);
        Assert.Equal(64, style.Foreground.B);
    }

    [Fact]
    public void Decrqm_DecPrivateMode_ReportsSetAndReset()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? response = null;
        decoder.SendOutput = bytes => response = Encoding.UTF8.GetString(bytes);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?25h\x1b[?25$p"));
        Assert.Equal("\x1b[?25;1$y", response);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?25l\x1b[?25$p"));
        Assert.Equal("\x1b[?25;2$y", response);
    }

    [Fact]
    public void Decrqm_Defaults_ReportSetAndReset()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? response = null;
        decoder.SendOutput = bytes => response = Encoding.UTF8.GetString(bytes);

        // Cursor blink (?12) defaults on, origin mode (?6) defaults off.
        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?12$p"));
        Assert.Equal("\x1b[?12;1$y", response);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?6$p"));
        Assert.Equal("\x1b[?6;2$y", response);
    }

    [Fact]
    public void Decrqm_UnknownMode_ReportsNotRecognised()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? response = null;
        decoder.SendOutput = bytes => response = Encoding.UTF8.GetString(bytes);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?999$p"));

        Assert.Equal("\x1b[?999;0$y", response);
    }

    [Fact]
    public void Decrqm_AnsiMode_ReportsInsertMode()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? response = null;
        decoder.SendOutput = bytes => response = Encoding.UTF8.GetString(bytes);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[4h\x1b[4$p"));
        Assert.Equal("\x1b[4;1$y", response);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[4l\x1b[4$p"));
        Assert.Equal("\x1b[4;2$y", response);
    }

    [Fact]
    public void Decstr_RestoresTheVt100State_WithoutTouchingTheScreen()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("AB"));
        decoder.Write(Encoding.UTF8.GetBytes("\x1b[1;31m"));
        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?25l\x1b[?6h\x1b[?5h\x1b[?69h"));
        decoder.Write(Encoding.UTF8.GetBytes("\x1b[5;10r\x1b[10;10H"));
        decoder.Write(Encoding.UTF8.GetBytes("\x1b[!p"));

        Assert.True(decoder.State.Modes.CursorVisible);
        Assert.False(decoder.State.Modes.OriginMode);
        Assert.False(decoder.State.Modes.ReverseVideo);
        Assert.False(decoder.State.Modes.LeftRightMarginMode);
        Assert.True(decoder.State.Modes.AutoWrap);
        Assert.False(decoder.State.Attributes.Bold);

        Assert.Equal(0, decoder.State.CursorX);
        Assert.Equal(0, decoder.State.CursorY);
        Assert.Equal(0, decoder.Buffer.ScrollTop);
        Assert.Equal(decoder.Buffer.Rows - 1, decoder.Buffer.ScrollBottom);

        Assert.Equal('A', decoder.Buffer.GetCell(0, 0).Character.Value);
        Assert.Equal('B', decoder.Buffer.GetCell(0, 1).Character.Value);
    }

    [Fact]
    public void Decstr_LeavesTheXtermExtensionsAlone()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1002h\x1b[?2004h\x1b[!p"));

        Assert.Equal(MouseTrackingMode.ButtonEvent, decoder.State.Modes.MouseTracking);
        Assert.True(decoder.State.Modes.BracketedPaste);
    }

    [Fact]
    public void MouseTrackingModes_MapToTheirOwnMode()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?9h"));
        Assert.Equal(MouseTrackingMode.X10, decoder.State.Modes.MouseTracking);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1000h"));
        Assert.Equal(MouseTrackingMode.ButtonPressRelease, decoder.State.Modes.MouseTracking);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1002h"));
        Assert.Equal(MouseTrackingMode.ButtonEvent, decoder.State.Modes.MouseTracking);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1003h"));
        Assert.Equal(MouseTrackingMode.AnyEvent, decoder.State.Modes.MouseTracking);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1000l"));
        Assert.Equal(MouseTrackingMode.Off, decoder.State.Modes.MouseTracking);
    }

    [Fact]
    public void Decrqm_ReportsTheActiveMouseMode()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? response = null;
        decoder.SendOutput = bytes => response = Encoding.UTF8.GetString(bytes);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1000h\x1b[?1000$p"));
        Assert.Equal("\x1b[?1000;1$y", response);

        // Only the mode that was set reports as set.
        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1002$p"));
        Assert.Equal("\x1b[?1002;2$y", response);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1003h\x1b[?1000$p"));
        Assert.Equal("\x1b[?1000;2$y", response);

        decoder.Write(Encoding.UTF8.GetBytes("\x1b[?1003$p"));
        Assert.Equal("\x1b[?1003;1$y", response);
    }

    [Fact]
    public void Osc9_RaisesNotificationReceived()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? received = null;
        decoder.NotificationReceived += (_, message) => received = message;

        decoder.Write(Encoding.UTF8.GetBytes("\x1b]9;hello world\x07"));

        Assert.Equal("hello world", received);
    }

    [Fact]
    public void Osc52_WhenAllowed_RaisesClipboardRequested()
    {
        TerminalDecoder decoder = CreateDecoder();
        decoder.Options.AllowClipboard = true;
        ClipboardRequestEventArgs? received = null;
        decoder.ClipboardRequested += (_, e) => received = e;

        decoder.Write(Encoding.UTF8.GetBytes("\x1b]52;c;aGVsbG8=\x07"));

        Assert.NotNull(received);
        Assert.Equal("c", received.Selection);
        Assert.Equal("aGVsbG8=", received.Data);
    }

    [Fact]
    public void Osc52_WhenDisallowed_DoesNotRaise()
    {
        TerminalDecoder decoder = CreateDecoder();
        decoder.Options.AllowClipboard = false;
        ClipboardRequestEventArgs? received = null;
        decoder.ClipboardRequested += (_, e) => received = e;

        decoder.Write(Encoding.UTF8.GetBytes("\x1b]52;c;aGVsbG8=\x07"));

        Assert.Null(received);
    }

    [Fact]
    public void Osc133_RaisesShellIntegrationMark()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? received = null;
        decoder.ShellIntegrationMark += (_, args) => received = args;

        decoder.Write(Encoding.UTF8.GetBytes("\x1b]133;A\x07"));

        Assert.Equal("A", received);
    }

    [Fact]
    public void Osc1337_RaisesIterm2Annotation()
    {
        TerminalDecoder decoder = CreateDecoder();
        string? received = null;
        decoder.Iterm2Annotation += (_, args) => received = args;

        decoder.Write(Encoding.UTF8.GetBytes("\x1b]1337;SetMark\x07"));

        Assert.Equal("SetMark", received);
    }

    [Fact]
    public void CharsetDesignation_IsConsumedWithoutError()
    {
        TerminalDecoder decoder = CreateDecoder();

        decoder.Write(Encoding.UTF8.GetBytes("\x1b(Bhello"));

        Assert.Equal('h', decoder.Buffer.GetCell(0, 0).Character.Value);
    }
}
