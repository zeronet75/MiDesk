using System.Net.Sockets;
using System.Windows.Media.Imaging;

namespace MiDesk.Services;

public sealed class RemoteGuest : IAsyncDisposable
{
    private Stream? _stream;
    private readonly SemaphoreSlim _send = new(1, 1);
    private CancellationTokenSource? _cts;
    private int _closed;
    /// <summary>True si el host cerró la sesión voluntariamente (mensaje «bye»).</summary>
    public bool RemoteSaidBye { get; private set; }

    public Permissions Permissions { get; private set; } = new();
    public string HostName { get; private set; } = "";
    public string HostId { get; private set; } = "";
    public List<MonitorDto> Monitors { get; } = new();

    public event Action<BitmapImage, FrameInfo>? FrameReceived;
    public event Action<byte[], FrameInfo>? FrameData;
    public event Action<string>? ChatReceived;
    public event Action<string>? ClipboardReceived;
    public event Action? Disconnected;
    public event Action? MonitorsReceived;
    public event Action<string>? TunnelOpened;
    public event Action<string, string>? TunnelError;
    public event Action<string, byte[]>? TunnelData;
    public event Action<string>? TunnelClosed;
    public event Action<WgReplyMsg>? WgReplied;
    public event Action<string>? ReverseTunnelConnectionReceived;
    public event Action<string, string>? ReverseTunnelError;
    public event Action<string>? ShellOutput;
    public event Action<AudioFormatMsg>? AudioFormatReceived;
    public event Action<AudioPacket, byte[]>? AudioBlockReceived;
    public event Action<SystemActionResult>? SystemActionResultReceived;
    public event Action<string>? FileReceived;

