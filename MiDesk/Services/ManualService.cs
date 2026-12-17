// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace MiDesk.Services;

/// <summary>
/// Manual de usuario en HTML, incrustado en la aplicación. Se escribe en la carpeta de
/// configuración y se abre en el navegador, opcionalmente en una sección concreta.
/// </summary>
public static class ManualService
{
    private const string ResourceName = "MiDesk.Manual.manual.html";
    private const string UrlPrefix = "manual:";

    public static string FilePath => Path.Combine(ConfigStore.DataDir, "manual.html");

    /// <summary>Sección pedida por un enlace de noticias del tipo <c>manual:conectar</c>.</summary>
    public static string? SectionFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var trimmed = url.Trim();
        if (!trimmed.StartsWith(UrlPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var section = trimmed[UrlPrefix.Length..].Trim().ToLowerInvariant();
        if (section.Length == 0 || section.Length > 40) return null;
        foreach (var c in section)
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return null;
        return section;
    }

    /// <summary>Escribe el manual en disco y devuelve la ruta del fichero.</summary>
    public static string Extract()
    {
        Directory.CreateDirectory(ConfigStore.DataDir);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("El manual no está incrustado en la aplicación.");
        using var file = File.Create(FilePath);
        stream.CopyTo(file);
        return FilePath;
    }

    /// <summary>Abre el manual en el navegador, en la sección indicada si se pasa.</summary>
    public static string Open(string? section = null)
    {
        var path = Extract();
        var url = new Uri(path).AbsoluteUri;
        if (!string.IsNullOrEmpty(section)) url += "#" + section;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return url;
    }
}
