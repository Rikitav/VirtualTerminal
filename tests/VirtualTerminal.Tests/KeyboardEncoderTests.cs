using VirtualTerminal.Input;

namespace VirtualTerminal.Tests;

public class KeyboardEncoderTests
{
    [Fact]
    public void Arrow_Up_ApplicationCursorOff_SendsEscBracketA()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.Up, TerminalModifier.None, modes);

        Assert.Equal("\x1b[A", seq);
    }

    [Fact]
    public void Arrow_Up_ApplicationCursorOn_SendsEscOA()
    {
        TerminalModes modes = new() { ApplicationCursorKeys = true };

        string? seq = KeyboardEncoder.Encode(TerminalKey.Up, TerminalModifier.None, modes);

        Assert.Equal("\x1bOA", seq);
    }

    [Fact]
    public void Arrow_WithShift_SendsModifiedSequence()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.Up, TerminalModifier.Shift, modes);

        Assert.Equal("\x1b[1;2A", seq);
    }

    [Fact]
    public void BracketedPaste_WrapsText()
    {
        string wrapped = KeyboardEncoder.WrapBracketedPaste("hello", bracketedPaste: true);

        Assert.Equal("\x1b[200~hello\x1b[201~", wrapped);
    }

    [Fact]
    public void BracketedPaste_Disabled_ReturnsPlainText()
    {
        string wrapped = KeyboardEncoder.WrapBracketedPaste("hello", bracketedPaste: false);

        Assert.Equal("hello", wrapped);
    }

    [Fact]
    public void ControlLetter_C_SendsEtx()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.None, TerminalModifier.Control, modes,
            TerminalKeyEventType.Press, 'c');

        Assert.Equal("\x03", seq);
    }

    [Fact]
    public void ControlLetter_Uppercase_SendsSoh()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.None, TerminalModifier.Control, modes,
            TerminalKeyEventType.Press, 'A');

        Assert.Equal("\x01", seq);
    }

    [Fact]
    public void ControlBracket_SendsEscape()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.None, TerminalModifier.Control, modes,
            TerminalKeyEventType.Press, '[');

        Assert.Equal("\x1b", seq);
    }

    [Fact]
    public void Letter_WithoutControlModifier_IsLeftToTextInput()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.None, TerminalModifier.None, modes,
            TerminalKeyEventType.Press, 'c');

        Assert.Null(seq);
    }

    [Fact]
    public void ControlLetter_Release_IsIgnored()
    {
        TerminalModes modes = new();

        string? seq = KeyboardEncoder.Encode(TerminalKey.None, TerminalModifier.Control, modes,
            TerminalKeyEventType.Release, 'c');

        Assert.Null(seq);
    }

    [Fact]
    public void ControlLetter_KittyDisambiguate_SendsUnicodeEscape()
    {
        TerminalModes modes = new() { KittyKeyboardFlags = KittyKeyboardFlags.DisambiguateEscapeCodes };

        string? seq = KeyboardEncoder.Encode(TerminalKey.None, TerminalModifier.Control, modes,
            TerminalKeyEventType.Press, 'c');

        Assert.Equal("\x1b[99;5u", seq);
    }

    [Theory]
    [InlineData('a', "\x01")]
    [InlineData('z', "\x1a")]
    [InlineData('@', "\0")]
    [InlineData(' ', "\0")]
    [InlineData('?', "\x7f")]
    [InlineData('1', null)]
    public void EncodeControlChar_MapsPrintableKeys(char key, string? expected)
    {
        Assert.Equal(expected, KeyboardEncoder.EncodeControlChar(key));
    }
}
