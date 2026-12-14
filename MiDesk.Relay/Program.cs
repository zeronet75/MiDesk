using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

// Modo servicio de Windows: el servicio arranca este mismo ejecutable como hijo.
if (args.Length > 0 && args[0] == "--service")
{
    var servicePort = args.Length > 1 && int.TryParse(args[1], out var parsedServicePort) ? parsedServicePort : 7080;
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

var port = args.Length > 0 && int.TryParse(args[0], out var p) ? p : 7080;
var listener = new TcpListener(IPAddress.Any, port);
listener.Start();
Console.WriteLine($"[MiDesk.Relay] Escuchando en 0.0.0.0:{port}");
Console.WriteLine("  REG <id>        → registro de un equipo");
Console.WriteLine("  CONNECT <id>    → solicitar sesión contra un equipo");
Console.WriteLine("  PAIR <token>    → conexión de datos emparejada");
Console.WriteLine("  INVITE ...      → reenviar una invitación a otro equipo");
Console.WriteLine("  NEWS            → noticias publicadas en news.json");
Console.WriteLine();

var hosts = new ConcurrentDictionary<string, HostEntry>();
var pending = new ConcurrentDictionary<string, byte>();
var pairs = new ConcurrentDictionary<string, (TcpClient? A, TcpClient? B)>();

while (true)
{
    var client = await listener.AcceptTcpClientAsync();
    _ = Task.Run(() => HandleAsync(client));
}

async Task HandleAsync(TcpClient client)
{
    try
    {
        var stream = client.GetStream();
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var line = await ReadLineAsync(stream, readCts.Token);
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 6)
        {
            client.Dispose();
            return;
        }

        switch (parts[0])
        {
            case "REG":
            {
                var id = parts[1];
                var fingerprint = parts.Length >= 3 ? parts[2] : "";
                var port = parts.Length >= 4 && int.TryParse(parts[3], out var parsedPort) ? parsedPort : 0;
                var lanIp = parts.Length >= 5 ? parts[4] : "";
                var advertisedIp = parts.Length >= 6 ? parts[5] : "";
                var observedIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
                var publicIp = IPAddress.TryParse(advertisedIp, out _) ? advertisedIp : observedIp;

                if (hosts.TryRemove(id, out var old))
                {
                    try { old.Client.Dispose(); } catch { }
                }
                hosts[id] = new HostEntry(client, fingerprint, port, lanIp, publicIp);
                var entry = hosts[id];
                Console.WriteLine($"[REG] {id} desde {publicIp} puerto={port} fp={fingerprint}");
                await WriteLineAsync(stream, "OK");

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
                client.Dispose();
                Console.WriteLine($"[REG] {id} desconectado");
                break;
            }

            case "CANDIDATES":
            {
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
                await WriteLineAsync(stream,
                    $"CANDIDATES {host.Fingerprint} {host.PublicIp} {host.Port} {host.LanIp} {host.Port}{udp}");
                client.Dispose();
                break;
            }

            case "CONNECT":
            {
                var id = parts[1];
                if (!hosts.TryGetValue(id, out var host) || !host.Client.Connected)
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
                    hosts.TryRemove(id, out _);
                    await WriteLineAsync(stream, "OFFLINE");
                    client.Dispose();
                    return;
                }

                await WriteLineAsync(stream, $"PAIRED {token} {host.Fingerprint}");
                Console.WriteLine($"[CONNECT] {id} emparejado, token {token}");
                client.Dispose();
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
                    !IsSafeField(alias, 800) || !IsSafeField(text, 4096))
                {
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
                    hosts.TryRemove(new KeyValuePair<string, HostEntry>(toId, target));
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

            case "PAIR":
            {
                var token = parts[1];
                if (!pending.ContainsKey(token))
                {
                    client.Dispose();
                    return;
                }

                var entry = pairs.AddOrUpdate(token,
                    _ => (client, null),
                    (_, old) => old.A is null ? (client, old.B) : (old.A, client));

                if (entry.A is not null && entry.B is not null)
                {
                    pairs.TryRemove(token, out _);
                    pending.TryRemove(token, out _);
                    Console.WriteLine($"[PAIR] token {token} emparejado");
                    _ = Task.Run(() => PipeAsync(entry.A, entry.B));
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
    if (!pending.TryRemove(token, out _)) return;
    if (pairs.TryRemove(token, out var pair))
    {
        TryDispose(pair.A);
        TryDispose(pair.B);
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
    if (s.Length is 0 or > 64) return false;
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

static async Task<string> ReadLineAsync(Stream s, CancellationToken ct)
{
    var sb = new StringBuilder();
    var one = new byte[1];
    while (true)
    {
        var n = await s.ReadAsync(one, ct);
        if (n == 0) throw new EndOfStreamException();
        if (one[0] == (byte)'\n') break;
        if (one[0] != (byte)'\r') sb.Append((char)one[0]);
        if (sb.Length > 4096) throw new InvalidDataException("línea demasiado larga");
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
