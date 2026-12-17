// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Text.Json;

namespace MiDesk.Services;

/// <summary>Un archivo enviado o recibido en una sesión.</summary>
public sealed class TransferEntry
{
    public DateTime When { get; set; }
    /// <summary>«in» recibido, «out» enviado.</summary>
    public string Direction { get; set; } = "";
    public string PeerId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }

    public string DirectionText => Direction == "in" ? "Recibido" : "Enviado";
}

/// <summary>Historial de transferencias de archivos, guardado en transfers.json.</summary>
public static class TransferHistory
{
    public const int MaxEntries = 300;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static string PathFile => Path.Combine(ConfigStore.DataDir, "transfers.json");

    public static List<TransferEntry> Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(PathFile))
                    return JsonSerializer.Deserialize<List<TransferEntry>>(File.ReadAllText(PathFile), Opts)
                           ?? new List<TransferEntry>();
            }
            catch
            {
                // historial ilegible: se empieza de cero
            }
            return new List<TransferEntry>();
        }
    }

    public static void Add(string direction, string peerId, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        lock (Gate)
        {
            var list = Load();
            long size = 0;
            try { size = new FileInfo(filePath).Length; } catch { }
            list.Add(new TransferEntry
            {
                When = DateTime.Now,
                Direction = direction == "in" ? "in" : "out",
                PeerId = (peerId ?? "").Trim(),
                Name = Path.GetFileName(filePath),
                Path = filePath,
                Size = size
            });
            if (list.Count > MaxEntries) list = list.Skip(list.Count - MaxEntries).ToList();
            try
            {
                Directory.CreateDirectory(ConfigStore.DataDir);
                ConfigStore.WriteAllTextAtomic(PathFile, JsonSerializer.Serialize(list, Opts));
            }
            catch
            {
                // el historial es informativo
            }
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            try { if (File.Exists(PathFile)) File.Delete(PathFile); } catch { }
        }
    }
}