    public static async Task<RemoteGuest> ConnectDirectAsync(string host, int port, string fingerprint,
        Func<Task<string?>> passwordProvider, Func<Task<string?>>? twoFactorProvider, CancellationToken ct,
        Action? onChallenge = null)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, ct);
        var guest = new RemoteGuest();
        try
        {
            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
            var ssl = await SecureTransport.ClientAsync(tcp.GetStream(), fingerprint, tlsCts.Token);
            await guest.AttachAsync(ssl, passwordProvider, twoFactorProvider, ct, onChallenge);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        guest._tcp = tcp;
        return guest;
    }

    public static async Task<RemoteGuest> ConnectStreamAsync(Stream stream, string fingerprint,
        Func<Task<string?>> passwordProvider, Func<Task<string?>>? twoFactorProvider, CancellationToken ct)
    {
        var guest = new RemoteGuest();
        using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
        var ssl = await SecureTransport.ClientAsync(stream, fingerprint, tlsCts.Token);
        await guest.AttachAsync(ssl, passwordProvider, twoFactorProvider, ct);
        return guest;
    }

    private TcpClient? _tcp;
    private FileStream? _incoming;
    private string? _incomingPath;

    public async Task AttachAsync(Stream stream, Func<Task<string?>> passwordProvider,
        Func<Task<string?>>? twoFactorProvider, CancellationToken ct, Action? onChallenge = null)
    {
        _stream = stream;
        _cts = new CancellationTokenSource();

        Envelope challenge;
        using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            hs.CancelAfter(TimeSpan.FromSeconds(10));
            await Protocol.SendAsync(stream, "hello", new HelloInfo
            {
                Id = ConfigStore.Config.Id,
                Alias = ConfigStore.Config.Alias
            }, ct: hs.Token);
            challenge = await Protocol.ReceiveAsync(stream, hs.Token);
        }

        if (challenge.Type == "rejected")
        {
            var rejection = challenge.Get<RejectInfo>();
            throw new InvalidOperationException(rejection?.Reason is { Length: > 0 } reason
                ? reason
                : "Conexión rechazada");
        }
        if (challenge.Type != "challenge")
            throw new InvalidOperationException("Respuesta inesperada del host: " + challenge.Type);

        var ch = challenge.Get<ChallengeInfo>() ?? new ChallengeInfo();
        // El host ya ha respondido al saludo: es el equipo correcto. A partir de aquí
        // el invitado puede tardar en rellenar contraseña/2FA y el host en aceptar.
        onChallenge?.Invoke();
        var password = ch.NeedPassword ? await passwordProvider() : "";
        var hash = ch.NeedPassword ? IdentityService.Hash(password ?? "", ch.Salt) : "";
        var code = ch.NeedTwoFactor && twoFactorProvider is not null
            ? await twoFactorProvider()
            : "";

        Envelope response;
        using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            // El host muestra la solicitud y espera a que la persona la acepte.
            hs.CancelAfter(TimeSpan.FromSeconds(120));
            await Protocol.SendAsync(stream, "auth", new AuthInfo { Hash = hash, Code = code ?? "" },
                ct: hs.Token);
            response = await Protocol.ReceiveAsync(stream, hs.Token);
        }
        if (response.Type == "rejected")
        {
            var r = response.Get<RejectInfo>();
            throw new InvalidOperationException(r?.Reason is { Length: > 0 } reason ? reason : "Conexión rechazada");
        }
        if (response.Type != "accepted")
            throw new InvalidOperationException("Respuesta inesperada del host: " + response.Type);

        var acc = response.Get<AcceptedInfo>() ?? new AcceptedInfo();
        Permissions = acc.Permissions;
        HostName = acc.Name;
        HostId = acc.Id;

        _ = Task.Run(() => ReceiveLoopAsync(_cts.Token), _cts.Token);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _stream is not null)
            {
                var env = await Protocol.ReceiveAsync(_stream, ct);
                switch (env.Type)
                {
                    case "frame":
                        if (env.Binary is { Length: > 0 })
                        {
                            var img = ScreenCapturer.DecodeJpeg(env.Binary);
                            var info = env.Get<FrameInfo>() ?? new FrameInfo();
                            FrameReceived?.Invoke(img, info);
                            FrameData?.Invoke(env.Binary, info);
                        }
                        break;
                    case "monitors":
                        var list = env.Get<List<MonitorDto>>();
                        if (list is not null)
                        {
                            Monitors.Clear();
                            Monitors.AddRange(list);
                            MonitorsReceived?.Invoke();
                        }
                        break;
                    case "chat":
                        var chat = env.Get<ChatMsg>();
                        if (chat is not null) ChatReceived?.Invoke(chat.Text);
                        break;
                    case "clipboard":
                        var clip = env.Get<ChatMsg>();
                        if (clip is not null) ClipboardReceived?.Invoke(clip.Text);
                        break;
                    case "tunnel_ok":
                    {
                        var message = env.Get<TunnelIdMsg>();
                        if (message is not null) TunnelOpened?.Invoke(message.Id);
                        break;
                    }
                    case "tunnel_error":
                    {
                        var message = env.Get<TunnelErrorMsg>();
                        if (message is not null) TunnelError?.Invoke(message.Id, message.Message);
                        break;
                    }
                    case "tunnel_data":
                    {
                        var message = env.Get<TunnelDataMsg>();
                        if (message is not null && env.Binary is { Length: > 0 })
                            TunnelData?.Invoke(message.Id, env.Binary);
                        break;
                    }
                    case "tunnel_closed":
                    {
                        var message = env.Get<TunnelIdMsg>();
                        if (message is not null) TunnelClosed?.Invoke(message.Id);
                        break;
                    }
                    case "wg_reply":
                    {
                        var message = env.Get<WgReplyMsg>();
                        if (message is not null) WgReplied?.Invoke(message);
                        break;
                    }
                    case "rtunnel_conn":
                    {
                        var message = env.Get<TunnelIdMsg>();
                        if (message is not null) ReverseTunnelConnectionReceived?.Invoke(message.Id);
                        break;
                    }
                    case "rtunnel_error":
                    {
                        var message = env.Get<ReverseTunnelErrorMsg>();
                        if (message is not null) ReverseTunnelError?.Invoke(message.Id, message.Message);
                        break;
                    }
                    case "shell_output":
                    {
                        var message = env.Get<ShellOutputMsg>();
                        if (message is not null) ShellOutput?.Invoke(message.Text);
                        break;
                    }
                    case "audio_format":
                    {
                        var format = env.Get<AudioFormatMsg>();
                        if (format is not null) AudioFormatReceived?.Invoke(format);
                        break;
                    }
                    case "audio_block":
                    {
                        var packet = env.Get<AudioPacket>();
                        if (packet is not null && env.Binary is { Length: > 0 })
                            AudioBlockReceived?.Invoke(packet, env.Binary);
                        break;
                    }
                    case "system_result":
                    {
                        var result = env.Get<SystemActionResult>();
                        if (result is not null) SystemActionResultReceived?.Invoke(result);
                        break;
                    }
                    case "file_start":
                    {
                        var start = env.Get<FileStartDto>();
                        if (start is null) break;

                        var directory = string.IsNullOrWhiteSpace(ConfigStore.Config.DownloadDirectory)
                            ? Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                "Downloads", "MiDesk")
                            : ConfigStore.Config.DownloadDirectory;
                        Directory.CreateDirectory(directory);

                        _incoming?.Dispose();
                        _incomingPath = Path.Combine(directory, Path.GetFileName(start.Name));
                        _incoming = new FileStream(_incomingPath, FileMode.Create, FileAccess.Write, FileShare.None);
                        break;
                    }
                    case "file_chunk":
                    {
                        var chunk = env.Get<FileChunkDto>();
                        if (_incoming is not null && chunk is not null && env.Binary is { Length: > 0 })
                        {
                            _incoming.Position = chunk.Offset;
                            await _incoming.WriteAsync(env.Binary, ct);
                        }
                        break;
                    }
                    case "file_end":
                    {
                        if (_incoming is null) break;
                        var path = _incomingPath;
                        await _incoming.FlushAsync(ct);
                        _incoming.Dispose();
                        _incoming = null;
                        if (path is not null) FileReceived?.Invoke(path);
                        break;
                    }
                    case "bye":
                        RemoteSaidBye = true;
                        return;
                }
            }
        }
        catch (Exception ex) { Log.Write("Invitado: " + ex.Message); }
        finally { RaiseClosed(); }
    }

    private void RaiseClosed()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
            Disconnected?.Invoke();
    }

    private async Task SendAsync(string type, object? payload)
    {
        var s = _stream;
        if (s is null) return;
        await _send.WaitAsync();
        try { await Protocol.SendAsync(s, type, payload, ct: _cts?.Token ?? default); }
        catch (Exception ex) { Log.Write("Envío: " + ex.Message); }
        finally { _send.Release(); }
    }

    public Task SendMove(double x, double y) => SendAsync("input", new InputEvent { Kind = "move", X = x, Y = y });
    // El host mueve el cursor a (X, Y) antes de pulsar; si no se envían, salta a (0, 0).
    public Task SendButton(string button, bool down, double x, double y) =>
        SendAsync("input", new InputEvent { Kind = down ? "down" : "up", Button = button, X = x, Y = y });
    public Task SendWheel(int delta) => SendAsync("input", new InputEvent { Kind = "wheel", Delta = delta });
    public Task SendKey(int vk, bool down) => SendAsync("input", new InputEvent { Kind = "key", Vk = vk, Down = down });
    public Task SendChat(string text) => SendAsync("chat", new ChatMsg { Text = text });
    public Task SendClipboard(string text) => SendAsync("clipboard", new ChatMsg { Text = text });
    public Task SendPrivacy(bool enabled) => SendAsync("privacy", new PrivacyMsg { Enabled = enabled });

    public Task SendTunnelOpen(string id, string host, int port) =>
        SendAsync("tunnel_open", new TunnelOpenMsg { Id = id, Host = host, Port = port });

    public Task SendTunnelData(string id, byte[] data) =>
        SendRawAsync("tunnel_data", new TunnelDataMsg { Id = id }, data);

    public Task SendTunnelClose(string id) =>
        SendAsync("tunnel_close", new TunnelIdMsg { Id = id });

    public Task SendWgRequest(string publicKey, int port) =>
        SendAsync("wg_request", new WgRequestMsg { PublicKey = publicKey, Port = port });

    public Task SendReverseTunnelStart(string id, int listenPort) =>
        SendAsync("rtunnel_start", new ReverseTunnelStartMsg { Id = id, ListenPort = listenPort });

    public Task SendReverseTunnelStop(string id) =>
        SendAsync("rtunnel_stop", new TunnelIdMsg { Id = id });

    public Task SendShellStart(string shell) =>
        SendAsync("shell_start", new ShellMsg { Shell = shell });

    public Task SendShellInput(string text) =>
        SendAsync("shell_input", new ShellMsg { Text = text });

    public Task SendShellStop() => SendAsync("shell_stop", new ShellMsg());

    public Task SendAudioStart() => SendAsync("audio_start", new { });
    public Task SendAudioStop() => SendAsync("audio_stop", new { });
    public Task SendMicStart() => SendAsync("mic_start", new { });
    public Task SendMicStop() => SendAsync("mic_stop", new { });
    public Task SendMicBlock(AudioPacket packet, byte[] pcm) => SendRawAsync("mic_block", packet, pcm);
    public Task SendCursorVisible(bool visible) =>
        SendAsync("cursor_visible", new CursorVisibleMsg { Visible = visible });
    public Task SendSystemAction(string action) => SendAsync("system_action", new SystemActionMsg { Action = action });
    public Task SendWhiteboardStroke(WhiteboardStroke stroke) => SendAsync("wb_stroke", stroke);
    public Task SendWhiteboardClear() => SendAsync("wb_clear", new { });
    private async Task SendRawAsync(string type, object? payload, byte[]? binary)
    {
        var s = _stream;
        if (s is null) return;
        await _send.WaitAsync();
        try { await Protocol.SendAsync(s, type, payload, binary, _cts?.Token ?? default); }
        catch (Exception ex) { Log.Write("Envío: " + ex.Message); }
        finally { _send.Release(); }
    }

    public Task SendFileRequest(string path) => SendAsync("file_get", new FileRequestDto { Path = path });

    public async Task SendFile(string path, bool clipboard = false, bool print = false)
    {
        var info = new FileInfo(path);
        await SendRawAsync("file_start", new FileStartDto
        {
            Name = info.Name,
            Size = info.Length,
            Clipboard = clipboard,
            Print = print
        }, null);

        const int chunk = 4 * 1024 * 1024;
        var buffer = new byte[chunk];
        long offset = 0;
        await using var fs = File.OpenRead(path);
        int read;
        while ((read = await fs.ReadAsync(buffer)) > 0)
        {
            var slice = new byte[read];
            Buffer.BlockCopy(buffer, 0, slice, 0, read);
            await SendRawAsync("file_chunk", new FileChunkDto { Offset = offset }, slice);
            offset += read;
        }
        await SendRawAsync("file_end", new { }, null);
    }

    public Task SelectMonitor(int index) => SendAsync("select_monitor", new MonitorDto { Index = index });
    public Task SetQuality(int quality, int fps) => SendAsync("quality", new QualityInfo { JpegQuality = quality, Fps = fps });
    public Task Bye() => SendAsync("bye", new { });

    public async ValueTask DisposeAsync()
    {
        try { await Bye(); } catch { }
        try { _incoming?.Dispose(); } catch { }
        _incoming = null;
        _cts?.Cancel();
        _tcp?.Dispose();
        _stream?.Dispose();
        await Task.CompletedTask;
    }
}
