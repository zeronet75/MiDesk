// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services;
using WinForms = System.Windows.Forms;

namespace MiDesk.Tests;

public sealed class CaptureTests
{
    [Fact]
    public void Monitors_Match_Physical_Screen_Bounds()
    {
        var monitors = ScreenCapturer.Monitors;
        var screens = WinForms.Screen.AllScreens;

        Assert.Equal(screens.Length, monitors.Count);
        foreach (var monitor in monitors)
        {
            var screen = screens.Single(s => s.DeviceName == monitor.Name);
            Assert.Equal(screen.Bounds.X, monitor.X);
            Assert.Equal(screen.Bounds.Y, monitor.Y);
            Assert.Equal(screen.Bounds.Width, monitor.Width);
            Assert.Equal(screen.Bounds.Height, monitor.Height);
        }
    }

    [Fact]
    public void Captured_Frame_Has_Monitor_Physical_Size()
    {
        foreach (var monitor in ScreenCapturer.Monitors)
        {
            var frame = ScreenCapturer.Capture(monitor, false, 0);
            Assert.Equal(monitor.Width, frame.PixelWidth);
            Assert.Equal(monitor.Height, frame.PixelHeight);
        }
    }
}
