## VirtualTerminal.SecureShell

**VirtualTerminal.SecureShell** is the SSH addon for the core `VirtualTerminal` library. `SecureShellSession` drives a remote shell through [`SSH.NET`](https://github.com/sshnet/SSH.NET) and plugs into the `TerminalControl` of the WPF, Avalonia or WinForms packages (the addon targets `net11.0-windows`).

---

## Getting started

### Reference the project

Add a project or package reference to `VirtualTerminal.SecureShell`. It already brings in `VirtualTerminal` and SSH.NET, so you do not add the latter yourself:

```xml
<PackageReference Include="SSH.NET" Version="2026.0.1" />
```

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
using System.Windows;
using VirtualTerminal;

public partial class MainWindow : Window
{
    private SecureShellSession? _session;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _session = new SecureShellSession("my-server.example.com", "user", "password");
        Terminal.Session = _session;

        if (!await _session.TryConnectAsync())
            MessageBox.Show("Failed to connect the SSH session.");
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _session?.Dispose();
    }
}
```

> **Never hardcode credentials** in a real application — read them from secure storage or prompt for them.

---

## `SecureShellSession` API

Namespace `VirtualTerminal`, in `SecureShellSession.cs`.

- Manages an `ISshClient` (`SshClient` in practice).
- Opens the interactive shell stream with terminal type `"xterm"` (initial size 80×24).
- Forwards user input into the shell and incoming shell output into the local `TerminalDecoder`.

### Properties

- **`ISshClient? Client`** — the underlying client.
- **`ShellStream? ShellStream`** — the interactive shell stream once connected.
- **`bool IsConnected`** — whether the client is connected.
- **`bool AutoFlush { get; set; } = true`** — flush the shell stream after each write.

### Constructors

None of them take an `Encoding`; input and output are UTF-8, fixed by `TerminalSession`.

- **`SecureShellSession(ISshClient client)`** — wraps an existing client; the session does **not** own or dispose it.
- **`SecureShellSession(ConnectionInfo connectionInfo)`** — creates and owns a new `SshClient`.
- **`SecureShellSession(string host, int port, string username, string password)`**
- **`SecureShellSession(string host, string username, string password)`**
- **`SecureShellSession(string host, int port, string username, params IPrivateKeySource[] keyFiles)`**
- **`SecureShellSession(string host, string username, params IPrivateKeySource[] keyFiles)`**

All of them except the first own the client they create.

### Connecting

- **`virtual Task ConnectAsync(CancellationToken cancellationToken = default)`** — connects the client and creates the interactive shell stream.
- **`Task<bool> TryConnectAsync(CancellationToken cancellationToken = default)`** — the same, returning `false` instead of throwing.
- **`virtual Task ReconnectAsync(CancellationToken cancellationToken = default)`** — retries up to 3 times with a 2 s delay; authentication failures fail fast instead of retrying.
- **`Task<bool> TryReconnectAsync(CancellationToken cancellationToken = default)`** — the non-throwing variant of `ReconnectAsync`.
- **`virtual Task DisconnectAsync(CancellationToken cancellationToken = default)`** — disconnects the client and disposes the shell stream.

### Input and output

- **`override void Write(ReadOnlySpan<byte> data)`** — writes input bytes to the shell stream, then flushes when `AutoFlush` is set.
- **`ValueTask WriteInputAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)`** and **`Task WriteInputAsync(byte[] data, CancellationToken cancellationToken = default)`** — asynchronous variants.
- **`virtual void Flush()`** and **`virtual Task FlushAsync(CancellationToken cancellationToken = default)`** — explicit flushes.
- Incoming data is decoded on `DataReceived`, which writes into the local `TerminalDecoder` and raises `BufferUpdated`.

Calling any of these while the session is not connected throws `ClientUninitializedException`.

### Resize

- **`override void Resize(ushort columns, ushort rows, bool pushScrollback = true)`** — resizes the local `TerminalScreenBuffer` and tells the remote side through `ShellStream.ChangeWindowSize`, so full-screen remote programs reflow at the new size.

### Disposal

`Dispose` disconnects (waiting up to 5 s) and disposes the client **it owns**; a client you passed in is left alone. Always dispose sessions you create:

```csharp
_session?.Dispose();
```

---

## Example: key-based authentication

```csharp
using Renci.SshNet;
using VirtualTerminal;

var keyFile = new PrivateKeyFile(@"C:\Users\me\.ssh\id_rsa");

var session = new SecureShellSession(
    host: "my-server.example.com",
    username: "me",
    keyFiles: keyFile);

Terminal.Session = session;
await session.ConnectAsync();
```

The resulting shell behaves like an xterm-compatible remote terminal inside your app.

---

## Handling failures without exceptions

```csharp
if (!await session.TryConnectAsync())
{
    // show a message, offer a retry, ...
}
```

```csharp
if (!await session.TryReconnectAsync())
{
    // give up and close the tab
}
```

---

## Notes and limitations

- **Channels**: only an interactive shell over `ShellStream` — no SFTP or exec channels.
- **Encoding**: UTF-8, fixed by `TerminalSession`.
- **Remote terminal type**: the stream is created as `"xterm"`, which is what most systems expect for full interactivity.
- **Resize**: forwarded to the remote shell as a window-change, so remote TUIs reflow with the control.
