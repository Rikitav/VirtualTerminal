## VirtualTerminal

**VirtualTerminal** is a UI-agnostic VT/ANSI terminal engine for .NET with **WPF**, **Avalonia** and **Windows Forms** controls.
It decodes terminal escape sequences into a cross-platform screen buffer and reaches a backend through one abstraction, `ITerminalSession`: a local ConPTY or Unix shell, an SSH connection, or your own session.

### Repository contents

| Project | Contents |
| --- | --- |
| `VirtualTerminal` | Core engine: `TerminalDecoder`, `TerminalScreenBuffer`, `TerminalSession`, `ITerminalSession`, terminal modes and options. |
| `VirtualTerminal.WPF` | `TerminalControl` for WPF (`System.Windows.Controls.Control`) plus the post-process shader plumbing. |
| `VirtualTerminal.Avalonia` | `TerminalControl` for Avalonia (`Avalonia.Controls.TemplatedControl`). |
| `VirtualTerminal.WinForms` | `TerminalControl` for Windows Forms (`System.Windows.Forms.Control`), GDI rendering. |
| `VirtualTerminal.CommandLine` | `CommandLineSession` (Windows ConPTY) and `UnixPtySession` (Unix PTY). |
| `VirtualTerminal.SecureShell` | `SecureShellSession`, an SSH.NET-backed remote shell. |
| `tests/VirtualTerminal.TestApp` | WPF demo: sessions, a multiplexer, and optional visual effects. |

Target frameworks: `net11.0` for the engine, the Avalonia control and `VirtualTerminal.CommandLine`; `net11.0-windows` for the WPF and WinForms controls and `VirtualTerminal.SecureShell`.

## Quick start

Reference `VirtualTerminal` (the other packages pull it in transitively), the control package for your UI stack, and a backend if you need one.

```xml
<!-- WPF -->
<Window ... xmlns:vt="clr-namespace:VirtualTerminal;assembly=VirtualTerminal.WPF">
    <vt:TerminalControl x:Name="Terminal"
                        AllowDirectInput="True"
                        Background="Black"
                        FontFamily="Cascadia Mono"
                        FontSize="14" />
</Window>
```

```xml
<!-- Avalonia: the session and the font use the CurrentSession / Terminal* names -->
<vt:TerminalControl x:Name="Terminal"
                    CurrentSession="{Binding Session}"
                    AllowDirectInput="True"
                    Background="Black"
                    TerminalFontFamily="Cascadia Mono"
                    TerminalFontSize="14" />
```

```csharp
_session = new CommandLineSession();   // defaults to cmd.exe
Terminal.Session = _session;          // WPF and WinForms
// Terminal.CurrentSession = _session; // Avalonia
```

Windows Forms builds its control in code:

```csharp
var terminal = new TerminalControl { Dock = DockStyle.Fill, Session = _session };
```

> **The control never owns the session.** Dispose it yourself when the window or tab closes.

## Sessions

`ITerminalSession` is the one interface a backend implements:

- `TerminalScreenBuffer Buffer { get; }`, `ITerminalDecoder Decoder { get; }`, `ITerminalTransport? Transport`
- `Encoding InputEncoding { get; }` and `Encoding OutputEncoding { get; }` (UTF-8)
- `string Title { get; }`, `int AvailableDataLength { get; }`
- `void Resize(ushort columns, ushort rows, bool pushScrollback = true)`
- `void Write(ReadOnlySpan<byte> data)`, `int Read(Span<byte> buffer)`, `byte[] ReadAll()`
- events `BufferUpdated`, `InputAvailable` and `Disconnected`
- `IDisposable` and `IAsyncDisposable`

`TerminalSession` in `VirtualTerminal.Session` is the base to derive from: it owns a decoder and a screen buffer, wires `BufferUpdated`, and a backend then only has to override `Write` and `Resize` and release itself in `Dispose`.

`TerminalDecoder.Write(ReadOnlySpan<byte>)` feeds the parser. `TerminalScreenBuffer` owns the primary and alternate grids, the scrollback ring, tab stops, the scroll region and dirty tracking — `Rows`, `Columns`, `GetRow(int)`, `GetScrollback()`, `ScrollbackCount`, `Resize(...)`, `SyncRoot`, `MarkRowClean(int)`.

`TerminalScreenBuffer.DirtyRowsChanged` is the repaint contract: it is raised when a clean row becomes dirty, so a control can repaint from that signal instead of polling.

## Controls

The controls render the active session's buffer with glyph-based text, encode keyboard and mouse input when `AllowDirectInput` is `true`, scroll the local scrollback with the wheel, and deliberately ignore `Ctrl`+wheel so the host can use it for zoom (the demo scales the font).

