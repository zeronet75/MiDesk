// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using MiDesk.Services;

namespace MiDesk.Linux;

/// <summary>Versión publicada en GitHub, enlace al paquete .deb y a su SHA-256, si los hay.</summary>
public sealed record LinuxRelease(string Tag, string? DebUrl, string? DebSha256Url = null);

/// <summary>
/// Comprueba si hay una versión nueva de MiDesk en GitHub, avisa con una
/// notificación y permite descargar e instalar el paquete .deb (con la
/// contraseña del administrador, que pide el escritorio).
/// </summary>
public static class LinuxUpdateCheck
{
    public const string Repository = "zeronet75/MiDesk";

    public static Version? CurrentVersion => typeof(LinuxUpdateCheck).Assembly.GetName().Version;

    /// <summary>Convierte «v1.2.3» o «1.2.3-beta» en versión, o null si no vale.</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var clean = tag.Trim().TrimStart('v', 'V').Split('-')[0];
        return Version.TryParse(clean, out var version) ? version : null;
    }

    /// <summary>Última versión publicada (etiqueta y .deb), o null si no se pudo consultar.</summary>
    public static async Task<LinuxRelease?> LatestReleaseAsync(CancellationToken ct = default) =>
        (await FetchLatestAsync(ct).ConfigureAwait(false)).Release;

    /// <summary>Resultado de consultar GitHub: el release o el motivo del fallo (red, JSON…).</summary>
    public sealed record LatestResult(LinuxRelease? Release, string? Error);

    /// <summary>Consulta el último release distinguiendo «no hay» de «no se pudo consultar».</summary>
    public static async Task<LatestResult> FetchLatestAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MiDesk-Linux-Updater");
            var json = await http.GetStringAsync(
                $"https://api.github.com/repos/{Repository}/releases/latest", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagElement))
                return new LatestResult(null, "la respuesta de GitHub no trae versión");
            var tag = tagElement.GetString() ?? "";
            string? debUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (!name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase)) continue;
                    if (asset.TryGetProperty("browser_download_url", out var url))
                    {
                        debUrl = url.GetString();
                        break;
                    }
                }
            }
            // La release publica <asset>.sha256 junto a cada archivo (deploy/Release-All.ps1):
            // se busca el del mismo nombre que el .deb para verificar la descarga.
            string? debShaUrl = null;
            if (debUrl is not null && root.TryGetProperty("assets", out var allAssets) && allAssets.ValueKind == JsonValueKind.Array)
            {
                var debName = Path.GetFileName(new Uri(debUrl).AbsolutePath);
                foreach (var asset in allAssets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (!name.Equals(debName + ".sha256", StringComparison.OrdinalIgnoreCase)) continue;
                    if (asset.TryGetProperty("browser_download_url", out var url))
                        debShaUrl = url.GetString();
                    break;
                }
            }
            return new LatestResult(new LinuxRelease(tag, debUrl, debShaUrl), null);
        }
        catch (Exception ex)
        {
            return new LatestResult(null, ex.Message);
        }
    }

    /// <summary>Etiqueta de la versión nueva, o null si ya se tiene la última.</summary>
    public static async Task<string?> CheckAsync(CancellationToken ct = default)
    {
        var release = await LatestReleaseAsync(ct).ConfigureAwait(false);
        if (release is null) return null;
        var latest = ParseVersion(release.Tag);
        var current = CurrentVersion;
        if (latest is null || current is null || latest <= current) return null;
        return release.Tag;
    }

    /// <summary>Descarga el .deb del release en la carpeta de datos; devuelve su ruta o null.</summary>
    public static async Task<string?> DownloadDebAsync(LinuxRelease release, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.DebUrl)) return null;
        try
        {
            var dir = Path.Combine(ConfigStore.DataDir, "updates");
            Directory.CreateDirectory(dir);
            var name = Path.GetFileName(new Uri(release.DebUrl).AbsolutePath);
            if (string.IsNullOrWhiteSpace(name)) name = $"midesk-linux_{release.Tag.TrimStart('v')}_amd64.deb";
            var path = Path.Combine(dir, name);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MiDesk-Linux-Updater");
            await using (var source = await http.GetStreamAsync(release.DebUrl, ct).ConfigureAwait(false))
            await using (var target = File.Create(path))
            {
                await source.CopyToAsync(target, ct).ConfigureAwait(false);
            }
            // Igual que en Windows: si no hay SHA-256 publicado no se instala nada (falla cerrado).
            if (string.IsNullOrWhiteSpace(release.DebSha256Url))
            {
                try { File.Delete(path); } catch { }
                Log.Write("Actualización Linux: el release no publica el .sha256 del .deb; no se instala.");
                return null;
            }
            var expectedText = await http.GetStringAsync(release.DebSha256Url, ct).ConfigureAwait(false);
            var expected = expectedText.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            await using var check = File.OpenRead(path);
            var actual = Convert.ToHexString(await System.Security.Cryptography.SHA256
                .HashDataAsync(check, ct).ConfigureAwait(false));
            if (expected.Length == 0 || !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(path); } catch { }
                Log.Write("Actualización Linux: el .deb no coincide con el SHA-256 publicado.");
                return null;
            }
            return path;
        }
        catch (Exception ex)
        {
            Log.Write("Actualización Linux: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Abre el instalador del paquete. Con pkexec, apt pide la contraseña en el
    /// escritorio; si no, el .deb se abre en el centro de software.
    /// </summary>
    public static string InstallDeb(string debPath)
    {
        try
        {
            if (File.Exists("/usr/bin/pkexec"))
            {
                var psi = new ProcessStartInfo("pkexec") { UseShellExecute = false };
                psi.ArgumentList.Add("apt-get");
                psi.ArgumentList.Add("install");
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add(debPath);
                Process.Start(psi);
                return "Instalador abierto: confirma con tu contraseña si se pide.";
            }
            Process.Start(new ProcessStartInfo("xdg-open", debPath) { UseShellExecute = false });
            return "Paquete abierto en el centro de software.";
        }
        catch (Exception ex)
        {
            return "No se pudo instalar la actualización: " + ex.Message;
        }
    }

    /// <summary>Comprueba al arrancar y, si hay versión nueva, avisa con una notificación.</summary>
    public static async Task CheckAndNotifyAsync()
    {
        var tag = await CheckAsync().ConfigureAwait(false);
        if (tag is null) return;
        Log.Write($"Actualización disponible en Linux: {tag} (instalada {CurrentVersion})");
        LinuxNotify.Show("Actualización de MiDesk disponible",
            $"Hay una versión nueva ({tag}). Instálala desde MiDesk: Acciones → Buscar actualizaciones.");
    }
}
