// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net.Sockets;
using System.Text;

namespace MiDesk.Services;

/// <summary>
/// Cliente del relay: mantiene el equipo registrado por ID y empareja sesiones
/// cuando la conexión directa no es posible (internet, NAT).
/// </summary>
public sealed class RelayClient : IAsyncDisposable
{
    private readonly AppConfig _config;
    private readonly Func<Stream, string, Task> _onIncoming;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly SemaphoreSlim _controlSend = new(1, 1);
    private Stream? _control;
    private int _status;
    private int _failures;
    private const int ControlLineLimit = 16 * 1024;
    private const int NewsLineLimit = 700 * 1024;
    private const int MaxEncodedAlias = 800;
    private const int MaxEncodedText = 8192;

    public int UdpLocalPort { get; private set; }
    public int UdpPublicPort { get; private set; }
    public string UdpPublicIp { get; private set; } = "";

    public void SetUdpInfo(string publicIp, int publicPort, int localPort)
    {
        var changed = UdpLocalPort != localPort || UdpPublicPort != publicPort ||
                      !string.Equals(UdpPublicIp, publicIp, StringComparison.Ordinal);
        UdpLocalPort = localPort;
        UdpPublicPort = publicPort;
        UdpPublicIp = publicIp ?? "";
        if (changed && Connected) _ = SendUdpInfoAsync();
    }

    public RelayClient(AppConfig config, Func<Stream, string, Task> onIncoming)
    {
        _config = config;
        _onIncoming = onIncoming;
    }

    public bool Enabled => !string.IsNullOrWhiteSpace(Host) && Port > 0;
    public string Endpoint => $"{Host}:{Port}";
    public bool Connected => Volatile.Read(ref _status) == 1;

    /// <summary>Relay concreto cuando el pool usa varios; vacío = el de la configuración.</summary>
    public string HostOverride { get; init; } = "";
    public int PortOverride { get; init; }

    private string Host => string.IsNullOrWhiteSpace(HostOverride) ? _config.RelayHost : HostOverride;
    private int Port => PortOverride > 0 ? PortOverride : _config.RelayPort;

    /// <summary>Si es false, el relay no publica candidato P2P (solo sesiones por relay).</summary>
    public bool AdvertiseCandidate { get; set; } = true;

    /// <summary>Puerto directo publicado (puede diferir del local si UPnP lo remapea).</summary>
    public int AdvertisedPort { get; set; }

    /// <summary>IP pública que el host anuncia al relay (necesaria tras hairpin NAT).</summary>
    public string AdvertisedPublicIp { get; set; } = "";

    public event Action? StatusChanged;
    public event Action<Invitation>? InvitationReceived;

