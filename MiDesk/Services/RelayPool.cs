// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net.Sockets;

namespace MiDesk.Services;

/// <summary>
/// Varios relays a la vez: el de la configuración más los de <see cref="AppConfig.ExtraRelays"/>.
/// El equipo se registra en todos y, al conectar, se prueba cada uno hasta dar con el peer.
/// Con la lista vacía el comportamiento es idéntico al de un único relay.
/// </summary>
public sealed class RelayPool : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private RelayClient[] _clients = Array.Empty<RelayClient>();
    private readonly AppConfig _config;
    private readonly Func<Stream, string, Task> _onIncoming;
    private readonly List<Action> _statusHandlers = new();
    private readonly List<Action<Invitation>> _invitationHandlers = new();
    private int _advertisedPort;
    private string _advertisedIp = "";
    private bool _advertiseCandidate = true;
    private int _udpLocalPort;
    private int _udpPublicPort;
    private string _udpPublicIp = "";

    public RelayPool(AppConfig config, Func<Stream, string, Task> onIncoming)
    {
        _config = config;
        _onIncoming = onIncoming;
        Build();
    }

    private void Build()
    {
        lock (_gate)
        {
            var list = new List<RelayClient> { new(_config, _onIncoming) };
            foreach (var (host, port) in Parse(_config.ExtraRelays, _config.RelayPort))
            {
                list.Add(new RelayClient(_config, _onIncoming) { HostOverride = host, PortOverride = port });
            }

            foreach (var client in list)
            {
                client.AdvertisedPort = _advertisedPort;
                client.AdvertisedPublicIp = _advertisedIp;
                client.AdvertiseCandidate = _advertiseCandidate;
                client.SetUdpInfo(_udpPublicIp, _udpPublicPort, _udpLocalPort);
                foreach (var handler in _statusHandlers) client.StatusChanged += handler;
                foreach (var handler in _invitationHandlers) client.InvitationReceived += handler;
            }
            _clients = list.ToArray();
        }
    }

    /// <summary>Relee «Relays adicionales» y vuelve a conectar (tras cambiar el relay del VPS).</summary>
    public async Task ReloadAsync()
    {
        await _reloadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var old = Volatile.Read(ref _clients);
            foreach (var client in old)
            {
                try { await client.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            Build();
            Start();
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    public IReadOnlyList<RelayClient> Clients => Array.AsReadOnly(Volatile.Read(ref _clients));
    public bool Enabled => Volatile.Read(ref _clients).Any(c => c.Enabled);
    public bool Connected => Volatile.Read(ref _clients).Any(c => c.Connected);

    /// <summary>Endpoint del relay principal (para la barra de estado).</summary>
    public string Endpoint => Volatile.Read(ref _clients).FirstOrDefault(c => c.Enabled)?.Endpoint ?? "(sin relay)";

    /// <summary>Último relay usado para emparejar una sesión (para mostrar la ruta).</summary>
    public string LastRelayEndpoint { get; private set; } = "";

    /// <summary>Puerto directo publicado; se aplica a todos los relays.</summary>
    public int AdvertisedPort
    {
        set
        {
            lock (_gate)
            {
                _advertisedPort = value;
                foreach (var c in _clients) c.AdvertisedPort = value;
            }
        }
    }

    /// <summary>
    /// Si es false (ajuste «Permitir conexiones directas» desmarcado), los relays no publican
    /// candidato P2P y solo se puede conectar por relay.
    /// </summary>
    public bool AdvertiseCandidate
    {
        set
        {
            lock (_gate)
            {
                _advertiseCandidate = value;
                foreach (var c in _clients) c.AdvertiseCandidate = value;
            }
        }
    }

    /// <summary>IP pública anunciada; se aplica a todos los relays.</summary>
    public string AdvertisedPublicIp
    {
        set
        {
            var ip = value ?? "";
            lock (_gate)
            {
                _advertisedIp = ip;
                foreach (var c in _clients) c.AdvertisedPublicIp = ip;
            }
        }
    }

    /// <summary>Endpoint UDP local del host (mismo puerto que escucha P2P UDP).</summary>
    public int UdpLocalPort
    {
        set
        {
            lock (_gate)
            {
                _udpLocalPort = value;
                foreach (var c in _clients) c.SetUdpInfo(_udpPublicIp, _udpPublicPort, value);
            }
        }
    }

    public int UdpPublicPort
    {
        set
        {
            lock (_gate)
            {
                _udpPublicPort = value;
                foreach (var c in _clients) c.SetUdpInfo(_udpPublicIp, value, _udpLocalPort);
            }
        }
    }

    public string UdpPublicIp
    {
        set
        {
            var ip = value ?? "";
            lock (_gate)
            {
                _udpPublicIp = ip;
                foreach (var c in _clients) c.SetUdpInfo(_udpPublicIp, _udpPublicPort, _udpLocalPort);
            }
        }
    }

    public event Action? StatusChanged
    {
        add
        {
            if (value is null) return;
            lock (_gate)
            {
                _statusHandlers.Add(value);
                foreach (var c in _clients) c.StatusChanged += value;
            }
        }
        remove
        {
            if (value is null) return;
            lock (_gate)
            {
                _statusHandlers.Remove(value);
                foreach (var c in _clients) c.StatusChanged -= value;
            }
        }
    }

    /// <summary>Invitaciones recibidas por cualquiera de los relays.</summary>
    public event Action<Invitation>? InvitationReceived
    {
        add
        {
            if (value is null) return;
            lock (_gate)
            {
                _invitationHandlers.Add(value);
                foreach (var c in _clients) c.InvitationReceived += value;
            }
        }
        remove
        {
            if (value is null) return;
            lock (_gate)
            {
                _invitationHandlers.Remove(value);
                foreach (var c in _clients) c.InvitationReceived -= value;
            }
        }
    }

    public void Start()
    {
        foreach (var c in Volatile.Read(ref _clients)) c.Start();
    }

    public async Task RestartAsync()
    {
        foreach (var c in Volatile.Read(ref _clients)) await c.RestartAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Relays en el orden en que conviene probarlos: primero los que ya tienen la
    /// conexión de control establecida (un relay caído no se espera).
    /// </summary>
    private IEnumerable<RelayClient> Ordered() =>
        Volatile.Read(ref _clients).Where(c => c.Enabled).OrderByDescending(c => c.Connected);

    /// <summary>
    /// Relays que merece la pena intentar: si alguno tiene la conexión de control
    /// abierta, los caídos se omiten (no se espera el tiempo de espera por ellos).
    /// </summary>
    private List<RelayClient> ForAttempt()
    {
        var enabled = Ordered().ToList();
        var connected = enabled.Where(c => c.Connected).ToList();
        return connected.Count > 0 ? connected : enabled;
    }

    /// <summary>Empareja contra el ID probando todos los relays en orden.</summary>
    public async Task<(Stream Stream, string Fingerprint)> ConnectAsync(string id, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var c in ForAttempt())
        {
            // Si un relay no responde (caído o inalcanzable), no se espera al
            // timeout del socket: se pasa al siguiente en pocos segundos.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(PerRelayTimeout);
            try
            {
                var result = await c.ConnectAsync(id, attempt.Token);
                LastRelayEndpoint = c.Endpoint;
                return result;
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
        foreach (var c in ForAttempt())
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

    /// <summary>Envía una invitación probando los relays en orden. True si alguno la entregó.</summary>
    public async Task<bool> SendInvitationAsync(string fromId, string toId, string fromAlias,
        string text, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var c in ForAttempt())
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(PerRelayTimeout);
            try
            {
                if (await c.SendInvitationAsync(fromId, toId, fromAlias, text, attempt.Token))
                    return true;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        if (last is not null) Log.Write("Invitación: " + last.Message);
        return false;
    }

    /// <summary>Noticias (JSON en texto) del primer relay que responda, o null si ninguno.</summary>
    public async Task<string?> GetNewsJsonAsync(CancellationToken ct)
    {
        foreach (var c in ForAttempt())
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(PerRelayTimeout);
            try
            {
                var raw = await c.GetNewsJsonAsync(attempt.Token);
                if (raw is not null) return raw;
            }
            catch
            {
                // se prueba el siguiente relay
            }
        }

        return null;
    }

    /// <summary>
    /// Presencia de un equipo según los relays, o null si ninguno lo sabe.
    /// Los relays se consultan a la vez y vale la primera respuesta clara: en serie,
    /// con varios equipos recientes, un ciclo de sondeo podía superar su intervalo.
    /// </summary>
    public async Task<bool?> IsOnlineAsync(string id, CancellationToken ct)
    {
        var clients = ForAttempt().ToArray();
        if (clients.Length == 0) return null;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new List<Task<bool?>>(clients.Length);
        foreach (var client in clients)
            pending.Add(AskPresenceAsync(client, id, linked.Token));

        bool? result = null;
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            var online = await done;
            if (online is not null)
            {
                result = online;
                break;
            }
        }

        linked.Cancel();
        return result;
    }

    private static async Task<bool?> AskPresenceAsync(RelayClient client, string id, CancellationToken ct)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attempt.CancelAfter(PerRelayTimeout);
        try
        {
            return await client.IsOnlineAsync(id, attempt.Token);
        }
        catch
        {
            // este relay no respondió
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in Volatile.Read(ref _clients)) await c.DisposeAsync().ConfigureAwait(false);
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
