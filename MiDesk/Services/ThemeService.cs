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

        if (theme == "sistema" && !_watchingSystem)
        {
            _watchingSystem = true;
            SystemEvents.UserPreferenceChanged += (_, _) => Apply("sistema");
        }
    }
}
