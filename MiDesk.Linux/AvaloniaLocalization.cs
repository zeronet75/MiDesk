// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MiDesk.Services;

/// <summary>
/// Equivalente Avalonia de <c>LocalizationService.Apply(Window)</c> (WPF): recorre el
/// árbol visual al abrir la ventana y traduce títulos, textos y contenidos de cadena.
/// </summary>
public static class AvaloniaLocalization
{
    public static void Apply(Control root)
    {
        if (root is Window window) window.Title = LocalizationService.T(window.Title);
        Walk(root);
    }

    private static void Walk(Control node)
    {
        switch (node)
        {
            case TextBlock text when !string.IsNullOrEmpty(text.Text):
                text.Text = LocalizationService.T(text.Text);
                break;
            case ContentControl content when content.Content is string text && text.Length > 0:
                content.Content = LocalizationService.T(text);
                break;
            case TextBox box when !string.IsNullOrEmpty(box.Watermark as string):
                box.Watermark = LocalizationService.T(box.Watermark as string);
                break;
        }

        // También los tooltips y las cabeceras de menú, que no son contenido visual.
        if (ToolTip.GetTip(node) is string tip && tip.Length > 0)
            ToolTip.SetTip(node, LocalizationService.T(tip));
        if (node is MenuItem item && item.Header is string header && header.Length > 0)
            item.Header = LocalizationService.T(header);

        foreach (var child in node.GetVisualChildren().OfType<Control>()) Walk(child);
    }
}
