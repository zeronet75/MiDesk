using System.Text.Json;

namespace MiDesk.Services;

/// <summary>
/// Huellas TLS conocidas por destino (host:puerto). La primera conexión manual exige
/// que el usuario introduzca la huella que muestra el host; las siguientes deben coincidir.
/// </summary>
public static class KnownHosts
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(ConfigStore.DataDir, "knownhosts.json");

    private static Dictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath))
                       ?? new Dictionary<string, string>();
        }
        catch (Exception ex)
        {
            Log.Write("knownhosts ilegible: " + ex.Message);
        }
        return new Dictionary<string, string>();
    }

    public static string? Get(string destination)
    {
        lock (Gate)
        {
            var all = Load();
            return all.TryGetValue(Normalize(destination), out var fp) ? fp : null;
        }
    }

    public static void Set(string destination, string fingerprint)
    {
        lock (Gate)
        {
            var all = Load();
            all[Normalize(destination)] = SecureTransport.NormalizeFingerprint(fingerprint);
            try
            {
                Directory.CreateDirectory(ConfigStore.DataDir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all, JsonOpts));
            }
            catch (Exception ex)
            {
                Log.Write("no se pudo guardar knownhosts: " + ex.Message);
            }
        }
    }

    private static string Normalize(string destination) => destination.Trim().ToLowerInvariant();
}
