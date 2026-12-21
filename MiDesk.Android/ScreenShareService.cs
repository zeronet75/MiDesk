using System;
using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Hardware.Display;
using Android.Media;
using Android.Media.Projection;
using Android.OS;
using Android.Views;
using SkiaSharp;

namespace MiDesk.Droid;

/// <summary>
/// Servicio en primer plano que captura la pantalla del móvil con MediaProjection
/// y publica fotogramas JPEG codificados.
/// </summary>
[Service(Exported = false, ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeMediaProjection)]
public class ScreenShareService : Service
{
    public const string ExtraResultCode = "resultCode";
    public const string ExtraData = "data";
    private const string ChannelId = "midesk_share";
    private const int NotificationId = 1001;

    public static ScreenShareService? Current { get; private set; }

    /// <summary>JPEG, ancho, alto. Se invoca desde un hilo de captura.</summary>
    public static event Action<byte[], int, int>? FrameReady;

    /// <summary>Tamaño real del último fotograma capturado (para mapear la entrada).</summary>
    public static int FrameWidth { get; private set; }
    public static int FrameHeight { get; private set; }

    /// <summary>Rotación (grados) del display cuando se capturó el fotograma.</summary>
    public static int FrameRotation { get; private set; }

    private MediaProjection? _projection;
    private VirtualDisplay? _display;
    private ImageReader? _reader;
    private int _width;
    private int _height;
    private int _density;
    private long _lastCaptureAt;
    // La codificación JPEG es pesada: se hace en su propio hilo, no en el de la interfaz.
    private HandlerThread? _captureThread;
    private Handler? _captureHandler;
    private global::Android.Hardware.Display.DisplayManager.IDisplayListener? _displayListener;

