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

    private const int MaxAuthFailures = 5;
    private static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AuthBlockDuration = TimeSpan.FromMinutes(1);
    private readonly object _authGate = new();
    private readonly Dictionary<string, (int Failures, DateTime First, DateTime BlockedUntil)> _authFailures = new();
    private readonly object _incomingGate = new();
    private int _incomingCount;
    private string _incomingId = "";
    private string _incomingAlias = "";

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
            }
        }
        IncomingSessionChanged?.Invoke();
    }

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

    public Func<string, string, string, Task<bool>>? IncomingConsent { get; set; }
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
                _ = Task.Run(async () =>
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

            var authKey = AuthKey(label, hi.Id);
            if (IsAuthBlocked(authKey))
            {
                Log.Write($"Host Linux: intento bloqueado desde {authKey}.");
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "demasiados intentos fallidos; espere un minuto" }, ct: cts.Token);
                return;
            }

            var needPassword = IdentityService.HasPassword(_config);
            var need2fa = _config.TwoFactorEnabled && !string.IsNullOrEmpty(_config.TwoFactorSecret);
            await Protocol.SendAsync(stream, "challenge", new ChallengeInfo
            {
                Salt = _config.PasswordSalt,
                NeedPassword = needPassword,
                NeedTwoFactor = need2fa
            }, ct: cts.Token);

            var auth = await Protocol.ReceiveAsync(stream, cts.Token);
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
            if (need2fa && !TotpService.Verify(_config.TwoFactorSecret, ah.Code, DateTime.UtcNow))
            {
                var delay = RegisterAuthFailure(authKey);
                try { await Task.Delay(delay, cts.Token); } catch { }
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "código 2FA incorrecto" }, ct: cts.Token);
                return;
            }
            lock (_authGate) _authFailures.Remove(authKey);

            var trusted = ConfigStore.IsTrustedId(_config, hi.Id);
            var auto = (_config.Unattended && _config.AccessMode == "always" && needPassword) || trusted;
            if (!auto)
            {
                var handler = IncomingConsent;
                if (handler is null)
                {
                    await Protocol.SendAsync(stream, "rejected",
                        new RejectInfo { Reason = "sin interfaz" }, ct: cts.Token);
                    return;
                }

                bool accepted;
                try
                {
                    accepted = await handler(hi.Id, hi.Alias, label)
                        .WaitAsync(TimeSpan.FromSeconds(120), cts.Token);
                }
                catch
                {
                    await Protocol.SendAsync(stream, "rejected",
                        new RejectInfo { Reason = "sin respuesta" }, ct: cts.Token);
                    return;
                }
                if (!accepted)
                {
                    await Protocol.SendAsync(stream, "rejected",
                        new RejectInfo { Reason = "rechazado" }, ct: cts.Token);
                    return;
                }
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
                var perms = _config.DefaultPermissions.Clone();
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

                BeginIncomingSession(hi.Id, hi.Alias);
                try
                {
                    using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    var captureTask = Task.Run(() =>
                        CaptureLoopAsync(stream, sendLock, capture, monitor, sessionCts.Token), sessionCts.Token);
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
        ILinuxCapture capture, MonitorDto monitor, CancellationToken ct)
    {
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
        FileStream? incoming = null;
        string? incomingPath = null;
        LinuxAudioPlayback? micPlayer = null;
        LinuxAudioCapture? audioCapture = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var env = await Protocol.ReceiveAsync(stream, ct);
                switch (env.Type)
                {
                    case "input":
                    {
                        var ev = env.Get<InputEvent>();
                        if (ev is not null && _config.ApplyRemoteInput) ApplyInput(ev, monitor);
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
                        if (clip is not null && _config.ApplyRemoteClipboard)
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
                        var dir = string.IsNullOrWhiteSpace(_config.DownloadDirectory)
                            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MiDesk")
                            : _config.DownloadDirectory;
                        Directory.CreateDirectory(dir);
                        incoming?.Dispose();
                        incomingPath = FileNames.UniquePath(dir, start.Name);
                        incoming = new FileStream(incomingPath, FileMode.Create, FileAccess.Write, FileShare.None);
                        break;
                    }
                    case "file_cancel":
                    {
                        if (incoming is not null)
                        {
                            incoming.Dispose();
                            incoming = null;
                            try { if (incomingPath is not null && File.Exists(incomingPath)) File.Delete(incomingPath); } catch { }
                            incomingPath = null;
                        }
                        break;
                    }
                    case "file_chunk":
                    {
                        var chunk = env.Get<FileChunkDto>();
                        if (incoming is not null && chunk is not null && env.Binary is { Length: > 0 })
                        {
                            incoming.Position = chunk.Offset;
                            await incoming.WriteAsync(env.Binary, ct);
                        }
                        break;
                    }
                    case "file_end":
                    {
                        incoming?.Dispose();
                        incoming = null;
                        if (incomingPath is not null) Status?.Invoke("Archivo recibido: " + incomingPath);
                        incomingPath = null;
                        break;
                    }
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
            var partial = incoming is not null && incomingPath is not null ? incomingPath : null;
            incoming?.Dispose();
            incoming = null;
            if (partial is not null)
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch { }
            }
            micPlayer?.Dispose();
            audioCapture?.Dispose();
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
