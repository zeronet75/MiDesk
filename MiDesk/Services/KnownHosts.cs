// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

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
            Save(all);
        }
    }

    public static void Remove(string destination)
    {
        lock (Gate)
        {
            var all = Load();
            if (all.Remove(Normalize(destination))) Save(all);
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            try { File.Delete(FilePath); } catch { }
        }
    }

    /// <summary>
    /// Si el ID ya se usó, la huella debe coincidir. Un cambio puede indicar
    /// suplantación o un equipo distinto en la misma dirección.
    /// </summary>
    public static void RequireUnchanged(string id, string fingerprint)
    {
        var known = Get("id:" + IdentityService.NormalizeId(id));
        if (known is null) return;
        if (!string.Equals(known, SecureTransport.NormalizeFingerprint(fingerprint),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "La huella del certificado de ese equipo ha cambiado desde la última conexión.\n\n" +
                "Por seguridad no se ha conectado. Verifique la huella en el equipo remoto " +
                "(Configuración → Cuenta) y olvide las huellas guardadas si el cambio es legítimo.");
    }

    private static void Save(Dictionary<string, string> all)
    {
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

    private static string Normalize(string destination) => destination.Trim().ToLowerInvariant();
}
