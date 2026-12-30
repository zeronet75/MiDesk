// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Collections.Generic;
using System.Net;

namespace MiDesk.Services;

/// <summary>
/// Protección contra fuerza bruta por clave: tras varios fallos en una ventana
/// se bloquea un tiempo. Compartida por los hosts de Windows, Linux y Android.
/// </summary>
public sealed class AuthThrottle
{
    private const int MaxFailures = 5;
    private const int MaxEntries = 1024;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BlockDuration = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, (int Failures, DateTime First, DateTime BlockedUntil)> _state = new();

    /// <summary>
    /// Clave del intento a partir de la etiqueta de la conexión: IP si la hay y
    /// «relay» compartido (la etiqueta del relay lleva un token único por intento).
    /// </summary>
    public static string KeyFor(string label)
    {
        var raw = label.StartsWith("udp:", StringComparison.OrdinalIgnoreCase) ? label[4..] : label;
        var host = raw;
        if (raw.StartsWith('['))
        {
            var end = raw.IndexOf(']');
            if (end > 0) host = raw[1..end];
        }
        else
        {
            var first = raw.IndexOf(':');
            if (first > 0 && first == raw.LastIndexOf(':')) host = raw[..first];
        }
        if (IPAddress.TryParse(host, out var address)) return address.ToString();
        var normalized = raw.Trim().ToLowerInvariant();
        if (normalized.Length > 128) normalized = normalized[..128];
        // La etiqueta del relay es `relay:<token>` (token único por intento): todos los
        // intentos por relay comparten la clave para que el bloqueo tras 5 fallos funcione.
        if (normalized.StartsWith("relay:", StringComparison.OrdinalIgnoreCase)) return "relay";
        if (normalized.StartsWith("label:relay:", StringComparison.OrdinalIgnoreCase)) return "relay";
        return "label:" + normalized;
    }

    public bool IsBlocked(string key)
    {
        lock (_gate)
        {
            if (!_state.TryGetValue(key, out var state)) return false;
            var now = DateTime.UtcNow;
            if (state.BlockedUntil > now) return true;
            if (now - state.First > FailureWindow || state.BlockedUntil != default)
            {
                _state.Remove(key);
                return false;
            }
            return false;
        }
    }

    /// <summary>Anota un fallo; devuelve lo que conviene tardar antes de responder.</summary>
    public TimeSpan RegisterFailure(string key)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            PruneLocked(now);
            if (!_state.TryGetValue(key, out var state) || now - state.First > FailureWindow)
            {
                if (!_state.ContainsKey(key) && _state.Count >= MaxEntries)
                {
                    var oldest = _state.OrderBy(pair => pair.Value.First).First();
                    _state.Remove(oldest.Key);
                }
                state = (0, now, default);
            }
            state.Failures++;
            if (state.Failures >= MaxFailures)
            {
                state.BlockedUntil = now + BlockDuration;
                Log.Write($"Acceso: bloqueo temporal para {key} tras {state.Failures} intentos fallidos.");
            }
            _state[key] = state;
            var delayMs = Math.Min(3000, 200 * state.Failures);
            return TimeSpan.FromMilliseconds(delayMs);
        }
    }

    public void Reset(string key)
    {
        lock (_gate) _state.Remove(key);
    }

    private void PruneLocked(DateTime now)
    {
        if (_state.Count == 0) return;
        List<string>? expired = null;
        foreach (var (key, state) in _state)
        {
            if (state.BlockedUntil > now) continue;
            if (state.BlockedUntil != default || now - state.First > FailureWindow)
                (expired ??= new List<string>()).Add(key);
        }
        if (expired is null) return;
        foreach (var key in expired) _state.Remove(key);
    }
}
