// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Net.Http;
using System.Text.Json;
using MiDesk.Services;

namespace MiDesk.Linux;

/// <summary>
/// Comprueba si hay una versión nueva de MiDesk en GitHub y avisa con una
/// notificación del escritorio. La instalación del .deb la decide el usuario.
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

    /// <summary>Etiqueta de la versión nueva, o null si ya se tiene la última.</summary>
    public static async Task<string?> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MiDesk-Linux-Updater");
            var json = await http.GetStringAsync(
                $"https://api.github.com/repos/{Repository}/releases/latest", ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tag_name", out var tagElement)) return null;
            var tag = tagElement.GetString() ?? "";
            var latest = ParseVersion(tag);
            var current = CurrentVersion;
            if (latest is null || current is null || latest <= current) return null;
            return tag;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Comprueba al arrancar y, si hay versión nueva, avisa con una notificación.</summary>
    public static async Task CheckAndNotifyAsync()
    {
        var tag = await CheckAsync().ConfigureAwait(false);
        if (tag is null) return;
        Log.Write($"Actualización disponible en Linux: {tag} (instalada {CurrentVersion})");
        LinuxNotify.Show("Actualización de MiDesk disponible",
            $"Hay una versión nueva ({tag}). Descárgala en github.com/{Repository}/releases");
    }
}
