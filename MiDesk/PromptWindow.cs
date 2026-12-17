// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;

namespace MiDesk;

/// <summary>Diálogo simple de entrada de texto (huella de certificado, etc.).</summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _box;
    public string? Value { get; private set; }

    public PromptWindow(string title, string message, string initial = "")
    {
        Title = title;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("Bg");
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        _box = new TextBox
        {
            Style = (Style)Application.Current.FindResource("Tb"),
            Height = 30,
            Text = initial
        };
        panel.Children.Add(_box);
        Loaded += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };

        var cancel = new Button
        {
            Content = "Cancelar",
            Style = (Style)Application.Current.FindResource("Btn"),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        cancel.Click += (_, _) => DialogResult = false;

        var ok = new Button
        {
            Content = "Aceptar",
            Style = (Style)Application.Current.FindResource("AccentBtn"),
            IsDefault = true
        };
        ok.Click += (_, _) =>
        {
            Value = _box.Text.Trim();
            DialogResult = true;
        };

        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
    }

    public static string? Ask(Window owner, string title, string message, string initial = "")
    {
        var window = new PromptWindow(title, message, initial) { Owner = owner };
        return window.ShowDialog() == true ? window.Value : null;
    }
}
