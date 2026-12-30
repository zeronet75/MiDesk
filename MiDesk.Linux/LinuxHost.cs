// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MiDesk.Services;

namespace MiDesk.Linux;

/// <summary>
/// Host Linux (modo servidor) sobre el mismo protocolo que MiDesk: acepta conexiones
/// TCP directas o por relay, pide permiso, captura la pantalla X11 y aplica entrada.
/// </summary>
public sealed class LinuxHost : IAsyncDisposable
{
    private readonly AppConfig _config;
    private TcpListener? _listener;
    private UdpP2pListener? _udpListener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    private const long MaxIncomingFileBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxFileChunkBytes = 4 * 1024 * 1024;
    private const int MaxAuthFailures = 5;
    private static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AuthBlockDuration = TimeSpan.FromMinutes(1);
    private readonly object _authGate = new();
    private readonly Dictionary<string, (int Failures, DateTime First, DateTime BlockedUntil)> _authFailures = new();
    private readonly object _incomingGate = new();
    // Conexiones LAN atendidas a la vez: sin tope, cualquiera de la red puede abrir
    // conexiones lentas que retienen TLS y protocolo hasta agotar memoria/hilos.
    private readonly SemaphoreSlim _lanSlots = new(8, 8);
    private int _incomingCount;
    private string _incomingId = "";
    private string _incomingAlias = "";

    // Sesión entrante activa, para poder responder a su chat desde la ventana.
    private Stream? _activeStream;
    private SemaphoreSlim? _activeSendLock;

    /// <summary>Número de sesiones entrantes activas y datos del último invitado.</summary>
    public (int Count, string Id, string Alias) IncomingState
    {
        get
        {
            lock (_incomingGate) return (_incomingCount, _incomingId, _incomingAlias);
        }
    }

    public event Action? IncomingSessionChanged;

    private void BeginIncomingSession(string id, string alias)
    {
        lock (_incomingGate)
        {
            _incomingCount++;
            _incomingId = id;
            _incomingAlias = alias;
        }
        IncomingSessionChanged?.Invoke();
    }

    private void EndIncomingSession(string id)
    {
        lock (_incomingGate)
        {
            _incomingCount = Math.Max(0, _incomingCount - 1);
            if (_incomingCount == 0)
            {
                _incomingId = "";
                _incomingAlias = "";
                _activeStream = null;   // ya no hay sesión a la que responder
                _activeSendLock = null;
            }
        }
        IncomingSessionChanged?.Invoke();
    }

    /// <summary>Envía un mensaje de chat al invitado de la sesión entrante activa.</summary>
    public async Task<bool> SendChatAsync(string text)
    {
        Stream? stream;
        SemaphoreSlim? sendLock;
        lock (_incomingGate) { stream = _activeStream; sendLock = _activeSendLock; }
        if (stream is null || sendLock is null) return false;
        await sendLock.WaitAsync();
        try
        {
            await Protocol.SendAsync(stream, "chat", new ChatMsg { Text = text });
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Chat host Linux: " + ex.Message);
            return false;
        }
        finally { sendLock.Release(); }
    }

