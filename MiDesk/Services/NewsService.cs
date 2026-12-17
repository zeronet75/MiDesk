// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text.Json;

namespace MiDesk.Services;

/// <summary>
/// Noticias servidas por nuestros relays (fichero <c>news.json</c> del relay) y copia
/// en caché local para mostrarlas también sin conexión.
/// </summary>
public static class NewsService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string CachePath => Path.Combine(ConfigStore.DataDir, "news-cache.json");

    /// <summary>Interpreta y sanea una lista JSON de noticias; nunca lanza por JSON inválido.</summary>
    public static IReadOnlyList<NewsItem> Parse(string json)
    {
        try
        {
            var items = JsonSerializer.Deserialize<List<NewsItem>>(json, JsonOpts) ?? new();
            return Sanitize(items);
        }
        catch
        {
            return Array.Empty<NewsItem>();
        }
    }

    public static IReadOnlyList<NewsItem> LoadCache()
    {
        try
        {
            if (File.Exists(CachePath))
                return Parse(File.ReadAllText(CachePath));
        }
        catch (Exception ex)
        {
            Log.Write("Noticias (caché): " + ex.Message);
        }
        return Array.Empty<NewsItem>();
    }

    public static void SaveCache(IEnumerable<NewsItem> items)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.DataDir);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(items.ToList(), JsonOpts));
        }
        catch (Exception ex)
        {
            Log.Write("Noticias (guardar caché): " + ex.Message);
        }
    }

    /// <summary>
    /// Pide las noticias al relay. Devuelve null si ningún relay respondió (sin conexión)
    /// o una lista (posiblemente vacía) si el relay contestó correctamente.
    /// </summary>
    public static async Task<IReadOnlyList<NewsItem>?> RefreshAsync(RelayPool relay, CancellationToken ct)
    {
        var raw = await relay.GetNewsJsonAsync(ct);
        if (raw is null) return null;

        var items = raw.Length == 0 ? Array.Empty<NewsItem>() : Parse(raw);
        SaveCache(items);
        return items;
    }

    /// <summary>Enlaces al manual del programa: <c>manual:seccion</c>.</summary>
    private static bool IsManualLink(string url)
    {
        const string prefix = "manual:";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var section = url[prefix.Length..];
        if (section.Length is 0 or > 40) return false;
        foreach (var c in section)
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
        return true;
    }

    private static List<NewsItem> Sanitize(List<NewsItem> items)
    {
        var result = new List<NewsItem>();
        foreach (var item in items)
        {
            if (item is null) continue;

            var title = (item.Title ?? "").Trim();
            var text = (item.Text ?? "").Trim();
            if (title.Length == 0 && text.Length == 0) continue;

            if (title.Length > 80) title = title[..80];
            if (text.Length > 300) text = text[..300];

            var date = (item.Date ?? "").Trim();
            if (date.Length > 20) date = date[..20];

            var url = (item.Url ?? "").Trim();
            if (!IsManualLink(url) &&
                (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            {
                url = "";
            }

            result.Add(new NewsItem { Title = title, Text = text, Date = date, Url = url });
            if (result.Count >= 12) break;
        }
        return result;
    }
}
