// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class CursorTests
{
    [Fact]
    public void Blend_Copies_Opaque_Pixels_And_Skips_Transparent()
    {
        var frame = new byte[4 * 4 * 4];
        var cursor = new CursorBitmap(2, 1, 0, 0, new byte[]
        {
            10, 20, 30, 255,
            40, 50, 60, 0
        });

        CursorRenderer.Blend(frame, 4, 4, 1, 1, cursor);

        var first = ((1 * 4) + 1) * 4;
        Assert.Equal(10, frame[first]);
        Assert.Equal(20, frame[first + 1]);
        Assert.Equal(30, frame[first + 2]);
        Assert.Equal(255, frame[first + 3]);

        var second = ((1 * 4) + 2) * 4;
        Assert.Equal(0, frame[second]);
        Assert.Equal(0, frame[second + 3]);
    }

    [Fact]
    public void Blend_Interpolates_Alpha()
    {
        var frame = new byte[2 * 2 * 4];
        for (var i = 0; i < frame.Length; i += 4)
        {
            frame[i] = 200;
            frame[i + 1] = 200;
            frame[i + 2] = 200;
            frame[i + 3] = 255;
        }

        var cursor = new CursorBitmap(1, 1, 0, 0, new byte[] { 0, 0, 0, 128 });

        CursorRenderer.Blend(frame, 2, 2, 0, 0, cursor);

        Assert.Equal(100, frame[0]);
        Assert.Equal(100, frame[1]);
        Assert.Equal(100, frame[2]);
        Assert.Equal(255, frame[3]);
    }

    [Fact]
    public void Blend_Clips_Cursor_At_Frame_Edges()
    {
        var frame = new byte[2 * 2 * 4];
        var cursor = new CursorBitmap(3, 3, 0, 0, Enumerable.Repeat((byte)255, 3 * 3 * 4).ToArray());

        CursorRenderer.Blend(frame, 2, 2, -1, -1, cursor);

        Assert.Equal(255, frame[0]);
        Assert.Equal(255, frame[3]);

        CursorRenderer.Blend(frame, 2, 2, 2, 2, cursor);
        Assert.Equal(255, frame[0]);
    }
}
