// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;

namespace MiDesk;

public partial class RecordingsWindow : Window
{
    private readonly string _directory = ConfigStore.Config.RecordingPath;

    public RecordingsWindow()
    {
        InitializeComponent();
        Refresh();
    }

    private void Refresh()
    {
        FilesList.Items.Clear();
        var failed = false;
        try
        {
            Directory.CreateDirectory(_directory);
            foreach (var file in Directory.GetFiles(_directory, "*.mp4").OrderByDescending(File.GetLastWriteTime))
            {
                FilesList.Items.Add(new ListBoxItem
                {
                    Content = Path.GetFileName(file),
                    Tag = file
                });
            }
        }
        catch (Exception ex)
        {
            failed = true;
            Ui.Status(StatusText, LocalizationService.T("No se pudieron listar las grabaciones:") + " " + ex.Message);
        }

        if (failed) return;
        Ui.Status(StatusText, FilesList.Items.Count == 0
            ? LocalizationService.Format("No hay grabaciones en {0}", _directory)
            : LocalizationService.Format("{0} grabación(es) en {1}", FilesList.Items.Count, _directory));
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(_directory);
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex)
        {
            Ui.Status(StatusText, LocalizationService.Format("No se pudo abrir la carpeta: {0}", ex.Message));
        }
    }

    private void FilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilesList.SelectedItem is not ListBoxItem item) return;
        try
        {
            Player.Source = new Uri(item.Tag!.ToString()!);
            Player.Play();
            Ui.Status(StatusText, "Reproduciendo " + Path.GetFileName(item.Tag!.ToString()));
        }
        catch (Exception ex)
        {
            Ui.Status(StatusText, "No se pudo reproducir: " + ex.Message);
        }
    }

    private void Play_Click(object sender, RoutedEventArgs e) => Player.Play();

    private void Pause_Click(object sender, RoutedEventArgs e) => Player.Pause();

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        Player.Stop();
        Player.Source = null;
        Ui.Status(StatusText, "Detenido.");
    }
}
