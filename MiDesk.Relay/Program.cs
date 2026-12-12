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
        if (parts.Length < 2 || parts.Length > 6)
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

                // Mantener viva la conexión de control hasta que el equipo se desconecte
                var buffer = new byte[256];
                while (true)
                {
                    var n = await stream.ReadAsync(buffer);
                    if (n == 0) break;
                }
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

                await WriteLineAsync(stream,
                    $"CANDIDATES {host.Fingerprint} {host.PublicIp} {host.Port} {host.LanIp} {host.Port}");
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
                    await WriteLineAsync(host.Client.GetStream(), $"RING {token}");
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

internal sealed record HostEntry(TcpClient Client, string Fingerprint, int Port, string LanIp, string PublicIp);
