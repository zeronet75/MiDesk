using System.Text.Json;

namespace MiDesk.Services;

public static class ConfigStore
{
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MiDesk");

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
    public static string RecentsPath => Path.Combine(DataDir, "recents.json");
    public static string InvitationsPath => Path.Combine(DataDir, "invitations.json");

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true
    };

    public static AppConfig Config { get; private set; } = new();

    public static void Load()
    {
        Directory.CreateDirectory(DataDir);
        try
        {
            if (File.Exists(ConfigPath))
                Config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), Opts) ?? new AppConfig();
        }
        catch (Exception ex)
        {
            Log.Write("No se pudo leer la configuración: " + ex.Message);
            Config = new AppConfig();
        }

        IdentityService.EnsureIdentity(Config);
        if (string.IsNullOrWhiteSpace(Config.ScreenshotPath))
            Config.ScreenshotPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MiDesk");
        if (string.IsNullOrWhiteSpace(Config.RecordingPath))
            Config.RecordingPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MiDesk");
        if (string.IsNullOrWhiteSpace(Config.RecordingNamePrefix))
            Config.RecordingNamePrefix = "midesk";
        if (string.IsNullOrWhiteSpace(Config.PrintWatchFolder))
            Config.PrintWatchFolder = DefaultPrintFolder();
        Save();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config, Opts));
        }
        catch (Exception ex)
        {
            Log.Write("No se pudo guardar la configuración: " + ex.Message);
        }
    }

    public static List<Contact> LoadContacts()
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

    public static void SaveContacts(IEnumerable<Contact> contacts)
    {
        try
        {
            File.WriteAllText(ContactsPath, JsonSerializer.Serialize(contacts.ToList(), Opts));
        }
        catch (Exception ex)
        {
            Log.Write("No se pudieron guardar los contactos: " + ex.Message);
        }
    }

    public static List<RecentSession> LoadRecents()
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

    public static void SaveRecents(IEnumerable<RecentSession> recents)
    {
        try
        {
            File.WriteAllText(RecentsPath, JsonSerializer.Serialize(recents.ToList(), Opts));
        }
        catch (Exception ex)
        {
            Log.Write("No se pudieron guardar las sesiones recientes: " + ex.Message);
        }
    }

    public static List<Invitation> LoadInvitations()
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

    public static void SaveInvitations(IEnumerable<Invitation> invitations)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(InvitationsPath,
                JsonSerializer.Serialize(invitations.ToList(), Opts));
        }
        catch (Exception ex)
        {
            Log.Write("No se pudieron guardar las invitaciones: " + ex.Message);
        }
    }

    public static void AddRecent(string id, string name)
    {
        var list = LoadRecents();
        var custom = list.FirstOrDefault(r => r.Id == id)?.CustomName ?? "";
        list.RemoveAll(r => r.Id == id);
        list.Insert(0, new RecentSession { Id = id, Name = name, CustomName = custom, When = DateTime.Now });
        if (list.Count > 20) list = list.Take(20).ToList();
        SaveRecents(list);
    }

    public static void RenameRecent(string id, string customName)
    {
        var list = LoadRecents();
        var item = list.FirstOrDefault(r => r.Id == id);
        if (item is null) return;
        item.CustomName = customName.Trim();
        SaveRecents(list);
    }

    public static void RemoveRecent(string id)
    {
        var list = LoadRecents();
        list.RemoveAll(r => r.Id == id);
        SaveRecents(list);
    }
}
