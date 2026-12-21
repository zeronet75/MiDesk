// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

#pragma warning disable CA2016 // El wrapper local SendAsync ya enlaza sessionCts.Token.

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
    /// <summary>Calidad y FPS de esta sesión: el invitado los ajusta sin tocar la config global.</summary>
    public int JpegQuality { get; set; } = 60;
    public int Fps { get; set; } = 15;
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
    /// <summary>Sincroniza el arranque y el cierre del listener (evita dejar el puerto abierto).</summary>
    private readonly object _listenerGate = new();
    private TcpListener? _listener;
    private UdpP2pListener? _udpListener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private string _lastAppliedClip = "";

    // Protección contra fuerza bruta: tras 5 fallos en 5 minutos se bloquea 1 minuto.
    private const int MaxAuthFailures = 5;
    private const int MaxAuthFailureEntries = 1024;
    private static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AuthBlockDuration = TimeSpan.FromMinutes(1);
    private readonly object _authGate = new();
    private readonly Dictionary<string, (int Failures, DateTime First, DateTime BlockedUntil)> _authFailures = new();

    private static string AuthKey(string label)
    {
        var raw = label.StartsWith("udp:", StringComparison.OrdinalIgnoreCase) ? label[4..] : label;
        var host = raw;
        if (raw.StartsWith('['))
        {
            var end = raw.IndexOf(']');
            if (end > 0) host = raw[1..end];
        }
        else
        {
            var first = raw.IndexOf(':');
            if (first > 0 && first == raw.LastIndexOf(':')) host = raw[..first];
        }
        if (IPAddress.TryParse(host, out var address)) return address.ToString();
        var normalized = raw.Trim().ToLowerInvariant();
        if (normalized.Length > 128) normalized = normalized[..128];
        return "label:" + normalized;
    }

    private void PruneAuthFailuresLocked(DateTime now)
    {
        if (_authFailures.Count == 0) return;
        var expired = new List<string>();
        foreach (var (key, state) in _authFailures)
        {
            if (state.BlockedUntil > now) continue;
            if (state.BlockedUntil != default || now - state.First > AuthFailureWindow)
                expired.Add(key);
        }
        foreach (var key in expired) _authFailures.Remove(key);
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
            PruneAuthFailuresLocked(now);
            if (!_authFailures.TryGetValue(key, out var state) || now - state.First > AuthFailureWindow)
            {
                if (!_authFailures.ContainsKey(key) && _authFailures.Count >= MaxAuthFailureEntries)
                {
                    var oldest = _authFailures.OrderBy(pair => pair.Value.First).First();
                    _authFailures.Remove(oldest.Key);
                }
                state = (0, now, default);
            }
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
    public HostSession? ActiveSession => Volatile.Read(ref _activeSession);
    private HostSession? _activeSession;
    private int _sessionBusy;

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
                lock (_listenerGate)
                {
                    // Pudo cancelarse justo entre la comprobacion y el Start.
                    if (ct.IsCancellationRequested)
                    {
                        try { listener.Stop(); } catch { }
                        return;
                    }
                    _listener = listener;
                    _acceptTask = Task.Run(() => AcceptLoopAsync(ct), ct);
                }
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

    private static bool IsValidTunnelId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 128 &&
        !id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    /// <summary>Acepta un flujo ya establecido (TCP directo o conexión emparejada por relay).</summary>
    public async Task HandleStreamAsync(Stream stream, string label, bool alreadySecured = false,
        CancellationToken outer = default)
    {
        // Detecta un invitado caído o suspendido aunque la conexión quede medio abierta.
        NetUtil.EnableKeepAlive(stream);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var sendLock = new SemaphoreSlim(1, 1);
        try
        {
        if (!alreadySecured)
        {
            using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
            stream = await SecureTransport.ServerAsync(stream, tlsCts.Token);
        }

        // Ventana para el handshake; incluye los diálogos de contraseña y 2FA del invitado,
        // por eso debe ser amplia (el invitado espera hasta 120 s a que el host acepte).
        cts.CancelAfter(TimeSpan.FromSeconds(150));

        var hello = await Protocol.ReceiveAsync(stream, maxJson: 16 * 1024, maxBinary: 0,
            ct: cts.Token);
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

        var authKey = AuthKey(label);
        // Por relay la etiqueta lleva un token único por intento: se comparte un contador
        // global para que los fallos acumulen y la fuerza bruta sea detectable.
        if (authKey.StartsWith("label:relay:", StringComparison.OrdinalIgnoreCase)) authKey = "relay";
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

        var auth = await Protocol.ReceiveAsync(stream, maxJson: 8 * 1024, maxBinary: 0,
            ct: cts.Token);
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
            && !TotpService.Verify(_config.TwoFactorSecret, ah.Code, DateTime.UtcNow,
                preventReplay: true))
        {
            var delay = RegisterAuthFailure(authKey);
            Log.Write($"Acceso: código 2FA incorrecto desde {authKey}.");
            try { await Task.Delay(delay, cts.Token); } catch { }
            await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "código 2FA incorrecto" }, ct: cts.Token);
            return;
        }

        ResetAuthFailures(authKey);
        cts.CancelAfter(Timeout.Infinite);

        if (Interlocked.CompareExchange(ref _sessionBusy, 1, 0) != 0)
        {
            await Protocol.SendAsync(stream, "rejected",
                new RejectInfo { Reason = "ya hay una sesión activa" }, ct: cts.Token);
            return;
        }
        HostSession? claimedSession = null;
        try
        {
            var session = new HostSession(stream, sendLock)
            {
                RemoteId = hi.Id,
                RemoteAlias = hi.Alias,
                JpegQuality = _config.JpegQuality,
                Fps = _config.Fps
            };
            claimedSession = session;

            Permissions perms;
            var trusted = ConfigStore.IsTrustedId(_config, hi.Id);
            // La confianza va por ID, y el ID es un dato público: sin contraseña configurada
            // no se entra solo (se pide consentimiento). Ver T1 de docs/backlog-auditoria.md.
            var hasPassword = IdentityService.HasPassword(_config);
            var auto = (_config.Unattended && _config.AccessMode == "always" && hasPassword) ||
                       (trusted && hasPassword);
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
                catch
                {
                    // Avisa a la ventana de que la solicitud ya no se puede aceptar.
                    request.Session.RaiseClosed();
                    await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "sin respuesta" }, ct: cts.Token);
                    return;
                }
                if (!result.Accept)
                {
                    await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "rechazado" }, ct: cts.Token);
                    return;
                }
                perms = result.Permissions;
            }

            session.Permissions = perms;
            Volatile.Write(ref _activeSession, session);
            await Protocol.SendAsync(stream, "accepted", new AcceptedInfo
            {
                Permissions = perms,
                Id = _config.Id,
                Alias = _config.Alias,
                Name = Environment.MachineName
            }, ct: cts.Token);

            try { ConnectionLog.Add("in", hi.Id, hi.Alias, label); } catch { }

            var monitors = ScreenCapturer.Monitors;
            await Protocol.SendAsync(stream, "monitors",
                monitors.Select(m => new MonitorDto { Index = m.Index, Name = m.Name, Width = m.Width, Height = m.Height }).ToList(),
                ct: cts.Token);

            // Fondo de escritorio del equipo, para la miniatura de «Sesiones recientes».
            try
            {
                var wallpaper = DesktopWallpaper.Thumbnail();
                if (wallpaper is { Length: > 0 })
                    await Protocol.SendAsync(stream, "wallpaper", binary: wallpaper, ct: cts.Token);
            }
            catch
            {
                // la miniatura es opcional: nunca debe impedir la sesión
            }

            var monitor = monitors.Count > 0 ? monitors[0] : new MonitorInfo(0, "pantalla", 0, 0, 1920, 1080);

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            session.AttachCancellation(sessionCts);
            var capture = Task.Run(() => CaptureLoopAsync(stream, sendLock, session, () => monitor, sessionCts.Token), sessionCts.Token);
            _ = Task.Run(() => ClipboardLoopAsync(session, sessionCts.Token), sessionCts.Token);

            var tunnels = new ConcurrentDictionary<string, TcpClient>();
            var reverseListeners = new Dictionary<string, TcpListener>();
            var reverseActive = new ConcurrentDictionary<string, string>();
            ShellHost? shell = null;
            var shellKind = "cmd";

            async Task SendAsync(string type, object? payload, byte[]? binary = null,
                CancellationToken ct = default)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token, ct);
                var token = linked.Token;
                await sendLock.WaitAsync(token);
                try
                {
                    var send = Protocol.SendAsync(stream, type, payload, binary, token);
                    try { await send.WaitAsync(token); }
                    catch (OperationCanceledException) when (!send.IsCompleted)
                    {
                        // Escritura cancelada a medias: la trama queda incompleta y la sesión rota.
                        try { sessionCts.Cancel(); } catch { }
                        _ = send.ContinueWith(static t => { _ = t.Exception; }, CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                        throw;
                    }
                }
                finally { sendLock.Release(); }
            }

            static bool TryRemoveTunnel(ConcurrentDictionary<string, TcpClient> map, string id,
                TcpClient client) =>
                ((ICollection<KeyValuePair<string, TcpClient>>)map).Remove(
                    new KeyValuePair<string, TcpClient>(id, client));

            async Task PumpTunnelAsync(TcpClient target, string id, CancellationToken ct,
                string? reverseListenerId = null)
            {
                var buffer = new byte[16 * 1024];
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var read = await target.GetStream().ReadAsync(buffer, ct);
                        if (read == 0) break;
                        await SendAsync("tunnel_data", new TunnelDataMsg { Id = id }, buffer[..read], ct);
                    }
                }
                catch (Exception ex) { Log.Write("Túnel: " + ex.Message); }
                finally
                {
                    var removed = TryRemoveTunnel(tunnels, id, target);
                    if (reverseListenerId is not null)
                    {
                        ((ICollection<KeyValuePair<string, string>>)reverseActive).Remove(
                            new KeyValuePair<string, string>(reverseListenerId, id));
                    }
                    try { target.Dispose(); } catch { }
                    if (removed)
                    {
                        try { await SendAsync("tunnel_closed", new TunnelIdMsg { Id = id }); } catch { }
                    }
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

            async Task ReverseAcceptLoopAsync(string listenerId, TcpListener listener, CancellationToken ct)
            {
                while (!ct.IsCancellationRequested)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync(ct); }
                    catch { break; }

                    var connectionId = listenerId + ":" + Guid.NewGuid().ToString("N");
                    if (reverseActive.TryGetValue(listenerId, out var oldId) &&
                        tunnels.TryRemove(oldId, out var oldClient))
                    {
                        try { oldClient.Dispose(); } catch { }
                    }
                    reverseActive[listenerId] = connectionId;
                    tunnels[connectionId] = client;
                    try
                    {
                        await SendAsync("rtunnel_conn", new TunnelIdMsg { Id = connectionId }, ct: ct);
                    }
                    catch
                    {
                        TryRemoveTunnel(tunnels, connectionId, client);
                        ((ICollection<KeyValuePair<string, string>>)reverseActive).Remove(
                            new KeyValuePair<string, string>(listenerId, connectionId));
                        try { client.Dispose(); } catch { }
                        continue;
                    }
                    _ = Task.Run(() => PumpTunnelAsync(client, connectionId, ct, listenerId), ct);
                }
            }

            IncomingFileTransfer? incoming = null;
            long incomingTotal = 0;
            long incomingTransferred = 0;
            var incomingClipboard = false;
            var incomingPrint = false;
            var fileSendGate = new SemaphoreSlim(1, 1);
            CancellationTokenSource? fileGetCts = null;
            TaskCompletionSource<long>? fileGetDecision = null;
            var fileGetDecisionGate = new object();
            const int maxFileChunk = 4 * 1024 * 1024;

            void ClearIncoming(bool deletePartial)
            {
                var transfer = incoming;
                incoming = null;
                if (transfer is not null) transfer.Abort(keepPartial: !deletePartial);
                incomingTotal = 0;
                incomingTransferred = 0;
                incomingClipboard = false;
                incomingPrint = false;
            }

            try
            {
                while (!sessionCts.IsCancellationRequested)
                {
                    var env = await Protocol.ReceiveAsync(stream, ct: sessionCts.Token);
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
                                // Solo afecta a esta sesión: la configuración global no se toca.
                                session.JpegQuality = Math.Clamp(q.JpegQuality, 10, 95);
                                session.Fps = Math.Clamp(q.Fps, 1, 30);
                            }
                            break;
                        case "cursor_visible":
                            var cursor = env.Get<CursorVisibleMsg>();
                            if (cursor is not null) session.DrawCursor = cursor.Visible;
                            break;
                        case "file_start":
                        {
                            var start = env.Get<FileStartDto>();
                            if (start is null) break;
                            ClearIncoming(false);
                            if (!perms.FileManager)
                            {
                                await SendAsync("file_error",
                                    new RejectInfo { Reason = "permiso de archivos no concedido" });
                                break;
                            }
                            try
                            {
                                if (start.Size < 0)
                                    throw new InvalidDataException("tamaño de archivo no válido");
                                var dir = string.IsNullOrWhiteSpace(_config.DownloadDirectory)
                                    ? Path.Combine(
                                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                        "Downloads", "MiDesk")
                                    : _config.DownloadDirectory;
                                var transfer = IncomingFileTransfer.Begin(dir, start, out var offset);
                                incoming = transfer;
                                incomingTotal = start.Size;
                                incomingTransferred = offset;
                                incomingClipboard = start.Clipboard;
                                incomingPrint = start.Print;
                                // Con parte previa se indica el desplazamiento; si no, se acepta.
                                if (offset > 0)
                                    await SendAsync("file_resume", new FileChunkDto { Offset = offset });
                                else
                                    await SendAsync("file_ok", new { });
                            }
                            catch (Exception ex)
                            {
                                Log.Write("Archivo entrante: " + ex.Message);
                                ClearIncoming(true);
                                try
                                {
                                    await SendAsync("file_error",
                                        new RejectInfo { Reason = ex.Message });
                                }
                                catch { }
                            }
                            break;
                        }
                        case "file_chunk":
                        {
                            var activeFile = incoming;
                            if (activeFile is null || env.Binary is not { Length: > 0 }) break;
                            var chunkInfo = env.Get<FileChunkDto>();
                            if (chunkInfo is null) break;
                            var length = env.Binary.Length;
                            var invalid = chunkInfo.Offset < 0 || length > maxFileChunk ||
                                          chunkInfo.Offset != incomingTransferred ||
                                          (incomingTotal >= 0 && chunkInfo.Offset > incomingTotal - length);
                            if (invalid)
                            {
                                Log.Write("Archivo entrante: fragmento con desplazamiento o tamaño no válido.");
                                ClearIncoming(true);
                                try
                                {
                                    await SendAsync("file_error",
                                        new RejectInfo { Reason = "fragmento no válido" });
                                }
                                catch { }
                                break;
                            }
                            try
                            {
                                await activeFile.WriteAsync(env.Binary, chunkInfo.Offset, sessionCts.Token);
                                incomingTransferred = chunkInfo.Offset + length;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                Log.Write("Archivo entrante: " + ex.Message);
                                ClearIncoming(false);
                                try
                                {
                                    await SendAsync("file_error",
                                        new RejectInfo { Reason = ex.Message });
                                }
                                catch { }
                            }
                            break;
                        }
                        case "file_cancel":
                        {
                            ClearIncoming(true);
                            try { fileGetCts?.Cancel(); } catch { }
                            break;
                        }
                        case "file_end":
                        {
                            var activeIncoming = incoming;
                            if (activeIncoming is null) break;
                            if (incomingTransferred != incomingTotal)
                            {
                                Log.Write("Archivo entrante: tamaño incompleto.");
                                ClearIncoming(false);
                                try
                                {
                                    await SendAsync("file_error",
                                        new RejectInfo { Reason = "tamaño incompleto" });
                                }
                                catch { }
                                break;
                            }
                            string path;
                            try
                            {
                                path = await activeIncoming.CompleteAsync(sessionCts.Token);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                Log.Write("Archivo entrante: " + ex.Message);
                                ClearIncoming(false);
                                try
                                {
                                    await SendAsync("file_error",
                                        new RejectInfo { Reason = ex.Message });
                                }
                                catch { }
                                break;
                            }
                            var clipboard = incomingClipboard;
                            var print = incomingPrint;
                            incoming = null;
                            incomingTotal = 0;
                            incomingTransferred = 0;
                            incomingClipboard = false;
                            incomingPrint = false;
                            session.RaiseChat($"[Archivo recibido: {path}]");
                            session.RaiseFiles(path, clipboard);
                            FilesReceived?.Invoke(path, clipboard);

                            if (print)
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
                            }
                            break;
                        }
                        case "file_ok":
                        {
                            lock (fileGetDecisionGate) fileGetDecision?.TrySetResult(0);
                            break;
                        }
                        case "file_resume":
                        {
                            var resume = env.Get<FileChunkDto>();
                            lock (fileGetDecisionGate)
                                fileGetDecision?.TrySetResult(Math.Max(0, resume?.Offset ?? 0));
                            break;
                        }
                        case "file_get":
                        {
                            var request = env.Get<FileRequestDto>();
                            if (request is null || string.IsNullOrWhiteSpace(request.Path))
                            {
                                await SendAsync("file_error",
                                    new RejectInfo { Reason = "solicitud de archivo no válida" });
                                break;
                            }
                            var requestPath = request.Path;
                            if (!perms.FileManager)
                            {
                                await SendAsync("file_error",
                                    new RejectInfo { Reason = "permiso de archivos no concedido" });
                                break;
                            }
                            if (!File.Exists(requestPath))
                            {
                                await SendAsync("file_error",
                                    new RejectInfo { Reason = "archivo no encontrado" });
                                break;
                            }

                            var getCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
                            var previousGet = Interlocked.Exchange(ref fileGetCts, getCts);
                            try { previousGet?.Cancel(); } catch { }
                            _ = Task.Run(async () =>
                            {
                                var token = getCts.Token;
                                var started = false;
                                var acquired = false;
                                var decision = new TaskCompletionSource<long>(
                                    TaskCreationOptions.RunContinuationsAsynchronously);
                                lock (fileGetDecisionGate) fileGetDecision = decision;
                                try
                                {
                                    await fileSendGate.WaitAsync(token);
                                    acquired = true;
                                    var info = new FileInfo(requestPath);
                                    await using var file = new FileStream(requestPath, FileMode.Open,
                                        FileAccess.Read, FileShare.Read);
                                    await SendAsync("file_start", new FileStartDto
                                    {
                                        Name = info.Name,
                                        Size = info.Length,
                                        ResumeKey = FileNames.ResumeKey(requestPath)
                                    }, ct: token);
                                    started = true;
                                    long startOffset;
                                    try
                                    {
                                        startOffset = await decision.Task.WaitAsync(
                                            TimeSpan.FromMilliseconds(800), token);
                                    }
                                    catch (TimeoutException)
                                    {
                                        // Invitado antiguo que no responde: se empieza de cero.
                                        startOffset = 0;
                                    }
                                    startOffset = Math.Clamp(startOffset, 0, info.Length);
                                    if (startOffset > 0) file.Seek(startOffset, SeekOrigin.Begin);
                                    var buffer = new byte[512 * 1024];
                                    long offset = startOffset;
                                    int read;
                                    while ((read = await file.ReadAsync(buffer, token)) > 0)
                                    {
                                        await SendAsync("file_chunk",
                                            new FileChunkDto { Offset = offset }, buffer[..read], token);
                                        offset += read;
                                    }
                                    if (offset != info.Length)
                                        throw new IOException("El archivo cambió durante el envío.");
                                    await SendAsync("file_end", new { }, ct: token);
                                }
                                catch (OperationCanceledException)
                                {
                                    if (started)
                                    {
                                        try { await SendAsync("file_cancel", new { }); } catch { }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Log.Write("Envío de archivo al invitado: " + ex.Message);
                                    try
                                    {
                                        if (started)
                                            await SendAsync("file_cancel", new { });
                                        else
                                            await SendAsync("file_error",
                                                new RejectInfo { Reason = ex.Message });
                                    }
                                    catch { }
                                }
                                finally
                                {
                                    lock (fileGetDecisionGate)
                                    {
                                        if (ReferenceEquals(fileGetDecision, decision))
                                            fileGetDecision = null;
                                    }
                                    if (acquired) fileSendGate.Release();
                                    Interlocked.CompareExchange(ref fileGetCts, null, getCts);
                                    getCts.Dispose();
                                }
                            }, CancellationToken.None);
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
                                "lock" or "logoff" or "switch_user" => perms.LockAccount,
                                "elevate" => perms.Elevate,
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
                            if (request is null) break;
                            if (!IsValidTunnelId(request.Id))
                            {
                                await SendAsync("rtunnel_error", new ReverseTunnelErrorMsg
                                {
                                    Id = request.Id ?? "",
                                    Message = "id de túnel no válido"
                                });
                                break;
                            }
                            if (!perms.TcpTunnel)
                            {
                                await SendAsync("rtunnel_error", new ReverseTunnelErrorMsg
                                {
                                    Id = request.Id,
                                    Message = "permiso de túnel TCP no concedido"
                                });
                                break;
                            }
                            if (reverseListeners.ContainsKey(request.Id) || tunnels.ContainsKey(request.Id) ||
                                reverseActive.ContainsKey(request.Id))
                            {
                                await SendAsync("rtunnel_error", new ReverseTunnelErrorMsg
                                {
                                    Id = request.Id,
                                    Message = "id de túnel duplicado"
                                });
                                break;
                            }
                            if (request.ListenPort is < 1 or > 65535)
                            {
                                await SendAsync("rtunnel_error", new ReverseTunnelErrorMsg
                                {
                                    Id = request.Id,
                                    Message = "puerto no válido"
                                });
                                break;
                            }

                            TcpListener? listener = null;
                            try
                            {
                                var newListener = new TcpListener(IPAddress.Loopback, request.ListenPort);
                                listener = newListener;
                                try { newListener.Start(); }
                                catch
                                {
                                    try { newListener.Stop(); } catch { }
                                    throw;
                                }
                                reverseListeners[request.Id] = newListener;
                                _ = Task.Run(() => ReverseAcceptLoopAsync(request.Id, newListener, sessionCts.Token),
                                    sessionCts.Token);
                                await SendAsync("rtunnel_ok", new TunnelIdMsg { Id = request.Id });
                            }
                            catch (Exception ex)
                            {
                                if (listener is not null)
                                {
                                    if (reverseListeners.TryGetValue(request.Id, out var current) &&
                                        ReferenceEquals(current, listener))
                                        reverseListeners.Remove(request.Id);
                                    try { listener.Stop(); } catch { }
                                }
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
                            if (stop is null || !IsValidTunnelId(stop.Id)) break;
                            if (reverseListeners.Remove(stop.Id, out var listener))
                            {
                                try { listener.Stop(); } catch { }
                            }
                            reverseActive.TryRemove(stop.Id, out _);
                            // Cierra cualquier conexión activa asociada al túnel inverso.
                            if (tunnels.TryRemove(stop.Id, out var legacyClient))
                            {
                                try { legacyClient.Dispose(); } catch { }
                            }
                            foreach (var pair in tunnels.ToArray())
                            {
                                if (!pair.Key.StartsWith(stop.Id + ":", StringComparison.Ordinal)) continue;
                                if (tunnels.TryRemove(pair.Key, out var client))
                                {
                                    try { client.Dispose(); } catch { }
                                }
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
                            if (open is null || !IsValidTunnelId(open.Id) ||
                                string.IsNullOrWhiteSpace(open.Host) || open.Port is < 1 or > 65535)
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
                            if (tunnels.ContainsKey(open.Id) || reverseListeners.ContainsKey(open.Id) ||
                                reverseActive.ContainsKey(open.Id))
                            {
                                await SendAsync("tunnel_error",
                                    new TunnelErrorMsg { Id = open.Id, Message = "id de túnel duplicado" });
                                break;
                            }
                            var tunnelId = open.Id;
                            var tunnelHost = open.Host;
                            var tunnelPort = open.Port;
                            _ = Task.Run(async () =>
                            {
                                TcpClient? target = null;
                                try
                                {
                                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
                                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                                    var client = new TcpClient();
                                    target = client;
                                    await client.ConnectAsync(tunnelHost, tunnelPort, timeout.Token);
                                    if (!tunnels.TryAdd(tunnelId, client))
                                    {
                                        client.Dispose();
                                        target = null;
                                        await SendAsync("tunnel_error",
                                            new TunnelErrorMsg { Id = tunnelId, Message = "id de túnel duplicado" });
                                        return;
                                    }
                                    await SendAsync("tunnel_ok", new TunnelIdMsg { Id = tunnelId });
                                    _ = Task.Run(() => PumpTunnelAsync(client, tunnelId, sessionCts.Token),
                                        sessionCts.Token);
                                }
                                catch (Exception ex)
                                {
                                    try { target?.Dispose(); } catch { }
                                    try
                                    {
                                        await SendAsync("tunnel_error",
                                            new TunnelErrorMsg { Id = tunnelId, Message = ex.Message });
                                    }
                                    catch { }
                                }
                            }, sessionCts.Token);
                            break;
                        }
                        case "tunnel_data":
                        {
                            var data = env.Get<TunnelDataMsg>();
                            if (data is not null && IsValidTunnelId(data.Id) && env.Binary is { Length: > 0 }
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
                            if (close is not null && IsValidTunnelId(close.Id) &&
                                tunnels.TryRemove(close.Id, out var target))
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
                                    shellKind = request?.Shell ?? "cmd";
                                    shell = ShellHost.Start(shellKind,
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
                        case "shell_elevate":
                        {
                            if (!perms.RemoteShell || !perms.Elevate)
                            {
                                await SendAsync("shell_output",
                                    new ShellOutputMsg { Text = "[Solicitud de elevación no permitida por el host]\r\n" });
                                break;
                            }
                            shell?.Dispose();
                            shell = null;
                            await SendAsync("shell_output",
                                new ShellOutputMsg { Text = "[Solicitando elevación (UAC) en el equipo remoto…]\r\n" });
                            try
                            {
                                shell = await ShellHost.StartElevatedAsync(shellKind,
                                    chunk => _ = SendAsync("shell_output", new ShellOutputMsg { Text = chunk }));
                                await SendAsync("shell_output",
                                    new ShellOutputMsg { Text = "[Shell elevado conectado]\r\n" });
                            }
                            catch (Exception ex)
                            {
                                await SendAsync("shell_output",
                                    new ShellOutputMsg { Text = "[Elevación fallida: " + ex.Message + "]\r\n" });
                            }
                            break;
                        }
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
                try { fileGetCts?.Cancel(); } catch { }
                try { await capture; } catch { }
                ClearIncoming(false);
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
                reverseActive.Clear();
                foreach (var listener in reverseListeners.Values)
                {
                    try { listener.Stop(); } catch { }
                }
                reverseListeners.Clear();
                try { InputInjector.ReleaseAll(); } catch { }
                session.RaiseClosed();
                Interlocked.CompareExchange(ref _activeSession, null, session);
                SessionClosed?.Invoke();
            }
        }
        finally
        {
            if (claimedSession is not null)
                Interlocked.CompareExchange(ref _activeSession, null, claimedSession);
            Interlocked.Exchange(ref _sessionBusy, 0);
        }
        }
        finally
        {
            try { await stream.DisposeAsync(); } catch { }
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

    private static async Task CaptureLoopAsync(Stream stream, SemaphoreSlim sendLock, HostSession session,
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
                var jpg = ScreenCapturer.EncodeJpeg(bmp, session.JpegQuality);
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

            var fps = Math.Clamp(session.Fps, 1, 30);
            var wait = 1000 / fps - (int)(Environment.TickCount64 - started);
            if (wait > 0)
            {
                try { await Task.Delay(wait, ct); } catch { break; }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { ActiveSession?.Close(); } catch { }
        Task? acceptTask;
        lock (_listenerGate)
        {
            _cts?.Cancel();
            _listener?.Stop();
            acceptTask = _acceptTask;
        }
        if (_udpListener is not null) { try { await _udpListener.DisposeAsync(); } catch { } }
        if (acceptTask is not null) { try { await acceptTask; } catch { } }
        _cts?.Dispose();
    }
}
