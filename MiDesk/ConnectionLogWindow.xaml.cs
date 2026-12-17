// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;

namespace MiDesk;

public partial class ConnectionLogWindow : Window
{
    public ConnectionLogWindow()
    {
        InitializeComponent();
        Refresh();
    }

    private void Refresh()
    {
        var entries = ConnectionLog.Load();
        EntriesList.Items.Clear();
        foreach (var entry in entries.OrderByDescending(x => x.When))
        {
            var route = string.IsNullOrWhiteSpace(entry.Route) ? "" : " · " + entry.Route;
            EntriesList.Items.Add(new ListBoxItem
            {
                Content = $"{entry.When:g}  ·  {entry.DirectionText}  ·  " +
                          $"{entry.Name} ({MainWindow.FormatId(entry.Id)}){route}"
            });
        }
        EmptyText.Visibility = EntriesList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = entries.Count == 1 ? "1 conexión registrada" : $"{entries.Count} conexiones registradas";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (Ui.Alert(this, "¿Borrar todo el registro de conexiones?", "Registro de conexiones",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        ConnectionLog.Clear();
        Refresh();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
