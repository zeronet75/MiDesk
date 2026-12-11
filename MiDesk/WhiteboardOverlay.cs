using System.Runtime.InteropServices;
using System.Windows;
using MiDesk.Services;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MiDesk;

/// <summary>Pizarra transparente sobre todos los monitores del host (click-through).</summary>
public sealed class WhiteboardOverlay : IDisposable
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    private Window? _window;
    private Canvas? _canvas;

    private void EnsureWindow()
    {
        if (_window is not null) return;

        _canvas = new Canvas();
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            IsHitTestVisible = false,
            Left = SystemParameters.VirtualScreenLeft,
            Top = SystemParameters.VirtualScreenTop,
            Width = SystemParameters.VirtualScreenWidth,
            Height = SystemParameters.VirtualScreenHeight,
            Content = _canvas
        };
        _window.Show();

        var handle = new WindowInteropHelper(_window).Handle;
        var style = GetWindowLong(handle, GwlExStyle);
        _ = SetWindowLong(handle, GwlExStyle, style | WsExLayered | WsExTransparent);
    }

    public void AddStroke(WhiteboardStroke stroke)
    {
        EnsureWindow();
        if (_canvas is null || _window is null || stroke.Points.Length < 2) return;

        var points = new PointCollection();
        foreach (var pair in stroke.Points)
        {
            if (pair.Length < 2) continue;
            points.Add(new Point(pair[0] * _window.Width, pair[1] * _window.Height));
        }
        if (points.Count < 2) return;

        Brush brush;
        try { brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(stroke.Color)); }
        catch { brush = Brushes.Red; }

        _canvas.Children.Add(new Polyline
        {
            Points = points,
            Stroke = brush,
            StrokeThickness = Math.Clamp(stroke.Width, 1, 12)
        });
    }

    public void Clear() => _canvas?.Children.Clear();

    public void Hide()
    {
        try { _window?.Close(); } catch { }
        _window = null;
        _canvas = null;
    }

    public void Dispose() => Hide();
}
