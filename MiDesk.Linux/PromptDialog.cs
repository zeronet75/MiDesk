// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MiDesk.Services;

namespace MiDesk.Linux;

public sealed class PromptDialog : Window
{
    private readonly TextBox _box;

    public PromptDialog(string title, string label, bool password = false, string? initial = null)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            TextWrapping = TextWrapping.Wrap
        });
        _box = new TextBox
        {
            PasswordChar = password ? '●' : '\0',
            MinWidth = 360,
            Text = initial ?? ""
        };
        panel.Children.Add(_box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        var cancel = new Button { Content = "Cancelar" };
        cancel.Click += (_, _) => Close(null);
        var ok = new Button { Content = "Aceptar" };
        ok.Click += (_, _) => Close(_box.Text ?? "");
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        Content = panel;
        Loaded += (_, _) => _box.Focus();
        Opened += (_, _) => AvaloniaLocalization.Apply(this);
    }
}
