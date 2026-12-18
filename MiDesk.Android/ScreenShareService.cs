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

    private MediaProjection? _projection;
    private VirtualDisplay? _display;
    private ImageReader? _reader;
    private int _width;
    private int _height;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent is null) return StartCommandResult.NotSticky;
        Current = this;
        CreateChannel();
        var notification = new Notification.Builder(this, ChannelId)
            .SetContentTitle(GetString(Resource.String.share_title))
            .SetContentText(GetString(Resource.String.share_text))
            .SetSmallIcon(global::Android.Resource.Drawable.IcMenuShare)
            .SetOngoing(true)
            .Build();
        // Android 14 exige el servicio en primer plano ANTES de usar la proyección.
        StartForeground(NotificationId, notification);

        var resultCode = intent.GetIntExtra(ExtraResultCode, 0);
        var data = intent.GetParcelableExtra(ExtraData) as Intent;
        if (data is null)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }

        var metrics = Resources!.DisplayMetrics!;
        _width = metrics.WidthPixels;
        _height = metrics.HeightPixels;
        var density = (int)metrics.DensityDpi;

        var manager = (MediaProjectionManager)GetSystemService(MediaProjectionService)!;
        _projection = manager.GetMediaProjection(resultCode, data);
        if (_projection is null)
        {
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        _projection.RegisterCallback(new ProjectionCallback(this), null);

        _reader = ImageReader.NewInstance(_width, _height, (ImageFormatType)1 /* PixelFormat.Rgba8888 */, 2);
        _reader.SetOnImageAvailableListener(new ImageListener(this), null);
        _display = _projection.CreateVirtualDisplay("MiDesk", _width, _height, density,
            (DisplayFlags)16 /* AUTO_MIRROR */, _reader.Surface, null, null);
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        try { _display?.Release(); } catch { }
        try { _reader?.Close(); } catch { }
        try { _projection?.Stop(); } catch { }
        _display = null;
        _reader = null;
        _projection = null;
        if (ReferenceEquals(Current, this)) Current = null;
        base.OnDestroy();
    }

    private void CreateChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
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
                var plane = image.GetPlanes()[0];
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
