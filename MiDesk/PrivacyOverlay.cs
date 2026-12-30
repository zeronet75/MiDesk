// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Runtime.InteropServices;
using System.Windows.Interop;
using MiDesk.Services;
using WinForms = System.Windows.Forms;

namespace MiDesk;

/// <summary>
/// Modo privacidad: cubre cada monitor con una capa negra no capturable y click-through.
/// El usuario local puede desactivarlo con una ventana pequeña clicable; se cierra al
/// terminar la sesión.
/// </summary>
public sealed class PrivacyOverlay : IDisposable
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;
    private const uint WdaMonitor = 0x00000001;
    private const uint WdaExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>
    /// Escala del monitor (píxeles físicos / 96 ppp). WinForms.Screen.Bounds viene en píxeles
    /// físicos (PerMonitorV2) y las ventanas WPF usan DIPs; hay que dividir por la escala.
    /// </summary>
    private static double ScaleFor(WinForms.Screen screen)
    {
        try
        {
            var center = new NativePoint
            {
                X = screen.Bounds.Left + screen.Bounds.Width / 2,
                Y = screen.Bounds.Top + screen.Bounds.Height / 2
            };
            var monitor = MonitorFromPoint(center, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch
        {
            // Sin API de DPI: escala 100 %
        }
        return 1.0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    private readonly List<Window> _windows = new();
    private Window? _controlWindow;
    private bool _closing;

    public bool IsActive => _windows.Count > 0;

    public void Show()
    {
        if (_windows.Count > 0 || _closing) return;

        try
        {
            foreach (var screen in WinForms.Screen.AllScreens)
            {
                var scale = ScaleFor(screen);
                var window = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    Topmost = true,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Focusable = false,
                    IsHitTestVisible = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = screen.Bounds.X / scale,
                    Top = screen.Bounds.Y / scale,
                    Width = screen.Bounds.Width / scale,
                    Height = screen.Bounds.Height / scale,
                    Background = Brushes.Black
                };
                window.SourceInitialized += (_, _) => ApplyOverlayStyles(window, clickThrough: true);
                window.Loaded += (_, _) => ApplyOverlayStyles(window, clickThrough: true);
                window.Closed += (_, _) => OnOverlayClosed(window);
                _windows.Add(window);
                window.Show();
            }

            if (_windows.Count > 0)
            {
                var control = BuildControlWindow();
                _controlWindow = control;
                control.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_controlWindow, control)) _controlWindow = null;
                    if (!_closing) Hide();
                };
                control.Show();
            }
        }
        catch (Exception ex)
        {
            Log.Write("Modo privacidad: no se pudo mostrar: " + ex.Message);
            Hide();
        }
    }

    private Window BuildControlWindow()
    {
        var area = SystemParameters.WorkArea;
        var window = new Window
        {
            Title = LocalizationService.T("Modo privacidad"),
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 420,
            Height = 150,
            Left = area.Left + Math.Max(0, (area.Width - 420) / 2),
            Top = area.Bottom - 150 - 24
        };

        var resources = Application.Current;
        var panelBrush = resources?.FindResource("Panel2") as Brush ?? Brushes.Black;
        var borderBrush = resources?.FindResource("Border") as Brush ?? Brushes.Gray;
        var textBrush = resources?.FindResource("Text") as Brush ?? Brushes.White;
        var mutedBrush = resources?.FindResource("Muted") as Brush ?? Brushes.LightGray;
        window.Background = panelBrush;

        var panel = new StackPanel
        {
            Margin = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T("Modo privacidad activo"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = textBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.T("La pantalla está oculta mientras el usuario remoto controla este equipo."),
            FontSize = 11,
            Foreground = mutedBrush,
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var button = new Button
        {
            Content = LocalizationService.T("Desactivar modo privacidad"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        button.Click += (_, _) => Hide();
        panel.Children.Add(button);

        window.Content = new Border
        {
            Background = panelBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = panel
        };
        window.SourceInitialized += (_, _) => ApplyOverlayStyles(window, clickThrough: false);
        window.Loaded += (_, _) => ApplyOverlayStyles(window, clickThrough: false);
        return window;
    }

    private static void ApplyOverlayStyles(Window window, bool clickThrough)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var style = GetWindowLong(handle, GwlExStyle);
            var add = WsExNoActivate | (clickThrough ? WsExTransparent : 0);
            if ((style & add) != add)
                _ = SetWindowLong(handle, GwlExStyle, style | add);

            if (!SetWindowDisplayAffinity(handle, WdaExcludeFromCapture) &&
                !SetWindowDisplayAffinity(handle, WdaMonitor))
            {
                Log.Write("Modo privacidad: no se pudo excluir la ventana de la captura.");
            }
        }
        catch (Exception ex)
        {
            Log.Write("Modo privacidad: estilos de ventana: " + ex.Message);
        }
    }

    private void OnOverlayClosed(Window window)
    {
        _windows.Remove(window);
        if (_closing) return;
        if (_windows.Count == 0) CloseControlWindow();
    }

    private void CloseControlWindow()
    {
        var control = _controlWindow;
        _controlWindow = null;
        if (control is null) return;
        try { control.Close(); } catch { }
    }

    public void Hide()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            var windows = _windows.ToArray();
            _windows.Clear();
            foreach (var window in windows)
            {
                try { window.Close(); } catch { }
            }
            CloseControlWindow();
        }
        finally
        {
            _closing = false;
        }
    }

    public void Dispose() => Hide();
}
