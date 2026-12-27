using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiuniumAgent.ToolHost;

namespace LiuniumAgent.Gateway;

public sealed record PtySessionInfoDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("session_id")] string? SessionId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("cwd")] string Cwd,
    [property: JsonPropertyName("cols")] int Cols,
    [property: JsonPropertyName("rows")] int Rows,
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("alive")] bool Alive,
    [property: JsonPropertyName("exit_code")] int? ExitCode,
    [property: JsonPropertyName("foreground_process")] string? ForegroundProcess);

public sealed record CreatePtyRequestDto(
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    [property: JsonPropertyName("cwd")] string? Cwd = null,
    [property: JsonPropertyName("cols")] int? Cols = null,
    [property: JsonPropertyName("rows")] int? Rows = null,
    [property: JsonPropertyName("shell")] string? Shell = null);

public sealed record ResizePtyRequestDto(
    [property: JsonPropertyName("cols")] int Cols,
    [property: JsonPropertyName("rows")] int Rows);

/// <summary>
/// Manages real interactive OS PTY sessions (backed by POSIX openpty/fork via stdlib python3 bridge on Unix).
/// Strictly strips TINADEC_HOST_CONTROL_TOKEN and LIUNIUM_MAGPIE_API_KEY from child shells.
/// Keeps a bounded 64 KiB scrollback ring buffer per PTY for instant reconnect replay.
/// </summary>
public sealed class PtyManager : IAsyncDisposable
{
    private const byte FrameData = 0x01;
    private const byte FrameResize = 0x02;
    private const byte FrameKill = 0x03;
    private const byte FrameExit = 0x04;

    private readonly PathGuard _guard;
    private readonly ConcurrentDictionary<string, PtySessionHandle> _sessions = new(StringComparer.Ordinal);

    // Compact binary-framed POSIX PTY bridge:
    //   Frame format: [1-byte type][4-byte big-endian length][payload bytes]
    //   0x01 = raw PTY I/O, 0x02 = resize JSON {"cols":C,"rows":R}, 0x03 = terminate, 0x04 = child exit code.
    private const string UnixPtyBridgeScript = """
        import errno, fcntl, json, os, pty, select, signal, struct, sys, termios

        def read_exact(fd, n):
            buf = bytearray()
            while len(buf) < n:
                chunk = os.read(fd, n - len(buf))
                if not chunk:
                    return None
                buf.extend(chunk)
            return bytes(buf)

        def write_frame(fd, ftype, payload):
            header = struct.pack(">BI", ftype, len(payload))
            data = header + payload
            view = memoryview(data)
            written = 0
            while written < len(data):
                try:
                    n = os.write(fd, view[written:])
                    if n <= 0:
                        break
                    written += n
                except OSError as e:
                    if e.errno in (errno.EAGAIN, errno.EWOULDBLOCK):
                        select.select([], [fd], [], 0.05)
                        continue
                    break

        def set_winsize(fd, rows, cols):
            fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", max(1, rows), max(1, cols), 0, 0))

        def main():
            shell = sys.argv[1]
            cwd = sys.argv[2]
            cols = int(sys.argv[3])
            rows = int(sys.argv[4])

            pid, master_fd = pty.fork()
            if pid == 0:
                try:
                    os.chdir(cwd)
                except Exception:
                    pass
                os.execvp(shell, [shell, "-i"])
                os._exit(127)

            set_winsize(master_fd, rows, cols)
            in_fd = sys.stdin.fileno()
            out_fd = sys.stdout.fileno()
            exit_code = None

            def terminate_group():
                try:
                    os.killpg(pid, signal.SIGHUP)
                except ProcessLookupError:
                    pass
                try:
                    os.kill(pid, signal.SIGTERM)
                except ProcessLookupError:
                    pass

            try:
                while True:
                    rlist, _, _ = select.select([master_fd, in_fd], [], [], 0.1)
                    if master_fd in rlist:
                        try:
                            data = os.read(master_fd, 4096)
                        except OSError as e:
                            if e.errno == errno.EIO:
                                data = b""
                            else:
                                raise
                        if not data:
                            break
                        write_frame(out_fd, 1, data)

                    if in_fd in rlist:
                        hdr = read_exact(in_fd, 5)
                        if hdr is None:
                            terminate_group()
                            break
                        ftype, length = struct.unpack(">BI", hdr)
                        payload = read_exact(in_fd, length) if length > 0 else b""
                        if payload is None:
                            terminate_group()
                            break
                        if ftype == 1:
                            view = memoryview(payload)
                            w = 0
                            while w < len(payload):
                                n = os.write(master_fd, view[w:])
                                if n <= 0:
                                    break
                                w += n
                        elif ftype == 2:
                            sz = json.loads(payload.decode("utf-8"))
                            set_winsize(master_fd, int(sz["rows"]), int(sz["cols"]))
                        elif ftype == 3:
                            terminate_group()
                            break

                    wpid, status = os.waitpid(pid, os.WNOHANG)
                    if wpid == pid:
                        exit_code = os.waitstatus_to_exitcode(status)
                        break

                if exit_code is None:
                    try:
                        _, status = os.waitpid(pid, 0)
                        exit_code = os.waitstatus_to_exitcode(status)
                    except ChildProcessError:
                        exit_code = 0
                write_frame(out_fd, 4, str(exit_code).encode("ascii"))
            finally:
                try:
                    os.close(master_fd)
                except OSError:
                    pass

        if __name__ == "__main__":
            main()
        """;

