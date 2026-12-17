// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

/// <summary>
/// Grabaciones abiertas (pantalla y sesión) para poder finalizarlas al cerrar la
/// aplicación. Si el proceso termina sin <see cref="Dispose"/>, el MP4 queda a 0 bytes.
/// </summary>
internal static class RecordingRegistry
{
    private static readonly List<IDisposable> Items = new();

    public static void Add(IDisposable recorder)
    {
        lock (Items) Items.Add(recorder);
    }

    public static void Remove(IDisposable recorder)
    {
        lock (Items) Items.Remove(recorder);
    }

    public static void DisposeAll()
    {
        IDisposable[] copy;
        lock (Items)
        {
            copy = Items.ToArray();
            Items.Clear();
        }

        foreach (var recorder in copy)
        {
            try { recorder.Dispose(); } catch { }
        }
    }
}
