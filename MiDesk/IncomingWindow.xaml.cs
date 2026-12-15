using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;
using MiDesk.Services.Recording;

namespace MiDesk;

public partial class IncomingWindow : Window
{
    private readonly IncomingRequest _request;
    private readonly Dictionary<string, CheckBox> _checks = new();
    private bool _accepted;
    private bool _localClose;
    private bool _sessionEndNotified;
    private ScreenRecorder? _recorder;

    /// <summary>ID del equipo que solicita la conexión (para no duplicar avisos).</summary>
    public string RemoteId => _request.RemoteId;

    /// <summary>True si la solicitud ya fue aceptada (sesión en curso).</summary>
    public bool IsAccepted => _accepted;

    public IncomingWindow(IncomingRequest request)
    {
        InitializeComponent();
        _request = request;

        RemoteText.Text = string.IsNullOrWhiteSpace(request.RemoteAlias)
            ? "Equipo " + MainWindow.FormatId(request.RemoteId)
            : request.RemoteAlias;
        IdText.Text = "ID: " + MainWindow.FormatId(request.RemoteId);
        AddressText.Text = "Desde: " + request.RemoteAddress;

        BuildPermissions();

        foreach (var record in ConfigStore.LoadChatHistory()
                     .Where(item => item.PeerId == _request.RemoteId)
                     .TakeLast(50))
        {
            var prefix = record.Direction == "out" ? "Yo: " : RemoteText.Text + ": ";
            ChatList.Items.Add(prefix + record.Text);
        }

        var chatMenu = new ContextMenu();
        var copyChat = new MenuItem { Header = "Copiar mensaje" };
        copyChat.Click += (_, _) =>
        {
            if (ChatList.SelectedItem is not string line) return;
            try { Clipboard.SetText(line); } catch { }
        };
        chatMenu.Items.Add(copyChat);
        ChatList.ContextMenu = chatMenu;

        request.Session.ChatReceived += OnChat;
        request.Session.FilesReceived += OnFilesReceived;
        request.Session.Closed += () => Dispatcher.BeginInvoke(() =>
        {
            if (_accepted) NotifySessionEnd();
        });

        Closed += (_, _) =>
        {
            if (_recorder is not null)
            {
                RecordingRegistry.Remove(_recorder);
                try { _recorder.Dispose(); } catch { }
                _recorder = null;
            }
            if (!_accepted) _request.Reject();
        };
    }

    private void BuildPermissions()
    {
        var defaults = ConfigStore.Config.DefaultPermissions;
        foreach (var (key, label) in Permissions.All)
        {
            var check = new CheckBox
            {
                Content = label,
                Style = (Style)FindResource("Chk"),
                IsChecked = defaults.Get(key),
                Margin = new Thickness(0, 0, 0, 7)
            };
            _checks[key] = check;
            PermissionsPanel.Children.Add(check);
        }
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        var perms = new Permissions();
        foreach (var (key, _) in Permissions.All)
            perms.Set(key, _checks[key].IsChecked == true);

        _accepted = true;
        if (TrustBox.IsChecked == true && _request.RemoteId.Length > 0)
            ConfigStore.SetTrusted(_request.RemoteId, true);
        _request.Accept(perms);

        AcceptButton.Visibility = Visibility.Collapsed;
        RejectButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Visible;
        Title = "Sesión activa";
        RemoteText.Text = "Sesión activa con " + RemoteText.Text;
        StatusMessage("Sesión aceptada. Puede chatear con el usuario remoto.");

        if (ConfigStore.Config.RecordIncoming)
        {
            var monitors = ScreenCapturer.Monitors;
            if (monitors.Count > 0)
            {
                try
                {
                    var path = RecordingPaths.Build(ConfigStore.Config.RecordingPath,
                        ConfigStore.Config.RecordingNamePrefix, "entrante");
                    _recorder = new ScreenRecorder(path, monitors[0], ConfigStore.Config.Fps,
                        message => Dispatcher.BeginInvoke(() => StatusMessage(message)),
                        ConfigStore.Config.RecordScreenAudio, ConfigStore.Config.RecordScreenMicrophone,
                        ConfigStore.Config.AudioRenderDevice, ConfigStore.Config.AudioCaptureDevice);
                    RecordingRegistry.Add(_recorder);
                    RecordingBadge.Visibility = Visibility.Visible;
                }
                catch (Exception ex)
                {
                    StatusMessage("No se pudo grabar la sesión: " + ex.Message);
                }
            }
        }
    }

    private void Reject_Click(object sender, RoutedEventArgs e)
    {
        _request.Reject();
        Close();
    }

    private void NotifySessionEnd()
    {
        if (_sessionEndNotified) return;
        _sessionEndNotified = true;

        if (_localClose || _request.Session.RemoteSaidBye) AlertSound.SessionEnded();
        else AlertSound.ConnectionLost();

        if (!IsVisible) return;
        Ui.Toast(LocalizationService.T("Conexión remota finalizada"));
        Close();
    }

    private void CloseSession_Click(object sender, RoutedEventArgs e)
    {
        _localClose = true;
        _request.Session.Close();
        Close();
    }

    private void StatusMessage(string text) =>
        ChatList.Items.Add("• " + LocalizationService.T(text));

    private void OnFilesReceived(string path, bool toClipboard) => Dispatcher.BeginInvoke(() =>
    {
        if (!toClipboard || !_request.Session.Permissions.ClipboardFiles) return;
        try
        {
            Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
            StatusMessage("Archivo recibido y copiado al portapapeles.");
        }
        catch (Exception ex)
        {
            StatusMessage("No se pudo copiar el archivo al portapapeles: " + ex.Message);
        }
    });

    private void OnChat(string text) => Dispatcher.BeginInvoke(() =>
    {
        ConfigStore.AddChatMessage(_request.RemoteId, "in", text);
        ChatList.Items.Add(RemoteText.Text + ": " + text);
        if (ChatList.Items.Count > 0) ChatList.ScrollIntoView(ChatList.Items[^1]);
        if (ConfigStore.Config.NotifyChat && !IsActive)
        {
            AlertSound.ChatMessage();
            App.Tray?.ShowBalloon("Mensaje de " + RemoteText.Text, text);
        }
    });

    private void ChatSend_Click(object sender, RoutedEventArgs e) => SendChat();

    private void ChatInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            SendChat();
            e.Handled = true;
        }
    }

    private void SendChat()
    {
        var text = ChatInput.Text.Trim();
        if (text.Length == 0) return;
        _ = _request.Session.SendChatAsync(text);
        ConfigStore.AddChatMessage(_request.RemoteId, "out", text);
        ChatList.Items.Add("Yo: " + text);
        ChatInput.Clear();
    }
}
