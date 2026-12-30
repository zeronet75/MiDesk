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

    // Último fotograma enviado: se reenvía al espectador nuevo para no ver negro
    // hasta el siguiente cambio de pantalla. El campo guarda una sola referencia
    // (lectura y escritura atómicas entre el hilo de captura y el de la sesión).
    private sealed record LastFrame(byte[] Jpeg, int Width, int Height);
    private LastFrame? _lastFrame;

    /// <summary>Reenvía el último fotograma al espectador recién conectado.</summary>
    public void ResendLastFrame()
    {
        if (_lastFrame is not { } frame) return;
        FrameReady?.Invoke(frame.Jpeg, frame.Width, frame.Height);
    }

    private MediaProjection? _projection;
    private VirtualDisplay? _display;
    private ImageReader? _reader;
    private int _width;
    private int _height;
    private int _density;
    // Lado del display virtual cuadrado (máximo de ancho y alto): nunca cambia.
    private int _side;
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
        // Cada consentimiento nuevo reemplaza al anterior: el viejo se suelta primero
        // (display, reader y listener), o la captura nueva no se crearía.
        _projection?.Stop();
        try { _display?.Release(); } catch { }
        try { _reader?.Close(); } catch { }
        _display = null;
        _reader = null;
        var dm = (global::Android.Hardware.Display.DisplayManager?)GetSystemService(DisplayService);
        if (_displayListener is not null)
        {
            try { dm?.UnregisterDisplayListener(_displayListener); } catch { }
            _displayListener = null;
        }
        _projection = manager.GetMediaProjection(resultCode, data);
        if (_projection is null)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        _projection.RegisterCallback(new ProjectionCallback(this), null);
        _density = density;
        _displayListener = new DisplayListener(this);
        dm?.RegisterDisplayListener(_displayListener, null);
        StartCapture(density);
        // No «pegajoso»: el consentimiento de MediaProjection es de un solo uso y, si
        // el sistema reinicia el servicio con el mismo intent, la proyección fallaría.
        return StartCommandResult.NotSticky;
    }

    /// <summary>Avisa de cambios del display (rotación o tamaño); la captura no se recrea (ver StartCapture).</summary>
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

    /// <summary>
    /// Crea la captura una sola vez por consentimiento. MediaProjection solo admite
    /// UN CreateVirtualDisplay por consentimiento (crear otro destruye la captura y
    /// deja la sesión abierta pero sin imagen, como se vio en pruebas reales), así que
    /// el display virtual es CUADRADO (el lado mayor de la pantalla) y nunca se recrea:
    /// al girar solo cambian las medidas y cada fotograma se recorta al contenido real
    /// (ver ImageListener). Así el PC recibe la imagen apaisada completa y sin marcos.
    /// </summary>
    private void StartCapture(int density)
    {
        if (_projection is null) return;
        var metrics = RealMetrics();
        _width = metrics.WidthPixels;
        _height = metrics.HeightPixels;
        if (_display is not null) return;
        _side = Math.Max(_width, _height);
        if (_captureThread is null)
        {
            _captureThread = new HandlerThread("midesk-capture");
            _captureThread.Start();
            _captureHandler = new Handler(_captureThread.Looper!);
        }
        _reader = ImageReader.NewInstance(_side, _side, (ImageFormatType)1 /* PixelFormat.Rgba8888 */, 2);
        // El listener corre en el hilo de captura: ahí se codifica el JPEG.
        _reader.SetOnImageAvailableListener(new ImageListener(this), _captureHandler);
        try
        {
            _display = _projection.CreateVirtualDisplay("MiDesk", _side, _side, density,
                (DisplayFlags)16 /* AUTO_MIRROR */, _reader.Surface, null, null);
            global::Android.Util.Log.Info("MiDesk", $"captura creada {_side}x{_side} (pantalla {_width}x{_height})");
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
        private int _errors;
        // Reutilizados entre fotogramas (ver OnImageAvailable).
        private byte[]? _bytes;
        private byte[]? _raw;
        private SKBitmap? _bitmap;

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

                // El display virtual es cuadrado: la pantalla espejada queda centrada y
                // con su proporción. Se recorta solo su rectángulo para no enviar marcos.
                // Las medidas se leen en el momento de capturar para que un giro se
                // refleje en el mismo fotograma (el aviso de rotación llega antes o después).
                var metrics = RealMetrics();
                var screenWidth = Math.Max(1, metrics.WidthPixels);
                var screenHeight = Math.Max(1, metrics.HeightPixels);
                var scale = Math.Min((double)image.Width / screenWidth, (double)image.Height / screenHeight);
                var cropWidth = Math.Min(image.Width, Math.Max(1, (int)Math.Round(screenWidth * scale)));
                var cropHeight = Math.Min(image.Height, Math.Max(1, (int)Math.Round(screenHeight * scale)));
                var cropX = (image.Width - cropWidth) / 2;
                var cropY = (image.Height - cropHeight) / 2;

                // Solo se copian las filas y columnas del contenido (nada de marcos).
                var rowStride = plane.RowStride;
                var rowBytes = cropWidth * 4;
                // Búferes reutilizados: en cada fotograma se reservaban ~20 MB y el GC
                // se comía el núcleo de la captura.
                if (_bytes is null || _bytes.Length != rowBytes * cropHeight)
                    _bytes = new byte[rowBytes * cropHeight];
                var bytes = _bytes;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // UNA sola llamada JNI para todo el plano: leer fila a fila desde
                // Java costaba ~14 ms por fila (15 s por fotograma en pruebas reales).
                buffer.Position(0);
                var rawLength = buffer.Remaining();
                if (_raw is null || _raw.Length < rawLength)
                    _raw = new byte[rawLength];
                var raw = _raw;
                buffer.Get(raw, 0, rawLength);
                for (var y = 0; y < cropHeight; y++)
                    Buffer.BlockCopy(raw, (cropY + y) * rowStride + cropX * 4, bytes, y * rowBytes, rowBytes);
                var copyMs = clock.ElapsedMilliseconds;

                if (_bitmap is null || _bitmap.Width != cropWidth || _bitmap.Height != cropHeight)
                {
                    _bitmap?.Dispose();
                    _bitmap = new SKBitmap(cropWidth, cropHeight, SKColorType.Rgba8888, SKAlphaType.Opaque);
                }
                var bitmap = _bitmap;
                Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
                var marshalMs = clock.ElapsedMilliseconds - copyMs;
                using var skImage = SKImage.FromBitmap(bitmap);
                using var jpeg = skImage.Encode(SKEncodedImageFormat.Jpeg, 55);
                var jpegBytes = jpeg.ToArray();
                var encodeMs = clock.ElapsedMilliseconds - copyMs - marshalMs;
                owner._lastFrame = new LastFrame(jpegBytes, cropWidth, cropHeight);
                FrameWidth = cropWidth;
                FrameHeight = cropHeight;
                FrameRotation = CurrentRotationDegrees();
                FrameReady?.Invoke(jpegBytes, cropWidth, cropHeight);
                _frames++;
                // Diagnóstico: tiempo por fase, de vez en cuando (no saturar el log).
                if (_frames == 1 || _frames % 300 == 0)
                    global::Android.Util.Log.Info("MiDesk",
                        $"captura: frames={_frames} {cropWidth}x{cropHeight} jpeg={jpegBytes.Length / 1024} KB copia={copyMs}ms marshal={marshalMs}ms encode={encodeMs}ms");
            }
            catch (Exception ex)
            {
                // fotograma descartado (se registra para poder diagnosticar)
                if (_errors++ % 30 == 0)
                    global::Android.Util.Log.Warn("MiDesk", $"fotograma({_errors}): {ex}");
            }
            finally
            {
                image?.Close();
            }
        }
    }
}
