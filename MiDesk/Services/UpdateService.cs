// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MiDesk.Services;

/// <summary>Información de una versión nueva publicada en GitHub.</summary>
public sealed class UpdateInfo
{
    public string Version { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Sha256 { get; init; } = "";
    /// <summary>URL del asset «.sha256» si la API no publica el digest del instalador.</summary>
    public string Sha256Url { get; init; } = "";
    public long Size { get; init; }
}

/// <summary>
/// Comprueba los releases de GitHub, descarga el instalador nuevo y lo ejecuta
/// para que MiDesk se actualice solo.
/// </summary>
public static class UpdateService
{
    public const string Repository = "zeronet75/MiDesk";
    private static readonly Uri LatestRelease =
        new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly Uri ReleasesList =
        new($"https://api.github.com/repos/{Repository}/releases?per_page=10");
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MiDesk-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>True si MiDesk se ejecuta como versión portable (sin instalador).</summary>
    public static bool IsPortable =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    /// <summary>Sufijo del fichero del release que corresponde a esta instalación.</summary>
    public static string AssetSuffix => IsPortable ? "-portable.zip" : "-setup.exe";

    /// <summary>Versión de este build, por ejemplo «0.1.0».</summary>
    public static string CurrentVersion
    {
        get
        {
            var info = typeof(UpdateService).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
                return info.Split('+')[0].Trim();
            var v = typeof(UpdateService).Assembly.GetName().Version;
            return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// <summary>Compara versiones tipo «v0.2.1»; devuelve &gt;0 si <paramref name="a"/> es mayor.</summary>
    public static int CompareVersions(string a, string b)
    {
        static int[] Parts(string value) =>
            value.Trim().TrimStart('v', 'V').Split('-')[0].Split('.')
                .Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();

        var pa = Parts(a ?? "");
        var pb = Parts(b ?? "");
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    /// <summary>Versión nueva disponible, o null si ya se tiene la última.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        var beta = ConfigStore.Config.BetaChannel;
        using var response = await Http
            .GetAsync(beta ? ReleasesList : LatestRelease, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        using var doc = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return ParseRelease(doc.RootElement, beta);
    }

    /// <summary>
    /// Elige el release y lo convierte en <see cref="UpdateInfo"/>: instalador de esta
    /// instalación, tamaño y firma (digest del asset o, si falta, la URL del «.sha256»).
    /// </summary>
    internal static UpdateInfo? ParseRelease(JsonElement document, bool beta)
    {
        var root = PickRelease(document, beta);
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("tag_name", out var tagElement)) return null;
        var tag = tagElement.GetString() ?? "";
        if (CompareVersions(tag, CurrentVersion) <= 0) return null;

        var notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            if (!name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            if (url.Length == 0) continue;
            var size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var bytes) ? bytes : 0;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            var sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest[7..]
                : "";
            // Respaldo: un asset «<nombre>.sha256» junto al instalador.
            var shaUrl = "";
            foreach (var extra in assets.EnumerateArray())
            {
                var extraName = extra.TryGetProperty("name", out var en) ? en.GetString() ?? "" : "";
                if (!extraName.Equals(name + ".sha256", StringComparison.OrdinalIgnoreCase)) continue;
                shaUrl = extra.TryGetProperty("browser_download_url", out var eu) ? eu.GetString() ?? "" : "";
            }
            return new UpdateInfo
            {
                Version = tag.TrimStart('v', 'V'),
                Notes = notes,
                Name = name,
                Url = url,
                Size = size,
                Sha256 = sha,
                Sha256Url = shaUrl
            };
        }
        return null;
    }

    /// <summary>
    /// Elige el release a usar: el de «latest» tal cual, o el más nuevo (beta incluida)
    /// de la lista saltando los borradores.
    /// </summary>
    internal static JsonElement PickRelease(JsonElement root, bool beta)
    {
        if (!beta) return root;
        if (root.ValueKind != JsonValueKind.Array) return default;
        foreach (var release in root.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                continue;
            return release;
        }
        return default;
    }

    /// <summary>Descarga el instalador en la carpeta temporal y devuelve su ruta.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct)
    {
        var dir = Path.Combine(Path.GetTempPath(), "MiDesk-Update");
        Directory.CreateDirectory(dir);
        var fileName = string.IsNullOrWhiteSpace(info.Name)
            ? $"MiDesk-{info.Version}{AssetSuffix}"
            : Path.GetFileName(info.Name);
        var path = Path.Combine(dir, fileName);

        using var response = await Http
            .GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = File.Create(path))
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                total += read;
                if (info.Size > 0)
                    progress?.Report((int)Math.Min(100, total * 100 / info.Size));
            }
        }

        if (info.Size > 0 && new FileInfo(path).Length != info.Size)
            throw new InvalidOperationException("La descarga no tiene el tamaño esperado.");
        // La firma viene del digest del asset o, si la API no lo da, del .sha256 publicado.
        var expected = info.Sha256;
        if (expected.Length == 0 && info.Sha256Url.Length > 0)
        {
            var text = await Http.GetStringAsync(info.Sha256Url, ct).ConfigureAwait(false);
            expected = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "";
        }
        // Falla cerrado: sin SHA-256 publicado no se acepta el archivo descargado.
        if (expected.Length == 0)
        {
            try { File.Delete(path); } catch { }
            throw new InvalidOperationException("El release no publica la firma SHA-256 de la descarga.");
        }
        using (var file = File.OpenRead(path))
        {
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256
                .HashDataAsync(file, ct).ConfigureAwait(false));
            if (!hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(path); } catch { }
                throw new InvalidOperationException("La descarga no coincide con la firma SHA-256 publicada.");
            }
        }
        return path;
    }

    /// <summary>Ejecuta el instalador descargado (Inno Setup cierra MiDesk y lo actualiza).</summary>
    public static void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    /// <summary>
    /// Versión portable: un script espera a que MiDesk se cierre, descomprime el ZIP
    /// nuevo encima de su carpeta y vuelve a abrir el programa.
    /// </summary>
    public static void RunPortableUpdate(string zipPath)
    {
        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var exe = Path.Combine(appDir, "MiDesk.exe");
        var script = Path.Combine(Path.GetDirectoryName(zipPath) ?? Path.GetTempPath(), "apply-update.cmd");
        var pid = Environment.ProcessId;
        var lines = new[]
        {
            "@echo off",
            ":wait",
            $"tasklist /FI \"PID eq {pid}\" | find \"{pid}\" >nul",
            "if not errorlevel 1 (",
            "  timeout /t 1 /nobreak >nul",
            "  goto wait",
            ")",
            $"tar -xf \"{zipPath}\" -C \"{appDir}\"",
            $"start \"\" \"{exe}\"",
            $"del \"{zipPath}\"",
            "(goto) 2>nul & del \"%~f0\""
        };
        File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }
}
