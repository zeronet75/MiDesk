using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MiDesk.Services;

/// <summary>
/// Mantiene al día el registro A del DDNS en Cloudflare. Se ejecuta dentro de la
/// propia aplicación (sin tareas programadas ni ventanas de consola).
/// El token está cifrado con DPAPI del usuario actual.
/// </summary>
public static class CloudflareDdns
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly TimeSpan Interval = TimeSpan.FromHours(8);

    private sealed class Ids
    {
        public string zone { get; set; } = "";
        public string record { get; set; } = "";
        public string name { get; set; } = "";
    }

    public static async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await UpdateOnceAsync(ct);
            }
            catch (Exception ex)
            {
                Log.Write("DDNS: " + ex.Message);
            }

            try
            {
                await Task.Delay(Interval, ct);
            }
            catch
            {
                break;
            }
        }
    }

    private static async Task UpdateOnceAsync(CancellationToken ct)
    {
        var tokenPath = Path.Combine(ConfigStore.DataDir, "cloudflare.token");
        var idsPath = Path.Combine(ConfigStore.DataDir, "cloudflare-ddns.json");
        if (!File.Exists(tokenPath) || !File.Exists(idsPath)) return;

        var token = Unprotect(await File.ReadAllTextAsync(tokenPath, ct));
        if (string.IsNullOrWhiteSpace(token)) return;

        var ids = JsonSerializer.Deserialize<Ids>(await File.ReadAllTextAsync(idsPath, ct));
        if (ids is null || ids.zone.Length == 0 || ids.record.Length == 0) return;

        var ip = (await Http.GetStringAsync("https://api.ipify.org", ct)).Trim();
        if (!System.Net.IPAddress.TryParse(ip, out _)) return;

        var uri = $"https://api.cloudflare.com/client/v4/zones/{ids.zone}/dns_records/{ids.record}";
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return;

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var current = document.RootElement
            .GetProperty("result")
            .GetProperty("content")
            .GetString() ?? "";

        if (current == ip) return;

        var body = JsonSerializer.Serialize(new
        {
            type = "A",
            name = ids.name,
            content = ip,
            ttl = 120,
            proxied = false
        });

        using var put = new HttpRequestMessage(HttpMethod.Put, uri)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        put.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var result = await Http.SendAsync(put, ct);
        if (result.IsSuccessStatusCode)
            Log.Write($"DDNS: {ids.name} actualizado {current} -> {ip}");
        else
            Log.Write($"DDNS: no se pudo actualizar ({result.StatusCode})");
    }

    /// <summary>Descifra el token guardado por PowerShell con ConvertFrom-SecureString (DPAPI).</summary>
    private static string Unprotect(string hex)
    {
        try
        {
            var bytes = Convert.FromHexString(hex.Trim());
            var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Encoding.Unicode.GetString(plain);
        }
        catch
        {
            return "";
        }
    }
}