    public PtyManager(PathGuard guard)
    {
        _guard = guard;
    }

    public PtySessionInfoDto Create(CreatePtyRequestDto req)
    {
        // The bridge is a POSIX openpty/pty.fork script driven through python3. On Windows there is
        // neither python3 nor a pty module (ConPTY is not wired up), so spawning it either throws
        // Win32Exception ("cannot find the file") or silently produces an already-dead session.
        // Fail loudly and deterministically instead of returning an unusable terminal handle.
        if (OperatingSystem.IsWindows())
        {
            throw new NotSupportedException(
                "Interactive PTY sessions require a POSIX platform (Linux/macOS): the terminal bridge uses " +
                "openpty/pty.fork via python3. Windows ConPTY support is not implemented; use the run_command " +
                "or shell tool for non-interactive commands.");
        }

        var cwd = string.IsNullOrWhiteSpace(req.Cwd)
            ? _guard.WorkspaceRoot
            : _guard.ResolveReadPath(req.Cwd);
        if (!Directory.Exists(cwd))
            throw new DirectoryNotFoundException($"PTY working directory not found: '{req.Cwd}'.");

        var cols = Math.Clamp(req.Cols ?? 100, 20, 500);
        var rows = Math.Clamp(req.Rows ?? 24, 5, 200);
        var shell = ResolveShell(req.Shell);
        var id = $"pty-{Guid.NewGuid():N}"[..12];

        var psi = new ProcessStartInfo("python3")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = cwd
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(UnixPtyBridgeScript);
        psi.ArgumentList.Add(shell);
        psi.ArgumentList.Add(cwd);
        psi.ArgumentList.Add(cols.ToString());
        psi.ArgumentList.Add(rows.ToString());

        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLORTERM"] = "truecolor";
        // Security boundary: never expose host control credentials to user shell processes.
        psi.Environment.Remove("TINADEC_HOST_CONTROL_TOKEN");
        psi.Environment.Remove("LIUNIUM_MAGPIE_API_KEY");

        Process proc;
        try
        {
            proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start PTY bridge process.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Surfaces as an actionable message instead of a bare OS error when python3 is missing.
            throw new InvalidOperationException(
                $"Unable to start the PTY bridge: 'python3' could not be launched ({ex.Message}). " +
                "Install python3 or use the run_command/shell tool.", ex);
        }

        var handle = new PtySessionHandle(id, req.SessionId, Path.GetFileName(shell), cwd, cols, rows, proc);
        _sessions[id] = handle;
        return handle.ToDto();
    }

    public IReadOnlyList<PtySessionInfoDto> List(string? sessionId = null) =>
        _sessions.Values
            .Where(s => string.IsNullOrWhiteSpace(sessionId) || string.Equals(s.SessionId, sessionId, StringComparison.Ordinal))
            .Select(s => s.ToDto())
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

    public bool TryGet(string id, out PtySessionHandle handle) => _sessions.TryGetValue(id, out handle!);

