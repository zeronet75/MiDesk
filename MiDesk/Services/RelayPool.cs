using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Varios relays a la vez: el de la configuración más los de <see cref="AppConfig.ExtraRelays"/>.
/// El equipo se registra en todos y, al conectar, se prueba cada uno hasta dar con el peer.
/// Con la lista vacía el comportamiento es idéntico al de un único relay.
/// </summary>
public sealed class RelayPool : IAsyncDisposable
{
    private readonly List<RelayClient> _clients = new();

    public RelayPool(AppConfig config, Func<Stream, string, Task> onIncoming)
    {
        _clients.Add(new RelayClient(config, onIncoming));
        foreach (var (host, port) in Parse(config.ExtraRelays, config.RelayPort))
        {
            _clients.Add(new RelayClient(config, onIncoming) { HostOverride = host, PortOverride = port });
        }
    }

    public IReadOnlyList<RelayClient> Clients => _clients;
    public bool Enabled => _clients.Any(c => c.Enabled);
    public bool Connected => _clients.Any(c => c.Connected);

    /// <summary>Endpoint del relay principal (para la barra de estado).</summary>
    public string Endpoint => _clients.FirstOrDefault(c => c.Enabled)?.Endpoint ?? "(sin relay)";

    /// <summary>Puerto directo publicado; se aplica a todos los relays.</summary>
    public int AdvertisedPort
    {
        set { foreach (var c in _clients) c.AdvertisedPort = value; }
    }

    /// <summary>IP pública anunciada; se aplica a todos los relays.</summary>
    public string AdvertisedPublicIp
    {
        set { foreach (var c in _clients) c.AdvertisedPublicIp = value; }
    }

    public event Action? StatusChanged
    {
        add { foreach (var c in _clients) c.StatusChanged += value; }
        remove { foreach (var c in _clients) c.StatusChanged -= value; }
    }

    public void Start()
    {
        foreach (var c in _clients) c.Start();
    }

    public async Task RestartAsync()
    {
        foreach (var c in _clients) await c.RestartAsync();
    }

    /// <summary>
    /// Relays en el orden en que conviene probarlos: primero los que ya tienen la
    /// conexión de control establecida (un relay caído no se espera).
    /// </summary>
    private IEnumerable<RelayClient> Ordered() =>
        _clients.Where(c => c.Enabled).OrderByDescending(c => c.Connected);

    /// <summary>Empareja contra el ID probando todos los relays en orden.</summary>
    public async Task<(Stream Stream, string Fingerprint)> ConnectAsync(string id, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var c in Ordered())
        {
            // Si un relay no responde (caído o inalcanzable), no se espera al
            // timeout del socket: se pasa al siguiente en pocos segundos.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(PerRelayTimeout);
            try
            {
                return await c.ConnectAsync(id, attempt.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                last = new TimeoutException($"El relay {c.Endpoint} no respondió a tiempo.");
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw last ?? new InvalidOperationException("No hay relay configurado.");
    }

    /// <summary>Primer endpoint directo publicado por cualquiera de los relays.</summary>
    public async Task<P2pCandidate?> GetCandidateAsync(string id, CancellationToken ct)
    {
        foreach (var c in Ordered())
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(PerRelayTimeout);
            try
            {
                var candidate = await c.GetCandidateAsync(id, attempt.Token);
                if (candidate is not null) return candidate;
            }
            catch
            {
                // ese relay no conoce al peer o no responde; se prueba el siguiente
            }
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
    }

    private static readonly char[] Separators = { ',', ';', '\n' };

    /// <summary>Tiempo máximo por relay antes de probar el siguiente.</summary>
    private static readonly TimeSpan PerRelayTimeout = TimeSpan.FromSeconds(4);

    private static IEnumerable<(string Host, int Port)> Parse(string value, int defaultPort)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;

        foreach (var raw in value.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim();
            if (entry.Length == 0) continue;

            var host = entry;
            var port = defaultPort;
            var idx = entry.LastIndexOf(':');
            if (idx > 0 && int.TryParse(entry[(idx + 1)..], out var parsed) && parsed is > 0 and <= 65535)
            {
                host = entry[..idx];
                port = parsed;
            }

            if (!string.IsNullOrWhiteSpace(host)) yield return (host.Trim(), port);
        }
    }
}
