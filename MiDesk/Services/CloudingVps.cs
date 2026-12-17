// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MiDesk.Services;

/// <summary>
/// Estado del VPS que hace de relay de respaldo, consultado a la API de Clouding.
/// La clave API la gestiona el usuario en la web de Clouding y aquí solo se lee,
/// cifrada con DPAPI del usuario actual (nunca se muestra ni se edita desde MiDesk).
/// </summary>
public static class CloudingVps
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private const string ApiBase = "https://api.clouding.io/v1";

    public static string KeyPath => Path.Combine(ConfigStore.DataDir, "clouding.key");

    public static bool HasKey => File.Exists(KeyPath);

    public sealed record State(string Name, string Status, string PowerState, string Ip)
    {
        public bool Archived => Status.Contains("Archiv", StringComparison.OrdinalIgnoreCase);
        public bool Active => Status.Contains("Active", StringComparison.OrdinalIgnoreCase) &&
                              PowerState.Contains("Running", StringComparison.OrdinalIgnoreCase);
        public override string ToString() => $"{Status}/{PowerState}";
    }

    private static string ReadKey()
    {
        if (!File.Exists(KeyPath)) return "";
        try
        {
            var bytes = Convert.FromHexString(File.ReadAllText(KeyPath).Trim());
            var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Encoding.Unicode.GetString(plain).Trim();
        }
        catch
        {
            return "";
        }
    }

    private static async Task<JsonDocument> CallAsync(HttpMethod method, string path, CancellationToken ct)
    {
        var key = ReadKey();
        if (key.Length == 0)
            throw new InvalidOperationException(
                "No hay clave API de Clouding en este equipo.\n\n" +
                "Créala en Clouding (Cuenta → API, grupo «Operador») y guárdala con el script " +
                "vps-relay.ps1 o copiando el fichero clouding.key.");

        using var request = new HttpRequestMessage(method, ApiBase + path);
        request.Headers.Add("X-API-KEY", key);
        using var response = await Http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var reason = response.StatusCode == HttpStatusCode.Unauthorized
                ? "clave API no válida o sin permisos"
                : $"error {(int)response.StatusCode}";
            throw new InvalidOperationException($"Clouding: {reason}.");
        }
        return JsonDocument.Parse(text);
    }

    public static async Task<State?> GetAsync(string serverName, CancellationToken ct)
    {
        using var document = await CallAsync(HttpMethod.Get, "/servers", ct);
        if (!document.RootElement.TryGetProperty("servers", out var servers)) return null;

        foreach (var server in servers.EnumerateArray())
        {
            var name = server.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (!string.Equals(name, serverName, StringComparison.OrdinalIgnoreCase)) continue;
            return new State(
                name,
                server.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "",
                server.TryGetProperty("powerState", out var p) ? p.GetString() ?? "" : "",
                server.TryGetProperty("publicIp", out var ip) ? ip.GetString() ?? "" : "");
        }

        return null;
    }

    private static async Task<string> FindIdAsync(string serverName, CancellationToken ct)
    {
        using var document = await CallAsync(HttpMethod.Get, "/servers", ct);
        if (document.RootElement.TryGetProperty("servers", out var servers))
        {
            foreach (var server in servers.EnumerateArray())
            {
                var name = server.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (string.Equals(name, serverName, StringComparison.OrdinalIgnoreCase))
                    return server.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
            }
        }
        throw new InvalidOperationException($"No encuentro el servidor «{serverName}» en la cuenta.");
    }

    public static async Task ArchiveAsync(string serverName, CancellationToken ct)
    {
        var id = await FindIdAsync(serverName, ct);
        using var _ = await CallAsync(HttpMethod.Post, $"/servers/{id}/archive", ct);
    }

    public static async Task UnarchiveAsync(string serverName, CancellationToken ct)
    {
        var id = await FindIdAsync(serverName, ct);
        using var _ = await CallAsync(HttpMethod.Post, $"/servers/{id}/unarchive", ct);
    }

    /// <summary>Espera a que el servidor quede archivado o activo; devuelve el último estado.</summary>
    public static async Task<State?> WaitAsync(string serverName, bool archived, TimeSpan timeout,
        IProgress<string>? progress, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        State? last = null;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            try
            {
                last = await GetAsync(serverName, ct);
                if (last is not null)
                {
                    progress?.Report(last.ToString());
                    if (archived ? last.Archived : last.Active) return last;
                }
            }
            catch (Exception ex) when (
                (ex is HttpRequestException or InvalidOperationException or JsonException) ||
                (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // la API puede no responder o devolver estados transitorios mientras cambia
                Log.Write("Clouding espera: " + ex.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
        return last;
    }
}
