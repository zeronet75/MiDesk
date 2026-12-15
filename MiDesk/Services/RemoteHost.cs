using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MiDesk.Services;

public sealed class IncomingRequest
{
    public string RemoteId { get; set; } = "";
    public string RemoteAlias { get; set; } = "";
    public string RemoteAddress { get; set; } = "";
    public HostSession Session { get; set; } = null!;
    public TaskCompletionSource<(bool Accept, Permissions Permissions)> Decision { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Accept(Permissions p) => Decision.TrySetResult((true, p));
    public void Reject() => Decision.TrySetResult((false, new Permissions()));
}

public sealed class HostSession
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _send;
    private CancellationTokenSource? _sessionCts;
    public string RemoteId { get; set; } = "";
    public string RemoteAlias { get; set; } = "";
    public Permissions Permissions { get; set; } = new();
    public bool DrawCursor { get; set; } = true;
    /// <summary>True si el invitado cerró la sesión voluntariamente (mensaje «bye»).</summary>
    public bool RemoteSaidBye { get; internal set; }
    public event Action<string>? ChatReceived;
    public event Action<string, bool>? FilesReceived;
    public event Action? Closed;

    internal HostSession(Stream stream, SemaphoreSlim send)
    {
        _stream = stream;
        _send = send;
    }

    /// <summary>Permite cerrar la sesión desde el host (botón «Finalizar sesión»).</summary>
    internal void AttachCancellation(CancellationTokenSource cts) => _sessionCts = cts;

    /// <summary>Corta la sesión en curso: el invitado pierde el control al instante.</summary>
    public void Close() => _ = CloseAsync();

    private async Task CloseAsync()
    {
        // Avisa al invitado de que el cierre es voluntario (no una caída).
        try
        {
            var bye = Task.Run(async () =>
            {
                await _send.WaitAsync();
                try { await Protocol.SendAsync(_stream, "bye", new { }); }
                finally { _send.Release(); }
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await bye.WaitAsync(timeout.Token);
        }
        catch
        {
            // el stream puede estar ya cerrado o tardar demasiado
        }

        try { _sessionCts?.Cancel(); } catch { }
    }

    public async Task SendChatAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        await _send.WaitAsync();
        try { await Protocol.SendAsync(_stream, "chat", new ChatMsg { Text = text }); }
        finally { _send.Release(); }
    }

    public async Task SendClipboardAsync(string text)
    {
        await _send.WaitAsync();
        try { await Protocol.SendAsync(_stream, "clipboard", new ChatMsg { Text = text }); }
        finally { _send.Release(); }
    }

    internal void RaiseChat(string text) => ChatReceived?.Invoke(text);
    internal void RaiseFiles(string path, bool clipboard) => FilesReceived?.Invoke(path, clipboard);
    internal void RaiseClosed() => Closed?.Invoke();
}

public sealed class RemoteHost : IAsyncDisposable
{
    private readonly AppConfig _config;
    private TcpListener? _listener;
    private UdpP2pListener? _udpListener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string _lastAppliedClip = "";

    // Protección contra fuerza bruta: tras 5 fallos en 5 minutos se bloquea 1 minuto.
    private const int MaxAuthFailures = 5;
    private static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AuthBlockDuration = TimeSpan.FromMinutes(1);
    private readonly object _authGate = new();
    private readonly Dictionary<string, (int Failures, DateTime First, DateTime BlockedUntil)> _authFailures = new();

    private static string AuthKey(string label, string id)
    {
        var raw = label.StartsWith("udp:", StringComparison.OrdinalIgnoreCase) ? label[4..] : label;
        var host = raw.Split(':')[0];
        if (IPAddress.TryParse(host, out var address)) return address.ToString();
        return "id:" + IdentityService.NormalizeId(id);
    }

    private bool IsAuthBlocked(string key)
    {
        lock (_authGate)
        {
            if (!_authFailures.TryGetValue(key, out var state)) return false;
            var now = DateTime.UtcNow;
            if (state.BlockedUntil > now) return true;
            if (now - state.First > AuthFailureWindow || state.BlockedUntil != default)
            {
                _authFailures.Remove(key);
                return false;
            }
            return false;
        }
    }