    public async Task<bool> ResizeAsync(string id, int cols, int rows, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(id, out var handle)) return false;
        await handle.ResizeAsync(Math.Clamp(cols, 20, 500), Math.Clamp(rows, 5, 200), ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> CloseAsync(string id)
    {
        if (!_sessions.TryRemove(id, out var handle)) return false;
        await handle.DisposeAsync().ConfigureAwait(false);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _sessions.Keys.ToArray())
        {
            if (_sessions.TryRemove(id, out var handle))
                await handle.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string ResolveShell(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested) && File.Exists(requested))
            return requested;
        var envShell = Environment.GetEnvironmentVariable("SHELL");
        if (!string.IsNullOrWhiteSpace(envShell) && File.Exists(envShell))
            return envShell;
        return File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";
    }

    public sealed class PtySessionHandle : IAsyncDisposable
    {
        private const int MaxScrollbackBytes = 64 * 1024;

        private readonly Process _process;
        private readonly int _pid;
        private readonly Stream _inStream;
        private readonly Stream _outStream;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _readLoop;
        private readonly Task _stderrDrain;
        private readonly object _stateLock = new();
        private readonly List<byte> _scrollback = [];
        private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
        private int _cols;
        private int _rows;
        private int? _exitCode;
        private volatile bool _alive = true;
        private int _disposed;

        public string Id { get; }
        public string? SessionId { get; }
        public string Title { get; }
        public string Cwd { get; }

        public PtySessionHandle(string id, string? sessionId, string title, string cwd, int cols, int rows, Process process)
        {
            Id = id;
            SessionId = sessionId;
            Title = title;
            Cwd = cwd;
            _cols = cols;
            _rows = rows;
            _process = process;
            // Cached at construction: reading Process.Id after DisposeAsync throws
            // InvalidOperationException, which turned a concurrent GET /pty into a 500.
            _pid = process.Id;
            _inStream = process.StandardInput.BaseStream;
            _outStream = process.StandardOutput.BaseStream;
            _readLoop = Task.Run(ReadFramesAsync);
            _stderrDrain = Task.Run(DrainStderrAsync);
        }

        public PtySessionInfoDto ToDto()
        {
            lock (_stateLock)
            {
                return new PtySessionInfoDto(Id, SessionId, Title, Cwd, _cols, _rows, _pid, _alive, _exitCode, Title);
            }
        }

        public Task WriteInputAsync(ReadOnlyMemory<byte> data, CancellationToken ct) =>
            WriteFrameAsync(FrameData, data, ct);

