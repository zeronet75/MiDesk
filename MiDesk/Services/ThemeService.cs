// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using Microsoft.Win32;

namespace MiDesk.Services;

/// <summary>
/// Cambia la paleta de la aplicación en caliente sustituyendo el diccionario de
/// recursos. Los estilos usan DynamicResource, así que las ventanas abiertas se
/// actualizan sin reiniciar.
/// </summary>
public static class ThemeService
{
    private static readonly object Gate = new();
    private static volatile string? _configuredTheme;
    private static bool _watchingSystem;

    public static string DictionaryPath(string? theme, bool systemUsesLight) =>
        IsLight(theme, systemUsesLight) ? "Themes/Light.xaml" : "Themes/Dark.xaml";

    public static bool IsLight(string? theme, bool systemUsesLight) =>
        theme == "claro" || (theme == "sistema" && systemUsesLight);

    public static bool SystemUsesLight()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0);
            return value is int light && light != 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Apply(string? theme)
    {
        _configuredTheme = theme;

        var app = Application.Current;
        if (app is null) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(new Action(() => ApplyOnUi(theme)));
            return;
        }
        ApplyOnUi(theme);
    }

    private static void ApplyOnUi(string? theme)
    {
        _configuredTheme = theme;
        var resources = Application.Current?.Resources;
        if (resources is null) return;

        var path = DictionaryPath(theme, SystemUsesLight());
        var merged = resources.MergedDictionaries;

        var current = merged.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.Contains("Themes/", StringComparison.OrdinalIgnoreCase) == true);

        var replacement = new ResourceDictionary { Source = new Uri(path, UriKind.Relative) };
        if (current is null) merged.Insert(0, replacement);
        else merged[merged.IndexOf(current)] = replacement;

        Log.Write($"Tema aplicado: {path} (tema='{theme}', diccionarios={merged.Count})");

        if (theme == "sistema") EnsureSystemWatcher();
        else DetachSystemWatcher();
    }

    private static void EnsureSystemWatcher()
    {
        lock (Gate)
        {
            if (_watchingSystem) return;
            _watchingSystem = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    private static void DetachSystemWatcher()
    {
        lock (Gate)
        {
            if (!_watchingSystem) return;
            _watchingSystem = false;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_configuredTheme != "sistema") return;
        var app = Application.Current;
        if (app is null) return;
        if (app.Dispatcher.CheckAccess())
        {
            ApplyOnUi("sistema");
            return;
        }
        try
        {
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_configuredTheme == "sistema") ApplyOnUi("sistema");
            }));
        }
        catch
        {
            // La aplicación puede estar cerrándose.
        }
    }
}