    /// <summary>Rotación actual del display en grados (0/90/180/270).</summary>
    public static int CurrentRotationDegrees()
    {
        try
        {
            var context = (global::Android.Content.Context?)Current ?? global::Android.App.Application.Context;
            var dm = (global::Android.Hardware.Display.DisplayManager?)context.GetSystemService(global::Android.Content.Context.DisplayService);
            var display = dm?.GetDisplay(global::Android.Views.Display.DefaultDisplay);
            return display is null ? 0 : (int)display.Rotation * 90;
        }
        catch { return 0; }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    /// <summary>Métricas reales del display en su rotación actual (no las de la ventana de la app).</summary>
    public static global::Android.Util.DisplayMetrics RealMetrics()
    {
        var metrics = new global::Android.Util.DisplayMetrics();
        var context = (global::Android.Content.Context?)Current ?? global::Android.App.Application.Context;
        var dm = (global::Android.Hardware.Display.DisplayManager?)context.GetSystemService(global::Android.Content.Context.DisplayService);
        var display = dm?.GetDisplay(global::Android.Views.Display.DefaultDisplay);
        if (display is not null)
        {
#pragma warning disable CA1422 // GetRealMetrics está obsoleto en 31+, pero sigue devolviendo el tamaño real
            display.GetRealMetrics(metrics);
#pragma warning restore CA1422
            return metrics;
        }
        var baseMetrics = context.Resources!.DisplayMetrics!;
        metrics.SetTo(baseMetrics);
        return metrics;
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent is null)
        {
            // Sin intent no hay consentimiento que reutilizar: no se queda el servicio vivo.
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        Current = this;
        CreateChannel();
        // Tocar la notificación vuelve a la app.
        var open = PendingIntent.GetActivity(this, 0,
            new global::Android.Content.Intent(this, typeof(MainActivity)),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        // En Android 8+ el builder lleva canal (obligatorio); en versiones anteriores no existe.
        Notification.Builder builder;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            builder = new Notification.Builder(this, ChannelId);
        else
#pragma warning disable CA1416 // rama solo alcanzable en versiones anteriores a 26
            builder = new Notification.Builder(this);
#pragma warning restore CA1416
        var notification = builder
            .SetContentTitle(GetString(Resource.String.share_title))
            .SetContentText(GetString(Resource.String.share_text))
            .SetSmallIcon(global::Android.Resource.Drawable.IcMenuShare)
            .SetContentIntent(open)
            .SetOngoing(true)
            .Build();
        // Android 14 exige el servicio en primer plano ANTES de usar la proyección.
        StartForeground(NotificationId, notification);

        var resultCode = intent.GetIntExtra(ExtraResultCode, 0);
#pragma warning disable CA1422 // GetParcelableExtra(string) está obsoleto en 33+ pero sigue funcionando
        var data = intent.GetParcelableExtra(ExtraData) as Intent;
#pragma warning restore CA1422
        if (data is null)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        var metrics = RealMetrics();
        _width = metrics.WidthPixels;
        _height = metrics.HeightPixels;
        var density = (int)metrics.DensityDpi;

        var manager = (MediaProjectionManager)GetSystemService(MediaProjectionService)!;
        // Cada consentimiento nuevo reemplaza al anterior: el viejo se suelta primero.
        _projection?.Stop();
        _projection = manager.GetMediaProjection(resultCode, data);
        if (_projection is null)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        _projection.RegisterCallback(new ProjectionCallback(this), null);
        _density = density;
        var dm = (global::Android.Hardware.Display.DisplayManager?)GetSystemService(DisplayService);
        _displayListener = new DisplayListener(this);
        dm?.RegisterDisplayListener(_displayListener, null);
        StartCapture(density);
        // No «pegajoso»: el consentimiento de MediaProjection es de un solo uso y, si
        // el sistema reinicia el servicio con el mismo intent, la proyección fallaría.
        return StartCommandResult.NotSticky;
    }

    /// <summary>Recrea la captura cuando el display cambia de rotación o tamaño.</summary>
    private sealed class DisplayListener(ScreenShareService owner)
        : Java.Lang.Object, global::Android.Hardware.Display.DisplayManager.IDisplayListener
    {
        public void OnDisplayAdded(int displayId) { }
        public void OnDisplayRemoved(int displayId) { }
        public void OnDisplayChanged(int displayId)
        {
            if (displayId == (int)global::Android.Views.Display.DefaultDisplay)
                owner.StartCapture(owner._density);
        }
    }

    /// <summary>(Re)crea la captura con el tamaño real actual del display.</summary>
    private void StartCapture(int density)
    {
        if (_projection is null) return;
        // Al girar pueden dispararse OnDisplayChanged y OnConfigurationChanged a la vez:
        // el segundo cierre dejaría al primero con una callback de imagen sobre un reader cerrado.
        var now = System.Environment.TickCount64;
        if (_reader is not null && now - _lastCaptureAt < 1000) return;
        _lastCaptureAt = now;
        var metrics = RealMetrics();
        _width = metrics.WidthPixels;
        _height = metrics.HeightPixels;
        try { _display?.Release(); } catch { }
        try { _reader?.Close(); } catch { }
        _reader = ImageReader.NewInstance(_width, _height, (ImageFormatType)1 /* PixelFormat.Rgba8888 */, 2);
        if (_captureThread is null)
        {
            _captureThread = new HandlerThread("midesk-capture");
            _captureThread.Start();
            _captureHandler = new Handler(_captureThread.Looper!);
        }
        // El listener corre en el hilo de captura: ahí se codifica el JPEG.
        _reader.SetOnImageAvailableListener(new ImageListener(this), _captureHandler);
        try
        {
            _display = _projection.CreateVirtualDisplay("MiDesk", _width, _height, density,
                (DisplayFlags)16 /* AUTO_MIRROR */, _reader.Surface, null, null);
            global::Android.Util.Log.Info("MiDesk", $"captura creada {_width}x{_height}");
        }
        catch (Exception ex)
        {
            // La proyección pudo ser revocada: no tumbar la app.
            global::Android.Util.Log.Warn("MiDesk", "captura: " + ex.Message);
            _display = null;
        }
    }

    public override void OnConfigurationChanged(global::Android.Content.Res.Configuration? newConfig)
    {
        if (newConfig is null) return;
        base.OnConfigurationChanged(newConfig);
        if (_projection is null) return;
        var density = (int)RealMetrics().DensityDpi;
        StartCapture(density);
    }

    /// <summary>
    /// El usuario cerró la app desde la lista de tareas: se deja de compartir la
    /// pantalla en vez de seguir en segundo plano (y aparecer «en línea» sin querer).
    /// </summary>
    public override void OnTaskRemoved(Intent? rootIntent)
    {
        StopSelf();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        try
        {
            var dm = (global::Android.Hardware.Display.DisplayManager?)GetSystemService(DisplayService);
            if (_displayListener is not null) dm?.UnregisterDisplayListener(_displayListener);
        }
        catch { }
        try { _display?.Release(); } catch { }
        try { _reader?.Close(); } catch { }
        try { _projection?.Stop(); } catch { }
        _display = null;
        _reader = null;
        _projection = null;
        try { _captureHandler = null; _captureThread?.QuitSafely(); _captureThread?.Dispose(); } catch { }
        _captureThread = null;
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }

    private void CreateChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (manager is null) return;
        var channel = new NotificationChannel(ChannelId, "MiDesk", NotificationImportance.Low);
        manager.CreateNotificationChannel(channel);
    }

    private sealed class ProjectionCallback(ScreenShareService owner) : MediaProjection.Callback
    {
        public override void OnStop() => owner.StopSelf();
    }

    private sealed class ImageListener(ScreenShareService owner) : Java.Lang.Object, ImageReader.IOnImageAvailableListener
    {
        private int _frames;

        public void OnImageAvailable(ImageReader? reader)
        {
            if (reader is null) return;
            Image? image = null;
            try
            {
                image = reader.AcquireLatestImage();
                if (image is null) return;
                var planes = image.GetPlanes();
                if (planes is null || planes.Length == 0) return;
                var plane = planes[0];
                var buffer = plane.Buffer;
                if (buffer is null) return;
                var bytes = new byte[buffer.Remaining()];
                buffer.Get(bytes);
                var rowStride = plane.RowStride;
                var paddedWidth = rowStride / 4;
                var height = image.Height;
                using var padded = new SKBitmap(paddedWidth, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
                Marshal.Copy(bytes, 0, padded.GetPixels(), bytes.Length);
                using var full = SKImage.FromBitmap(padded);
                using var cropped = full.Subset(SKRectI.Create(0, 0, Math.Min(owner._width, paddedWidth), height));
                using var jpeg = cropped.Encode(SKEncodedImageFormat.Jpeg, 55);
                FrameWidth = cropped.Width;
                FrameHeight = cropped.Height;
                FrameRotation = CurrentRotationDegrees();
                FrameReady?.Invoke(jpeg.ToArray(), cropped.Width, cropped.Height);
                if (++_frames % 60 == 0)
                    global::Android.Util.Log.Info("MiDesk", $"captura: frames={_frames}");
            }
            catch
            {
                // fotograma descartado
            }
            finally
            {
                image?.Close();
            }
        }
    }
}
