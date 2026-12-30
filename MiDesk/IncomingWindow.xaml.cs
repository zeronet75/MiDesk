// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;
using MiDesk.Services;
using MiDesk.Services.Recording;

namespace MiDesk;

public partial class IncomingWindow : Window
{
    private readonly IncomingRequest _request;
    private readonly Dictionary<string, CheckBox> _checks = new();
    private readonly Action<string> _chatHandler;
    private readonly Action<string, bool> _filesHandler;
    private readonly Action _sessionClosedHandler;
    private string _remoteAlias = "";
    private bool _accepted;
    private bool _localClose;
    private bool _sessionEnded;
    private bool _sessionEndNotified;
    private bool _closed;
    private ScreenRecorder? _recorder;

    /// <summary>ID del equipo que solicita la conexión (para no duplicar avisos).</summary>
    public string RemoteId => _request.RemoteId;

    /// <summary>True si la solicitud ya fue aceptada (sesión en curso).</summary>
    public bool IsAccepted => _accepted && !_sessionEnded;

    public IncomingWindow(IncomingRequest request)
    {
        InitializeComponent();
        _request = request;

        _remoteAlias = string.IsNullOrWhiteSpace(request.RemoteAlias)
            ? LocalizationService.Format("Equipo {0}", MainWindow.FormatId(request.RemoteId))
            : request.RemoteAlias;
        RemoteText.Text = _remoteAlias;
        IdText.Text = LocalizationService.Format("ID: {0}", MainWindow.FormatId(request.RemoteId));
        AddressText.Text = LocalizationService.Format("Desde: {0}", request.RemoteAddress);

        BuildPermissions();

        foreach (var record in ConfigStore.LoadChatHistory()
                     .Where(item => item.PeerId == _request.RemoteId)
                     .TakeLast(50))
        {
            var prefix = record.Direction == "out" ? LocalizationService.T("Yo: ") : _remoteAlias + ": ";
            AddChatLine(prefix + record.Text, record.When);
        }

        var chatMenu = new ContextMenu();
        var copyChat = new MenuItem { Header = "Copiar mensaje" };
        copyChat.Click += (_, _) =>
        {
            if (ChatList.SelectedItem is not string line) return;
            try
            {
                Clipboard.SetText(line);
            }
            catch (Exception ex)
            {
                StatusMessage(LocalizationService.Format("No se pudo copiar al portapapeles: {0}", ex.Message));
            }
        };
        chatMenu.Items.Add(copyChat);
        ChatList.ContextMenu = chatMenu;

        _chatHandler = OnChat;
        _filesHandler = OnFilesReceived;
        _sessionClosedHandler = () =>
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closed) return;
                    if (_accepted)
                    {
                        NotifySessionEnd();
                        return;
                    }
                    // La solicitud pendiente terminó (timeout o cierre remoto): ya no se puede aceptar.
                    _request.Reject();
                    StatusMessage("La solicitud de conexión ha expirado o se ha cancelado.");
                    AcceptButton.IsEnabled = false;
                    RejectButton.IsEnabled = false;
                }));
            }
            catch { }
        };
        request.Session.ChatReceived += _chatHandler;
        request.Session.FilesReceived += _filesHandler;
        request.Session.Closed += _sessionClosedHandler;

        Closed += (_, _) =>
        {
            _closed = true;
            request.Session.ChatReceived -= _chatHandler;
            request.Session.FilesReceived -= _filesHandler;
            request.Session.Closed -= _sessionClosedHandler;

            DisposeRecorder();

            if (!_accepted)
            {
                _request.Reject();
            }
            else if (!_sessionEnded && !_localClose)
            {
                // Cerrar la ventana con la X aceptada no debe dejar la sesión activa sin interfaz.
                _localClose = true;
                _request.Session.Close();
            }
        };
    }

    private void BuildPermissions()
    {
        // Si ya se concedieron permisos a este equipo, se recuerdan.
        var defaults = ConfigStore.LoadPermissionsFor(_request.RemoteId)
                       ?? ConfigStore.Config.DefaultPermissions;
        foreach (var (key, label) in Permissions.All)
        {
            var check = new CheckBox
            {
                Content = LocalizationService.T(label),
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
        // Carrera: si otra solicitud ya fue aceptada (o hay una sesión saliente),
        // esta se rechaza.
        if (App.Host.ActiveSession is not null || MainWindow.HasActiveRemoteSession())
        {
            _request.Reject();
            Ui.Alert(this, "Ya hay una sesión remota en curso.",
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
            return;
        }

        var perms = new Permissions();
        foreach (var (key, _) in Permissions.All)
            perms.Set(key, _checks[key].IsChecked == true);

        _accepted = true;
        if (_request.RemoteId.Length > 0)
            ConfigStore.SavePermissionsFor(_request.RemoteId, perms);
        if (TrustBox.IsChecked == true && _request.RemoteId.Length > 0)
            ConfigStore.SetTrusted(_request.RemoteId, true);
        _request.Accept(perms);

        AcceptButton.Visibility = Visibility.Collapsed;
        RejectButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Visible;
        Title = LocalizationService.T("Sesión activa");
        RemoteText.Text = LocalizationService.Format("Sesión activa con {0}", _remoteAlias);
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
                        message => Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!_closed) StatusMessage(message);
                        })),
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
        _sessionEnded = true;

        if (_localClose || _request.Session.RemoteSaidBye) AlertSound.SessionEnded();
        else AlertSound.ConnectionLost();

        if (_recorder is not null)
        {
            DisposeRecorder();
            RecordingBadge.Visibility = Visibility.Collapsed;
        }

        LockIfConfigured();
        if (!IsVisible || _closed) return;
        Ui.Toast(LocalizationService.T("Conexión remota finalizada"));
        if (ConfigStore.Config.CloseIncomingOnDisconnect)
        {
            Close();
            return;
        }

        StatusMessage("Conexión remota finalizada");
        RecordingBadge.Visibility = Visibility.Collapsed;
        AcceptButton.Visibility = Visibility.Collapsed;
        RejectButton.Visibility = Visibility.Collapsed;
        CloseButton.Content = LocalizationService.T("Cerrar");
        CloseButton.Visibility = Visibility.Visible;
    }

    private void CloseSession_Click(object sender, RoutedEventArgs e)
    {
        if (!_sessionEnded)
        {
            _localClose = true;
            _request.Session.Close();
        }
        // Aviso (texto y sonido) también cuando el cierre lo pide este equipo:
        // al marcar la sesión como notificada, NotifySessionEnd ya no corre.
        _sessionEndNotified = true;
        AlertSound.SessionEnded();
        LockIfConfigured();
        Ui.Toast(LocalizationService.T("Conexión remota finalizada"));
        Close();
    }

    private bool _lockDone;

    /// <summary>Ajuste «Bloquear el puesto de trabajo al finalizar la sesión».</summary>
    private void LockIfConfigured()
    {
        if (_lockDone) return;
        _lockDone = true;
        if (!ConfigStore.Config.LockAtEnd) return;
        try
        {
            var result = SystemActions.Execute("lock");
            if (!result.Ok) Log.Write("Bloqueo al finalizar: " + result.Message);
        }
        catch (Exception ex)
        {
            Log.Write("Bloqueo al finalizar: " + ex.Message);
        }
    }

    private void DisposeRecorder()
    {
        if (_recorder is null) return;
        RecordingRegistry.Remove(_recorder);
        try { _recorder.Dispose(); } catch { }
        _recorder = null;
    }

    private void StatusMessage(string text) =>
        ChatList.Items.Add("• " + LocalizationService.T(text));

    private void OnFilesReceived(string path, bool toClipboard)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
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
            }));
        }
        catch { }
    }

    private void OnChat(string text)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                ConfigStore.AddChatMessage(_request.RemoteId, "in", text);
                AddChatLine(_remoteAlias + ": " + text);
                if (ConfigStore.Config.NotifyChat && !IsActive)
                {
                    AlertSound.ChatMessage();
                    App.Tray?.ShowBalloon("Mensaje de " + _remoteAlias, text);
                }
            }));
        }
        catch { }
    }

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
        AddChatLine(LocalizationService.T("Yo: ") + text);
        ChatInput.Clear();
    }

    /// <summary>Añade una línea al chat con la hora y se desplaza al final.</summary>
    private void AddChatLine(string line, DateTime? when = null)
    {
        var stamp = when ?? DateTime.Now;
        var prefix = stamp.Year > 2000 ? $"[{stamp:HH:mm}] " : "";
        ChatList.Items.Add(prefix + line);
        if (ChatList.Items.Count > 0) ChatList.ScrollIntoView(ChatList.Items[^1]);
    }

    private void ChatClear_Click(object sender, RoutedEventArgs e)
    {
        if (ChatList.Items.Count == 0) return;
        if (Ui.Alert(this, "¿Borrar el historial de chat con este equipo?", "MiDesk",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ChatList.Items.Clear();
        ConfigStore.ClearChatHistory(_request.RemoteId);
    }
}
