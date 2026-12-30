using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Android.App;
using Avalonia.Threading;
using MiDesk;
using MiDesk.Services;

namespace MiDesk.Droid;

/// <summary>Solicitud de conexión entrante que el usuario debe aceptar en el móvil.</summary>
public sealed class AndroidIncomingRequest
{
    public string RemoteId { get; init; } = "";
    public string RemoteAlias { get; init; } = "";
    public string Label { get; init; } = "";
    /// <summary>Permisos elegidos por el usuario al aceptar (null = los predeterminados).</summary>
    public Permissions? Granted { get; set; }
    public TaskCompletionSource<bool> Decision { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// Lado host para Android: acepta invitados por el relay, envía la captura de
/// MediaProjection e inyecta la entrada con el servicio de accesibilidad.
/// Mismo protocolo en el cable que RemoteHost (Windows).
/// </summary>
public sealed class AndroidHost
{
    private readonly AppConfig _config;
    private static readonly AuthThrottle _authThrottle = new();

    public event Action<AndroidIncomingRequest>? Incoming;
    public event Action<string>? ChatReceived;

    /// <summary>Envía un mensaje de chat al invitado durante la sesión (null si no hay).</summary>
    public Func<string, Task>? SendChatAsync { get; private set; }

    public AndroidHost(AppConfig config) => _config = config;

    public async Task HandleStreamAsync(Stream stream, string label, CancellationToken outer = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var sendLock = new SemaphoreSlim(1, 1);
        Channel<(byte[] Jpeg, int Width, int Height)>? frames = null;
        Action<byte[], int, int>? onFrame = null;
        var acquired = false;
        try
        {
            using (var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
            {
                tlsCts.CancelAfter(TimeSpan.FromSeconds(15));
                stream = await SecureTransport.ServerAsync(stream, tlsCts.Token);
            }
            cts.CancelAfter(TimeSpan.FromSeconds(150));

            var hello = await Protocol.ReceiveAsync(stream, maxJson: 16 * 1024, maxBinary: 0, ct: cts.Token);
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

            // Una sola sesión activa: el estado de entrada (botones, mayúsculas, cursor)
            // es de esta instancia y dos invitados a la vez se lo pisaban entre sí.
            // Solo se libera en el `finally` si esta conexión fue la que lo adquirió.
            acquired = Interlocked.CompareExchange(ref _busy, 1, 0) == 0;
            if (!acquired)
            {
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "ya hay una sesión activa" }, ct: cts.Token);
                return;
            }

            // Si el 2FA está activado sin secreto se pide igualmente y falla al verificar
            // (falla cerrado en vez de omitir el segundo factor).
            var need2fa = _config.TwoFactorEnabled;
            await Protocol.SendAsync(stream, "challenge", new ChallengeInfo
            {
                Salt = _config.PasswordSalt,
                NeedPassword = IdentityService.HasPassword(_config),
                NeedTwoFactor = need2fa
            }, ct: cts.Token);

            var auth = await Protocol.ReceiveAsync(stream, maxJson: 8 * 1024, maxBinary: 0, ct: cts.Token);
            var ah = auth.Get<AuthInfo>() ?? new AuthInfo();
            // Misma protección contra fuerza bruta que los hosts de escritorio.
            var authKey = AuthThrottle.KeyFor(label);
            if (_authThrottle.IsBlocked(authKey))
            {
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "demasiados intentos fallidos; espere un minuto" }, ct: cts.Token);
                return;
            }
            if (IdentityService.HasPassword(_config))
            {
                bool ok;
                try
                {
                    ok = CryptographicOperations.FixedTimeEquals(
                        Convert.FromBase64String(ah.Hash),
                        Convert.FromBase64String(_config.PasswordHash));
                }
                catch { ok = false; }
                if (!ok)
                {
                    var delay = _authThrottle.RegisterFailure(authKey);
                    try { await Task.Delay(delay, cts.Token); } catch { }
                    await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "contraseña incorrecta" }, ct: cts.Token);
                    return;
                }
                _authThrottle.Reset(authKey);
            }
            if (need2fa && !TotpService.Verify(_config.TwoFactorSecret, ah.Code, DateTime.UtcNow, preventReplay: true))
            {
                var delay = _authThrottle.RegisterFailure(authKey);
                try { await Task.Delay(delay, cts.Token); } catch { }
                await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "código 2FA incorrecto" }, ct: cts.Token);
                return;
            }

            var handler = Incoming;
            if (handler is null)
            {
                await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "sin interfaz" }, ct: cts.Token);
                return;
            }
            if (ScreenShareService.Current is null)
            {
                await Protocol.SendAsync(stream, "rejected",
                    new RejectInfo { Reason = "el móvil no está compartiendo la pantalla" }, ct: cts.Token);
                return;
            }
            var request = new AndroidIncomingRequest { RemoteId = hi.Id, RemoteAlias = hi.Alias, Label = label };
            handler(request);
            bool accept;
            try { accept = await request.Decision.Task.WaitAsync(TimeSpan.FromSeconds(120), cts.Token); }
            catch { accept = false; }
            if (!accept)
            {
                await Protocol.SendAsync(stream, "rejected", new RejectInfo { Reason = "rechazado" }, ct: cts.Token);
                return;
            }

            // Permisos elegidos en el diálogo; si no hay, los recordados del equipo o los predeterminados.
            var perms = (request.Granted ?? ConfigStore.LoadPermissionsFor(hi.Id) ?? _config.DefaultPermissions).Clone();
            // El tiempo límite era solo para el handshake; una vez aceptada, la sesión queda abierta.
            cts.CancelAfter(Timeout.Infinite);
            await Protocol.SendAsync(stream, "accepted", new AcceptedInfo
            {
                Permissions = perms,
                Id = _config.Id,
                Alias = _config.Alias,
                Name = global::Android.OS.Build.Model ?? "Android"
            }, ct: cts.Token);

            // Si el control está desactivado en este equipo, el invitado debe saberlo
            // en vez de mover el ratón sin efecto.
            if (MainActivity.Current?.IsAccessibilityServiceEnabled() != true)
            {
                try
                {
                    await Protocol.SendAsync(stream, "chat", new ChatMsg
                    {
                        Text = LocalizationService.T(
                            "Aviso: este equipo no tiene activado el control remoto (servicio de accesibilidad). Solo se puede ver la pantalla.")
                    }, ct: cts.Token);
                }
                catch { }
            }

            var metrics = (MainActivity.Current?.Resources?.DisplayMetrics) ?? null;
            var width = metrics?.WidthPixels ?? 1080;
            var height = metrics?.HeightPixels ?? 2400;
            await Protocol.SendAsync(stream, "monitors",
                new List<MonitorDto> { new() { Index = 0, Name = "Pantalla", Width = width, Height = height } },
                ct: cts.Token);

            // Fondo de escritorio del equipo, para la miniatura de «Sesiones recientes».
            try
            {
                var wallpaper = AndroidWallpaper.Thumbnail();
                if (wallpaper is { Length: > 0 })
                {
                    Android.Util.Log.Info("MiDesk", $"Fondo enviado: {wallpaper.Length} bytes");
                    await Protocol.SendAsync(stream, "wallpaper", binary: wallpaper, ct: cts.Token);
                }
                else
                {
                    Android.Util.Log.Info("MiDesk", "Sin fondo del sistema para enviar");
                }
            }
            catch
            {
                // la miniatura es opcional: nunca debe impedir la sesión
            }

            // Fotogramas de la proyección (se descartan si el envío va lento).
            frames = Channel.CreateBounded<(byte[], int, int)>(
                new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
            var queue = frames;
            onFrame = (jpeg, w, h) => queue.Writer.TryWrite((jpeg, w, h));
            // Sin permiso de pantalla no se envían fotogramas.
            if (perms.Screen)
            {
                ScreenShareService.FrameReady += onFrame;
                // Si la pantalla no cambia, el espectador nuevo se quedaría en negro:
                // se le reenvía el último fotograma en cuanto se suscribe.
                ScreenShareService.Current?.ResendLastFrame();
            }

            _ = Task.Run(async () =>
            {
                await foreach (var (jpeg, w, h) in frames.Reader.ReadAllAsync(cts.Token))
                {
                    try
                    {
                        await sendLock.WaitAsync(cts.Token);
                        try
                        {
                            await Protocol.SendAsync(stream, "frame",
                                new FrameInfo { Monitor = 0, Width = w, Height = h }, jpeg, cts.Token);
                        }
                        finally { sendLock.Release(); }
                    }
                    catch { break; }
                }
            }, cts.Token);

            // Entrada y mensajes del invitado.
            SendChatAsync = async text =>
            {
                await sendLock.WaitAsync(cts.Token);
                try { await Protocol.SendAsync(stream, "chat", new ChatMsg { Text = text }, ct: cts.Token); }
                finally { sendLock.Release(); }
            };
            while (!cts.IsCancellationRequested)
            {
                var msg = await Protocol.ReceiveAsync(stream, maxJson: 64 * 1024, maxBinary: 4 * 1024 * 1024, ct: cts.Token);
                switch (msg.Type)
                {
                    case "input":
                        // Se mapea con el tamaño real del fotograma, que es el espacio
                        // de coordenadas que ve el invitado (no el DisplayMetrics inicial).
                        // Sin permiso de control no se inyecta entrada.
                        if (perms.Control && msg.Get<InputEvent>() is { } input)
                            ApplyInput(input);
                        break;
                    case "chat":
                        if (msg.Get<ChatMsg>() is { } chat)
                            Dispatcher.UIThread.Post(() => ChatReceived?.Invoke(chat.Text));
                        break;
                    case "clipboard":
                        if (perms.Clipboard && msg.Get<ChatMsg>() is { } clip)
                        {
                            // El portapapeles remoto se aplica directamente en este equipo.
                            SetClipboard(clip.Text);
                        }
                        break;
                    case "bye":
                        // El invitado cierra la sesión: se termina en vez de quedarse bloqueado.
                        return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Write("Host Android: " + ex.Message);
        }
        finally
        {
            if (acquired)
            {
                SendChatAsync = null;
                if (onFrame is not null) ScreenShareService.FrameReady -= onFrame;
                frames?.Writer.TryComplete();
                Interlocked.Exchange(ref _busy, 0);
            }
            sendLock.Dispose();
        }
    }

    private int _busy;

    private TcpListener? _lanListener;
    private CancellationTokenSource? _lanCts;
    // Máximo de conexiones LAN atendidas a la vez: cualquiera en la red puede
    // abrir conexiones y sin tope agotaría la memoria del móvil.
    private readonly SemaphoreSlim _lanSlots = new(8, 8);

    /// <summary>
    /// Escucha conexiones directas en la red local (mismo protocolo que por relay).
    /// Sin esto todo el tráfico del móvil iba por el relay de internet incluso estando
    /// en la misma red, con mucho retardo.
    /// </summary>
    public void StartLan()
    {
        if (_lanCts is not null) return;
        _lanCts = new CancellationTokenSource();
        _ = Task.Run(() => ListenLanAsync(_lanCts.Token));
    }

    private async Task ListenLanAsync(CancellationToken ct)
    {
        // Al reabrir la app desde recientes, la vista anterior puede tener el puerto
        // unos instantes: se reintenta en vez de quedarse sin escucha para siempre.
        const int attempts = 10;
        for (var attempt = 1; attempt <= attempts && !ct.IsCancellationRequested; attempt++)
        {
            var listener = new TcpListener(IPAddress.Any, _config.ListenPort);
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                try { listener.Stop(); } catch { }
                if (attempt == attempts)
                {
                    Log.Write($"Host Android LAN: no se pudo abrir el puerto {_config.ListenPort}: {ex.Message}");
                    return;
                }
                try { await Task.Delay(500, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            _lanListener = listener;
            if (ct.IsCancellationRequested)
            {
                // Se cerró justo entre el bind y la asignación: no dejar el puerto abierto.
                try { listener.Stop(); } catch { }
                _lanListener = null;
                return;
            }
            Log.Write($"Host Android escuchando en LAN (puerto {_config.ListenPort}).");
            await AcceptLanAsync(listener, ct).ConfigureAwait(false);
            return;
        }
    }

    public void StopLan()
    {
        try { _lanCts?.Cancel(); } catch { }
        try { _lanListener?.Stop(); } catch { }
        _lanListener = null;
        _lanCts = null;
    }

    private async Task AcceptLanAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception)
            {
                if (ct.IsCancellationRequested) return;
                continue;
            }
            var label = client.Client.RemoteEndPoint?.ToString() ?? "LAN";
            // Sin hueco libre se rechaza en el acto (no se acumulan tareas ni TLS).
            if (!_lanSlots.Wait(0, CancellationToken.None))
            {
                try { client.Dispose(); } catch { }
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                        await HandleStreamAsync(client.GetStream(), label, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Write("Host Android LAN: " + ex.Message);
                }
                finally
                {
                    _lanSlots.Release();
                }
            }, CancellationToken.None);
        }
    }

    private double _downX, _downY;
    private bool _isDown;
    private bool _shift;
    private float _lastX, _lastY;

    private void ApplyInput(InputEvent e)
    {
        var service = MiDeskAccessibilityService.Instance;
        if (service is null) return;
        // El espacio de inyección es el display real en su rotación actual.
        var real = ScreenShareService.RealMetrics();
        int width = real.WidthPixels;
        int height = real.HeightPixels;
        // El fotograma mostrado puede ser de otra orientación (el espejo se congela
        // mientras el móvil gira): se ajusta la rotación antes de escalar.
        var nx = Math.Clamp(e.X, 0, 1);
        var ny = Math.Clamp(e.Y, 0, 1);
        if (ScreenShareService.FrameWidth > 0)
        {
            var delta = ((ScreenShareService.CurrentRotationDegrees() - ScreenShareService.FrameRotation) % 360 + 360) % 360;
            (nx, ny) = delta switch
            {
                90 => (1 - ny, nx),
                180 => (1 - nx, 1 - ny),
                270 => (ny, 1 - nx),
                _ => (nx, ny)
            };
        }
        var x = (float)Math.Round(nx * (width - 1));
        var y = (float)Math.Round(ny * (height - 1));
        global::Android.Util.Log.Info("MiDesk",
            $"input kind={e.Kind} norm=({e.X:F3},{e.Y:F3}) real={width}x{height} frame={ScreenShareService.FrameWidth}x{ScreenShareService.FrameHeight} -> ({x},{y})");
        switch (e.Kind)
        {
            case "down":
                _downX = x; _downY = y; _isDown = true; _lastX = x; _lastY = y;
                break;
            case "up":
                if (_isDown && Math.Abs(x - _downX) + Math.Abs(y - _downY) > 20)
                    service.Swipe((float)_downX, (float)_downY, x, y, 200);
                else if (!service.ClickAt((int)x, (int)y))
                    service.Tap(x, y);
                _isDown = false;
                _lastX = x; _lastY = y;
                break;
            case "move":
                _lastX = x; _lastY = y;
                break;
            case "wheel":
                // La rueda no trae coordenadas: se desplaza donde está el puntero.
                service.ScrollAt((int)_lastX, (int)_lastY, forward: e.Delta < 0);
                break;
            case "key":
                if (e.Vk is 0x10 or 0xA0 or 0xA1) { _shift = e.Down; break; } // Mayúsculas
                // La acción global solo en la pulsación (el soltar llegaría dos veces).
                if (e.Down && !service.TypeKey(e.Vk, _shift, e.Down)) service.PerformGlobalActionForKey(e.Vk);
                break;
        }
    }

    private static void SetClipboard(string text)
    {
        try
        {
            var context = global::Android.App.Application.Context;
            var manager = (global::Android.Content.ClipboardManager?)context.GetSystemService(global::Android.Content.Context.ClipboardService);
            manager?.PrimaryClip = global::Android.Content.ClipData.NewPlainText("MiDesk", text);
        }
        catch { }
    }
}