    private TimeSpan RegisterAuthFailure(string key)
    {
        lock (_authGate)
        {
            var now = DateTime.UtcNow;
            if (!_authFailures.TryGetValue(key, out var state) || now - state.First > AuthFailureWindow)
                state = (0, now, default);
            state.Failures++;
            if (state.Failures >= MaxAuthFailures)
            {
                state.BlockedUntil = now + AuthBlockDuration;
                Log.Write($"Acceso: bloqueo temporal para {key} tras {state.Failures} intentos fallidos.");
            }
            _authFailures[key] = state;
            var delayMs = Math.Min(3000, 200 * state.Failures);
            return TimeSpan.FromMilliseconds(delayMs);
        }
    }

    private void ResetAuthFailures(string key)
    {
        lock (_authGate) _authFailures.Remove(key);
    }

    public event Action? UdpInfoChanged;
    public int UdpLocalPort { get; private set; }
    public int UdpPublicPort { get; private set; }
    public string UdpPublicIp { get; private set; } = "";

    public event Action<IncomingRequest>? Incoming;
    public event Action<InputEvent>? InputReceived;
    public event Action<string>? ClipboardReceived;
    public event Action<string>? ChatReceived;
    public event Action? SessionClosed;
    public event Action<bool>? PrivacyRequested;
    public event Action<string>? SystemActionReceived;
    public event Action<string, bool>? FilesReceived;
    public event Action<string>? PrintRequested;
    public event Action<WhiteboardStroke>? WhiteboardStrokeReceived;
    public event Action? WhiteboardCleared;

    /// <summary>Sesión activa (solo una a la vez) para chat del host y diagnósticos.</summary>
    public HostSession? ActiveSession { get; private set; }

    /// <summary>La UI indica si la ventana principal está visible (modo de acceso «visible»).</summary>
    public Func<bool>? HostVisible { get; set; }
    public string Endpoint => $"{NetUtil.LocalIPv4()}:{_config.ListenPort}";

    public RemoteHost(AppConfig config) => _config = config;

    public void Start()
    {
        _cts = new CancellationTokenSource();
        // El puerto puede estar todavía en manos de la instancia anterior al reiniciar:
        // se reintenta en segundo plano en vez de quedarse sin escuchar.
        _ = Task.Run(() => StartListenerAsync(_cts.Token));
        _ = Task.Run(() => StartUdpAsync(_cts.Token));
    }

    private async Task StartUdpAsync(CancellationToken ct)
    {
        try
        {
            var listener = new UdpP2pListener(_config.ListenPort, (stream, label) =>
                HandleStreamAsync(stream, label));
            await listener.StartAsync(ct).ConfigureAwait(false);
            _udpListener = listener;
            UdpLocalPort = listener.LocalPort;
            UdpPublicIp = listener.PublicIp;
            UdpPublicPort = listener.PublicPort;
            var pub = UdpPublicPort > 0 ? $", público {UdpPublicIp}:{UdpPublicPort}" : "";
            Log.Write($"P2P UDP escuchando en {UdpLocalPort}{pub}.");
            UdpInfoChanged?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("P2P UDP no disponible: " + ex.Message);
        }
    }

    private async Task StartListenerAsync(CancellationToken ct)
    {
        const int attempts = 5;
        for (var attempt = 1; attempt <= attempts && !ct.IsCancellationRequested; attempt++)
        {
            var listener = new TcpListener(IPAddress.Any, _config.ListenPort);
            try
            {
                listener.Start();
                _listener = listener;
                _acceptTask = Task.Run(() => AcceptLoopAsync(ct), ct);
                Log.Write($"Host escuchando en {_config.ListenPort}");
                return;
            }
            catch (Exception ex)
            {
                try { listener.Stop(); } catch { }
                Log.Write($"No se pudo abrir el puerto {_config.ListenPort} " +
                          $"(intento {attempt}/{attempts}): {ex.Message}");
                try { await Task.Delay(1000, ct); }
                catch (OperationCanceledException) { return; }
            }
        }

        Log.Write($"Host sin escuchar: el puerto {_config.ListenPort} sigue ocupado.");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener!;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var tcp = await listener.AcceptTcpClientAsync(ct);
                var label = tcp.Client.RemoteEndPoint?.ToString() ?? "desconocido";
                _ = Task.Run(async () =>
                {
                    using (tcp)
                    {
                        try { await HandleStreamAsync(tcp.GetStream(), label, outer: ct); }
                        catch (Exception ex) { Log.Write($"Sesión {label}: {ex.Message}"); }
                    }
                }, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Write("Accept: " + ex.Message); }
        }
    }

