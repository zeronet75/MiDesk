// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MiDesk.Services;

/// <summary>
/// Mapea el puerto TCP directo con UPnP IGD (WANIPConnection/WANPPPConnection).
/// Si el router no lo soporta, devuelve null y MiDesk sigue usando el relay.
/// </summary>
public static class UpnpPortMapper
{
    // La Livebox de Orange tarda varios segundos en contestar el IGD; 4 s se quedaba corto.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<UpnpMapping?> TryMapAsync(int localPort, string localIp,
        CancellationToken ct = default)
    {
        if (localPort is <= 0 or > 65535 || string.IsNullOrWhiteSpace(localIp)) return null;

        var locations = await DiscoverAsync(ct);
        if (locations.Count == 0)
        {
            Log.Write("UPnP: ningún IGD respondió al descubrimiento SSDP.");
            return null;
        }

        foreach (var location in locations)
        {
            // Reintento por si el IGD tarda en estar listo (p. ej. justo al arrancar MiDesk).
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    var mapping = await TryMapLocationAsync(location, localPort, localIp, ct);
                    if (mapping is not null)
                    {
                        SaveLocation(location);
                        return mapping;
                    }
                    break;
                }
                catch (Exception ex)
                {
                    Log.Write($"UPnP ({attempt}/2): {ex.Message}");
                    if (attempt == 2) break;
                    try { await Task.Delay(TimeSpan.FromMilliseconds(800), ct); } catch { }
                }
            }
        }

        return null;
    }

    /// <summary>XML sin DTD (evita expansión de entidades) y con tamaño acotado.</summary>
    private static XDocument ParseXml(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        return XDocument.Load(reader);
    }

    private static async Task<UpnpMapping?> TryMapLocationAsync(string location, int localPort,
        string localIp, CancellationToken ct)
    {
        var xml = await Http.GetStringAsync(location, ct);
        var document = ParseXml(xml);
        var service = FindService(document, new Uri(location));
        if (service is null)
        {
            Log.Write("UPnP: el IGD " + location + " no ofrece WANIPConnection.");
            return null;
        }

        var externalIp = await GetExternalIpAsync(service, ct);
        if (!await AddMappingAsync(service, localPort, localIp, ct))
        {
            // Algunos routers devuelven conflicto si ya existe; se reintenta tras borrar.
            await DeleteMappingAsync(service, localPort, ct);
            if (!await AddMappingAsync(service, localPort, localIp, ct))
            {
                Log.Write($"UPnP: el IGD rechazó el mapeo del puerto {localPort}.");
                return null;
            }
        }

        Log.Write($"UPnP: {localIp}:{localPort} publicado como {externalIp}:{localPort}");
        return new UpnpMapping(service, localPort, externalIp);
    }

    public static async Task<bool> RemoveMappingAsync(int externalPort, CancellationToken ct = default)
    {
        foreach (var location in await DiscoverAsync(ct))
        {
            try
            {
                var xml = await Http.GetStringAsync(location, ct);
                var document = ParseXml(xml);
                var service = FindService(document, new Uri(location));
                if (service is null) continue;
                await DeleteMappingAsync(service, externalPort, ct);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("UPnP borrado: " + ex.Message);
            }
        }

        return false;
    }

    private static async Task<List<string>> DiscoverAsync(CancellationToken ct)
    {
        var locations = new List<string>();
        try
        {
            using var udp = new System.Net.Sockets.UdpClient(0);
            var request = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\n" +
                "HOST: 239.255.255.250:1900\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "MX: 2\r\n" +
                "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n" +
                "USER-AGENT: MiDesk/1.0 UPnP/1.1\r\n\r\n");
            await udp.SendAsync(request, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            while (!timeout.IsCancellationRequested)
            {
                try
                {
                    var response = await udp.ReceiveAsync(timeout.Token);
                    var text = Encoding.ASCII.GetString(response.Buffer);
                    foreach (var line in text.Split("\r\n"))
                    {
                        if (!line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase)) continue;
                        var location = line["LOCATION:".Length..].Trim();
                        if (!locations.Contains(location, StringComparer.OrdinalIgnoreCase))
                            locations.Add(location);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("UPnP SSDP: " + ex.Message);
        }

        // La Livebox responde al SSDP de forma intermitente: si conocemos una URL
        // válida del IGD (y sigue siendo la puerta de enlace), se prueba primero.
        var cached = LoadLocation();
        if (cached is not null && Uri.TryCreate(cached, UriKind.Absolute, out var cachedUri) &&
            IsLocalGateway(cachedUri) &&
            !locations.Contains(cached, StringComparer.OrdinalIgnoreCase))
        {
            locations.Insert(0, cached);
        }

        return locations;
    }

    private static string CachePath => Path.Combine(ConfigStore.DataDir, "upnp-igd.txt");

    private static string? LoadLocation()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var text = File.ReadAllText(CachePath).Trim();
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? text
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveLocation(string location)
    {
        try
        {
            var current = LoadLocation();
            if (string.Equals(current, location, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(ConfigStore.DataDir);
            File.WriteAllText(CachePath, location);
            Log.Write("UPnP: IGD recordado en caché (" + location + ").");
        }
        catch (Exception ex)
        {
            Log.Write("UPnP caché: " + ex.Message);
        }
    }

    private static bool IsLocalGateway(Uri location)
    {
        try
        {
            if (!IPAddress.TryParse(location.Host, out var address)) return false;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var gateway in nic.GetIPProperties().GatewayAddresses)
                {
                    if (gateway.Address.Equals(address)) return true;
                }
            }
        }
        catch
        {
            // sin interfaces disponibles
        }

        return false;
    }

    internal static UpnpService? FindService(XDocument document, Uri location)
    {
        foreach (var service in document.Descendants().Where(element => element.Name.LocalName == "service"))
        {
            var type = service.Elements().FirstOrDefault(element => element.Name.LocalName == "serviceType")?.Value;
            var control = service.Elements().FirstOrDefault(element => element.Name.LocalName == "controlURL")?.Value;
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(control)) continue;
            if (!type.Contains("WANIPConnection", StringComparison.OrdinalIgnoreCase) &&
                !type.Contains("WANPPPConnection", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!Uri.TryCreate(location, control, out var controlUri)) continue;
            // El controlURL debe estar en el mismo equipo que describió el servicio
            // (o ser la pasarela local): nada de enviar SOAP a un host arbitrario.
            if (!string.Equals(controlUri.Host, location.Host, StringComparison.OrdinalIgnoreCase) &&
                !IsLocalGateway(controlUri)) continue;
            return new UpnpService(controlUri, type);
        }

        return null;
    }

    private static async Task<string> GetExternalIpAsync(UpnpService service, CancellationToken ct)
    {
        const string body =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
            "<u:GetExternalIPAddress xmlns:u=\"{0}\"></u:GetExternalIPAddress>" +
            "</s:Body></s:Envelope>";
        var response = await PostAsync(service, "GetExternalIPAddress",
            string.Format(body, service.ServiceType), ct);
        if (response is null) return "";
        var document = ParseXml(response);
        return document.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "NewExternalIPAddress")?.Value ?? "";
    }

    private static async Task<bool> AddMappingAsync(UpnpService service, int port, string localIp,
        CancellationToken ct)
    {
        const string body =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
            "<u:AddPortMapping xmlns:u=\"{0}\">" +
            "<NewRemoteHost></NewRemoteHost><NewExternalPort>{1}</NewExternalPort>" +
            "<NewProtocol>TCP</NewProtocol><NewInternalPort>{1}</NewInternalPort>" +
            "<NewInternalClient>{2}</NewInternalClient><NewEnabled>1</NewEnabled>" +
            "<NewPortMappingDescription>MiDesk</NewPortMappingDescription>" +
            "<NewLeaseDuration>0</NewLeaseDuration>" +
            "</u:AddPortMapping></s:Body></s:Envelope>";
        var response = await PostAsync(service, "AddPortMapping",
            string.Format(body, service.ServiceType, port, localIp), ct);
        return response is not null;
    }

    private static async Task DeleteMappingAsync(UpnpService service, int port, CancellationToken ct)
    {
        const string body =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
            "<u:DeletePortMapping xmlns:u=\"{0}\">" +
            "<NewRemoteHost></NewRemoteHost><NewExternalPort>{1}</NewExternalPort>" +
            "<NewProtocol>TCP</NewProtocol>" +
            "</u:DeletePortMapping></s:Body></s:Envelope>";
        await PostAsync(service, "DeletePortMapping", string.Format(body, service.ServiceType, port), ct);
    }

    private static async Task<string?> PostAsync(UpnpService service, string action, string body,
        CancellationToken ct)
    {
        using var content = new StringContent(body, Encoding.UTF8, "text/xml");
        content.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{service.ServiceType}#{action}\"");
        using var response = await Http.PostAsync(service.ControlUri, content, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode || text.Contains("UPnPError", StringComparison.OrdinalIgnoreCase))
            return null;
        return text;
    }
}

internal sealed record UpnpService(Uri ControlUri, string ServiceType);

public sealed class UpnpMapping : IPortMapping
{
    private readonly UpnpService _service;
    private readonly int _port;
    private int _disposed;

    internal UpnpMapping(UpnpService service, int port, string externalIp)
    {
        _service = service;
        _port = port;
        ExternalIp = externalIp;
    }

    public string ExternalIp { get; }
    public int ExternalPort => _port;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            using var content = new StringContent(
                "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                $"<u:DeletePortMapping xmlns:u=\"{_service.ServiceType}\">" +
                $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{_port}</NewExternalPort>" +
                "<NewProtocol>TCP</NewProtocol></u:DeletePortMapping></s:Body></s:Envelope>",
                Encoding.UTF8, "text/xml");
            content.Headers.TryAddWithoutValidation("SOAPACTION",
                $"\"{_service.ServiceType}#DeletePortMapping\"");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            await http.PostAsync(_service.ControlUri, content).ConfigureAwait(false);
        }
        catch { }
    }
}
