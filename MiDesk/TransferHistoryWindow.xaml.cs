// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;

namespace MiDesk;

public partial class TransferHistoryWindow : Window
{
    private readonly MainWindow _main;

    public TransferHistoryWindow(MainWindow main)
    {
        InitializeComponent();
        _main = main;
        Refresh();
    }

    private void Refresh()
    {
        var entries = TransferHistory.Load();
        EntriesList.Items.Clear();
        foreach (var entry in entries.OrderByDescending(x => x.When))
        {
            var size = entry.Size > 0 ? $" · {entry.Size / 1024.0:0.0} KB" : "";
            var peer = string.IsNullOrWhiteSpace(entry.PeerId) ? "" : $" · {MainWindow.FormatId(entry.PeerId)}";
            EntriesList.Items.Add(new ListBoxItem
            {
                Content = $"{entry.When:g}  ·  {entry.DirectionText}  ·  {entry.Name}{size}{peer}",
                Tag = entry
            });
        }
        EmptyText.Visibility = EntriesList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = entries.Count == 1 ? "1 transferencia" : $"{entries.Count} transferencias";
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (EntriesList.SelectedItem is not ListBoxItem { Tag: TransferEntry entry }) return;
        try
        {
            if (File.Exists(entry.Path))
                Process.Start("explorer.exe", $"/select,\"{entry.Path}\"");
            else if (Directory.Exists(Path.GetDirectoryName(entry.Path)))
                Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(entry.Path)}\"");
            else
                StatusText.Text = "El archivo ya no existe.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void Resend_Click(object sender, RoutedEventArgs e)
    {
        if (EntriesList.SelectedItem is not ListBoxItem { Tag: TransferEntry entry }) return;
        if (!File.Exists(entry.Path))
        {
            StatusText.Text = "El archivo ya no existe; no se puede reenviar.";
            return;
        }
        if (string.IsNullOrWhiteSpace(entry.PeerId))
        {
            StatusText.Text = "No se conoce el equipo de destino.";
            return;
        }
        var path = entry.Path;
        _main.ConnectAsyncAndRun(entry.PeerId, window => window.SendFiles(new[] { path }));
        StatusText.Text = "Conectando para reenviar " + entry.Name + "…";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (Ui.Alert(this, "¿Borrar todo el historial de transferencias?", "Historial de transferencias",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        TransferHistory.Clear();
        Refresh();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
