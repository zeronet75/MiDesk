// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Text.Json;

namespace MiDesk.Services;

/// <summary>Una conexión entrante o saliente establecida.</summary>
public sealed class ConnectionEntry
{
    public DateTime When { get; set; }
    /// <summary>«in» si alguien se conectó a este equipo, «out» si salimos nosotros.</summary>
    public string Direction { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Route { get; set; } = "";

    public string DirectionText => Direction == "in" ? "Entrante" : "Saliente";
}

/// <summary>Historial de conexiones establecidas, guardado en connections.json.</summary>
public static class ConnectionLog
{
    public const int MaxEntries = 500;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static string PathFile => Path.Combine(ConfigStore.DataDir, "connections.json");

    public static List<ConnectionEntry> Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(PathFile))
                    return JsonSerializer.Deserialize<List<ConnectionEntry>>(File.ReadAllText(PathFile), Opts)
                           ?? new List<ConnectionEntry>();
            }
            catch
            {
                // registro ilegible: se empieza de cero sin romper nada
            }
            return new List<ConnectionEntry>();
        }
    }

    public static void Add(string direction, string id, string name, string route)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        lock (Gate)
        {
            var list = Load();
            list.Add(new ConnectionEntry
            {
                When = DateTime.Now,
                Direction = direction == "in" ? "in" : "out",
                Id = id.Trim(),
                Name = (name ?? "").Trim(),
                Route = (route ?? "").Trim()
            });
            if (list.Count > MaxEntries) list = list.Skip(list.Count - MaxEntries).ToList();
            Save(list);
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(PathFile)) File.Delete(PathFile);
            }
            catch
            {
                // sin permisos: se queda como estaba
            }
        }
    }

    private static void Save(List<ConnectionEntry> list)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.DataDir);
            ConfigStore.WriteAllTextAtomic(PathFile, JsonSerializer.Serialize(list, Opts));
        }
        catch
        {
            // el registro es informativo: no debe tumbar la aplicación
        }
    }
}
