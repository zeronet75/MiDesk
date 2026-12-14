using System.Runtime.InteropServices;

namespace MiDesk.Services;

/// <summary>Avisos sonoros del sistema (asíncronos y sin recursos externos).</summary>
public static class AlertSound
{
    private const uint MbIconHand = 0x00000010;
    private const uint MbIconExclamation = 0x00000030;
    private const uint MbIconAsterisk = 0x00000040;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);

    /// <summary>Ha llegado una solicitud de conexión (ventana de permiso).</summary>
    public static void IncomingRequest() => Play(MbIconExclamation);

    /// <summary>La sesión ha terminado de forma voluntaria por cualquiera de los dos lados.</summary>
    public static void SessionEnded() => Play(MbIconAsterisk);

    /// <summary>Se ha perdido la conexión sin cierre voluntario.</summary>
    public static void ConnectionLost() => Play(MbIconHand);

    private static void Play(uint type)
    {
        try { MessageBeep(type); } catch { }
    }
}
