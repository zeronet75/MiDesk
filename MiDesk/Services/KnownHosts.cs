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

    private static Dictionary<string, string>? Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath))
                       ?? new Dictionary<string, string>();
            return new Dictionary<string, string>();
        }
        catch (Exception ex)
        {
            // Existe pero no se puede leer: no se pueden comparar las huellas (se falla cerrado).
            Log.Write("knownhosts ilegible: " + ex.Message);
            return null;
        }
    }

    public static string? Get(string destination)
    {
        lock (Gate)
        {
            var all = Load();
            return all is not null && all.TryGetValue(Normalize(destination), out var fp) ? fp : null;
        }
    }

    public static void Set(string destination, string fingerprint)
    {
        if (!SecureTransport.IsValidFingerprint(fingerprint)) return;
        lock (Gate)
        {
            var all = Load();
            if (all is null)
            {
                // No se sobrescribe un fichero ilegible: se perderían todas las huellas.
                Log.Write("no se guarda la huella: knownhosts ilegible");
                return;
            }
            all[Normalize(destination)] = SecureTransport.NormalizeFingerprint(fingerprint);
            Save(all);
        }
    }

    public static void Remove(string destination)
    {
        lock (Gate)
        {
            var all = Load();
            if (all is not null && all.Remove(Normalize(destination))) Save(all);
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
        lock (Gate)
        {
            var all = Load();
            if (all is null)
                throw new InvalidOperationException(
                    "No se pudo leer la lista de huellas conocidas (knownhosts.json).\n\n" +
                    "Por seguridad no se ha conectado. Restaure o borre ese fichero y vuelva a intentarlo.");
            var known = all.TryGetValue(Normalize("id:" + IdentityService.NormalizeId(id)), out var fp) ? fp : null;
            if (known is null) return;
            if (!string.Equals(known, SecureTransport.NormalizeFingerprint(fingerprint),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "La huella del certificado de ese equipo ha cambiado desde la última conexión.\n\n" +
                    "Por seguridad no se ha conectado. Verifique la huella en el equipo remoto " +
                    "(Configuración → Cuenta) y olvide las huellas guardadas si el cambio es legítimo.");
        }
    }

    private static void Save(Dictionary<string, string> all)
    {
        try
        {
            // Escritura atómica: un corte a medias perdería todas las fijaciones.
            ConfigStore.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(all, JsonOpts));
        }
        catch (Exception ex)
        {
            Log.Write("no se pudo guardar knownhosts: " + ex.Message);
        }
    }

    private static string Normalize(string destination) => destination.Trim().ToLowerInvariant();
}