    public void Start()
    {
        if (!Enabled) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ControlLoopAsync(_cts.Token));
    }

    private void SetStatus(bool connected)
    {
        var v = connected ? 1 : 0;
        if (Interlocked.Exchange(ref _status, v) != v)
            StatusChanged?.Invoke();
    }

    /// <summary>Tras un relay que no entiende la prueba de identidad se vuelve al REG clásico.</summary>
    private bool _legacyRegistration;
    private DateTime _legacyUntil;

    /// <summary>
    /// Pasa a modo clásico un tiempo limitado: un fallo transitorio (timeout al leer
    /// el nonce) no debe desactivar la prueba de identidad para siempre.
    /// </summary>
    private void DegradeToLegacy()
    {
        _legacyRegistration = true;
        _legacyUntil = DateTime.UtcNow.AddMinutes(1);
    }

    private async Task ControlLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            // Cumplido el plazo, se vuelve a intentar con prueba de identidad.
            if (_legacyRegistration && DateTime.UtcNow > _legacyUntil) _legacyRegistration = false;
            Stream? s = null;
            try
            {
                s = await ProxyService.ConnectAsync(Host, Port, _config, ct);
                var advertisedPort = !AdvertiseCandidate ? 0 : (AdvertisedPort > 0 ? AdvertisedPort : _config.ListenPort);
                // Los campos vacíos van como «-» para que el certificado no se desplace de posición.
                var lan = NetUtil.LocalIPv4();
                var pub = System.Net.IPAddress.TryParse(AdvertisedPublicIp, out _) ? AdvertisedPublicIp : "-";
                var reg = $"REG {_config.Id} {SecureTransport.LocalFingerprint} {advertisedPort} {(lan.Length > 0 ? lan : "-")} {pub}";
                await NetUtil.WriteLineAsync(s,
                    _legacyRegistration ? reg : reg + " " + SecureTransport.PublicCertificateBase64, ct);
                if (!_legacyRegistration)
                {
                    // Prueba de identidad: el relay manda un nonce y el equipo lo firma.
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    handshake.CancelAfter(TimeSpan.FromSeconds(8));
                    string challenge;
                    try
                    {
                        challenge = (await NetUtil.ReadLineAsync(s, ControlLineLimit, handshake.Token)).Trim();
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or OperationCanceledException)
                    {
                        // Relay antiguo (cierra la conexión o no responde): se reintenta sin prueba.
                        DegradeToLegacy();
                        Log.Write("Relay sin prueba de identidad; se reintenta en modo clásico: " + ex.Message);
                        throw;
                    }
                    if (!challenge.StartsWith("NONCE ", StringComparison.Ordinal))
                    {
                        // Un ERROR explícito no se degrada: es un rechazo real del relay.
                        if (challenge.StartsWith("ERROR ", StringComparison.Ordinal))
                            throw new InvalidOperationException("El relay rechazó el registro: " + challenge);
                        DegradeToLegacy();
                        throw new InvalidOperationException("El relay no pidió prueba de identidad.");
                    }
                    var nonce = Convert.FromBase64String(challenge[6..].Trim());
                    await NetUtil.WriteLineAsync(s,
                        "PROOF " + Convert.ToBase64String(SecureTransport.Sign(nonce)), ct);
                    var answer = (await NetUtil.ReadLineAsync(s, ControlLineLimit, handshake.Token)).Trim();
                    if (answer != "OK")
                        throw new InvalidOperationException("El relay rechazó la prueba de identidad: " + answer);
                }
                await WriteUdpInfoAsync(s, ct);
                _control = s;
                SetStatus(true);
                _failures = 0;
                Log.Write($"Relay conectado ({Endpoint}) como {_config.Id}");

                while (!ct.IsCancellationRequested)
                {
                    var line = await NetUtil.ReadLineAsync(s, ControlLineLimit, ct);
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[0] == "RING")
                        _ = Task.Run(() => AcceptRingAsync(parts[1], ct), ct);
                    else if (parts.Length == 2 && parts[0] == "ERROR")
                    {
                        Log.Write($"Relay rechazó el registro ({Endpoint}): {line}");
                    }
                    else if (parts.Length == 4 && parts[0] == "INVITE")
                    {
                        var fromId = parts[1];
                        if (fromId.Length is 0 or > 64) continue;
                        if (parts[2].Length > MaxEncodedAlias || parts[3].Length > MaxEncodedText) continue;
                        var invitation = new Invitation
                        {
                            FromId = fromId,
                            FromAlias = DecodeField(parts[2]),
                            Text = DecodeField(parts[3]),
                            ReceivedAt = DateTime.Now
                        };
                        _ = Task.Run(() =>
                        {
                            try { InvitationReceived?.Invoke(invitation); }
                            catch (Exception ex) { Log.Write("Invitación: " + ex.Message); }
                        }, ct);
                    }
                }
            }
            catch (Exception ex)
            {
                // Sin conexión no se anota cada intento: el primero y luego cada 10.
                if (!ct.IsCancellationRequested)
                {
                    _failures++;
                    if (_failures == 1 || _failures % 10 == 0)
                        Log.Write($"Relay {Endpoint}: sin conexión (intento {_failures}): {ex.Message}");
                }
            }
            finally
            {
                _control = null;
                SetStatus(false);
                s?.Dispose();
            }

            try { await Task.Delay(3000, ct); } catch { }
        }
    }

    private async Task WriteUdpInfoAsync(Stream stream, CancellationToken ct)
    {
        if (UdpLocalPort <= 0) return;
        var ip = string.IsNullOrWhiteSpace(UdpPublicIp) ? "-" : UdpPublicIp;
        await NetUtil.WriteLineAsync(stream,
            $"UDPINFO {ip} {UdpPublicPort} {UdpLocalPort}", ct).ConfigureAwait(false);
    }

    private async Task SendUdpInfoAsync()
    {
        var stream = _control;
        if (stream is null) return;
        try
        {
            await _controlSend.WaitAsync().ConfigureAwait(false);
            try
            {
                await WriteUdpInfoAsync(stream, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _controlSend.Release();
            }
        }
        catch
        {
            // la conexión de control se reconectará
        }
    }

    private async Task AcceptRingAsync(string token, CancellationToken ct)
    {
        Stream? stream = null;
        try
        {
            stream = await ProxyService.ConnectAsync(Host, Port, _config, ct);
            await NetUtil.WriteLineAsync(stream, $"PAIR {token}", ct);
            await _onIncoming(stream, "relay:" + token);
        }
        catch (Exception ex) { Log.Write("Relay RING: " + ex.Message); }
        finally
        {
            try { stream?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Pide al relay el endpoint directo publicado por el host. Devuelve null si
    /// el relay no lo conoce o el host no anunció puerto.
    /// </summary>
    public async Task<P2pCandidate?> GetCandidateAsync(string id, CancellationToken ct)
    {
        if (!Enabled || !IsSafeId(id)) return null;

        using var signal = new BufferedStream(await ProxyService.ConnectAsync(Host, Port, _config, ct), 8192);
        await NetUtil.WriteLineAsync(signal, $"CANDIDATES {id}", ct);
        var line = await NetUtil.ReadLineAsync(signal, ControlLineLimit, ct);
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || parts[0] != "CANDIDATES") return null;

        var fingerprint = parts[1];
        if (!SecureTransport.IsValidFingerprint(fingerprint)) return null;
        if (!int.TryParse(parts[3], out var port) || port is <= 0 or > 65535) return null;

        var lan = parts.Length >= 5 ? parts[4] : "";
        var udpHost = "";
        var udpPort = 0;
        var udpLocal = 0;
        if (parts.Length >= 9)
        {
            if (parts[6] != "-" && IPAddress.TryParse(parts[6], out _)) udpHost = parts[6];
            _ = int.TryParse(parts[7], out udpPort);
            _ = int.TryParse(parts[8], out udpLocal);
        }
        return new P2pCandidate(fingerprint, parts[2], port, lan, udpHost, udpPort, lan, udpLocal);
    }

    /// <summary>
    /// Pide al relay una sesión contra el ID indicado y devuelve el flujo emparejado
    /// junto con la huella TLS publicada por el host.
    /// </summary>
    public async Task<(Stream Stream, string Fingerprint)> ConnectAsync(string id, CancellationToken ct)
    {
        if (!IsSafeId(id)) throw new ArgumentException("ID no válido.", nameof(id));
        using var signal = new BufferedStream(await ProxyService.ConnectAsync(Host, Port, _config, ct), 8192);
        await NetUtil.WriteLineAsync(signal, $"CONNECT {id}", ct);
        var line = await NetUtil.ReadLineAsync(signal, ControlLineLimit, ct);

        if (!line.StartsWith("PAIRED ", StringComparison.Ordinal))
            throw new InvalidOperationException(line == "OFFLINE"
                ? "Ese equipo no está conectado al relay."
                : "Relay: " + line);

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var token = parts.Length >= 2 ? parts[1] : "";
        var fingerprint = parts.Length >= 3 ? parts[2] : "";
        if (token.Length is 0 or > 128)
            throw new InvalidOperationException("El relay no devolvió un token válido.");
        if (!SecureTransport.IsValidFingerprint(fingerprint))
            throw new InvalidOperationException("El relay no publicó una huella de certificado válida.");

        var data = await ProxyService.ConnectAsync(Host, Port, _config, ct);
        try
        {
            await NetUtil.WriteLineAsync(data, $"PAIR {token}", ct);
            return (data, fingerprint);
        }
        catch
        {
            try { await data.DisposeAsync(); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Envía una invitación al equipo indicado a través de este relay.
    /// Devuelve true si el relay confirmó la entrega al equipo destino.
    /// </summary>
    public async Task<bool> SendInvitationAsync(string fromId, string toId, string fromAlias,
        string text, CancellationToken ct)
    {
        if (!Enabled) return false;
        if (!IsSafeId(fromId) || !IsSafeId(toId)) return false;
        var aliasField = EncodeField(fromAlias);
        var textField = EncodeField(text);
        if (aliasField.Length > MaxEncodedAlias || textField.Length > MaxEncodedText) return false;

        using var signal = new BufferedStream(await ProxyService.ConnectAsync(Host, Port, _config, ct), 8192);
        await NetUtil.WriteLineAsync(signal,
            $"INVITE {fromId} {toId} {aliasField} {textField}", ct);
        var line = await NetUtil.ReadLineAsync(signal, ControlLineLimit, ct);
        return line.Trim() == "SENT";
    }

    private static bool IsSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || id is "." or "..") return false;
        foreach (var c in id)
        {
            var ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// Pregunta al relay si un equipo está conectado.
    /// Devuelve true/false según su respuesta, o null si no se pudo saber.
    /// </summary>
    public async Task<bool?> IsOnlineAsync(string id, CancellationToken ct)
    {
        if (!Enabled || !IsSafeId(id)) return null;

        using var signal = new BufferedStream(await ProxyService.ConnectAsync(Host, Port, _config, ct), 8192);
        await NetUtil.WriteLineAsync(signal, "ONLINE " + id, ct);
        var line = (await NetUtil.ReadLineAsync(signal, ControlLineLimit, ct)).Trim();
        return line switch
        {
            "ONLINE 1" => true,
            "ONLINE 0" => false,
            _ => null
        };
    }

    /// <summary>Pide el fichero de noticias del relay (JSON) o null si no respondió.</summary>
    public async Task<string?> GetNewsJsonAsync(CancellationToken ct)
    {
        if (!Enabled) return null;

        using var signal = new BufferedStream(await ProxyService.ConnectAsync(Host, Port, _config, ct), 8192);
        await NetUtil.WriteLineAsync(signal, "NEWS", ct);
        string line;
        try
        {
            line = await NetUtil.ReadLineAsync(signal, NewsLineLimit, ct);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        if (!line.StartsWith("NEWS ", StringComparison.Ordinal)) return null;

        var payload = line[5..].Trim();
        if (payload == "-") return "";
        if (payload.Length == 0 || payload.Length > 512 * 1024) return null;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        }
        catch
        {
            return null;
        }
    }

    private static string EncodeField(string value) =>
        value.Length == 0 ? "-" : Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string DecodeField(string value)
    {
        if (value.Length == 0 || value == "-") return "";
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
        catch
        {
            return "";
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        try { _control?.Dispose(); } catch { }
        if (_loop is not null) { try { await _loop; } catch { } }
        _loop = null;
        _cts?.Dispose();
        _cts = null;
        await Task.CompletedTask;
    }

    /// <summary>Reconecta el control para volver a registrar ID, puerto e IP pública.</summary>
    public async Task RestartAsync()
    {
        var oldCts = _cts;
        var oldLoop = _loop;
        _cts = null;
        _loop = null;
        oldCts?.Cancel();
        try { _control?.Dispose(); } catch { }
        if (oldLoop is not null)
        {
            try { await oldLoop; } catch { }
        }
        oldCts?.Dispose();
        Start();
    }
}

public sealed record P2pCandidate(string Fingerprint, string PublicHost, int Port, string LanHost,
    string UdpHost = "", int UdpPort = 0, string UdpLanHost = "", int UdpLanPort = 0);