- **`Session`** (WPF, WinForms) / **`CurrentSession`** (Avalonia) — the active `ITerminalSession`.
- **`AllowDirectInput`** (default `true`) — send encoded keyboard input to the session.
- **`CursorVisible`** (default `true`) — master cursor switch; DECTCEM (`ESC[?25l/h`) is still honoured.
- **`CursorRenderer`** (default `DefaultTerminalCursorRenderer`) — pluggable cursor visual.
- **`ScrollbackLines`** (default `10000`) and **`LineHeight`** (default `1.0`).
- **`FontFamily`** / **`FontSize`** (WPF, and `Font` on WinForms) or **`TerminalFontFamily`** / **`TerminalFontSize`** (Avalonia).
- **`Clear()`** — sends `ESC[2J ESC[H`.
- WPF and Avalonia only: **`ResizeSettleDelay`** and **`ResizeRenderSuppression`**, both `TimeSpan.Zero` by default.
- WPF only: **`AutoScrolling`** (read-only, `true` while the view is pinned to the live bottom), the **`ScreenUpdated`** event and **`GetVisibleScreenText()`** for hosts that scan the visible screen.

A custom cursor derives from `TerminalCursorRenderer` (in `VirtualTerminal.Cursors`, shipped by the WPF and Avalonia packages) and overrides `MoveTo(Rect)` and `Render(DrawingContext)`. The control calls `MoveTo` whenever the cursor cell changes and `Render` on every pass, with `IsCursorVisible`, `CursorBlinkMode`, `Shape` (DECSCUSR) and `BackgroundColor` (OSC 12) taken from terminal state. Blinking and animation belong to the renderer; `Attach`/`Detach` is where it can start and stop its own clock.

### Built-in commands

WPF exposes static `RoutedUICommand`s and Avalonia static `TerminalCommand`s: `CopyCommand`, `PasteCommand`, `SelectAllCommand`, `ClearCommand` and `ScrollToBottomCommand`.

```xml
<vt:TerminalControl.ContextMenu>
    <ContextMenu>
        <MenuItem Command="{x:Static vt:TerminalControl.CopyCommand}"
                  CommandTarget="{Binding PlacementTarget, RelativeSource={RelativeSource AncestorType=ContextMenu}}" />
        <MenuItem Command="{x:Static vt:TerminalControl.PasteCommand}"
                  CommandTarget="{Binding PlacementTarget, RelativeSource={RelativeSource AncestorType=ContextMenu}}" />
    </ContextMenu>
</vt:TerminalControl.ContextMenu>
```

With no `ContextMenu` set, the right mouse button behaves the terminal way — copy when something is selected, paste otherwise. WinForms exposes the same operations as `Copy()` and `Paste()`.

### Keyboard

- Printable keys are sent as text. `Enter`, `Tab`, `Backspace`, `Esc`, the arrows, `Home`/`End`/`Insert`/`Delete`/`PageUp`/`PageDown` and `F1`–`F12` are encoded as VT sequences, honouring modifiers (`CSI 1;N…`), `DECCKM` and backspace-sends-`^H`.
- **`Ctrl`+key sends the C0 control code** — `Ctrl+C` is `0x03`, `Ctrl+A` is `0x01` — so interrupts and readline keys reach the running program. Under the Kitty keyboard protocol the same stroke is sent as `CSI <codepoint>;<mods>u`.
- **`Ctrl+Shift+C`** copies the selection and **`Ctrl+V`** pastes.
- **Left `Alt`** + character sends the xterm meta sequence `ESC <char>`; AltGr is left to text input.
- When the program enables mouse reporting (`DECSET 1000/1002/1003`), clicks, drags and the wheel are forwarded to it (SGR 1006 when requested); hold **Shift** to select text locally instead.

## Optional visual effects (WPF)

`VirtualTerminal.WPF` ships the post-process plumbing: `PostProcessEffect` as a base for pixel-shader effects, `PostProcess.Attach`/`Detach` to apply one to any element and keep its size uniform in sync, and `ShaderResource` to load the compiled shader from an application resource. Shader resources belong to the application, so effects can live outside the library; the demo app has worked examples (bloom, a CRT television, a Portal-style recolour, a BEL flashbang and a VS Code "power mode"). An effect that needs to know where the caret is — for a flash, a particle burst or a popup — can read `TerminalControl.CaretBounds` and `TerminalControl.CellSize`. Nothing in the control references these effects: they are opt-in attachments.

## Notes and limitations

- **Resizing** applies immediately by default: `ResizeSettleDelay` and `ResizeRenderSuppression` are `TimeSpan.Zero`, so the session reflows once per size change. Raise them (for example 80 ms settle, 100 ms suppression) when a backend emits a dirty intermediate reflow. A minimum grid of 10×3 is enforced.
- **ConPTY** owns its own reflow; the engine resizes the local geometry and lets ConPTY repaint the visible area.
- **Dispose sessions yourself** — the control does not own them. `Dispose()` on a control releases its renderer and timers, and the control must not be used afterwards.
- **Platforms**: the WPF and WinForms controls and the SSH addon are Windows-only; the engine, the Avalonia control and `UnixPtySession` are cross-platform.

## License

Apache License 2.0 — see [LICENSE.txt](LICENSE.txt).
