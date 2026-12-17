// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var ok = await UpdateOnceAsync(ct).ConfigureAwait(false);
                if (ok)
                {
                    failures = 0;
                }
                else
                {
                    failures++;
                    Log.Write($"DDNS: actualización fallida (intento {failures}).");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                Log.Write($"DDNS: intento {failures}: {ex.Message}");
            }

            var delay = failures is > 0 and < 4
                ? TimeSpan.FromSeconds(30 * failures)
                : Interval;
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static async Task<bool> UpdateOnceAsync(CancellationToken ct)
    {
        var tokenPath = Path.Combine(ConfigStore.DataDir, "cloudflare.token");
        var idsPath = Path.Combine(ConfigStore.DataDir, "cloudflare-ddns.json");
        if (!File.Exists(tokenPath) || !File.Exists(idsPath)) return true;

        var token = Unprotect(await File.ReadAllTextAsync(tokenPath, ct).ConfigureAwait(false));
        if (string.IsNullOrWhiteSpace(token))
        {
            Log.Write("DDNS: token de Cloudflare ilegible o vacío.");
            return false;
        }

        var ids = JsonSerializer.Deserialize<Ids>(
            await File.ReadAllTextAsync(idsPath, ct).ConfigureAwait(false));
        if (ids is null || ids.zone.Length == 0 || ids.record.Length == 0)
        {
            Log.Write("DDNS: falta zone/record en cloudflare-ddns.json.");
            return false;
        }

        var ip = (await Http.GetStringAsync("https://api.ipify.org", ct).ConfigureAwait(false)).Trim();
        if (!System.Net.IPAddress.TryParse(ip, out _))
        {
            Log.Write("DDNS: IP pública recibida no válida.");
            return false;
        }

        var uri = $"https://api.cloudflare.com/client/v4/zones/{ids.zone}/dns_records/{ids.record}";
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            Log.Write($"DDNS: consulta del registro falló ({response.StatusCode})");
            return false;
        }

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var current = document.RootElement
            .GetProperty("result")
            .GetProperty("content")
            .GetString() ?? "";

        if (current == ip) return true;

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

        using var result = await Http.SendAsync(put, ct).ConfigureAwait(false);
        if (result.IsSuccessStatusCode)
        {
            Log.Write($"DDNS: {ids.name} actualizado {current} -> {ip}");
            return true;
        }

        Log.Write($"DDNS: no se pudo actualizar ({result.StatusCode})");
        return false;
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
