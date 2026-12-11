using MiDesk.Services;

namespace MiDesk.Tests;

public sealed class CaptureTests
{
    [Fact]
    public void Capture_Returns_Frame_For_Each_Monitor()
    {
        var monitors = ScreenCapturer.Monitors;
        Assert.NotEmpty(monitors);

        foreach (var monitor in monitors)
        {
            var frame = ScreenCapturer.Capture(monitor);
            Assert.NotNull(frame);
            Assert.True(frame.PixelWidth > 0);
            Assert.True(frame.PixelHeight > 0);
        }
    }
}