    private static string AuthKey(string label, string id)
    {
        // Usa la misma normalización que el host Windows: IP real (también IPv6) y
        // una sola clave «relay» para todos los intentos por relay (el token de la
        // etiqueta es único por intento y rotarlo no debe evitar el bloqueo).
        var key = AuthThrottle.KeyFor(label);
        if (!key.StartsWith("label:", StringComparison.Ordinal)) return key;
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
                Log.Write($"Host Linux: bloqueo temporal para {key} tras {state.Failures} intentos fallidos.");
            }
            _authFailures[key] = state;
            return TimeSpan.FromMilliseconds(Math.Min(3000, 200 * state.Failures));
        }
    }

    public event Action? UdpInfoChanged;
    public int UdpLocalPort { get; private set; }
    public int UdpPublicPort { get; private set; }
    public string UdpPublicIp { get; private set; } = "";

    /// <summary>Devuelve los permisos concedidos o null si se rechaza la solicitud.</summary>
    public Func<string, string, string, Task<Permissions?>>? IncomingConsent { get; set; }

    /// <summary>Si la ventana de MiDesk está visible (para AccessMode = visible).</summary>
    public Func<bool>? HostVisible { get; set; }
    public event Action<string>? ChatReceived;
    public event Action<string>? Status;

    public LinuxHost(AppConfig config)
    {
        _config = config;
    }

    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, _config.ListenPort);
        try
        {
            _listener.Start();
        }
        catch (Exception ex)
        {
            _listener = null;
            throw new InvalidOperationException(
                $"No se pudo abrir el puerto {_config.ListenPort}: {ex.Message}", ex);
        }
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _ = Task.Run(() => StartUdpAsync(_cts.Token));
        Log.Write($"Host Linux escuchando en {_config.ListenPort}");
        Status?.Invoke($"Host escuchando en {_config.ListenPort}");
        await Task.CompletedTask;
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
            Log.Write($"Host Linux P2P UDP escuchando en {UdpLocalPort}.");
            UdpInfoChanged?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("Host Linux P2P UDP no disponible: " + ex.Message);
        }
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
                if (!_lanSlots.Wait(0, CancellationToken.None))
                {
                    Log.Write($"Host Linux: demasiadas conexiones LAN a la vez; se rechaza {label}.");
                    tcp.Dispose();
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (tcp)
                        {
                            try
                            {
                                await HandleStreamAsync(tcp.GetStream(), label, ct);
                            }
                            catch (Exception ex)
                            {
                                Log.Write($"Host Linux ({label}): {ex.Message}");
                            }
                        }
                    }
                    finally
                    {
                        _lanSlots.Release();
                    }
                }, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Write("Host Linux accept: " + ex.Message);
            }
        }
    }

    public async Task HandleStreamAsync(Stream stream, string label, CancellationToken outer = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        using var sendLock = new SemaphoreSlim(1, 1);
        try
        {
            if (stream is not System.Net.Security.SslStream)
            {
                using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
                stream = await SecureTransport.ServerAsync(stream, tlsCts.Token);
            }

            cts.CancelAfter(TimeSpan.FromSeconds(150));
            var hello = await Protocol.ReceiveAsync(stream, ct: cts.Token);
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
                Log.Write($"Host Linux: intento bloqueado desde {authKey}.");
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "demasiados intentos fallidos; espere un minuto" }, ct: cts.Token);
                return;
            }

            var needPassword = IdentityService.HasPassword(_config);
            // Si el 2FA está activado sin secreto se pide igualmente y falla al verificar
            // (falla cerrado en vez de omitir el segundo factor).
            var need2fa = _config.TwoFactorEnabled;
            await Protocol.SendAsync(stream, "challenge", new ChallengeInfo
            {
                Salt = _config.PasswordSalt,
                NeedPassword = needPassword,
                NeedTwoFactor = need2fa
            }, ct: cts.Token);

            var auth = await Protocol.ReceiveAsync(stream, ct: cts.Token);
            var ah = auth.Get<AuthInfo>() ?? new AuthInfo();
            var ok = true;
            if (needPassword)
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
                try { await Task.Delay(delay, cts.Token); } catch { }
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "contraseña incorrecta" }, ct: cts.Token);
                return;
            }
            if (need2fa && !TotpService.Verify(_config.TwoFactorSecret, ah.Code, DateTime.UtcNow, preventReplay: true))
            {
                var delay = RegisterAuthFailure(authKey);
                try { await Task.Delay(delay, cts.Token); } catch { }
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "código 2FA incorrecto" }, ct: cts.Token);
                return;
            }
            lock (_authGate) _authFailures.Remove(authKey);

            var trusted = ConfigStore.IsTrustedId(_config, hi.Id);
            // Igual que en Windows: un ID de confianza solo entra sin diálogo si hay
            // contraseña configurada (el ID es un dato público y no es autenticación).
            var auto = (_config.Unattended && _config.AccessMode == "always" && needPassword) ||
                       (trusted && needPassword);
            Permissions permissions;
            if (auto)
            {
                permissions = _config.DefaultPermissions.Clone();
            }
            else
            {
                var handler = IncomingConsent;
                if (handler is null)
                {
                    await Protocol.SendAsync(stream, "rejected",
                        new RejectInfo { Reason = "sin interfaz" }, ct: cts.Token);
                    return;
                }

                Permissions? selected;
                try
                {
                    selected = await handler(hi.Id, hi.Alias, label)
                        .WaitAsync(TimeSpan.FromSeconds(120), cts.Token);
                }
                catch
                {
                    await Protocol.SendAsync(stream, "rejected",
                        new RejectInfo { Reason = "sin respuesta" }, ct: cts.Token);
                    return;
                }
                if (selected is null)
                {
                    await Protocol.SendAsync(stream, "rejected",
                        new RejectInfo { Reason = "rechazado" }, ct: cts.Token);
                    return;
                }
                permissions = selected;
            }

            ILinuxCapture? capture = null;
            var captureError = "";
            try
            {
                var x11 = new LinuxScreenCapture();
                _ = x11.CaptureJpeg(30); // comprobar que XGetImage funciona antes de aceptar
                capture = x11;
            }
            catch (Exception ex1)
            {
                Log.Write("Host Linux X11: " + ex1.Message);
                try
                {
                    var (w, h) = LinuxX11.GetDisplaySize();
                    if (w <= 0 || h <= 0) { w = 1920; h = 1080; }
                    Status?.Invoke("Solicitando permiso de captura de pantalla (portal Wayland)…");
                    var portal = new LinuxPortalCapture(
                        Path.Combine(AppContext.BaseDirectory, "portal_capture.py"),
                        w, h, 30);
                    _ = portal.CaptureJpeg(30);
                    capture = portal;
                }
                catch (Exception ex2)
                {
                    captureError = ex1.Message + " / portal: " + ex2.Message;
                    Log.Write("Host Linux portal: " + ex2.Message);
                }
            }
            if (capture is null)
            {
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "captura no disponible: " + captureError }, ct: cts.Token);
                return;
            }

            using (capture)
            using (LinuxIdleInhibit.TryStart(Path.Combine(AppContext.BaseDirectory, "idle_inhibit.py")))
            {
                cts.CancelAfter(Timeout.Infinite);
                var perms = permissions;
                var monitor = new MonitorDto
                {
                    Index = 0,
                    Name = "pantalla",
                    Width = capture.Width,
                    Height = capture.Height
                };

                LinuxInput.Configure(monitor.Width, monitor.Height);
                await SendAsync(stream, sendLock, "accepted", new AcceptedInfo
                {
                    Permissions = perms,
                    Id = _config.Id,
                    Alias = _config.Alias,
                    Name = Environment.MachineName
                }, ct: cts.Token);
                await SendAsync(stream, sendLock, "monitors", new List<MonitorDto> { monitor }, ct: cts.Token);
                lock (_incomingGate) { _activeStream = stream; _activeSendLock = sendLock; }

                // Fondo de escritorio del equipo, para la miniatura de «Sesiones recientes».
                try
                {
                    var wallpaper = LinuxWallpaper.Thumbnail();
                    if (wallpaper is { Length: > 0 })
                        await SendAsync(stream, sendLock, "wallpaper", null, wallpaper, cts.Token);
                }
                catch
                {
                    // la miniatura es opcional: nunca debe impedir la sesión
                }

                BeginIncomingSession(hi.Id, hi.Alias);
                try
                {
                    using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    var captureTask = Task.Run(() =>
                        CaptureLoopAsync(stream, sendLock, capture, monitor, perms, sessionCts.Token), sessionCts.Token);
                    try
                    {
                        await ReceiveLoopAsync(stream, sendLock, monitor, perms, sessionCts.Token);
                    }
                    finally
                    {
                        sessionCts.Cancel();
                        try { await captureTask; } catch { }
                    }
                    Log.Write($"Host Linux: sesión con {hi.Id} finalizada.");
                    Status?.Invoke("Sesión entrante finalizada");
                }
                finally
                {
                    EndIncomingSession(hi.Id);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write($"Host Linux ({label}): {ex.Message}");
        }
    }

    private async Task CaptureLoopAsync(Stream stream, SemaphoreSlim sendLock,
        ILinuxCapture capture, MonitorDto monitor, Permissions perms, CancellationToken ct)
    {
        // Sin permiso de pantalla no se envía ningún fotograma al invitado.
        if (!perms.Screen) return;
        var frame = new FrameInfo { Monitor = 0, Width = capture.Width, Height = capture.Height };
        while (!ct.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            try
            {
                var jpeg = capture.CaptureJpeg(_config.JpegQuality);
                await SendAsync(stream, sendLock, "frame", frame, jpeg, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (capture is LinuxPortalCapture portal)
                {
                    Log.Write("Host Linux captura: " + ex.Message + " - reiniciando portal.");
                    portal.FirstFrameTimeoutMs = 8000;
                    if (portal.Restart())
                    {
                        try { await Task.Delay(300, ct); } catch (OperationCanceledException) { break; }
                        continue;
                    }
                }
                else
                {
                    Log.Write("Host Linux captura: " + ex.Message);
                }
                try { await Task.Delay(300, ct); } catch (OperationCanceledException) { break; }
            }
            var wait = 1000 / Math.Clamp(_config.Fps, 1, 30) - (int)(Environment.TickCount64 - started);
            if (wait > 0)
            {
                try { await Task.Delay(wait, ct); } catch { break; }
            }
        }
    }

    private async Task ReceiveLoopAsync(Stream stream, SemaphoreSlim sendLock,
        MonitorDto monitor, Permissions perms, CancellationToken ct)
    {
        IncomingFileTransfer? incoming = null;
        long incomingTotal = 0;
        long incomingTransferred = 0;
        LinuxAudioPlayback? micPlayer = null;
        LinuxAudioCapture? audioCapture = null;
        var tunnels = new ConcurrentDictionary<string, TcpClient>();
        var reverseListeners = new Dictionary<string, TcpListener>();
        Process? shell = null;
        var shellGate = new object();
        TaskCompletionSource<long>? fileGetDecision = null;
        var fileGetDecisionGate = new object();
        // Una sola descarga (file_get) a la vez: dos peticiones simultáneas comparten la
        // decisión file_ok/file_resume y mezclarían las tramas.
        var fileGetGate = new SemaphoreSlim(1, 1);

        async Task PumpTunnelAsync(TcpClient target, string id)
        {
            var buffer = new byte[16 * 1024];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var read = await target.GetStream().ReadAsync(buffer, ct);
                    if (read == 0) break;
                    await SendAsync(stream, sendLock, "tunnel_data",
                        new TunnelDataMsg { Id = id }, buffer[..read], ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write("Host Linux túnel: " + ex.Message);
            }
            catch (OperationCanceledException) { }
            finally
            {
                tunnels.TryRemove(id, out _);
                try { target.Dispose(); } catch { }
                try
                {
                    await SendAsync(stream, sendLock, "tunnel_closed",
                        new TunnelIdMsg { Id = id }, ct: ct);
                }
                catch { }
            }
        }

        async Task ReverseAcceptLoopAsync(string id, TcpListener listener)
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
                try
                {
                    await SendAsync(stream, sendLock, "rtunnel_conn",
                        new TunnelIdMsg { Id = id }, ct: ct);
                }
                catch { client.Dispose(); tunnels.TryRemove(id, out _); break; }
                _ = Task.Run(() => PumpTunnelAsync(client, id), CancellationToken.None);
            }
        }

        async Task PumpShellReaderAsync(Process process, StreamReader reader)
        {
            var buffer = new char[2048];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var read = await reader.ReadAsync(buffer.AsMemory(), ct);
                    if (read <= 0) break;
                    await SendAsync(stream, sendLock, "shell_output",
                        new ShellOutputMsg { Text = new string(buffer, 0, read) }, ct: ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Write("Host Linux shell lectura: " + ex.Message);
            }
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var env = await Protocol.ReceiveAsync(stream, ct: ct);
                switch (env.Type)
                {
                    case "input":
                    {
                        var ev = env.Get<InputEvent>();
                        if (ev is not null && perms.Control && _config.ApplyRemoteInput) ApplyInput(ev, monitor);
                        break;
                    }
                    case "quality":
                    {
                        var q = env.Get<QualityInfo>();
                        if (q is not null)
                        {
                            _config.JpegQuality = Math.Clamp(q.JpegQuality, 10, 95);
                            _config.Fps = Math.Clamp(q.Fps, 1, 30);
                        }
                        break;
                    }
                    case "chat":
                    {
                        var chat = env.Get<ChatMsg>();
                        if (chat is not null) ChatReceived?.Invoke(chat.Text);
                        break;
                    }
                    case "clipboard":
                    {
                        var clip = env.Get<ChatMsg>();
                        if (clip is not null && perms.Clipboard && _config.ApplyRemoteClipboard)
                        {
                            try { await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                                TopLevelClipboard.SetTextAsync(clip.Text)); } catch { }
                        }
                        break;
                    }
                    case "file_start":
                    {
                        var start = env.Get<FileStartDto>();
                        if (start is null) break;
                        incoming?.Abort(keepPartial: false);
                        incoming = null;
                        if (!perms.FileManager)
                        {
                            await SendAsync(stream, sendLock, "file_error",
                                new RejectInfo { Reason = "permiso de archivos no concedido" }, ct: ct);
                            break;
                        }
                        var dir = string.IsNullOrWhiteSpace(_config.DownloadDirectory)
                            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MiDesk")
                            : _config.DownloadDirectory;
                        try
                        {
                            // Mismas cuotas que el host Windows: tamaño válido, máximo y espacio libre.
                            if (start.Size < 0) throw new InvalidDataException("tamaño de archivo no válido");
                            if (start.Size > MaxIncomingFileBytes)
                                throw new InvalidDataException("el archivo supera el tamaño máximo (8 GB)");
                            long? free = null;
                            try
                            {
                                var root = Path.GetPathRoot(Path.GetFullPath(dir));
                                if (!string.IsNullOrEmpty(root)) free = new DriveInfo(root).AvailableFreeSpace;
                            }
                            catch { }
                            if (free is { } available && available < start.Size)
                                throw new InvalidDataException("no hay espacio libre suficiente");
                            var transfer = IncomingFileTransfer.Begin(dir, start, out var offset);
                            incoming = transfer;
                            incomingTotal = start.Size;
                            incomingTransferred = offset;
                            // Con parte previa se indica el desplazamiento; si no, se acepta.
                            if (offset > 0)
                                await SendAsync(stream, sendLock, "file_resume",
                                    new FileChunkDto { Offset = offset }, ct: ct);
                            else
                                await SendAsync(stream, sendLock, "file_ok", new { }, ct: ct);
                        }
                        catch (Exception ex)
                        {
                            Log.Write("Host Linux archivo entrante: " + ex.Message);
                            incoming = null;
                            try
                            {
                                await SendAsync(stream, sendLock, "file_error",
                                    new RejectInfo { Reason = ex.Message }, ct: ct);
                            }
                            catch { }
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
                    case "file_cancel":
                    {
                        incoming?.Abort(keepPartial: false);
                        incoming = null;
                        incomingTotal = 0;
                        incomingTransferred = 0;
                        break;
                    }
                    case "file_chunk":
                    {
                        var chunk = env.Get<FileChunkDto>();
                        if (incoming is not null && chunk is not null && env.Binary is { Length: > 0 })
                        {
                            if (env.Binary.Length > MaxFileChunkBytes)
                            {
                                Log.Write("Host Linux archivo entrante: fragmento demasiado grande.");
                                incoming.Abort(keepPartial: false);
                                incoming = null;
                                break;
                            }
                            if (chunk.Offset != incomingTransferred ||
                                (incomingTotal >= 0 && chunk.Offset > incomingTotal - env.Binary.Length))
                            {
                                Log.Write("Host Linux archivo entrante: fragmento no válido.");
                                incoming.Abort(keepPartial: false);
                                incoming = null;
                                break;
                            }
                            await incoming.WriteAsync(env.Binary, chunk.Offset, ct);
                            incomingTransferred = chunk.Offset + env.Binary.Length;
                        }
                        break;
                    }
                    case "file_end":
                    {
                        if (incoming is null) break;
                        if (incomingTransferred != incomingTotal)
                        {
                            Log.Write("Host Linux archivo entrante: tamaño incompleto.");
                            incoming.Abort(keepPartial: true);
                            incoming = null;
                            break;
                        }
                        try
                        {
                            var path = await incoming.CompleteAsync(ct);
                            Status?.Invoke("Archivo recibido: " + path);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            Log.Write("Host Linux archivo entrante: " + ex.Message);
                            incoming.Abort(keepPartial: true);
                        }
                        incoming = null;
                        incomingTotal = 0;
                        incomingTransferred = 0;
                        break;
                    }
                    case "file_get":
                    {
                        var request = env.Get<FileRequestDto>();
                        if (request is null || !perms.FileManager || !File.Exists(request.Path)) break;
                        var requestPath = request.Path;
                        // En segundo plano: la respuesta (file_ok/file_resume) llega por este
                        // mismo bucle de recepción y no se puede esperar de forma síncrona.
                        _ = Task.Run(async () =>
                        {
                            await fileGetGate.WaitAsync();
                            try
                            {
                            var decision = new TaskCompletionSource<long>(
                                TaskCreationOptions.RunContinuationsAsynchronously);
                            lock (fileGetDecisionGate) fileGetDecision = decision;
                            var started = false;
                            try
                            {
                                var info = new FileInfo(requestPath);
                                await SendAsync(stream, sendLock, "file_start", new FileStartDto
                                {
                                    Name = info.Name,
                                    Size = info.Length,
                                    ResumeKey = FileNames.ResumeKey(requestPath)
                                }, ct: ct);
                                started = true;
                                long startOffset;
                                try
                                {
                                    startOffset = await decision.Task.WaitAsync(
                                        TimeSpan.FromSeconds(5), ct);
                                }
                                catch (TimeoutException)
                                {
                                    // Invitado antiguo que no responde: se empieza de cero.
                                    startOffset = 0;
                                }
                                startOffset = Math.Clamp(startOffset, 0, info.Length);
                                await using var file = File.OpenRead(requestPath);
                                if (startOffset > 0) file.Seek(startOffset, SeekOrigin.Begin);
                                var buffer = new byte[512 * 1024];
                                long offset = startOffset;
                                int read;
                                while ((read = await file.ReadAsync(buffer, ct)) > 0)
                                {
                                    var slice = new byte[read];
                                    Buffer.BlockCopy(buffer, 0, slice, 0, read);
                                    await SendAsync(stream, sendLock, "file_chunk",
                                        new FileChunkDto { Offset = offset }, slice, ct);
                                    offset += read;
                                }
                                await SendAsync(stream, sendLock, "file_end", new { }, ct: ct);
                            }
                            catch (OperationCanceledException)
                            {
                                if (started)
                                {
                                    try { await SendAsync(stream, sendLock, "file_cancel", new { }, ct: CancellationToken.None); } catch { }
                                }
                            }
                            catch (Exception ex)
                            {
                                Log.Write("Host Linux envío de archivo: " + ex.Message);
                                try
                                {
                                    if (started)
                                        await SendAsync(stream, sendLock, "file_cancel", new { }, ct: CancellationToken.None);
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
                            }
                            }
                            finally
                            {
                                fileGetGate.Release();
                            }
                        }, CancellationToken.None);
                        break;
                    }
                    case "system_action":
                    {
                        var request = env.Get<SystemActionMsg>();
                        if (request is null) break;
                        var result = await ExecuteSystemActionAsync(request.Action, perms);
                        await SendAsync(stream, sendLock, "system_result", result, ct: ct);
                        break;
                    }
                    case "tunnel_open":
                    {
                        var open = env.Get<TunnelOpenMsg>();
                        if (open is null || string.IsNullOrWhiteSpace(open.Host) || open.Port is < 1 or > 65535)
                        {
                            await SendAsync(stream, sendLock, "tunnel_error",
                                new TunnelErrorMsg { Id = open?.Id ?? "", Message = "parámetros no válidos" }, ct: ct);
                            break;
                        }
                        if (!perms.TcpTunnel)
                        {
                            await SendAsync(stream, sendLock, "tunnel_error",
                                new TunnelErrorMsg { Id = open.Id, Message = "permiso de túnel TCP no concedido" }, ct: ct);
                            break;
                        }
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                                var target = new TcpClient();
                                await target.ConnectAsync(open.Host, open.Port, timeout.Token);
                                tunnels[open.Id] = target;
                                await SendAsync(stream, sendLock, "tunnel_ok",
                                    new TunnelIdMsg { Id = open.Id }, ct: ct);
                                _ = Task.Run(() => PumpTunnelAsync(target, open.Id), CancellationToken.None);
                            }
                            catch (Exception ex)
                            {
                                try
                                {
                                    await SendAsync(stream, sendLock, "tunnel_error",
                                        new TunnelErrorMsg { Id = open.Id, Message = ex.Message }, ct: ct);
                                }
                                catch { }
                            }
                        }, CancellationToken.None);
                        break;
                    }
                    case "tunnel_data":
                    {
                        var data = env.Get<TunnelDataMsg>();
                        if (data is not null && env.Binary is { Length: > 0 } &&
                            tunnels.TryGetValue(data.Id, out var target))
                        {
                            try { await target.GetStream().WriteAsync(env.Binary, ct); }
                            catch (Exception ex) { Log.Write("Host Linux túnel escritura: " + ex.Message); }
                        }
                        break;
                    }
                    case "tunnel_close":
                    {
                        var close = env.Get<TunnelIdMsg>();
                        if (close is not null && tunnels.TryRemove(close.Id, out var target))
                        {
                            try { target.Dispose(); } catch { }
                            await SendAsync(stream, sendLock, "tunnel_closed",
                                new TunnelIdMsg { Id = close.Id }, ct: ct);
                        }
                        break;
                    }
                    case "rtunnel_start":
                    {
                        var request = env.Get<ReverseTunnelStartMsg>();
                        if (request is null) break;
                        if (!perms.TcpTunnel || request.ListenPort is < 1 or > 65535 ||
                            reverseListeners.ContainsKey(request.Id))
                        {
                            await SendAsync(stream, sendLock, "rtunnel_error", new ReverseTunnelErrorMsg
                            {
                                Id = request.Id,
                                Message = !perms.TcpTunnel
                                    ? "permiso de túnel TCP no concedido"
                                    : "puerto no válido o túnel ya activo"
                            }, ct: ct);
                            break;
                        }
                        try
                        {
                            var listener = new TcpListener(IPAddress.Loopback, request.ListenPort);
                            listener.Start();
                            reverseListeners[request.Id] = listener;
                            _ = Task.Run(() => ReverseAcceptLoopAsync(request.Id, listener), CancellationToken.None);
                            await SendAsync(stream, sendLock, "rtunnel_ok",
                                new TunnelIdMsg { Id = request.Id }, ct: ct);
                        }
                        catch (Exception ex)
                        {
                            await SendAsync(stream, sendLock, "rtunnel_error",
                                new ReverseTunnelErrorMsg { Id = request.Id, Message = ex.Message }, ct: ct);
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
                    case "shell_start":
                    {
                        var request = env.Get<ShellMsg>();
                        if (!perms.RemoteShell)
                        {
                            await SendAsync(stream, sendLock, "shell_output",
                                new ShellOutputMsg { Text = "[Remote Shell no permitido por el host]\r\n" }, ct: ct);
                            break;
                        }
                        if (shell is not null) break;
                        try
                        {
                            var requested = (request?.Shell ?? "bash").Trim().ToLowerInvariant();
                            var file = requested == "sh" ? "/bin/sh" : "/bin/bash";
                            var psi = new ProcessStartInfo(file)
                            {
                                UseShellExecute = false,
                                RedirectStandardInput = true,
                                RedirectStandardOutput = true,
                                RedirectStandardError = true,
                                CreateNoWindow = true
                            };
                            var process = Process.Start(psi)
                                ?? throw new InvalidOperationException("No se pudo iniciar " + file);
                            shell = process;
                            _ = Task.Run(() => PumpShellReaderAsync(process, process.StandardOutput), CancellationToken.None);
                            _ = Task.Run(() => PumpShellReaderAsync(process, process.StandardError), CancellationToken.None);
                            await SendAsync(stream, sendLock, "shell_output",
                                new ShellOutputMsg { Text = "[Shell: " + file + "]\r\n" }, ct: ct);
                        }
                        catch (Exception ex)
                        {
                            await SendAsync(stream, sendLock, "shell_output",
                                new ShellOutputMsg { Text = "[Error: " + ex.Message + "]\r\n" }, ct: ct);
                        }
                        break;
                    }
                    case "shell_input":
                    {
                        var input = env.Get<ShellMsg>();
                        if (shell is null || input is null || !perms.RemoteShell) break;
                        var text = (input.Text ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
                        lock (shellGate)
                        {
                            try
                            {
                                shell.StandardInput.Write(text);
                                shell.StandardInput.Flush();
                            }
                            catch (Exception ex) { Log.Write("Host Linux shell entrada: " + ex.Message); }
                        }
                        break;
                    }
                    case "shell_stop":
                        lock (shellGate)
                        {
                            if (shell is not null)
                            {
                                try { shell.Kill(true); } catch { }
                                try { shell.Dispose(); } catch { }
                                shell = null;
                            }
                        }
                        break;
                    case "bye":
                        return;
                    case "mic_start":
                        if (perms.Sound)
                            micPlayer ??= LinuxAudioPlayback.TryStart(48000, 2);
                        break;
                    case "mic_stop":
                        micPlayer?.Dispose();
                        micPlayer = null;
                        break;
                    case "mic_block":
                        if (perms.Sound && env.Binary is { Length: > 0 })
                            micPlayer?.Write(env.Binary);
                        break;
                    case "audio_start":
                        if (perms.Sound && audioCapture is null)
                        {
                            var loopback = LinuxAudioCapture.TryStart((pcm, ts, seq) =>
                            {
                                _ = SendAsync(stream, sendLock, "audio_block",
                                    new AudioPacket { TimestampMs = ts, Sequence = seq }, pcm, ct);
                            }, "@DEFAULT_MONITOR@");
                            if (loopback is not null)
                            {
                                audioCapture = loopback;
                                _ = SendAsync(stream, sendLock, "audio_format",
                                    new AudioFormatMsg { Rate = 48000, Bits = 16, Channels = 2 }, null, ct);
                                Log.Write("Host Linux audio: loopback activo.");
                            }
                        }
                        break;
                    case "audio_stop":
                        audioCapture?.Dispose();
                        audioCapture = null;
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("Host Linux sesión: " + ex.Message);
        }
        finally
        {
            incoming?.Abort(keepPartial: true);
            incoming = null;
            micPlayer?.Dispose();
            audioCapture?.Dispose();
            lock (shellGate)
            {
                if (shell is not null)
                {
                    try { shell.Kill(true); } catch { }
                    try { shell.Dispose(); } catch { }
                    shell = null;
                }
            }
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
        }
    }

    private static async Task<SystemActionResult> ExecuteSystemActionAsync(string action, Permissions perms)
    {
        var allowed = action switch
        {
            "lock" or "logoff" or "switch_user" or "elevate" => perms.LockAccount,
            "restart" => perms.Restart,
            "sas" => perms.Sas,
            _ => false
        };
        if (!allowed)
        {
            return new SystemActionResult
            {
                Action = action, Ok = false, Message = "Permiso no concedido."
            };
        }

        (string File, string[] Args) command = action switch
        {
            "lock" => ("loginctl", new[] { "lock-session" }),
            "logoff" => ("gnome-session-quit", new[] { "--logout", "--no-prompt" }),
            "restart" => ("gnome-session-quit", new[] { "--reboot", "--no-prompt" }),
            _ => ("", Array.Empty<string>())
        };
        if (command.File.Length == 0)
        {
            return new SystemActionResult
            {
                Action = action, Ok = false,
                Message = "Acción no disponible en host Linux: " + action
            };
        }

        try
        {
            var psi = new ProcessStartInfo(command.File)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in command.Args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("No se pudo ejecutar " + command.File);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new SystemActionResult { Action = action, Ok = false, Message = "La acción tardó demasiado." };
            }
            var ok = process.ExitCode == 0;
            return new SystemActionResult
            {
                Action = action,
                Ok = ok,
                Message = ok
                    ? action switch
                    {
                        "lock" => "Equipo bloqueado.",
                        "logoff" => "Cerrando sesión del usuario.",
                        "restart" => "Reiniciando el equipo.",
                        _ => "Acción realizada."
                    }
                    : $"{command.File} terminó con código {process.ExitCode}."
            };
        }
        catch (Exception ex)
        {
            return new SystemActionResult { Action = action, Ok = false, Message = ex.Message };
        }
    }

    private static void ApplyInput(InputEvent e, MonitorDto m)
    {
        var x = m.Width > 0 ? (int)Math.Round(Math.Clamp(e.X, 0, 1) * (m.Width - 1)) : 0;
        var y = m.Height > 0 ? (int)Math.Round(Math.Clamp(e.Y, 0, 1) * (m.Height - 1)) : 0;
        switch (e.Kind)
        {
            case "move":
                LinuxInput.MoveTo(x, y);
                break;
            case "down":
            case "up":
                LinuxInput.MoveTo(x, y);
                LinuxInput.Button(e.Button, e.Kind == "down");
                break;
            case "wheel":
                LinuxInput.Wheel(e.Delta);
                break;
            case "key":
                LinuxInput.Key(e.Vk, e.Down);
                break;
        }
    }

    private static async Task SendAsync(Stream stream, SemaphoreSlim sendLock, string type,
        object? payload = null, byte[]? binary = null, CancellationToken ct = default)
    {
        await sendLock.WaitAsync(ct);
        try
        {
            await Protocol.SendAsync(stream, type, payload, binary, ct);
        }
        finally
        {
            sendLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        if (_acceptTask is not null)
        {
            try { await _acceptTask; } catch { }
        }
        if (_udpListener is not null)
        {
            try { await _udpListener.DisposeAsync(); } catch { }
            _udpListener = null;
        }
        _cts?.Dispose();
        await Task.CompletedTask;
    }
}

internal static class TopLevelClipboard
{
    public static void SetTextAsync(string text)
    {
        try
        {
            var window = Avalonia.Application.Current?.ApplicationLifetime is
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow
                : null;
            if (window?.Clipboard is not null) _ = window.Clipboard.SetTextAsync(text);
        }
        catch { }
    }
}
