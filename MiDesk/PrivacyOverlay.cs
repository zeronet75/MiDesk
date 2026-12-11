using WinForms = System.Windows.Forms;

namespace MiDesk;

/// <summary>
/// Modo privacidad: cubre cada monitor con una ventana negra. El usuario local puede
/// desactivarlo con el botón visible; se cierra al terminar la sesión.
/// </summary>
public sealed class PrivacyOverlay : IDisposable
{
    private readonly List<Window> _windows = new();

    public bool IsActive => _windows.Count > 0;

    public void Show()
    {
        if (_windows.Count > 0) return;

        foreach (var screen in WinForms.Screen.AllScreens)
        {
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = screen.Bounds.X,
                Top = screen.Bounds.Y,
                Width = screen.Bounds.Width,
                Height = screen.Bounds.Height,
                Background = Brushes.Black,
                Content = BuildContent()
            };
            window.Show();
            _windows.Add(window);
        }
    }

    private StackPanel BuildContent()
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        panel.Children.Add(new TextBlock
        {
            Text = "Modo privacidad activo",
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        panel.Children.Add(new TextBlock
        {
            Text = "La pantalla está oculta mientras el usuario remoto controla este equipo.",
            Foreground = Brushes.LightGray,
            Margin = new Thickness(0, 12, 0, 20),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 620,
            TextAlignment = TextAlignment.Center
        });

        var button = new Button
        {
            Content = "Desactivar modo privacidad",
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        button.Click += (_, _) => Hide();

        panel.Children.Add(button);
        return panel;
    }

    public void Hide()
    {
        foreach (var window in _windows.ToArray())
        {
            try { window.Close(); } catch { }
        }
        _windows.Clear();
    }

    public void Dispose() => Hide();
}
