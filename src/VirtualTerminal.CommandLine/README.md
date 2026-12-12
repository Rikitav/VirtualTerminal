## VirtualTerminal.CommandLine

**VirtualTerminal.CommandLine** is the local-shell addon for the core `VirtualTerminal` library. It provides two `TerminalSession` implementations:

- **`CommandLineSession`** — a Windows pseudoconsole (ConPTY) session: `cmd.exe`, PowerShell, or any console program.
- **`UnixPtySession`** — a session on the POSIX pseudo-terminal of the host, so a real shell runs on Linux/macOS.

Either one plugs straight into the `TerminalControl` of the WPF, Avalonia or WinForms packages.

---

## Getting started

### Reference the project

1. Add a project or package reference to `VirtualTerminal.CommandLine`; it already references `VirtualTerminal`.
2. It targets `net10.0`, so a `net10.0` or `net10.0-windows` app can reference it.

### Basic usage

```xml
<Window ...
        xmlns:vt="clr-namespace:VirtualTerminal;assembly=VirtualTerminal.WPF">
    <Grid>
        <vt:TerminalControl x:Name="Terminal" AllowDirectInput="True" />
    </Grid>
</Window>
```

```csharp
using VirtualTerminal;

public partial class MainWindow : Window
{
    private CommandLineSession? _session;

    public MainWindow()
    {
        InitializeComponent();

        _session = new CommandLineSession(); // defaults to cmd.exe
        Terminal.Session = _session;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _session?.Dispose();
    }
}
```

You now have an interactive command prompt embedded in your window. On a Unix host, start a PTY session instead:

```csharp
_session = new UnixPtySession();                          // the user's default shell
var bash = new UnixPtySession("/bin/bash", "/home/me");   // shell, working directory
```

---

## `CommandLineSession` (Windows ConPTY)

Namespace `VirtualTerminal`, in `CommandLineSession.cs`.

- Creates a pseudoconsole and spawns a child process attached to it.
- Reads the child's output on a background loop, converts it from the session encoding and feeds it to the local `TerminalDecoder`, notifying the UI through `BufferUpdated`.
- Forwards user input to the child process.

### Constructors

- **`CommandLineSession()`** — starts `C:\Windows\System32\cmd.exe`.
- **`CommandLineSession(string application)`** — starts `application` as the child process.
- **`CommandLineSession(ProcessCreationInfo process)`** — full control over command line, working directory and environment (`VirtualTerminal.Interop.ProcessCreationInfo`).

### Members

- **`override string Title`** — derived from the started executable.
- **`PseudoConsole PseudoConsole`** — the underlying pseudoconsole (child process plus pipes).
- **`override void Resize(ushort columns, ushort rows, bool pushScrollback = false)`** — resizes the local buffer geometry and tells ConPTY the new size.
- **`override void Write(ReadOnlySpan<byte> data)`** — writes input bytes to the child's stdin.

### Resize

ConPTY owns the reflow, so `Resize` resizes the local `TerminalScreenBuffer` *without* pushing rows into scrollback and calls `PseudoConsole.Resize(columns, rows)`; ConPTY then repaints the visible area itself. The engine deliberately does not clear the screen first, which would flash a blank frame.

### Disposal

`Dispose` cancels the read loop and disposes the `PseudoConsole`. Always dispose the session yourself — the control does not own it:

```csharp
_session?.Dispose();
```

---

## `UnixPtySession`

Namespace `VirtualTerminal`, in `UnixPtySession.cs`. Runs a shell on the host's pseudo-terminal, so the child sees a real TTY.

- **`UnixPtySession(string? shellPath = null, string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null)`** — `null` starts the user's default shell in the current directory; the dictionary adds environment variables to the child's.
- **`override void Write(ReadOnlySpan<byte> data)`** — writes input bytes to the PTY master.
- **`override string Title`** — reports the shell.

It is for Unix hosts; on Windows use `CommandLineSession`. Dispose it like any session.

---

## `PseudoConsole` and interop

`VirtualTerminal.Interop` holds the Windows plumbing:

- **`PseudoConsole`** — the ConPTY handle, child process, stdin writer and stdout reader, exposing `Reader`, `Writer` and `Resize`.
- **`PseudoConsoleFactory.Start(TerminalScreenBuffer buffer, ProcessCreationInfo processInfo)`** — creates the pipes, calls `CreatePseudoConsole` with the buffer dimensions, starts the child through `Win32ProcessFactory.Start` and returns the `PseudoConsole` wrapping it.

You only need these directly if you build a custom session around ConPTY.

---

## Starting a custom program

```csharp
var powershell = new CommandLineSession(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
var python = new CommandLineSession(@"C:\python314\python.exe");
var tool = new CommandLineSession(@"C:\path\to\mytool.exe");
Terminal.Session = tool;
```

All VT output from the program is rendered by the control.

---

## Tips and limitations

- **Host support**: ConPTY needs a modern Windows 10/11; `UnixPtySession` needs a Unix host.
- **Encoding**: UTF-8 for both sessions (`TerminalSession` fixes `InputEncoding` and `OutputEncoding` to UTF-8).
- **Resizing** applies immediately by default — the controls' `ResizeSettleDelay` and `ResizeRenderSuppression` are `TimeSpan.Zero`, so the session reflows once per size change. Raise them if you want a drag batched into fewer reflows. A minimum grid of 10×3 is enforced so shells do not reset at extremely small window sizes.
