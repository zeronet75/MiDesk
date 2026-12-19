// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MiDesk.Services;

namespace MiDesk;

public partial class ShellWindow : Window
{
    private readonly RemoteGuest _guest;
    private bool _started;
    private bool _closed;

    public ShellWindow(RemoteGuest guest)
    {
        InitializeComponent();
        _guest = guest;
        _guest.ShellOutput += OnOutput;
        Loaded += (_, _) => StartShell();
        Closed += (_, _) =>
        {
            _closed = true;
            _guest.ShellOutput -= OnOutput;
            _ = StopShellAsync();
        };
    }

    private async Task StopShellAsync()
    {
        try { await _guest.SendShellStop(); } catch { }
    }

    private string SelectedShell =>
        (ShellCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() == "PowerShell"
            ? "powershell"
            : "cmd";

    private void StartShell()
    {
        if (_closed) return;
        _started = true;
        OutputBox.Clear();
        Ui.Status(StatusText, "Shell: " + SelectedShell);
        try { _ = _guest.SendShellStart(SelectedShell); } catch { }
        InputBox.Focus();
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        try { _ = _guest.SendShellStop(); } catch { }
        StartShell();
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        Ui.Status(StatusText, "Solicitando elevación en el equipo remoto…");
        try { _ = _guest.SendShellElevate(); } catch { }
    }

    private void ShellCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_started) Restart_Click(sender, e);
    }

    private void OnOutput(string text)
    {
        if (_closed) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                OutputBox.AppendText(text);
                OutputBox.ScrollToEnd();
            }));
        }
        catch { }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => Send();

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Send();
            e.Handled = true;
        }
    }

    private void Send()
    {
        if (_closed) return;
        var text = InputBox.Text;
        if (text.Length == 0) return;
        try { _ = _guest.SendShellInput(text + "\r\n"); } catch { }
        InputBox.Clear();
    }
}