    /// <summary>Acepta un flujo ya establecido (TCP directo o conexión emparejada por relay).</summary>
    public async Task HandleStreamAsync(Stream stream, string label, bool alreadySecured = false,
        CancellationToken outer = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var sendLock = new SemaphoreSlim(1, 1);

        if (!alreadySecured)
        {
            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
            stream = await SecureTransport.ServerAsync(stream, tlsCts.Token);
        }

        // Ventana para el handshake; incluye los diálogos de contraseña y 2FA del invitado,
        // por eso debe ser amplia (el invitado espera hasta 120 s a que el host acepte).
        cts.CancelAfter(TimeSpan.FromSeconds(150));

        var hello = await Protocol.ReceiveAsync(stream, cts.Token);
        if (hello.Type != "hello")
        {
            await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "protocolo" }, ct: cts.Token);
            return;
        }
        var hi = hello.Get<HelloInfo>() ?? new HelloInfo();

        if (_config.AccessMode == "never")
        {
            await Protocol.SendAsync(stream, "rejected",
                new RejectInfo { Reason = "el equipo no acepta conexiones" }, ct: cts.Token);
            return;
        }

        if (_config.AccessMode == "visible" && HostVisible is not null && !HostVisible())
        {
            await Protocol.SendAsync(stream, "rejected",
                new RejectInfo { Reason = "la ventana de MiDesk no está visible en el host" }, ct: cts.Token);
            return;
        }

        var authKey = AuthKey(label, hi.Id);
        if (IsAuthBlocked(authKey))
        {
            Log.Write($"Acceso: intento bloqueado desde {authKey}.");
            await Protocol.SendAsync(stream, "rejected",
                new RejectInfo { Reason = "demasiados intentos fallidos; espere un minuto" }, ct: cts.Token);
            return;
        }

        await Protocol.SendAsync(stream, "challenge", new ChallengeInfo
        {
            Salt = _config.PasswordSalt,
            NeedPassword = IdentityService.HasPassword(_config),
            NeedTwoFactor = _config.TwoFactorEnabled && !string.IsNullOrEmpty(_config.TwoFactorSecret)
        }, ct: cts.Token);

        var auth = await Protocol.ReceiveAsync(stream, cts.Token);
        var ah = auth.Get<AuthInfo>() ?? new AuthInfo();

        var ok = true;
        if (IdentityService.HasPassword(_config))
        {
            try
            {
                ok = CryptographicOperations.FixedTimeEquals(
                    Convert.FromBase64String(ah.Hash),
                    Convert.FromBase64String(_config.PasswordHash));
            }
            catch { ok = false; }
        }

        if (!ok)
        {
            var delay = RegisterAuthFailure(authKey);
            Log.Write($"Acceso: contraseña incorrecta desde {authKey}.");
            try { await Task.Delay(delay, cts.Token); } catch { }
            await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "contraseña incorrecta" }, ct: cts.Token);
            return;
        }

        if (_config.TwoFactorEnabled && !string.IsNullOrEmpty(_config.TwoFactorSecret)
            && !TotpService.Verify(_config.TwoFactorSecret, ah.Code, DateTime.UtcNow))
        {
            var delay = RegisterAuthFailure(authKey);
            Log.Write($"Acceso: código 2FA incorrecto desde {authKey}.");
            try { await Task.Delay(delay, cts.Token); } catch { }
            await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "código 2FA incorrecto" }, ct: cts.Token);
            return;
        }

        ResetAuthFailures(authKey);
        cts.CancelAfter(Timeout.Infinite);

            var session = new HostSession(stream, sendLock)
            {
                RemoteId = hi.Id,
                RemoteAlias = hi.Alias
            };

            Permissions perms;
            var trusted = ConfigStore.IsTrustedId(_config, hi.Id);
            var auto = (_config.Unattended && _config.AccessMode == "always"
                       && IdentityService.HasPassword(_config)) || trusted;
            if (auto)
            {
                if (trusted) Log.Write($"Acceso automático para ID de confianza {hi.Id}.");
                perms = _config.DefaultPermissions.Clone();
            }
            else
            {
                var request = new IncomingRequest
                {
                    RemoteId = hi.Id,
                    RemoteAlias = hi.Alias,
                    RemoteAddress = label,
                    Session = session
                };
                var handler = Incoming;
                if (handler is null)
                {
                    await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "sin interfaz" }, ct: cts.Token);
                    return;
                }
                handler(request);
                (bool Accept, Permissions Permissions) result;
                try { result = await request.Decision.Task.WaitAsync(TimeSpan.FromSeconds(120), cts.Token); }
                catch { await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "sin respuesta" }, ct: cts.Token); return; }
                if (!result.Accept)
                {
                    await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "rechazado" }, ct: cts.Token);
                    return;
                }
                perms = result.Permissions;
            }

            session.Permissions = perms;
            ActiveSession = session;
            await Protocol.SendAsync(stream, "accepted", new AcceptedInfo
            {
                Permissions = perms,
                Id = _config.Id,
                Alias = _config.Alias,
                Name = Environment.MachineName
            }, ct: cts.Token);

            var monitors = ScreenCapturer.Monitors;
            await Protocol.SendAsync(stream, "monitors",
                monitors.Select(m => new MonitorDto { Index = m.Index, Name = m.Name, Width = m.Width, Height = m.Height }).ToList(),
                ct: cts.Token);

            var monitor = monitors.Count > 0 ? monitors[0] : new MonitorInfo(0, "pantalla", 0, 0, 1920, 1080);

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            session.AttachCancellation(sessionCts);
            var capture = Task.Run(() => CaptureLoopAsync(stream, sendLock, session, () => monitor, sessionCts.Token), sessionCts.Token);
            _ = Task.Run(() => ClipboardLoopAsync(session, sessionCts.Token), sessionCts.Token);

            var tunnels = new System.Collections.Concurrent.ConcurrentDictionary<string, TcpClient>();
            var reverseListeners = new Dictionary<string, TcpListener>();
            ShellHost? shell = null;

            async Task SendAsync(string type, object? payload, byte[]? binary = null)
            {
                await sendLock.WaitAsync(sessionCts.Token);
                try { await Protocol.SendAsync(stream, type, payload, binary, sessionCts.Token); }
                finally { sendLock.Release(); }
            }

            async Task PumpTunnelAsync(TcpClient target, string id, CancellationToken ct)
            {
                var buffer = new byte[16 * 1024];
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var read = await target.GetStream().ReadAsync(buffer, ct);
                        if (read == 0) break;
                        await SendAsync("tunnel_data", new TunnelDataMsg { Id = id }, buffer[..read]);
                    }
                }
                catch (Exception ex) { Log.Write("Túnel: " + ex.Message); }
                finally
                {
                    tunnels.TryRemove(id, out _);
                    try { target.Dispose(); } catch { }
                    try { await SendAsync("tunnel_closed", new TunnelIdMsg { Id = id }); } catch { }
                }
            }

            AudioEngine? audio = null;
            AudioEngine? GetAudio()
            {
                if (audio is not null) return audio;
                try
                {
                    audio = new AudioEngine();
                    audio.LoopbackBlock += block =>
                    {
                        _ = SendAsync("audio_block", new AudioPacket
                        {
                            TimestampMs = block.TimestampMs,
                            Sequence = block.Sequence
                        }, block.Pcm);
                    };
                    audio.Status += message => Log.Write("Audio host: " + message);
                }
                catch (Exception ex)
                {
                    Log.Write("Audio host: " + ex.Message);
                    audio = null;
                }
                return audio;
            }

            PcmPlayer? micPlayer = null;

            async Task ReverseAcceptLoopAsync(string id, TcpListener listener, CancellationToken ct)
            {
                while (!ct.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(ct); }
                    catch { break; }

                    if (tunnels.ContainsKey(id))
                    {
                        client.Dispose();
                        continue;
                    }

                    tunnels[id] = client;
                    await SendAsync("rtunnel_conn", new TunnelIdMsg { Id = id });
                    _ = Task.Run(() => PumpTunnelAsync(client, id, ct), ct);
                }
            }

            FileStream? incoming = null;
            string? incomingName = null;
            string? incomingPath = null;
            var incomingClipboard = false;
            var incomingPrint = false;

            try
            {
                while (!sessionCts.IsCancellationRequested)
                {
                    var env = await Protocol.ReceiveAsync(stream, sessionCts.Token);
                    switch (env.Type)
                    {
                        case "input":
                            var ev = env.Get<InputEvent>();
                            if (ev is not null && perms.Control)
                            {
                                InputReceived?.Invoke(ev);
                                if (_config.ApplyRemoteInput) ApplyInput(ev, monitor);
                            }
                            break;
                        case "chat":
                            var chat = env.Get<ChatMsg>();
                            if (chat is not null)
                            {
                                ChatReceived?.Invoke(chat.Text);
                                session.RaiseChat(chat.Text);
                            }
                            break;
                        case "clipboard":
                            var clip = env.Get<ChatMsg>();
                            if (clip is not null && perms.Clipboard)
                            {
                                ClipboardReceived?.Invoke(clip.Text);
                                if (_config.ApplyRemoteClipboard)
                                {
                                    var applied = ClipboardNative.TrySetText(clip.Text);
                                    _lastAppliedClip = clip.Text;
                                    Log.Write($"Portapapeles: recibidos {clip.Text.Length} caracteres, aplicado={applied}.");
                                }
                                else
                                {
                                    Log.Write("Portapapeles: ApplyRemoteClipboard desactivado.");
                                }
                            }
                            else if (clip is not null)
                            {
                                Log.Write("Portapapeles: el permiso del host lo deniega.");
                            }
                            break;
                        case "select_monitor":
                            var sel = env.Get<MonitorDto>();
                            if (sel is not null && sel.Index >= 0 && sel.Index < monitors.Count)
                                monitor = monitors[sel.Index];
                            break;
                        case "quality":
                            var q = env.Get<QualityInfo>();
                            if (q is not null)
                            {
                                _config.JpegQuality = Math.Clamp(q.JpegQuality, 10, 95);
                                _config.Fps = Math.Clamp(q.Fps, 1, 30);
                            }
                            break;
                        case "cursor_visible":
                            var cursor = env.Get<CursorVisibleMsg>();
                            if (cursor is not null) session.DrawCursor = cursor.Visible;
                            break;
                        case "file_start":
                            var start = env.Get<FileStartDto>();
                            if (start is not null && perms.FileManager)
                            {
                                try
                                {
                                    incoming?.Dispose();
                                    var dir = string.IsNullOrWhiteSpace(_config.DownloadDirectory)
                                        ? Path.Combine(
                                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                            "Downloads", "MiDesk")
                                        : _config.DownloadDirectory;
                                    Directory.CreateDirectory(dir);
                                    incomingPath = FileNames.UniquePath(dir, start.Name);
                                    incomingName = Path.GetFileName(incomingPath);
                                    incomingClipboard = start.Clipboard;
                                    incomingPrint = start.Print;
                                    incoming = new FileStream(incomingPath,
                                        FileMode.Create, FileAccess.Write, FileShare.None);
                                }
                                catch (Exception ex)
                                {
                                    Log.Write("Archivo entrante: " + ex.Message);
                                    incoming = null;
                                }
                            }
                            break;
                        case "file_chunk":
                            if (incoming is not null && env.Binary is { Length: > 0 })
                            {
                                var chunkInfo = env.Get<FileChunkDto>();
                                if (chunkInfo is not null && chunkInfo.Offset >= 0)
                                {
                                    incoming.Position = chunkInfo.Offset;
                                    await incoming.WriteAsync(env.Binary, sessionCts.Token);
                                }
                            }
                            break;
                        case "file_cancel":
                            if (incoming is not null)
                            {
                                var partial = incomingPath;
                                incoming.Dispose();
                                incoming = null;
                                try { if (partial is not null && File.Exists(partial)) File.Delete(partial); } catch { }
                                incomingClipboard = false;
                                incomingPrint = false;
                                incomingName = null;
                                incomingPath = null;
                            }
                            break;
                        case "file_end":
                            if (incoming is not null)
                            {
                                var path = incomingPath ?? Path.Combine(
                                    string.IsNullOrWhiteSpace(_config.DownloadDirectory)
                                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MiDesk")
                                        : _config.DownloadDirectory,
                                    incomingName ?? "archivo");
                                await incoming.FlushAsync(sessionCts.Token);
                                incoming.Dispose();
                                incoming = null;
                                incomingPath = null;
                                incomingName = null;
                                session.RaiseChat($"[Archivo recibido: {path}]");
                                session.RaiseFiles(path, incomingClipboard);
                                FilesReceived?.Invoke(path, incomingClipboard);
                                incomingClipboard = false;

                                if (incomingPrint)
                                {
                                    if (perms.Print)
                                    {
                                        PrintRequested?.Invoke(path);
                                        if (_config.ApplyPrint)
                                        {
                                            var printResult = SystemActions.Print(path);
                                            session.RaiseChat("[Impresión] " + printResult.Message);
                                        }
                                    }
                                    incomingPrint = false;
                                }
                            }
                            break;
                        case "file_get":
                        {
                            var request = env.Get<FileRequestDto>();
                            if (request is null || !perms.FileManager || !File.Exists(request.Path)) break;

                            try
                            {
                                var info = new FileInfo(request.Path);
                                await SendAsync("file_start", new FileStartDto
                                {
                                    Name = info.Name,
                                    Size = info.Length
                                });

                                await using var file = File.OpenRead(request.Path);
                                var buffer = new byte[512 * 1024];
                                long offset = 0;
                                int read;
                                while ((read = await file.ReadAsync(buffer, sessionCts.Token)) > 0)
                                {
                                    await SendAsync("file_chunk", new FileChunkDto { Offset = offset }, buffer[..read]);
                                    offset += read;
                                }
                                await SendAsync("file_end", new { });
                            }
                            catch (Exception ex)
                            {
                                Log.Write("Envío de archivo al invitado: " + ex.Message);
                            }
                            break;
                        }
                        case "audio_start":
                            if (perms.Sound)
                            {
                                GetAudio()?.StartLoopback(_config.AudioRenderDevice);
                                await SendAsync("audio_format", new AudioFormatMsg());
                            }
                            break;
                        case "audio_stop":
                            audio?.StopLoopback();
                            break;
                        case "mic_start":
                            if (perms.Sound)
                                micPlayer ??= PcmPlayer.TryCreate(message => Log.Write("Audio host: " + message));
                            break;
                        case "mic_block":
                            if (perms.Sound && env.Binary is { Length: > 0 })
                            {
                                micPlayer ??= PcmPlayer.TryCreate(message => Log.Write("Audio host: " + message));
                                micPlayer?.Add(env.Binary);
                            }
                            break;
                        case "mic_stop":
                            micPlayer?.Dispose();
                            micPlayer = null;
                            break;
                        case "wb_stroke":
                        {
                            var stroke = env.Get<WhiteboardStroke>();
                            if (stroke is not null && perms.Whiteboard)
                                WhiteboardStrokeReceived?.Invoke(stroke);
                            break;
                        }
                        case "wb_clear":
                            if (perms.Whiteboard) WhiteboardCleared?.Invoke();
                            break;
                        case "system_action":
                        {
                            var request = env.Get<SystemActionMsg>();
                            if (request is null) break;

                            var allowed = request.Action switch
                            {
                                "lock" or "logoff" or "switch_user" or "elevate" => perms.LockAccount,
                                "restart" => perms.Restart,
                                "sas" => perms.Sas,
                                _ => false
                            };

                            if (!allowed)
                            {
                                await SendAsync("system_result", new SystemActionResult
                                {
                                    Action = request.Action,
                                    Ok = false,
                                    Message = "Permiso no concedido."
                                });
                                break;
                            }

                            SystemActionReceived?.Invoke(request.Action);

                            if (!_config.ApplySystemActions)
                            {
                                await SendAsync("system_result", new SystemActionResult
                                {
                                    Action = request.Action,
                                    Ok = true,
                                    Message = "Acción simulada (pruebas)."
                                });
                                break;
                            }

                            var result = await Task.Run(() => SystemActions.Execute(request.Action));
                            await SendAsync("system_result", new SystemActionResult
                            {
                                Action = request.Action,
                                Ok = result.Ok,
                                Message = result.Message
                            });
                            break;
                        }
                        case "privacy":
                            var privacy = env.Get<PrivacyMsg>();
                            if (privacy is not null && perms.Privacy)
                                PrivacyRequested?.Invoke(privacy.Enabled);
                            break;
                        case "rtunnel_start":
                        {
                            var request = env.Get<ReverseTunnelStartMsg>();
                            if (request is null || !perms.TcpTunnel || reverseListeners.ContainsKey(request.Id))
                                break;

                            try
                            {
                                var listener = new TcpListener(IPAddress.Loopback, request.ListenPort);
                                listener.Start();
                                reverseListeners[request.Id] = listener;
                                _ = Task.Run(() => ReverseAcceptLoopAsync(request.Id, listener, sessionCts.Token),
                                    sessionCts.Token);
                                await SendAsync("rtunnel_ok", new TunnelIdMsg { Id = request.Id });
                            }
                            catch (Exception ex)
                            {
                                await SendAsync("rtunnel_error", new ReverseTunnelErrorMsg
                                {
                                    Id = request.Id,
                                    Message = ex.Message
                                });
                            }
                            break;
                        }
                        case "rtunnel_stop":
                        {
                            var stop = env.Get<TunnelIdMsg>();
                            if (stop is null) break;
                            if (reverseListeners.Remove(stop.Id, out var listener))
                            {
                                try { listener.Stop(); } catch { }
                            }
                            if (tunnels.TryRemove(stop.Id, out var client))
                            {
                                try { client.Dispose(); } catch { }
                            }
                            break;
                        }
                        case "wg_request":
                        {
                            var request = env.Get<WgRequestMsg>();
                            if (request is null || string.IsNullOrWhiteSpace(request.PublicKey))
                                break;

                            if (!perms.Vpn)
                            {
                                await SendAsync("wg_reply",
                                    new WgReplyMsg { Error = "permiso de VPN no concedido" });
                                break;
                            }
                            if (!WireGuardService.IsInstalled)
                            {
                                await SendAsync("wg_reply",
                                    new WgReplyMsg { Error = "WireGuard no está instalado en este equipo" });
                                break;
                            }

                            try
                            {
                                var port = request.Port is > 0 and < 65536
                                    ? request.Port
                                    : WireGuardService.DefaultPort;
                                var hostKey = await Task.Run(() =>
                                    WireGuardService.ConfigureHost(port, request.PublicKey));
                                // Endpoint público: IP fija si está configurada; si no, el nombre
                                // del relay (DDNS) cuando es un nombre; si no, la IP local.
                                var endpoint = !string.IsNullOrWhiteSpace(_config.P2pPublicIp)
                                    ? _config.P2pPublicIp
                                    : !string.IsNullOrWhiteSpace(_config.RelayHost) &&
                                      !_config.RelayHost.All(char.IsDigit) &&
                                      !_config.RelayHost.Contains(':')
                                        ? _config.RelayHost
                                        : NetUtil.LocalIPv4();
                                Log.Write($"VPN: túnel WireGuard preparado (10.9.0.1:{port}).");
                                await SendAsync("wg_reply",
                                    new WgReplyMsg { PublicKey = hostKey, Endpoint = endpoint, Port = port });
                            }
                            catch (Exception ex)
                            {
                                Log.Write("VPN: " + ex.Message);
                                await SendAsync("wg_reply", new WgReplyMsg { Error = ex.Message });
                            }
                            break;
                        }
                        case "tunnel_open":
                        {
                            var open = env.Get<TunnelOpenMsg>();
                            if (open is null || string.IsNullOrWhiteSpace(open.Host) || open.Port is < 1 or > 65535)
                            {
                                await SendAsync("tunnel_error",
                                    new TunnelErrorMsg { Id = open?.Id ?? "", Message = "parámetros no válidos" });
                                break;
                            }
                            if (!perms.TcpTunnel)
                            {
                                await SendAsync("tunnel_error",
                                    new TunnelErrorMsg { Id = open.Id, Message = "permiso de túnel TCP no concedido" });
                                break;
                            }
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
                                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                                    var target = new TcpClient();
                                    await target.ConnectAsync(open.Host, open.Port, timeout.Token);
                                    tunnels[open.Id] = target;
                                    await SendAsync("tunnel_ok", new TunnelIdMsg { Id = open.Id });
                                    _ = Task.Run(() => PumpTunnelAsync(target, open.Id, sessionCts.Token), sessionCts.Token);
                                }
                                catch (Exception ex)
                                {
                                    await SendAsync("tunnel_error",
                                        new TunnelErrorMsg { Id = open.Id, Message = ex.Message });
                                }
                            }, sessionCts.Token);
                            break;
                        }
                        case "tunnel_data":
                        {
                            var data = env.Get<TunnelDataMsg>();
                            if (data is not null && env.Binary is { Length: > 0 }
                                && tunnels.TryGetValue(data.Id, out var target))
                            {
                                try { await target.GetStream().WriteAsync(env.Binary, sessionCts.Token); }
                                catch (Exception ex) { Log.Write("Túnel: " + ex.Message); }
                            }
                            break;
                        }
                        case "tunnel_close":
                        {
                            var close = env.Get<TunnelIdMsg>();
                            if (close is not null && tunnels.TryRemove(close.Id, out var target))
                            {
                                try { target.Dispose(); } catch { }
                                await SendAsync("tunnel_closed", new TunnelIdMsg { Id = close.Id });
                            }
                            break;
                        }
                        case "shell_start":
                        {
                            var request = env.Get<ShellMsg>();
                            if (!perms.RemoteShell)
                            {
                                await SendAsync("shell_output",
                                    new ShellOutputMsg { Text = "[Remote Shell no permitido por el host]\r\n" });
                                break;
                            }
                            if (shell is null)
                            {
                                try
                                {
                                    shell = ShellHost.Start(request?.Shell ?? "cmd",
                                        chunk => _ = SendAsync("shell_output", new ShellOutputMsg { Text = chunk }));
                                }
                                catch (Exception ex)
                                {
                                    await SendAsync("shell_output",
                                        new ShellOutputMsg { Text = "[Error: " + ex.Message + "]\r\n" });
                                }
                            }
                            break;
                        }
                        case "shell_input":
                            shell?.Write(env.Get<ShellMsg>()?.Text ?? "");
                            break;
                        case "shell_stop":
                            shell?.Dispose();
                            shell = null;
                            break;
                        case "bye":
                            session.RemoteSaidBye = true;
                            sessionCts.Cancel();
                            break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Write("Sesión: " + ex.Message); }
            finally
            {
                sessionCts.Cancel();
                try { await capture; } catch { }
                try { incoming?.Dispose(); } catch { }
                if (incoming is not null && incomingPath is not null)
                {
                    try { if (File.Exists(incomingPath)) File.Delete(incomingPath); } catch { }
                }
                try { audio?.Dispose(); } catch { }
                try { micPlayer?.Dispose(); } catch { }
                micPlayer = null;
                try { shell?.Dispose(); } catch { }
                shell = null;
                foreach (var tunnel in tunnels.Values)
                {
                    try { tunnel.Dispose(); } catch { }
                }
                tunnels.Clear();
                foreach (var listener in reverseListeners.Values)
                {
                    try { listener.Stop(); } catch { }
                }
                reverseListeners.Clear();
                session.RaiseClosed();
                if (ReferenceEquals(ActiveSession, session)) ActiveSession = null;
                SessionClosed?.Invoke();
            }
    }

    /// <summary>Envía al invitado los cambios del portapapeles del host (sentido inverso).</summary>
    private async Task ClipboardLoopAsync(HostSession session, CancellationToken ct)
    {
        var last = "";
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (session.Permissions.Clipboard && _config.ClipboardSync &&
                    ClipboardNative.TryGetText(out var text) &&
                    !string.IsNullOrEmpty(text) && text != last && text != _lastAppliedClip)
                {
                    last = text;
                    Log.Write($"Portapapeles: enviando {text.Length} caracteres al invitado.");
                    await session.SendClipboardAsync(text);
                }
            }
            catch
            {
                // el portapapeles puede estar bloqueado por otro proceso
            }

            try
            {
                await Task.Delay(800, ct);
            }
            catch
            {
                break;
            }
        }
    }

    private static void ApplyInput(InputEvent e, MonitorInfo m)    {
        var x = m.X + (int)Math.Round(Math.Clamp(e.X, 0, 1) * (m.Width - 1));
        var y = m.Y + (int)Math.Round(Math.Clamp(e.Y, 0, 1) * (m.Height - 1));
        switch (e.Kind)
        {
            case "move":
                InputInjector.MoveTo(x, y);
                break;
            case "down":
            case "up":
                InputInjector.MoveTo(x, y);
                InputInjector.Button(e.Button, e.Kind == "down");
                break;
            case "wheel":
                InputInjector.Wheel(e.Delta);
                break;
            case "key":
                InputInjector.Key((ushort)e.Vk, e.Down);
                break;
        }
    }

    private async Task CaptureLoopAsync(Stream stream, SemaphoreSlim sendLock, HostSession session,
        Func<MonitorInfo> monitor, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            try
            {
                if (!session.Permissions.Screen)
                {
                    await Task.Delay(300, ct);
                    continue;
                }
                var mon = monitor();
                var bmp = ScreenCapturer.Capture(mon, session.DrawCursor);
                var jpg = ScreenCapturer.EncodeJpeg(bmp, _config.JpegQuality);
                await sendLock.WaitAsync(ct);
                try
                {
                    await Protocol.SendAsync(stream, "frame",
                        new FrameInfo { Monitor = mon.Index, Width = mon.Width, Height = mon.Height }, jpg, ct);
                }
                finally { sendLock.Release(); }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Write("Captura: " + ex.Message);
                await Task.Delay(200, ct);
            }

            var fps = Math.Clamp(_config.Fps, 1, 30);
            var wait = 1000 / fps - (int)(Environment.TickCount64 - started);
            if (wait > 0)
            {
                try { await Task.Delay(wait, ct); } catch { break; }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        if (_udpListener is not null) { try { await _udpListener.DisposeAsync(); } catch { } }
        if (_acceptTask is not null) { try { await _acceptTask; } catch { } }
        _cts?.Dispose();
    }
}
