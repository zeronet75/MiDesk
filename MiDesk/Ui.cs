// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;

namespace MiDesk;

/// <summary>Ayudas de interfaz que aplican el idioma activo a estados y diálogos.</summary>
public static class Ui
{
    public static void Status(TextBlock block, string text) => block.Text = LocalizationService.T(text);

    public static MessageBoxResult Alert(string text, string caption) =>
        MessageBox.Show(LocalizationService.T(text), LocalizationService.T(caption));

    public static MessageBoxResult Alert(string text, string caption, MessageBoxButton button) =>
        MessageBox.Show(LocalizationService.T(text), LocalizationService.T(caption), button);

    public static MessageBoxResult Alert(string text, string caption, MessageBoxButton button, MessageBoxImage image) =>
        MessageBox.Show(LocalizationService.T(text), LocalizationService.T(caption), button, image);

    public static MessageBoxResult Alert(Window owner, string text, string caption) =>
        MessageBox.Show(owner, LocalizationService.T(text), LocalizationService.T(caption));

    public static MessageBoxResult Alert(Window owner, string text, string caption, MessageBoxButton button) =>
        MessageBox.Show(owner, LocalizationService.T(text), LocalizationService.T(caption), button);

    public static MessageBoxResult Alert(Window owner, string text, string caption, MessageBoxButton button,
        MessageBoxImage image) =>
        MessageBox.Show(owner, LocalizationService.T(text), LocalizationService.T(caption), button, image);

    public static string Format(string template, params object[] args) =>
        string.Format(LocalizationService.T(template), args);

    /// <summary>Muestra un aviso flotante que se cierra solo (4 s por defecto).</summary>
    public static void Toast(string text, TimeSpan? duration = null)
    {
        var window = new ToastWindow(LocalizationService.T(text), duration ?? TimeSpan.FromSeconds(4));
        window.Show();
    }
}
