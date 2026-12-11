using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MiDesk.Services;

namespace MiDesk;

public partial class ShellWindow : Window
{
    private readonly RemoteGuest _guest;
    private bool _started;

    public ShellWindow(RemoteGuest guest)
    {
        InitializeComponent();
        _guest = guest;
        _guest.ShellOutput += OnOutput;
        Loaded += (_, _) => StartShell();
        Closed += (_, _) =>
        {
            _guest.ShellOutput -= OnOutput;
            _ = _guest.SendShellStop();
        };
    }

    private string SelectedShell =>
        (ShellCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() == "PowerShell"
            ? "powershell"
            : "cmd";

    private void StartShell()
    {
        _started = true;
        OutputBox.Clear();
        Ui.Status(StatusText, "Shell: " + SelectedShell);
        _ = _guest.SendShellStart(SelectedShell);
        InputBox.Focus();
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        _ = _guest.SendShellStop();
        StartShell();
    }

    private void ShellCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_started) Restart_Click(sender, e);
    }

    private void OnOutput(string text) => Dispatcher.BeginInvoke(() =>
    {
        OutputBox.AppendText(text);
        OutputBox.ScrollToEnd();
    });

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
        var text = InputBox.Text;
        if (text.Length == 0) return;
        _ = _guest.SendShellInput(text + "\r\n");
        InputBox.Clear();
    }
}
