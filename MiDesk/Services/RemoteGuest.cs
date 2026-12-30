// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net.Sockets;

namespace MiDesk.Services;

public sealed class FileProgressInfo
{
    public string Name { get; set; } = "";
    public bool Incoming { get; set; }
    public long Transferred { get; set; }
    public long Total { get; set; }
    public bool Done { get; set; }
    public bool Cancelled { get; set; }
}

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
    /// <summary>True si el host envió el fondo de su escritorio (sustituye a la captura de la sesión).</summary>
    public bool WallpaperReceived { get; private set; }
    public List<MonitorDto> Monitors { get; } = new();

    public event Action<byte[], FrameInfo>? FrameData;
    /// <summary>Fondo de escritorio del host (JPEG reducido) para la miniatura de la sesión.</summary>
    public event Action<byte[]>? WallpaperData;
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
    public event Action<FileProgressInfo>? FileProgress;

    /// <summary>Tipo de ruta usada por la sesión: LAN, P2P UDP, P2P TCP o Relay.</summary>
    public string Route { get; set; } = "";

    public static async Task<RemoteGuest> ConnectDirectAsync(string host, int port, string fingerprint,
        Func<Task<string?>> passwordProvider, Func<Task<string?>>? twoFactorProvider, CancellationToken ct,
        Action? onChallenge = null)
    {
        var tcp = new TcpClient();
        Stream? ssl = null;
        var guest = new RemoteGuest();
        try
        {
            await tcp.ConnectAsync(host, port, ct);
            // Keepalive TCP en el socket real (antes de envolverlo en TLS).
            NetUtil.EnableKeepAlive(tcp.GetStream());
            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
            var sslStream = await SecureTransport.ClientAsync(tcp.GetStream(), fingerprint, tlsCts.Token);
            ssl = sslStream;
            await guest.AttachAsync(sslStream, passwordProvider, twoFactorProvider, ct, onChallenge);
        }
        catch
        {
            try { ssl?.Dispose(); } catch { }
            tcp.Dispose();
            throw;
        }
        guest._tcp = tcp;
        return guest;
    }

    public static async Task<RemoteGuest> ConnectStreamAsync(Stream stream, string fingerprint,
        Func<Task<string?>> passwordProvider, Func<Task<string?>>? twoFactorProvider, CancellationToken ct,
        Action? onChallenge = null)
    {
        var guest = new RemoteGuest();
        Stream? ssl = null;
        try
        {
            // Keepalive TCP en el flujo crudo (el SslStream que se pasa a AttachAsync no es NetworkStream).
            NetUtil.EnableKeepAlive(stream);
            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
            var sslStream = await SecureTransport.ClientAsync(stream, fingerprint, tlsCts.Token);
            ssl = sslStream;
            await guest.AttachAsync(sslStream, passwordProvider, twoFactorProvider, ct, onChallenge);
            return guest;
        }
        catch
        {
            try { ssl?.Dispose(); } catch { }
            try { await stream.DisposeAsync(); } catch { }
            throw;
        }
    }

    private TcpClient? _tcp;
    private IncomingFileTransfer? _incoming;
    private string? _incomingPath;
    private string _incomingName = "";
    private long _incomingTotal;
    private long _incomingTransferred;
    private readonly SemaphoreSlim _fileGate = new(1, 1);
    private CancellationTokenSource? _activeFileCts;
    private Task? _receiveTask;
    private readonly object _decisionGate = new();
    private TaskCompletionSource<long>? _fileStartDecision;
    private volatile bool _hostRejectedFile;
    private const int MaxFileChunkBytes = 4 * 1024 * 1024;
    private const long MaxIncomingFileBytes = 8L * 1024 * 1024 * 1024;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);
    // El host puede tardar en decidir el reinicio de una transferencia (disco lento, parte
    // grande): con un plazo corto el invitado empezaría en 0 y el host rechazaría los trozos.
    private static readonly TimeSpan FileStartDecisionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Cancela la transferencia de archivo saliente en curso.</summary>
    public void CancelFileTransfer()
    {
        try { _activeFileCts?.Cancel(); } catch { }
    }

    public async Task AttachAsync(Stream stream, Func<Task<string?>> passwordProvider,
        Func<Task<string?>>? twoFactorProvider, CancellationToken ct, Action? onChallenge = null)
    {
        // Si el host desaparece, el keepalive TCP cierra la conexión en vez de colgarla.
        NetUtil.EnableKeepAlive(stream);
        _stream = stream;
        _cts = new CancellationTokenSource();

        try
        {
            Envelope challenge;
            using (var hs = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                hs.CancelAfter(TimeSpan.FromSeconds(10));
                await Protocol.SendAsync(stream, "hello", new HelloInfo
                {
                    Id = ConfigStore.Config.Id,
                    Alias = ConfigStore.Config.Alias
                }, ct: hs.Token);
                challenge = await Protocol.ReceiveAsync(stream, maxJson: 16 * 1024, maxBinary: 0,
                    ct: hs.Token);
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
                response = await Protocol.ReceiveAsync(stream, maxJson: 32 * 1024, maxBinary: 0,
                    ct: hs.Token);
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

            _receiveTask = Task.Run(() => ReceiveLoopAsync(_cts.Token), _cts.Token);
        }
        catch
        {
            try { _cts.Cancel(); } catch { }
            try { _cts.Dispose(); } catch { }
            _cts = null;
            _stream = null;
            try { await stream.DisposeAsync(); } catch { }
            throw;
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _stream is not null)
            {
                var env = await Protocol.ReceiveAsync(_stream, ct: ct);
                switch (env.Type)
                {
                    case "frame":
                        if (env.Binary is { Length: > 0 })
                        {
                            var info = env.Get<FrameInfo>() ?? new FrameInfo();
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
                    case "wallpaper":
                        if (env.Binary is { Length: > 0 })
                        {
                            WallpaperReceived = true;
                            WallpaperData?.Invoke(env.Binary);
                        }
                        break;
                    case "chat":
                        var chat = env.Get<ChatMsg>();
                        if (chat is not null) ChatReceived?.Invoke(chat.Text ?? "");
                        break;
                    case "clipboard":
                        var clip = env.Get<ChatMsg>();
                        if (clip is not null) ClipboardReceived?.Invoke(clip.Text ?? "");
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

                        DiscardIncoming();
                        try
                        {
                            if (start.Size < 0) throw new InvalidDataException("tamaño de archivo no válido");
                            var directory = string.IsNullOrWhiteSpace(ConfigStore.Config.DownloadDirectory)
                                ? Path.Combine(
                                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                    "Downloads", "MiDesk")
                                : ConfigStore.Config.DownloadDirectory;
                            Directory.CreateDirectory(directory);
                            // Mismas cuotas que el host Windows: tamaño máximo y espacio libre.
                            if (start.Size > MaxIncomingFileBytes)
                                throw new InvalidDataException("el archivo supera el tamaño máximo (8 GB)");
                            long? free = null;
                            try
                            {
                                var root = Path.GetPathRoot(Path.GetFullPath(directory));
                                if (!string.IsNullOrEmpty(root)) free = new DriveInfo(root).AvailableFreeSpace;
                            }
                            catch { }
                            if (free is { } available && available < start.Size)
                                throw new InvalidDataException("no hay espacio libre suficiente");

                            var stream = IncomingFileTransfer.Begin(directory, start, out var offset);
                            _incoming = stream;
                            _incomingPath = stream.Path;
                            _incomingName = start.Name;
                            _incomingTotal = start.Size;
                            _incomingTransferred = offset;
                            FileProgress?.Invoke(new FileProgressInfo
                            {
                                Name = _incomingName, Incoming = true, Transferred = offset, Total = _incomingTotal
                            });
                            // Con parte previa se indica el desplazamiento; si no, se acepta.
                            if (offset > 0)
                                await SendRawAsync("file_resume", new FileChunkDto { Offset = offset }, null);
                            else
                                await SendRawAsync("file_ok", new { }, null);
                        }
                        catch (Exception ex)
                        {
                            Log.Write("Archivo entrante: " + ex.Message);
                            AbortIncomingProgress(_incomingName, _incomingTotal);
                            try { await SendRawAsync("file_cancel", new { }, null); } catch { }
                        }
                        break;
                    }
                    case "file_ok":
                    {
                        lock (_decisionGate)
                        {
                            _fileStartDecision?.TrySetResult(0);
                        }
                        break;
                    }
                    case "file_resume":
                    {
                        var resume = env.Get<FileChunkDto>();
                        lock (_decisionGate)
                        {
                            _fileStartDecision?.TrySetResult(Math.Max(0, resume?.Offset ?? 0));
                        }
                        break;
                    }
                    case "file_error":
                    {
                        var error = env.Get<RejectInfo>();
                        Log.Write("Archivo rechazado: " + (error?.Reason ?? "error"));
                        _hostRejectedFile = true;
                        var incoming = _incoming;
                        if (incoming is not null)
                        {
                            var name = _incomingName;
                            var total = _incomingTotal;
                            AbortIncomingProgress(name, total);
                        }
                        lock (_decisionGate) _fileStartDecision?.TrySetResult(-1);
                        try { _activeFileCts?.Cancel(); } catch { }
                        break;
                    }
                    case "file_chunk":
                    {
                        var chunk = env.Get<FileChunkDto>();
                        if (_incoming is not null && chunk is not null && env.Binary is { Length: > 0 })
                        {
                            var length = env.Binary.Length;
                            var total = _incomingTotal;
                            var invalid = chunk.Offset < 0 || length > MaxFileChunkBytes ||
                                          chunk.Offset != _incomingTransferred ||
                                          (total >= 0 && chunk.Offset > total - length);
                            if (invalid)
                            {
                                Log.Write("Archivo entrante: fragmento con desplazamiento o tamaño no válido.");
                                var name = _incomingName;
                                AbortIncomingProgress(name, total);
                                try { await SendRawAsync("file_cancel", new { }, null); } catch { }
                                break;
                            }
                            try
                            {
                                await _incoming.WriteAsync(env.Binary, chunk.Offset, ct);
                                _incomingTransferred = chunk.Offset + length;
                                FileProgress?.Invoke(new FileProgressInfo
                                {
                                    Name = _incomingName, Incoming = true,
                                    Transferred = _incomingTransferred, Total = _incomingTotal
                                });
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                Log.Write("Archivo entrante: " + ex.Message);
                                var name = _incomingName;
                                AbortIncomingProgress(name, total);
                                try { await SendRawAsync("file_cancel", new { }, null); } catch { }
                            }
                        }
                        break;
                    }
                    case "file_end":
                    {
                        var incoming = _incoming;
                        if (incoming is null) break;
                        var name = _incomingName;
                        var total = _incomingTotal;
                        if (_incomingTransferred != total)
                        {
                            Log.Write("Archivo entrante: tamaño incompleto.");
                            AbortIncomingProgress(name, total);
                            try { await SendRawAsync("file_cancel", new { }, null); } catch { }
                            break;
                        }
                        string path;
                        try
                        {
                            path = await incoming.CompleteAsync(ct);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            Log.Write("Archivo entrante: " + ex.Message);
                            AbortIncomingProgress(name, total);
                            try { await SendRawAsync("file_cancel", new { }, null); } catch { }
                            break;
                        }
                        _incoming = null;
                        _incomingPath = null;
                        _incomingName = "";
                        _incomingTotal = 0;
                        _incomingTransferred = 0;
                        FileProgress?.Invoke(new FileProgressInfo
                        {
                            Name = name, Incoming = true, Transferred = total, Total = total, Done = true
                        });
                        if (path is not null) FileReceived?.Invoke(path);
                        break;
                    }
                    case "file_cancel":
                    {
                        if (_incoming is not null)
                        {
                            var name = _incomingName;
                            var total = _incomingTotal;
                            AbortIncomingProgress(name, total);
                        }
                        else
                        {
                            _hostRejectedFile = true;
                            lock (_decisionGate) _fileStartDecision?.TrySetResult(-1);
                            try { _activeFileCts?.Cancel(); } catch { }
                        }
                        break;
                    }
                    case "bye":
                        RemoteSaidBye = true;
                        return;
                }
            }
        }
        catch (Exception ex) { Log.Write("Invitado: " + ex.Message); }
        finally
        {
            DiscardIncoming();
            RaiseClosed();
        }
    }

    private void DiscardIncoming()
    {
        var transfer = _incoming;
        _incoming = null;
        _incomingPath = null;
        _incomingName = "";
        _incomingTotal = 0;
        _incomingTransferred = 0;
        // Una parte incompleta se conserva para poder reanudar la descarga.
        transfer?.Abort(keepPartial: true);
    }

    private void AbortIncomingProgress(string? name, long total)
    {
        DiscardIncoming();
        FileProgress?.Invoke(new FileProgressInfo
        {
            Name = name ?? "", Incoming = true, Transferred = 0, Total = total, Cancelled = true
        });
    }

    private void RaiseClosed()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
            Disconnected?.Invoke();
    }

    private Task SendAsync(string type, object? payload) =>
        SendCoreAsync(type, payload, null, throwOnError: false, CancellationToken.None);

    private async Task SendCoreAsync(string type, object? payload, byte[]? binary,
        bool throwOnError, CancellationToken ct)
    {
        var s = _stream;
        if (s is null)
        {
            if (throwOnError) throw new IOException("Sin conexión con el equipo remoto.");
            return;
        }
        var sessionToken = _cts?.Token ?? CancellationToken.None;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, ct);
        linked.CancelAfter(SendTimeout);
        var token = linked.Token;
        var acquired = false;
        Task? sendTask = null;
        try
        {
            await _send.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            sendTask = Protocol.SendAsync(s, type, payload, binary, token);
            await AwaitSendAsync(sendTask, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!throwOnError)
        {
            Log.Write("Envío: cancelado o sin respuesta.");
        }
        catch (Exception ex) when (!throwOnError)
        {
            Log.Write("Envío: " + ex.Message);
        }
        finally
        {
            if (acquired)
            {
                // No se libera el turno de envío hasta que la escritura haya terminado,
                // aunque sea con error: dos escrituras a la vez corrompen la trama.
                if (sendTask is not null)
                {
                    try { await sendTask.ConfigureAwait(false); } catch { }
                }
                try { _send.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task SendFileCancelAsync()
    {
        var s = _stream;
        if (s is null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            _cts?.Token ?? CancellationToken.None, timeout.Token);
        var token = linked.Token;
        var acquired = false;
        try
        {
            await _send.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            await AwaitSendAsync(Protocol.SendAsync(s, "file_cancel", new { }, ct: token), token)
                .ConfigureAwait(false);
        }
        catch
        {
            // cancelación best-effort
        }
        finally
        {
            if (acquired)
            {
                try { _send.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task AwaitSendAsync(Task send, CancellationToken token)
    {
        try
        {
            await send.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!send.IsCompleted)
        {
            // Una escritura cancelada a medias deja la trama incompleta: la sesión
            // se da por rota y no se vuelve a usar el stream.
            try { _cts?.Cancel(); } catch { }
            try { _stream?.Dispose(); } catch { }
            _ = send.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    public Task SendMove(double x, double y) => SendAsync("input", new InputEvent { Kind = "move", X = x, Y = y });
    // El host mueve el cursor a (X, Y) antes de pulsar; si no se envían, salta a (0, 0).
    public Task SendButton(string button, bool down, double x, double y) =>
        SendAsync("input", new InputEvent { Kind = down ? "down" : "up", Button = button, X = x, Y = y });
    public Task SendWheel(int delta) => SendAsync("input", new InputEvent { Kind = "wheel", Delta = delta });
    public Task SendKey(int vk, bool down) => SendAsync("input", new InputEvent { Kind = "key", Vk = vk, Down = down });
    public Task SendChat(string text) => SendAsync("chat", new ChatMsg { Text = ClampText(text) });
    public Task SendClipboard(string text) => SendAsync("clipboard", new ChatMsg { Text = ClampText(text) });

    /// <summary>Recorta textos enormes para no superar DefaultMaxJson (eso cerraría la sesión).</summary>
    internal static string ClampText(string? text)
    {
        var value = text ?? "";
        if (value.Length <= Protocol.MaxTextChars) return value;
        Log.Write($"Texto de {value.Length} caracteres recortado a {Protocol.MaxTextChars} antes de enviarlo.");
        return value[..Protocol.MaxTextChars];
    }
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

    /// <summary>Pide al host que reinicie el shell con privilegios (UAC allí).</summary>
    public Task SendShellElevate() => SendAsync("shell_elevate", new ShellMsg());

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
    private Task SendRawAsync(string type, object? payload, byte[]? binary) =>
        SendCoreAsync(type, payload, binary, throwOnError: false, CancellationToken.None);

    public Task SendFileRequest(string path) => SendAsync("file_get", new FileRequestDto { Path = path });

    private Task SendFileRawAsync(string type, object? payload, byte[]? binary, CancellationToken ct = default) =>
        SendCoreAsync(type, payload, binary, throwOnError: true, ct);

    public async Task SendFile(string path, bool clipboard = false, bool print = false, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        await _fileGate.WaitAsync(ct);
        using var fileCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeFileCts = fileCts;
        _hostRejectedFile = false;
        var decision = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_decisionGate) _fileStartDecision = decision;
        var token = fileCts.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            await SendFileRawAsync("file_start", new FileStartDto
            {
                Name = info.Name,
                Size = info.Length,
                Clipboard = clipboard,
                Print = print,
                ResumeKey = FileNames.ResumeKey(path)
            }, null, token);

            long startOffset;
            try
            {
                startOffset = await decision.Task.WaitAsync(FileStartDecisionTimeout, token);
            }
            catch (TimeoutException)
            {
                // Host antiguo que no responde al inicio: se mantiene la compatibilidad.
                startOffset = 0;
            }
            if (startOffset < 0)
            {
                FileProgress?.Invoke(new FileProgressInfo
                {
                    Name = info.Name, Incoming = false, Transferred = 0, Total = info.Length, Cancelled = true
                });
                return;
            }
            startOffset = Math.Min(startOffset, info.Length);

            FileProgress?.Invoke(new FileProgressInfo
            {
                Name = info.Name, Incoming = false, Transferred = startOffset, Total = info.Length
            });

            const int chunk = 512 * 1024;
            var buffer = new byte[chunk];
            long offset = startOffset;
            await using var fs = File.OpenRead(path);
            if (startOffset > 0) fs.Seek(startOffset, SeekOrigin.Begin);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (_hostRejectedFile) break;
                var read = await fs.ReadAsync(buffer, token);
                if (read <= 0) break;
                token.ThrowIfCancellationRequested();
                var slice = new byte[read];
                Buffer.BlockCopy(buffer, 0, slice, 0, read);
                await SendFileRawAsync("file_chunk", new FileChunkDto { Offset = offset }, slice, token);
                offset += read;
                FileProgress?.Invoke(new FileProgressInfo
                {
                    Name = info.Name, Incoming = false, Transferred = offset, Total = info.Length
                });
            }
            if (_hostRejectedFile)
            {
                FileProgress?.Invoke(new FileProgressInfo
                {
                    Name = info.Name, Incoming = false, Transferred = 0, Total = info.Length, Cancelled = true
                });
                return;
            }
            if (offset != info.Length)
            {
                await SendFileCancelAsync().ConfigureAwait(false);
                FileProgress?.Invoke(new FileProgressInfo
                {
                    Name = info.Name, Incoming = false, Transferred = 0, Total = info.Length, Cancelled = true
                });
                return;
            }
            token.ThrowIfCancellationRequested();
            await SendFileRawAsync("file_end", new { }, null, token);
            if (_hostRejectedFile)
            {
                FileProgress?.Invoke(new FileProgressInfo
                {
                    Name = info.Name, Incoming = false, Transferred = 0, Total = info.Length, Cancelled = true
                });
                return;
            }
            FileProgress?.Invoke(new FileProgressInfo
            {
                Name = info.Name, Incoming = false, Transferred = info.Length, Total = info.Length, Done = true
            });
        }
        catch (OperationCanceledException) when (_hostRejectedFile)
        {
            FileProgress?.Invoke(new FileProgressInfo
            {
                Name = info.Name, Incoming = false, Transferred = 0, Total = info.Length, Cancelled = true
            });
        }
        catch (OperationCanceledException)
        {
            await SendFileCancelAsync().ConfigureAwait(false);
            FileProgress?.Invoke(new FileProgressInfo
            {
                Name = info.Name, Incoming = false, Transferred = 0, Total = info.Length, Cancelled = true
            });
            throw;
        }
        finally
        {
            lock (_decisionGate)
            {
                if (ReferenceEquals(_fileStartDecision, decision)) _fileStartDecision = null;
            }
            if (ReferenceEquals(_activeFileCts, fileCts)) _activeFileCts = null;
            _fileGate.Release();
        }
    }

    public Task SelectMonitor(int index) => SendAsync("select_monitor", new MonitorDto { Index = index });
    public Task SetQuality(int quality, int fps) => SendAsync("quality", new QualityInfo { JpegQuality = quality, Fps = fps });
    public Task Bye() => SendAsync("bye", new { });

    public async ValueTask DisposeAsync()
    {
        try { _activeFileCts?.Cancel(); } catch { }
        var stream = _stream;
        if (stream is not null)
        {
            // «bye» es best-effort: nunca debe bloquear el cierre de la sesión.
            var bye = Task.Run(async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await _send.WaitAsync(timeout.Token).ConfigureAwait(false);
                    try
                    {
                        await AwaitSendAsync(
                            Protocol.SendAsync(stream!, "bye", new { }, ct: timeout.Token),
                            timeout.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { _send.Release(); } catch (ObjectDisposedException) { }
                    }
                }
                catch
                {
                    // el stream puede estar cerrado o bloqueado
                }
            });
            try { await bye.WaitAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false); } catch { }
        }

        try { _cts?.Cancel(); } catch { }
        DiscardIncoming();
        try { _tcp?.Dispose(); } catch { }
        try { _stream?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;

        var receive = _receiveTask;
        _receiveTask = null;
        if (receive is not null)
        {
            try { await receive.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
        }
        if (receive is null || receive.IsCompleted)
        {
            try { _cts?.Dispose(); } catch { }
        }
        else
        {
            // No se puede disponer mientras el bucle la usa: se libera al terminarlo.
            var cts = _cts;
            _ = receive.ContinueWith(_ => { try { cts?.Dispose(); } catch { } },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        _cts = null;
    }
}
