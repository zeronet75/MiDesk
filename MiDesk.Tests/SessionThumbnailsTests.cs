// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class SessionThumbnailsTests
{
    [Fact]
    public void Save_And_Load_RoundTrip()
    {
        var id = "test-" + Guid.NewGuid().ToString("N");
        try
        {
            var source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null, new byte[12], 6);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            var jpeg = ms.ToArray();

            SessionThumbnails.Save(id, jpeg);
            var path = SessionThumbnails.PathFor(id);
            Assert.NotNull(path);
            Assert.True(File.Exists(path));

            var loaded = SessionThumbnails.Load(id);
            Assert.NotNull(loaded);
            Assert.Equal(2, loaded!.PixelWidth);
        }
        finally
        {
            SessionThumbnails.Delete(id);
        }
    }

    [Fact]
    public void Save_Ignores_Empty_Payload()
    {
        var id = "test-" + Guid.NewGuid().ToString("N");
        try
        {
            SessionThumbnails.Save(id, Array.Empty<byte>());
            var path = SessionThumbnails.PathFor(id);
            Assert.NotNull(path);
            Assert.False(File.Exists(path));
        }
        finally
        {
            SessionThumbnails.Delete(id);
        }
    }

    [Fact]
    public void PathFor_Rejects_Empty_Id()
    {
        Assert.Null(SessionThumbnails.PathFor(""));
        Assert.Null(SessionThumbnails.PathFor("   "));
    }

    [Fact]
    public void Wallpaper_Thumbnail_Is_A_Jpeg_When_The_Machine_Has_A_Wallpaper()
    {
        // En equipos sin fondo de imagen (o sin Windows) no hay nada que comprobar.
        if (DesktopWallpaper.FindPath() is null) return;

        var jpeg = DesktopWallpaper.Thumbnail();
        Assert.NotNull(jpeg);
        Assert.True(jpeg!.Length > 4);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        Assert.Equal(0xFF, jpeg[^2]);
        Assert.Equal(0xD9, jpeg[^1]);
    }
}
