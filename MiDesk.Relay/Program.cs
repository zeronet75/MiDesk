// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

// Modo servicio de Windows: el servicio arranca este mismo ejecutable como hijo.
if (args.Length > 0 && args[0] == "--service")
{
    var servicePort = 7080;
    if (args.Length > 1 && (!int.TryParse(args[1], out servicePort) || servicePort is < 1 or > 65535))
    {
        Console.Error.WriteLine($"Puerto no válido para el servicio: '{args[1]}' (usa 1-65535).");
        Environment.Exit(1);
    }
    if (OperatingSystem.IsWindows())
    {
        RunWindowsService(servicePort);
    }
    else
    {
        Console.Error.WriteLine("El modo --service solo está disponible en Windows.");
    }
    return;
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static void RunWindowsService(int port) =>
    System.ServiceProcess.ServiceBase.Run(new MiDesk.Relay.RelayService(port));

var port = 7080;
// 0 = que el sistema elija un puerto libre (lo usan los tests); el resto, 1-65535.
if (args.Length > 0 && (!int.TryParse(args[0], out port) || port is < 0 or > 65535))
{
    Console.Error.WriteLine($"Puerto no válido: '{args[0]}' (usa 0-65535).");
    Environment.Exit(1);
}
var listener = new TcpListener(IPAddress.Any, port);
listener.Start();
var boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
Console.WriteLine($"[MiDesk.Relay] Escuchando en 0.0.0.0:{boundPort}");
Console.WriteLine("  REG <id>        → registro de un equipo");
Console.WriteLine("  CONNECT <id>    → solicitar sesión contra un equipo");
Console.WriteLine("  PAIR <token>    → conexión de datos emparejada");
Console.WriteLine("  INVITE ...      → reenviar una invitación a otro equipo");
Console.WriteLine("  NEWS            → noticias publicadas en news.json");
Console.WriteLine("  ONLINE <id>     → indica si un equipo está conectado");
Console.WriteLine();

const int MaxCommandLine = 16 * 1024;
const int MaxHosts = 4096;
const int MaxPending = 2048;
const int MaxPairs = 2048;
const int MaxConnections = 1024;
const int MaxCommandsPerWindow = 60;
const int RateWindowMs = 1000;

var hosts = new ConcurrentDictionary<string, HostEntry>();
var pending = new ConcurrentDictionary<string, byte>();
var pairs = new ConcurrentDictionary<string, (TcpClient? A, TcpClient? B)>();
var activeConnections = 0;
var rateGate = new object();
var pairGate = new object();
var commandRate = new Dictionary<string, (int Count, long WindowStart)>();

bool AllowCommand(IPAddress? address)
{
    if (address is null) return true;
    lock (rateGate)
    {
        var now = Environment.TickCount64;
        if (commandRate.Count > 1024)
        {
            foreach (var rateKey in commandRate.Where(pair => now - pair.Value.WindowStart > RateWindowMs * 2)
                         .Select(pair => pair.Key).ToList())
                commandRate.Remove(rateKey);
        }
        var key = address.ToString();
        if (commandRate.TryGetValue(key, out var state) && now - state.WindowStart < RateWindowMs)
        {
            if (state.Count >= MaxCommandsPerWindow) return false;
            commandRate[key] = (state.Count + 1, state.WindowStart);
            return true;
        }
        commandRate[key] = (1, now);
        return true;
    }
}

while (true)
{
    var client = await listener.AcceptTcpClientAsync();
    if (Interlocked.Increment(ref activeConnections) > MaxConnections)
    {
        Interlocked.Decrement(ref activeConnections);
        try { client.Dispose(); } catch { }
        continue;
    }
    _ = Task.Run(async () =>
    {
        try { await HandleAsync(client); }
        finally { Interlocked.Decrement(ref activeConnections); }
    });
}

// Detecta equipos caídos (suspensión, corte de red) sin esperar al timeout TCP
// por defecto: sondas de mantener vivo cada 30 s, 3 reintentos.
void EnableKeepAlive(TcpClient c)
{
    try
    {
        var socket = c.Client;
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
    }
    catch { }
}

async Task HandleAsync(TcpClient client)
{
    EnableKeepAlive(client);
    try
    {
        var stream = client.GetStream();
        var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var line = await ReadLineAsync(stream, readCts.Token, MaxCommandLine);
        if (!AllowCommand(remoteIp))
        {
            client.Dispose();
            return;
        }
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 7)
        {
            client.Dispose();
            return;
        }

        switch (parts[0])
        {
            case "REG":
            {
                if (parts.Length < 3)
                {
                    client.Dispose();
                    return;
                }
                var id = parts[1];
                var fingerprint = parts[2];
                if (!IsSafeId(id) || !IsValidFingerprint(fingerprint))
                {
                    client.Dispose();
                    return;
                }
                var port = 0;
                if (parts.Length >= 4 &&
                    (!int.TryParse(parts[3], out port) || port is < 0 or > 65535))
                {
                    client.Dispose();
                    return;
                }
                var lanIp = parts.Length >= 5 ? parts[4] : "";
                var advertisedIp = parts.Length >= 6 ? parts[5] : "";
                // «-» es el marcador de campo vacío (los vacíos reales colapsarían el split).
                if (lanIp == "-") lanIp = "";
                if (advertisedIp == "-") advertisedIp = "";
                if ((lanIp.Length > 0 && !IPAddress.TryParse(lanIp, out _)) ||
                    (advertisedIp.Length > 0 && !IPAddress.TryParse(advertisedIp, out _)))
                {
                    client.Dispose();
                    return;
                }

                // Prueba de identidad (opcional, 7o campo con el certificado en DER base64):
                // el equipo firma un nonce con su clave y el relay lo verifica con su clave publica.
                if (parts.Length == 7)                {
                    byte[] certDer;
                    try { certDer = Convert.FromBase64String(parts[6]); }
                    catch { client.Dispose(); return; }
                    X509Certificate2 cert;
                    try { cert = X509CertificateLoader.LoadCertificate(certDer); }
                    catch { client.Dispose(); return; }
                    using (cert)
                    {
                        var certFp = Convert.ToHexString(SHA256.HashData(certDer)).ToLowerInvariant();
                        if (!string.Equals(certFp, fingerprint, StringComparison.OrdinalIgnoreCase))
                        {
                            client.Dispose();
                            return;
                        }
                        var nonce = RandomNumberGenerator.GetBytes(32);
                        await WriteLineAsync(stream, "NONCE " + Convert.ToBase64String(nonce));
                        string proofLine;
                        try
                        {
                            using var proofCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                            proofLine = await ReadLineAsync(stream, proofCts.Token, MaxCommandLine);
                        }
                        catch { client.Dispose(); return; }
                        var pp = proofLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        byte[] signature;
                        try { signature = pp.Length == 2 && pp[0] == "PROOF" ? Convert.FromBase64String(pp[1]) : Array.Empty<byte>(); }
                        catch { signature = Array.Empty<byte>(); }
                        using var rsa = cert.GetRSAPublicKey();
                        if (rsa is null || signature.Length == 0 ||
                            !rsa.VerifyData(nonce, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                        {
                            Console.WriteLine($"[REG] prueba de identidad rechazada para {id}");
                            try { await WriteLineAsync(stream, "ERROR proof"); } catch { }
                            client.Dispose();
                            return;
                        }
                    }
                }
                if (hosts.Count >= MaxHosts && !hosts.ContainsKey(id))
                {
                    client.Dispose();
                    return;
                }
                // Renovar un ID ya registrado exige la prueba de identidad: sin ella
                // cualquiera que conozca la huella publica podria expulsar al equipo real.
                if (parts.Length < 7 && hosts.ContainsKey(id))
                {
                    Console.WriteLine($"[REG] rechazado {id}: renovacion sin prueba de identidad");
                    try { await WriteLineAsync(stream, "ERROR proof required"); } catch { }
                    client.Dispose();
                    return;
                }
                var observedIp = remoteIp?.ToString() ?? "";
                var publicIp = IPAddress.TryParse(advertisedIp, out _) ? advertisedIp : observedIp;

                if (hosts.TryGetValue(id, out var old))
                {
                    // Un ID ya registrado solo se renueva desde el mismo equipo (misma
                    // huella): otro no puede ocuparlo ni expulsar al legítimo.
                    if (!string.Equals(old.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"[REG] rechazado {id}: huella distinta de la registrada");
                        try { await WriteLineAsync(stream, "ERROR fingerprint"); } catch { }
                        client.Dispose();
                        return;
                    }
                    hosts.TryRemove(id, out _);
                    try { old.Client.Dispose(); } catch { }
                }
                var entry = new HostEntry(client, fingerprint, port, lanIp, publicIp);
                // Escribe OK y publica el host bajo su cerrojo de escritura: un CONNECT
                // concurrente no puede intercalar un RING antes del OK en el socket de control.
                await entry.WriteLock.WaitAsync();
                try
                {
                    await WriteLineAsync(stream, "OK");
                    hosts[id] = entry;
                }
                finally
                {
                    entry.WriteLock.Release();
                }
                Console.WriteLine($"[REG] {id} desde {publicIp} puerto={port} fp={fingerprint}");

                // Mantener viva la conexión de control hasta que el equipo se desconecte.
                // Además admite líneas UDPINFO <ip|-> <puertoPúblico> <puertoLocal>.
                try
                {
                    while (true)
                    {
                        var controlLine = await ReadLineAsync(stream, CancellationToken.None);
                        var cp = controlLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (cp.Length >= 4 && cp[0] == "UDPINFO")
                        {
                            var ipOk = cp[1] == "-" || IPAddress.TryParse(cp[1], out _);
                            var pubOk = int.TryParse(cp[2], out var pub) && pub is >= 0 and <= 65535;
                            var locOk = int.TryParse(cp[3], out var loc) && loc is > 0 and <= 65535;
                            if (ipOk && pubOk && locOk)
                            {
                                entry.UdpPublicIp = cp[1] == "-" ? "" : cp[1];
                                entry.UdpPublicPort = pub;
                                entry.UdpLocalPort = loc;
                            }
                        }
                    }
                }
                catch { }
                hosts.TryRemove(new KeyValuePair<string, HostEntry>(id, entry));
                try { client.Dispose(); } catch { }
                Console.WriteLine($"[REG] {id} desconectado");
                break;
            }

            case "CANDIDATES":
            {
                if (parts.Length < 2 || !IsSafeId(parts[1]))
                {
                    client.Dispose();
                    return;
                }
                var id = parts[1];
                if (!hosts.TryGetValue(id, out var host) || !host.Client.Connected || host.Port <= 0)
                {
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }

                var udp = host.UdpLocalPort > 0
                    ? $" {(host.UdpPublicIp.Length > 0 ? host.UdpPublicIp : "-")} {host.UdpPublicPort} {host.UdpLocalPort}"
                    : "";
                // La IP local del host solo se revela a quien pueda estar en su red:
                // mismo equipo (loopback), misma /24 o misma IP pública (mismo NAT).
                var requesterIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                var lanVisible = false;
                if (requesterIp is not null && IPAddress.TryParse(host.LanIp, out var lanAddr))
                {
                    var ra = requesterIp.GetAddressBytes();
                    var la = lanAddr.GetAddressBytes();
                    lanVisible = IPAddress.IsLoopback(requesterIp)
                        || (ra.Length == 4 && la.Length == 4 && ra[0] == la[0] && ra[1] == la[1] && ra[2] == la[2])
                        || requesterIp.ToString() == host.PublicIp;
                }
                var lanIp = host.LanIp;
                if (lanIp.Length > 0 && !lanVisible) lanIp = "-";
                await WriteLineAsync(stream,
                    $"CANDIDATES {host.Fingerprint} {host.PublicIp} {host.Port} {lanIp} {host.Port}{udp}");
                client.Dispose();
                break;
            }

            case "CONNECT":
            {
                if (parts.Length < 2 || !IsSafeId(parts[1]))
                {
                    client.Dispose();
                    return;
                }
                var id = parts[1];
                if (!hosts.TryGetValue(id, out var host) || !host.Client.Connected)
                {
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }
                if (pending.Count >= MaxPending)
                {
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }

                var token = Guid.NewGuid().ToString("N");
                pending[token] = 1;
                _ = CleanupTokenAsync(token);
                try
                {
                    await SendHostLineAsync(host, $"RING {token}");
                }
                catch
                {
                    pending.TryRemove(token, out _);
                    if (hosts.TryRemove(new KeyValuePair<string, HostEntry>(id, host)))
                    {
                        try { host.Client.Dispose(); } catch { }
                    }
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }

                try
                {
                    await WriteLineAsync(stream, $"PAIRED {token} {host.Fingerprint}");
                }
                catch
                {
                    pending.TryRemove(token, out _);
                    throw;
                }
                Console.WriteLine($"[CONNECT] {id} emparejado, token {token}");
                try { client.Dispose(); } catch { }
                break;
            }

            case "INVITE":
            {
                if (parts.Length < 5)
                {
                    client.Dispose();
                    return;
                }
                var fromId = parts[1];
                var toId = parts[2];
                var alias = parts[3];
                var text = parts[4];
                if (!IsSafeId(fromId) || !IsSafeId(toId) ||
                    !IsSafeField(alias, 800) || !IsSafeField(text, 8192))
                {
                    client.Dispose();
                    return;
                }
                // Solo se invita en nombre propio: el fromId debe tener su conexión de
                // control registrada y el INVITE venir desde la misma IP que ella.
                var requesterIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                var senderIp = hosts.TryGetValue(fromId, out var sender) && sender.Client.Connected
                    ? (sender.Client.Client.RemoteEndPoint as IPEndPoint)?.Address
                    : null;
                if (requesterIp is null || senderIp is null || !requesterIp.Equals(senderIp))
                {
                    await WriteLineAsync(stream, "DENIED");
                    client.Dispose();
                    return;
                }
                if (!hosts.TryGetValue(toId, out var target) || !target.Client.Connected)
                {
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }
                try
                {
                    await SendHostLineAsync(target, $"INVITE {fromId} {alias} {text}");
                }
                catch
                {
                    if (hosts.TryRemove(new KeyValuePair<string, HostEntry>(toId, target)))
                    {
                        try { target.Client.Dispose(); } catch { }
                    }
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }
                await WriteLineAsync(stream, "SENT");
                Console.WriteLine($"[INVITE] {fromId} -> {toId}");
                client.Dispose();
                break;
            }

            case "NEWS":
            {
                var newsPath = Environment.GetEnvironmentVariable("MIDESK_NEWS_FILE");
                if (string.IsNullOrWhiteSpace(newsPath))
                    newsPath = Path.Combine(AppContext.BaseDirectory, "news.json");
                var payload = "-";
                try
                {
                    if (File.Exists(newsPath))
                    {
                        var info = new FileInfo(newsPath);
                        if (info.Length > 0 && info.Length <= 256 * 1024)
                            payload = Convert.ToBase64String(await File.ReadAllBytesAsync(newsPath));
                    }
                }
                catch
                {
                    payload = "-";
                }
                await WriteLineAsync(stream, "NEWS " + payload);
                client.Dispose();
                break;
            }

            case "ONLINE":
            {
                if (parts.Length != 2 || !IsSafeId(parts[1]))
                {
                    client.Dispose();
                    return;
                }
                await WriteLineAsync(stream, hosts.ContainsKey(parts[1]) ? "ONLINE 1" : "ONLINE 0");
                client.Dispose();
                break;
            }

            case "PAIR":
            {
                if (parts.Length < 2 || parts[1].Length is 0 or > 128)
                {
                    client.Dispose();
                    return;
                }
                var token = parts[1];
                TcpClient? first = null;
                TcpClient? second = null;
                lock (pairGate)
                {
                    if (!pending.ContainsKey(token))
                    {
                        client.Dispose();
                        return;
                    }
                    if (pairs.Count >= MaxPairs && !pairs.ContainsKey(token))
                    {
                        client.Dispose();
                        return;
                    }
                    if (!pairs.TryGetValue(token, out var old))
                    {
                        pairs[token] = (client, null);
                    }
                    else if (old.B is not null || old.A is null)
                    {
                        client.Dispose();
                        return;
                    }
                    else
                    {
                        first = old.A;
                        second = client;
                        pairs.TryRemove(token, out _);
                        pending.TryRemove(token, out _);
                    }
                }
                if (first is not null && second is not null)
                {
                    var a = first!;
                    var b = second!;
                    Console.WriteLine($"[PAIR] token {token} emparejado");
                    _ = Task.Run(() => PipeAsync(a, b));
                }
                break;
            }

            default:
                client.Dispose();
                break;
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine("[Error] " + ex.Message);
        try { client.Dispose(); } catch { }
    }
}

static async Task PipeAsync(TcpClient a, TcpClient b)
{
    var sa = a.GetStream();
    var sb = b.GetStream();
    var t1 = CopyAsync(sa, sb);
    var t2 = CopyAsync(sb, sa);
    await Task.WhenAny(t1, t2);
    try { a.Dispose(); } catch { }
    try { b.Dispose(); } catch { }
}

static async Task CopyAsync(Stream from, Stream to)
{
    var buffer = new byte[65536];
    try
    {
        while (true)
        {
            var n = await from.ReadAsync(buffer);
            if (n == 0) break;
            await to.WriteAsync(buffer.AsMemory(0, n));
        }
    }
    catch { }
}

// Evita que un token pendiente o un emparejamiento a medias crezcan sin límite.
async Task CleanupTokenAsync(string token)
{
    await Task.Delay(TimeSpan.FromMinutes(2));
    (TcpClient? A, TcpClient? B)? expired = null;
    lock (pairGate)
    {
        if (!pending.TryRemove(token, out _)) return;
        if (pairs.TryRemove(token, out var pairToRemove)) expired = pairToRemove;
    }
    if (expired is { } expiredPair)
    {
        TryDispose(expiredPair.A);
        TryDispose(expiredPair.B);
    }
}

static void TryDispose(TcpClient? client)
{
    try { client?.Dispose(); } catch { }
}

static async Task WriteLineAsync(Stream s, string line)
{
    var bytes = Encoding.UTF8.GetBytes(line + "\n");
    await s.WriteAsync(bytes);
    await s.FlushAsync();
}

// Los avisos al equipo (RING/INVITE) pueden coincidir: se serializan por conexión.
static async Task SendHostLineAsync(HostEntry host, string line)
{
    await host.WriteLock.WaitAsync();
    try
    {
        await WriteLineAsync(host.Client.GetStream(), line);
    }
    finally
    {
        host.WriteLock.Release();
    }
}

static bool IsSafeId(string s)
{
    if (s.Length is 0 or > 64 || s is "." or "..") return false;
    foreach (var c in s)
        if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return false;
    return true;
}

static bool IsSafeField(string s, int maxLength)
{
    if (s.Length == 0 || s.Length > maxLength) return false;
    if (s == "-") return true;
    foreach (var c in s)
        if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return false;
    return true;
}

static bool IsValidFingerprint(string s)
{
    if (s.Length != 64) return false;
    foreach (var c in s)
        if (!Uri.IsHexDigit(c)) return false;
    return true;
}

static async Task<string> ReadLineAsync(Stream s, CancellationToken ct, int maxLength = 4096)
{
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLength);
    var sb = new StringBuilder();
    var one = new byte[1];
    while (true)
    {
        var n = await s.ReadAsync(one, ct);
        if (n == 0) throw new EndOfStreamException();
        if (one[0] == (byte)'\n') break;
        if (one[0] != (byte)'\r') sb.Append((char)one[0]);
        if (sb.Length > maxLength) throw new InvalidDataException("línea demasiado larga");
    }
    return sb.ToString();
}

internal sealed class HostEntry
{
    public HostEntry(TcpClient client, string fingerprint, int port, string lanIp, string publicIp)
    {
        Client = client;
        Fingerprint = fingerprint;
        Port = port;
        LanIp = lanIp;
        PublicIp = publicIp;
    }

    public TcpClient Client { get; }
    public string Fingerprint { get; }
    public int Port { get; }
    public string LanIp { get; }
    public string PublicIp { get; }
    public string UdpPublicIp { get; set; } = "";
    public int UdpPublicPort { get; set; }
    public int UdpLocalPort { get; set; }
    public SemaphoreSlim WriteLock { get; } = new(1, 1);
}
