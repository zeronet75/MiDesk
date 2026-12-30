// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Text.Json;

namespace MiDesk.Services;

public static class ConfigStore
{
    public static string DataDir { get; } = ResolveDataDir();

    /// <summary>
    /// Carpeta de datos: la del usuario, salvo en la versión portable (existe
    /// <c>portable.txt</c> junto al ejecutable), que guarda todo junto al programa.
    /// </summary>
    private static string ResolveDataDir()
    {
        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MiDesk");
        try
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt")))
                return fallback;

            var portableDir = Path.Combine(AppContext.BaseDirectory, "MiDesk-data");
            Directory.CreateDirectory(portableDir);

            // Primera ejecución desde el ZIP: se trae la configuración existente para
            // no perder el ID ni los contactos.
            if (!File.Exists(Path.Combine(portableDir, "config.json")) &&
                File.Exists(Path.Combine(fallback, "config.json")))
            {
                foreach (var file in Directory.GetFiles(fallback))
                {
                    try
                    {
                        File.Copy(file, Path.Combine(portableDir, Path.GetFileName(file)), overwrite: false);
                    }
                    catch
                    {
                        // un fichero ocupado no debe impedir arrancar
                    }
                }
            }
            return portableDir;
        }
        catch
        {
            return fallback;
        }
    }

    private static string DefaultPrintFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
                "MiDesk Impresora Virtual");
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "MiDesk Impresora Virtual");
    }

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string ContactsPath => Path.Combine(DataDir, "contacts.json");
    public static string PermissionsPath => Path.Combine(DataDir, "permissions.json");
    public static string RecentsPath => Path.Combine(DataDir, "recents.json");
    public static string PresencePath => Path.Combine(DataDir, "presence.json");
    public static string InvitationsPath => Path.Combine(DataDir, "invitations.json");
    public static string SentInvitationsPath => Path.Combine(DataDir, "sent-invitations.json");
    public static string ChatHistoryPath => Path.Combine(DataDir, "chat-history.json");

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true
    };

    private static readonly object Gate = new();

    public static AppConfig Config { get; private set; } = new();

    /// <summary>
    /// En Unix (Linux/Android) deja un archivo de datos del usuario legible solo por su dueño.
    /// En Windows no hace nada (los secretos van con DPAPI).
    /// </summary>
    internal static void RestrictFile(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
            // Sistema de archivos sin permisos POSIX: nada que hacer
        }
    }

    /// <summary>En Unix deja la carpeta de datos accesible solo por su dueño.</summary>
    internal static void RestrictDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            if (Directory.Exists(path))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch
        {
            // Sistema de archivos sin permisos POSIX: nada que hacer
        }
    }

    internal static void WriteAllTextAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, content);
            RestrictFile(temp);
            File.Move(temp, path, overwrite: true);
            RestrictFile(path);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    internal static AppConfig LoadConfigFromFile(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Opts) ?? new AppConfig();
        }
        catch (Exception ex)
        {
            Log.Write("No se pudo leer la configuración: " + ex.Message);
            var backup = path + ".bad";
            try { File.Copy(path, backup, overwrite: true); }
            catch
            {
                try { File.Move(path, backup, overwrite: true); } catch { }
            }
        }
        return new AppConfig();
    }

    public static void Load()
    {
        lock (Gate)
        {
            Directory.CreateDirectory(DataDir);
            RestrictDirectory(DataDir);
            Config = LoadConfigFromFile(ConfigPath);

            IdentityService.EnsureIdentity(Config);
            if (string.IsNullOrWhiteSpace(Config.ScreenshotPath))
                Config.ScreenshotPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MiDesk");
            if (string.IsNullOrWhiteSpace(Config.RecordingPath))
                Config.RecordingPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MiDesk");
            if (string.IsNullOrWhiteSpace(Config.RecordingNamePrefix))
                Config.RecordingNamePrefix = "midesk";
            if (string.IsNullOrWhiteSpace(Config.PrintWatchFolder))
                Config.PrintWatchFolder = DefaultPrintFolder();
            // Relays por defecto: el principal y los respaldos (Zorin y el VPS). El
            // cliente prueba la lista en orden, así que el VPS se usa siempre que esté activo.
            if (string.IsNullOrWhiteSpace(Config.RelayHost))
                Config.RelayHost = "midesk.movileslaguna.com";
            if (string.IsNullOrWhiteSpace(Config.ExtraRelays))
                Config.ExtraRelays = "midesk.movileslaguna.com:7081, vps.movileslaguna.com:443";
            Save();
        }
    }

    public static void Save()
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(ConfigPath, JsonSerializer.Serialize(Config, Opts));
            }
            catch (Exception ex)
            {
                Log.Write("No se pudo guardar la configuración: " + ex.Message);
            }
        }
    }

    public static List<Contact> LoadContacts()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(ContactsPath))
                    return JsonSerializer.Deserialize<List<Contact>>(File.ReadAllText(ContactsPath), Opts) ?? new();
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron leer los contactos: " + ex.Message);
            }
            return new List<Contact>();
        }
    }

    public static void SaveContacts(IEnumerable<Contact> contacts)
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(ContactsPath, JsonSerializer.Serialize(contacts.ToList(), Opts));
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron guardar los contactos: " + ex.Message);
            }
        }
    }

    public static List<RecentSession> LoadRecents()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(RecentsPath))
                    return JsonSerializer.Deserialize<List<RecentSession>>(File.ReadAllText(RecentsPath), Opts) ?? new();
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron leer las sesiones recientes: " + ex.Message);
            }
            return new List<RecentSession>();
        }
    }

    public static void SaveRecents(IEnumerable<RecentSession> recents)
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(RecentsPath, JsonSerializer.Serialize(recents.ToList(), Opts));
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron guardar las sesiones recientes: " + ex.Message);
            }
        }
    }

    /// <summary>Última vez visto en línea de cada equipo (UTC), para el punto gris de recientes.</summary>
    public static Dictionary<string, DateTime> LoadLastSeen()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(PresencePath))
                    return JsonSerializer.Deserialize<Dictionary<string, DateTime>>(
                        File.ReadAllText(PresencePath), Opts) ?? new();
            }
            catch (Exception ex)
            {
                Log.Write("No se pudo leer la última presencia: " + ex.Message);
            }
            return new Dictionary<string, DateTime>();
        }
    }

    public static void SaveLastSeen(IReadOnlyDictionary<string, DateTime> lastSeen)
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(PresencePath, JsonSerializer.Serialize(lastSeen, Opts));
            }
            catch (Exception ex)
            {
                Log.Write("No se pudo guardar la última presencia: " + ex.Message);
            }
        }
    }

    public static List<Invitation> LoadInvitations()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(InvitationsPath))
                {
                    var list = JsonSerializer.Deserialize<List<Invitation>>(
                        File.ReadAllText(InvitationsPath), Opts) ?? new();
                    return list.OrderByDescending(i => i.ReceivedAt).ToList();
                }
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron leer las invitaciones: " + ex.Message);
            }
            return new List<Invitation>();
        }
    }

    public static void SaveInvitations(IEnumerable<Invitation> invitations)
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(InvitationsPath,
                    JsonSerializer.Serialize(invitations.ToList(), Opts));
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron guardar las invitaciones: " + ex.Message);
            }
        }
    }

    public static List<SentInvitation> LoadSentInvitations()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(SentInvitationsPath))
                    return JsonSerializer.Deserialize<List<SentInvitation>>(
                        File.ReadAllText(SentInvitationsPath), Opts) ?? new();
            }
            catch (Exception ex) { Log.Write("No se pudo leer el historial de invitaciones: " + ex.Message); }
            return new List<SentInvitation>();
        }
    }

    public static void SaveSentInvitations(IEnumerable<SentInvitation> items)
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(SentInvitationsPath, JsonSerializer.Serialize(items.ToList(), Opts));
            }
            catch (Exception ex) { Log.Write("No se pudo guardar el historial de invitaciones: " + ex.Message); }
        }
    }

    public static List<ChatMessageRecord> LoadChatHistory()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(ChatHistoryPath))
                    return JsonSerializer.Deserialize<List<ChatMessageRecord>>(
                        File.ReadAllText(ChatHistoryPath), Opts) ?? new();
            }
            catch (Exception ex) { Log.Write("No se pudo leer el historial de chat: " + ex.Message); }
            return new List<ChatMessageRecord>();
        }
    }

    public static void SaveChatHistory(IEnumerable<ChatMessageRecord> items)
    {
        lock (Gate)
        {
            try
            {
                WriteAllTextAtomic(ChatHistoryPath, JsonSerializer.Serialize(items.ToList(), Opts));
            }
            catch (Exception ex) { Log.Write("No se pudo guardar el historial de chat: " + ex.Message); }
        }
    }

    public static void AddChatMessage(string peerId, string direction, string text)
    {
        lock (Gate)
        {
            var list = LoadChatHistory();
            list.Add(new ChatMessageRecord { PeerId = peerId, Direction = direction, Text = text });
            // Se acota por equipo (no global): cada conversación conserva las suyas.
            if (list.Count(item => item.PeerId == peerId) > MaxChatMessagesPerPeer)
            {
                var first = list.FindIndex(item => item.PeerId == peerId);
                list.RemoveAt(first);
            }
            SaveChatHistory(list);
        }
    }

    /// <summary>Mensajes conservados por cada equipo en el historial de chat.</summary>
    public const int MaxChatMessagesPerPeer = 200;

    /// <summary>Borra el historial de chat guardado: todo, o solo el de un equipo.</summary>
    public static void ClearChatHistory(string? peerId = null)
    {
        lock (Gate)
        {
            var list = LoadChatHistory();
            SaveChatHistory(peerId is null
                ? new List<ChatMessageRecord>()
                : list.Where(item => item.PeerId != peerId));
        }
    }

    private static readonly char[] TrustedSeparators = { ',', ';', '\n', '\r', '\t' };

    /// <summary>True si el ID está en la lista de confianza o marcado como confiable en la libreta.</summary>
    public static bool IsTrustedId(AppConfig cfg, string id)
    {
        var normalized = IdentityService.NormalizeId(id);
        if (normalized.Length == 0) return false;
        foreach (var entry in (cfg.TrustedIds ?? "")
                     .Split(TrustedSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (IdentityService.NormalizeId(entry) == normalized) return true;
        }

        try
        {
            return LoadContacts().Any(c => c.Trusted &&
                IdentityService.NormalizeId(c.Id) == normalized);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Añade o quita un ID de la lista de confianza (configuración y libreta).</summary>
    public static void SetTrusted(string id, bool trusted)
    {
        lock (Gate)
        {
            var normalized = IdentityService.NormalizeId(id);
            if (normalized.Length == 0) return;

            var contacts = LoadContacts();
            var contactChanged = false;
            foreach (var contact in contacts.Where(c => IdentityService.NormalizeId(c.Id) == normalized))
            {
                if (contact.Trusted == trusted) continue;
                contact.Trusted = trusted;
                contactChanged = true;
            }
            if (contactChanged) SaveContacts(contacts);

            var list = (Config.TrustedIds ?? "")
                .Split(TrustedSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Where(entry => IdentityService.NormalizeId(entry) != normalized)
                .ToList();
            if (trusted) list.Add(normalized);
            var next = string.Join(", ", list);
            if (next != (Config.TrustedIds ?? ""))
            {
                Config.TrustedIds = next;
                Save();
            }
        }
    }

    public static void AddRecent(string id, string name)
    {
        lock (Gate)
        {
            var list = LoadRecents();
            var custom = list.FirstOrDefault(r => r.Id == id)?.CustomName ?? "";
            list.RemoveAll(r => r.Id == id);
            list.Insert(0, new RecentSession { Id = id, Name = name, CustomName = custom, When = DateTime.Now });
            if (list.Count > 20) list = list.Take(20).ToList();
            SaveRecents(list);
        }
    }

    public static void RenameRecent(string id, string customName)
    {
        lock (Gate)
        {
            var list = LoadRecents();
            var item = list.FirstOrDefault(r => r.Id == id);
            if (item is null) return;
            item.CustomName = customName.Trim();
            SaveRecents(list);
        }
    }

    /// <summary>Guarda la MAC de un equipo reciente para despertarlo con Wake-on-LAN.</summary>
    public static void SetRecentMac(string id, string mac)
    {
        lock (Gate)
        {
            var list = LoadRecents();
            var item = list.FirstOrDefault(r => r.Id == id);
            if (item is null) return;
            item.Mac = mac.Trim();
            SaveRecents(list);
        }
    }

    /// <summary>Permisos concedidos la última vez a ese equipo, si se recordaron.</summary>
    public static Permissions? LoadPermissionsFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (Gate)
        {
            try
            {
                if (!File.Exists(PermissionsPath)) return null;
                var map = JsonSerializer.Deserialize<Dictionary<string, Permissions>>(
                    File.ReadAllText(PermissionsPath), Opts);
                return map is not null && map.TryGetValue(id.Trim(), out var perms) ? perms : null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Recuerda los permisos concedidos a un equipo para la próxima conexión.</summary>
    public static void SavePermissionsFor(string id, Permissions permissions)
    {
        if (string.IsNullOrWhiteSpace(id) || permissions is null) return;
        lock (Gate)
        {
            var map = new Dictionary<string, Permissions>();
            try
            {
                if (File.Exists(PermissionsPath))
                    map = JsonSerializer.Deserialize<Dictionary<string, Permissions>>(
                              File.ReadAllText(PermissionsPath), Opts) ?? map;
            }
            catch
            {
                map.Clear();
            }
            map[id.Trim()] = permissions;
            try
            {
                WriteAllTextAtomic(PermissionsPath, JsonSerializer.Serialize(map, Opts));
            }
            catch (Exception ex)
            {
                Log.Write("No se pudieron guardar los permisos del equipo: " + ex.Message);
            }
        }
    }

    public static void ForgetPermissionsFor(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        lock (Gate)
        {
            try
            {
                if (!File.Exists(PermissionsPath)) return;
                var map = JsonSerializer.Deserialize<Dictionary<string, Permissions>>(
                    File.ReadAllText(PermissionsPath), Opts);
                if (map is null || !map.Remove(id.Trim())) return;
                WriteAllTextAtomic(PermissionsPath, JsonSerializer.Serialize(map, Opts));
            }
            catch
            {
                // sin permisos guardados que borrar
            }
        }
    }

    public static void RemoveRecent(string id)
    {
        lock (Gate)
        {
            var list = LoadRecents();
            list.RemoveAll(r => r.Id == id);
            SaveRecents(list);
        }
    }
}