        public async Task ResizeAsync(int cols, int rows, CancellationToken ct)
        {
            lock (_stateLock) { _cols = cols; _rows = rows; }
            var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { cols, rows }));
            await WriteFrameAsync(FrameResize, json, ct).ConfigureAwait(false);
        }

        public async Task AttachWebSocketAsync(WebSocket ws, CancellationToken ct)
        {
            var clientId = Guid.NewGuid();
            _clients[clientId] = ws;
            try
            {
                // Replay buffered scrollback immediately on attach.
                byte[] snapshot;
                int? exitCode;
                lock (_stateLock)
                {
                    snapshot = _scrollback.ToArray();
                    exitCode = _exitCode;
                }
                if (snapshot.Length > 0 && ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(snapshot, WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
                }
                if (exitCode.HasValue && ws.State == WebSocketState.Open)
                {
                    await SendExitJsonAsync(ws, exitCode.Value, ct).ConfigureAwait(false);
                }

                var buffer = new byte[8192];
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    if (result.MessageType == WebSocketMessageType.Binary)
                    {
                        await WriteInputAsync(buffer.AsMemory(0, result.Count), ct).ConfigureAwait(false);
                    }
                    else if (result.MessageType == WebSocketMessageType.Text)
                    {
                        var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                        if (!await TryHandleControlFrameAsync(text, ct).ConfigureAwait(false))
                        {
                            await WriteInputAsync(Encoding.UTF8.GetBytes(text), ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (WebSocketException) { }
            catch (OperationCanceledException) { }
            finally
            {
                _clients.TryRemove(clientId, out _);
                if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None).ConfigureAwait(false); }
                    catch { }
                }
            }
        }

        private async Task<bool> TryHandleControlFrameAsync(string text, CancellationToken ct)
        {
            if (!text.StartsWith('{')) return false;
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                if (!doc.RootElement.TryGetProperty("type", out var tEl) || tEl.ValueKind != JsonValueKind.String)
                    return false;
                var type = tEl.GetString();
                if (type == "resize"
                    && doc.RootElement.TryGetProperty("cols", out var cEl)
                    && doc.RootElement.TryGetProperty("rows", out var rEl))
                {
                    await ResizeAsync(cEl.GetInt32(), rEl.GetInt32(), ct).ConfigureAwait(false);
                    return true;
                }
                if (type == "input"
                    && doc.RootElement.TryGetProperty("data", out var dEl)
                    && dEl.ValueKind == JsonValueKind.String)
                {
                    await WriteInputAsync(Encoding.UTF8.GetBytes(dEl.GetString()!), ct).ConfigureAwait(false);
                    return true;
                }
                return false;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private async Task WriteFrameAsync(byte type, ReadOnlyMemory<byte> payload, CancellationToken ct)
        {
            if (!_alive) return;
            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_alive) return;
                var header = new byte[5];
                header[0] = type;
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1, 4), payload.Length);
                await _inStream.WriteAsync(header, ct).ConfigureAwait(false);
                if (payload.Length > 0)
                    await _inStream.WriteAsync(payload, ct).ConfigureAwait(false);
                await _inStream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task ReadFramesAsync()
        {
            var header = new byte[5];
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(_outStream, header, _cts.Token).ConfigureAwait(false))
                        break;
                    var ftype = header[0];
                    var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1, 4));
                    if (length < 0 || length > 16 * 1024 * 1024)
                        break;

                    var payload = length > 0 ? new byte[length] : [];
                    if (length > 0 && !await ReadExactAsync(_outStream, payload, _cts.Token).ConfigureAwait(false))
                        break;

                    if (ftype == FrameData)
                    {
                        lock (_stateLock)
                        {
                            _scrollback.AddRange(payload);
                            if (_scrollback.Count > MaxScrollbackBytes)
                                _scrollback.RemoveRange(0, _scrollback.Count - MaxScrollbackBytes);
                        }
                        await BroadcastBinaryAsync(payload).ConfigureAwait(false);
                    }
                    else if (ftype == FrameExit)
                    {
                        var code = int.TryParse(Encoding.ASCII.GetString(payload), out var c) ? c : 0;
                        lock (_stateLock) { _exitCode = code; _alive = false; }
                        await BroadcastExitAsync(code).ConfigureAwait(false);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally
            {
                lock (_stateLock) { _alive = false; _exitCode ??= 0; }
            }
        }

        private async Task DrainStderrAsync()
        {
            try
            {
                while (await _process.StandardError.ReadLineAsync(_cts.Token).ConfigureAwait(false) is not null) { }
            }
            catch { }
        }

        private async Task BroadcastBinaryAsync(byte[] payload)
        {
            foreach (var (cid, ws) in _clients)
            {
                if (ws.State != WebSocketState.Open) { _clients.TryRemove(cid, out _); continue; }
                try { await ws.SendAsync(payload, WebSocketMessageType.Binary, true, _cts.Token).ConfigureAwait(false); }
                catch { _clients.TryRemove(cid, out _); }
            }
        }

        private async Task BroadcastExitAsync(int code)
        {
            foreach (var (cid, ws) in _clients)
            {
                if (ws.State != WebSocketState.Open) continue;
                try { await SendExitJsonAsync(ws, code, CancellationToken.None).ConfigureAwait(false); }
                catch { _clients.TryRemove(cid, out _); }
            }
        }

        private static Task SendExitJsonAsync(WebSocket ws, int code, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "exit", code }));
            return ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }

        private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { await WriteFrameAsync(FrameKill, ReadOnlyMemory<byte>.Empty, CancellationToken.None).ConfigureAwait(false); }
            catch { }
            _alive = false;
            await _cts.CancelAsync().ConfigureAwait(false);

            foreach (var ws in _clients.Values)
            {
                try { ws.Abort(); } catch { }
            }
            _clients.Clear();

            try
            {
                if (!_process.HasExited)
                {
                    using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await _process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
                    catch
                    {
                        try { _process.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            catch { }

            try { await _readLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
            try { await _stderrDrain.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
            _process.Dispose();
            _cts.Dispose();
            _writeLock.Dispose();
        }
    }
}
