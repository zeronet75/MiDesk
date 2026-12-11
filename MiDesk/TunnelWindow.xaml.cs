using System.Windows;
using MiDesk.Services;

namespace MiDesk;

public partial class TunnelWindow : Window
{
    private readonly RemoteGuest _guest;
    private TunnelSession? _direct;
    private ReverseTunnelSession? _reverse;

    public TunnelWindow(RemoteGuest guest)
    {
        InitializeComponent();
        _guest = guest;
        Closed += async (_, _) => await DisposeSessionAsync();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_direct is not null || _reverse is not null) return;

        if (!int.TryParse(LocalPortBox.Text, out var localPort) || localPort is < 1024 or > 65535)
        {
            Ui.Status(StatusText, "Puerto local no válido (1024-65535).");
            return;
        }
        if (!int.TryParse(TargetPortBox.Text, out var targetPort) || targetPort is < 1 or > 65535)
        {
            Ui.Status(StatusText, "Puerto destino no válido.");
            return;
        }
        if (string.IsNullOrWhiteSpace(TargetHostBox.Text))
        {
            Ui.Status(StatusText, "Indique el host destino.");
            return;
        }

        try
        {
            if (ModeCombo.SelectedIndex == 0)
            {
                _direct = new TunnelSession(_guest, localPort, TargetHostBox.Text.Trim(), targetPort);
                _direct.Status += OnStatus;
                _direct.Start();
                Ui.Status(StatusText, $"Escuchando en 127.0.0.1:{_direct.BoundPort}");
            }
            else
            {
                _reverse = new ReverseTunnelSession(_guest, localPort, TargetHostBox.Text.Trim(), targetPort);
                _reverse.Status += OnStatus;
                _reverse.Start();
                Ui.Status(StatusText, $"Túnel inverso: el host escucha en {localPort}");
            }

            StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            Ui.Status(StatusText, "Error: " + ex.Message);
            await DisposeSessionAsync();
        }
    }

    private async void Stop_Click(object sender, RoutedEventArgs e) => await DisposeSessionAsync();

    private void OnStatus(string message) =>
        Dispatcher.BeginInvoke(() => Ui.Status(StatusText, message));

    private async Task DisposeSessionAsync()
    {
        if (_direct is not null)
        {
            _direct.Status -= OnStatus;
            await _direct.DisposeAsync();
            _direct = null;
        }

        if (_reverse is not null)
        {
            _reverse.Status -= OnStatus;
            await _reverse.DisposeAsync();
            _reverse = null;
        }

        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        Ui.Status(StatusText, "Detenido.");
    }
}
