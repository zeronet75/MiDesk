// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Collections.Generic;

namespace MiDesk.Services;

/// <summary>
/// Estado de presencia de los equipos de «Sesiones recientes»: el último valor
/// consultado, la última vez que se les vio en línea y los indicadores de cada
/// tarjeta. Un mismo equipo puede tener varias tarjetas (la tira inferior y la
/// pestaña de recientes), así que se guardan todas.
/// </summary>
public sealed class PresenceTracker<TDot>
{
    private readonly Dictionary<string, bool?> _states = new();
    private readonly Dictionary<string, DateTime> _lastSeen = new();
    private readonly Dictionary<string, List<TDot>> _dots = new();

    /// <summary>Última vez visto en línea por ID (UTC).</summary>
    public IReadOnlyDictionary<string, DateTime> LastSeen => _lastSeen;

    /// <summary>Restaura las marcas de última presencia guardadas en disco.</summary>
    public void SeedLastSeen(IEnumerable<KeyValuePair<string, DateTime>> values)
    {
        foreach (var (id, when) in values) _lastSeen[id] = when;
    }

    public DateTime? LastSeenOf(string id) => _lastSeen.TryGetValue(id, out var when) ? when : null;

    /// <summary>Se llama al reconstruir las tarjetas: los indicadores viejos dejan de valer.</summary>
    public void ClearDots() => _dots.Clear();

    public void AddDot(string id, TDot dot)
    {
        if (!_dots.TryGetValue(id, out var list))
            _dots[id] = list = new List<TDot>();
        list.Add(dot);
    }

    /// <summary>Todos los indicadores de un equipo (vacío si no hay tarjetas).</summary>
    public IReadOnlyList<TDot> DotsFor(string id) =>
        _dots.TryGetValue(id, out var list) ? list : Array.Empty<TDot>();

    /// <summary>
    /// Registra el estado consultado. Devuelve true solo si cambió desde la última
    /// vez, para no repetir logs ni guardar en disco en cada sondeo. La marca de
    /// última presencia sí se refresca en cada observación en línea, aunque el
    /// estado no cambie: si no, «sin conexión desde» mostraría la primera vez vista.
    /// </summary>
    public bool Update(string id, bool? online, DateTime nowUtc)
    {
        if (online == true) _lastSeen[id] = nowUtc;
        if (_states.TryGetValue(id, out var previous) && previous == online) return false;
        _states[id] = online;
        return true;
    }

    /// <summary>Descarta las marcas de equipos que ya no están en recientes. True si quitó alguna.</summary>
    public bool Prune(IReadOnlyCollection<string> keep)
    {
        List<string>? stale = null;
        foreach (var id in _lastSeen.Keys)
            if (!keep.Contains(id)) (stale ??= new List<string>()).Add(id);
        if (stale is null) return false;
        foreach (var id in stale) _lastSeen.Remove(id);
        return true;
    }
}
