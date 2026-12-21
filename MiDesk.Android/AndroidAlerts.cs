using Android.Media;

namespace MiDesk.Droid;

/// <summary>
/// Avisos sonoros de la app Android con los tonos del sistema (mismas alertas que
/// la versión de escritorio: chat, solicitud entrante, sesión terminada o perdida).
/// </summary>
public static class AndroidAlerts
{
    public static void Chat() => Play(RingtoneType.Notification);

    public static void IncomingRequest() => Play(RingtoneType.Notification);

    public static void SessionEnded() => Play(RingtoneType.Notification);

    public static void ConnectionLost() => Play(RingtoneType.Alarm);

    private static void Play(RingtoneType type)
    {
        try
        {
            var uri = RingtoneManager.GetDefaultUri(type);
            if (uri is null) return;
            var ringtone = RingtoneManager.GetRingtone(global::Android.App.Application.Context, uri);
            // Sin Dispose inmediato: el objeto se libera con el GC y el tono termina solo.
            ringtone?.Play();
        }
        catch
        {
            // sin tono disponible: nunca debe romper la app
        }
    }
}
