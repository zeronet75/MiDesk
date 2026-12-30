// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MiDesk.Services;
using MiDesk.Services.Audio;
using MiDesk.Services.Recording;
using WinForms = System.Windows.Forms;

namespace MiDesk;

public partial class SessionWindow : Window
{
    private readonly RemoteGuest _guest;
    private readonly AudioEngine _audioEngine;
    private PcmPlayer? _player;
    private Mp4Recorder? _sessionRecorder;
    private readonly PcmMixer _mixer = new();
    private bool _recordingSession;
    private string? _sessionRecordingPath;
    private int _sessionRecorderWidth;
    private int _sessionRecorderHeight;
    private bool _whiteboardActive;
    private bool _drawing;
    private byte[]? _lastFrameJpeg;
    private readonly List<(double X, double Y)> _strokePoints = new();
    private readonly string _address;
    private readonly DispatcherTimer _clipTimer;
    private readonly DispatcherTimer _statusTimer;
    private string _lastClip = "";
    private int _frames;
    private long _lastTick;
    private double _fps;
    private BitmapSource? _currentFrame;
    private (double X, double Y)? _lastPoint;
    private ContextMenu? _menu;
    private bool _fullscreen;
    private Rect? _restoreBounds;
    private readonly Queue<string> _fileQueue = new();
    private bool _fileQueueRunning;
    private string _fileTransferName = "";
    private bool _fileIncoming;
    private long _fileLastTicks;
    private long _fileLastBytes;
    private double _fileSpeed;
    private long _adaptiveLastChange;
    private int _filePanelVersion;
    private bool _closed;
    // Calidad/adaptativo de ESTA sesión: cambiarlos desde el menú no modifica la
    // configuración global ni las próximas sesiones.
    private int _qualityTarget;
    private int _fpsTarget;
    private bool _adaptiveQuality;

    public SessionWindow(RemoteGuest guest, string address, string hostName)
    {
        InitializeComponent();
        _guest = guest;
        _address = address;
        _qualityTarget = ConfigStore.Config.JpegQuality;
        _fpsTarget = ConfigStore.Config.Fps;
        _adaptiveQuality = ConfigStore.Config.AdaptiveQuality;

        _audioEngine = new AudioEngine();
        _audioEngine.MicrophoneBlock += block =>
        {
            _ = _guest.SendMicBlock(
                new AudioPacket { TimestampMs = block.TimestampMs, Sequence = block.Sequence }, block.Pcm);

            if (_recordingSession && _sessionRecorder is not null)
                _mixer.AddMicrophone(block.Pcm);
        };
        _audioEngine.Status += message => Dispatcher.BeginInvoke(() => Ui.Status(StatusText, message));

        _guest.AudioFormatReceived += OnAudioFormat;
        _guest.AudioBlockReceived += OnAudioBlock;
        _guest.FrameData += OnFrameData;
        _guest.WallpaperData += OnWallpaperData;
        _guest.SystemActionResultReceived += OnSystemActionResult;
        _guest.FileReceived += OnFileReceived;

        RemoteName.Text = string.IsNullOrWhiteSpace(hostName) ? address : hostName;
        RemoteId.Text = MainWindow.FormatId(guest.HostId);
        Title = $"MiDesk — {RemoteName.Text}";

        _guest.Disconnected += OnDisconnected;
        _guest.ChatReceived += OnChat;
        _guest.ClipboardReceived += OnClipboard;
        _guest.FileProgress += OnFileProgress;
        _guest.MonitorsReceived += OnMonitorsReceived;

        // Historial de chat persistente de esta sesión.
        var history = ConfigStore.LoadChatHistory()
            .Where(item => item.PeerId == _guest.HostId)
            .TakeLast(200)
            .ToList();
        foreach (var item in history)
        {
            var prefix = item.Direction == "out" ? LocalizationService.T("Yo: ") : RemoteName.Text + ": ";
            AddChat(prefix + item.Text, scroll: false, when: item.When);
        }

        var chatMenu = new ContextMenu();
        var copyChat = new MenuItem { Header = "Copiar mensaje" };
        copyChat.Click += (_, _) => CopySelectedChat();
        chatMenu.Items.Add(copyChat);
        ChatList.ContextMenu = chatMenu;

        try { if (Clipboard.ContainsText()) _lastClip = Clipboard.GetText(); } catch { }
        _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _clipTimer.Tick += ClipTimer_Tick;
        if (ConfigStore.Config.ClipboardSync) _clipTimer.Start();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();

        Loaded += (_, _) =>
        {
            FitToWorkArea();
            Keyboard.Focus(RemoteImage);

            RemoteImage.Stretch = ConfigStore.Config.ViewMode switch
            {
                "fill" => Stretch.Fill,
                "original" => Stretch.None,
                _ => Stretch.Uniform
            };

            if (ConfigStore.Config.TransmitSound) _ = _guest.SendAudioStart();
            _ = _guest.SendCursorVisible(ConfigStore.Config.ShowRemoteCursor);

            if (ConfigStore.Config.Microphone)
            {
                _audioEngine.StartMicrophone(ConfigStore.Config.AudioCaptureDevice);
                _ = _guest.SendMicStart();
            }

            if (ConfigStore.Config.RecordOutgoing) ToggleRecording();
            StartPrintBridge();
        };
        Closing += (_, _) =>
        {
            // Cierre del usuario (X, Alt+F4 o el botón): es voluntario, no una caída.
            // El cierre provocado por una desconexión se marca antes de llamar a Close().
            if (!_closingDueToDisconnect) _userClosing = true;
            CloseChildWindows();
        };
        Closed += (_, _) => _ = CleanupAsync();
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
    }

    private void CloseChildWindows()
    {
        try
        {
            foreach (var child in OwnedWindows.Cast<Window>().ToArray())
            {
                try { child.Close(); } catch { }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Cierre de ventanas hijas: " + ex.Message);
        }
    }

    private void OnFileReceived(string path)
    {
        TransferHistory.Add("in", _guest.HostId, path);
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                Ui.Status(StatusText, "Archivo recibido: " + path);
            }));
        }
        catch { }
    }

    private void OnMonitorsReceived()
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closed) UpdateStatus();
            }));
        }
        catch { }
    }

    // ---------- Vídeo ----------

    private void UpdateStatus()
    {
        var now = Environment.TickCount64;
        if (_lastTick == 0) _lastTick = now;
        if (now - _lastTick >= 1000)
        {
            _fps = _frames * 1000.0 / Math.Max(1, now - _lastTick);
            _frames = 0;
            _lastTick = now;
            ApplyAdaptiveQuality(now);
        }
        var size = _currentFrame is null ? "-" : $"{_currentFrame.PixelWidth}x{_currentFrame.PixelHeight}";
        var route = string.IsNullOrWhiteSpace(_guest.Route) ? "" : $" · {_guest.Route}";
        Ui.Status(StatusText, $"Conectado · {_fps:0} fps · {size} · {RemoteName.Text}{route}");
    }

    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        if (area.Width <= 0 || area.Height <= 0) return;
        Width = Math.Max(MinWidth, Math.Min(Width, area.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, area.Height));
        if (Left < area.Left) Left = area.Left;
        if (Top < area.Top) Top = area.Top;
        if (Left + Width > area.Right) Left = Math.Max(area.Left, area.Right - Width);
        if (Top + Height > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);
    }

    private void ApplyAdaptiveQuality(long now)
    {
        if (!_adaptiveQuality || _currentFrame is null) return;
        if (now - _adaptiveLastChange < 4000) return;
        if (_fps <= 0) return;

        var quality = _qualityTarget;
        var fps = _fpsTarget;
        var newQuality = quality;
        var newFps = fps;
        if (_fps < fps * 0.8)
        {
            // Primero se baja calidad; el fps objetivo solo baja si la calidad ya es mínima.
            if (quality > 35)
                newQuality = Math.Max(35, quality - 6);
            else if (fps > 8)
                newFps = Math.Max(8, fps - 2);
        }
        else if (_fps >= fps * 0.95 && quality < 75)
        {
            newQuality = Math.Min(75, quality + 3);
        }

        if (newQuality == quality && newFps == fps) return;
        _adaptiveLastChange = now;
        _qualityTarget = newQuality;
        _fpsTarget = newFps;
        _ = _guest.SetQuality(newQuality, newFps);
        Log.Write($"Calidad adaptativa: {_fps:0} fps → {newQuality} %, {newFps} fps.");
    }

    /// <summary>Se dispara si la sesión cae sin que el usuario la cierre, para reintentar sola.</summary>
    public event Action<string>? ReconnectRequested;

    private bool _userClosing;
    private bool _closingDueToDisconnect;

    private void OnDisconnected()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed || _userClosing) return;

            if (_guest.RemoteSaidBye) AlertSound.SessionEnded();
            else AlertSound.ConnectionLost();
            Ui.Toast("Conexión remota finalizada");

            if (_guest.RemoteSaidBye)
            {
                // El otro equipo cerró la sesión: no se reintenta.
                _closingDueToDisconnect = true;
                Close();
                return;
            }

            Ui.Status(StatusText, "Sesión interrumpida. Reconectando…");
            ReconnectRequested?.Invoke(_address);
            _closingDueToDisconnect = true;
            Close();
        });
    }

    // ---------- Ratón ----------

    private (double X, double Y)? MapPoint(Point p)
    {
        if (RemoteImage.Source is not BitmapSource src) return null;
        return ImageMapping.MapPoint(RemoteImage.Stretch, RemoteImage.ActualWidth, RemoteImage.ActualHeight,
            src.PixelWidth, src.PixelHeight, p.X, p.Y);
    }

    private void RemoteImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (_whiteboardActive)
        {
            if (_drawing && MapPoint(e.GetPosition(RemoteImage)) is { } point)
                _strokePoints.Add(point);
            return;
        }

        if (MapPoint(e.GetPosition(RemoteImage)) is { } p)
        {
            _lastPoint = p;
            _ = _guest.SendMove(p.X, p.Y);
        }
    }

    private void RemoteImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_whiteboardActive)
        {
            _drawing = true;
            _strokePoints.Clear();
            if (MapPoint(e.GetPosition(RemoteImage)) is { } point) _strokePoints.Add(point);
            e.Handled = true;
            return;
        }

        Keyboard.Focus(RemoteImage);
        RemoteImage.CaptureMouse();
        if (MapPoint(e.GetPosition(RemoteImage)) is not { } p)
        {
            e.Handled = true;
            return;
        }

        _lastPoint = p;
        _ = _guest.SendMove(p.X, p.Y);
        _ = _guest.SendButton("left", true, p.X, p.Y);
        e.Handled = true;
    }

    private void RemoteImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_whiteboardActive)
        {
            _drawing = false;
            FinishStroke();
            e.Handled = true;
            return;
        }

        RemoteImage.ReleaseMouseCapture();
        if ((MapPoint(e.GetPosition(RemoteImage)) ?? _lastPoint) is { } p)
            _ = _guest.SendButton("left", false, p.X, p.Y);
        e.Handled = true;
    }

    private void RemoteImage_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (MapPoint(e.GetPosition(RemoteImage)) is not { } p)
        {
            e.Handled = true;
            return;
        }

        _lastPoint = p;
        _ = _guest.SendMove(p.X, p.Y);
        _ = _guest.SendButton("right", true, p.X, p.Y);
        e.Handled = true;
    }

    private void RemoteImage_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((MapPoint(e.GetPosition(RemoteImage)) ?? _lastPoint) is { } p)
            _ = _guest.SendButton("right", false, p.X, p.Y);
        e.Handled = true;
    }

    private void RemoteImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _ = _guest.SendWheel(e.Delta > 0 ? 120 : -120);
        e.Handled = true;
    }

    // ---------- Teclado ----------

    private static bool IsTypingInTextBox() =>
        Keyboard.FocusedElement is TextBoxBase;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _fullscreen)
        {
            ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (IsTypingInTextBox()) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C && ChatList.IsKeyboardFocusWithin)
        {
            CopySelectedChat();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V && ClipboardHasImage())
        {
            SendClipboardImage();
            e.Handled = true;
            return;
        }

        var vk = KeyInterop.VirtualKeyFromKey(e.Key);
        if (vk == 0) return;
        _ = _guest.SendKey(vk, true);
        e.Handled = true;
    }

    /// <summary>El portapapeles puede estar bloqueado por otro proceso (CLIPBRD_E_CANT_OPEN).</summary>
    private static bool ClipboardHasImage()
    {
        try
        {
            return Clipboard.ContainsImage();
        }
        catch
        {
            return false;
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (IsTypingInTextBox()) return;
        var vk = KeyInterop.VirtualKeyFromKey(e.Key);
        if (vk == 0) return;
        _ = _guest.SendKey(vk, false);
        e.Handled = true;
    }

    // ---------- Portapapeles ----------

    /// <summary>Tope de texto de portapapeles enviado (una trama JSON por encima de 4 MB cierra la sesión).</summary>
    internal const int MaxClipboardChars = 256 * 1024;

    private void ClipTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            if (!ConfigStore.Config.ClipboardSync) return;
            if (!Clipboard.ContainsText()) return;
            var text = Clipboard.GetText();
            if (string.IsNullOrEmpty(text) || text == _lastClip) return;
            _lastClip = text;
            if (text.Length > MaxClipboardChars)
            {
                Log.Write($"Portapapeles: {text.Length} caracteres supera el máximo ({MaxClipboardChars}); no se envía.");
                Ui.Status(StatusText, "El texto copiado es demasiado grande para compartirlo con el equipo remoto.");
                return;
            }
            Log.Write($"Portapapeles: enviando {text.Length} caracteres.");
            _ = _guest.SendClipboard(text);
        }
        catch (Exception ex)
        {
            Log.Write("Portapapeles: no se pudo leer/enviar: " + ex.Message);
        }
    }

    private void OnClipboard(string text)
    {
        text ??= "";
        Log.Write($"Portapapeles: recibidos del host {text.Length} caracteres.");
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                try
                {
                    _lastClip = text;
                    Clipboard.SetText(text);
                }
                catch (Exception ex)
                {
                    Log.Write("Portapapeles: no se pudo aplicar el del host: " + ex.Message);
                }
            }));
        }
        catch { }
    }

    // ---------- Chat ----------

    private void Chat_Click(object sender, RoutedEventArgs e)
    {
        ChatPanel.Visibility = ChatPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (ChatPanel.Visibility == Visibility.Visible) ChatInput.Focus();
    }

    private void ChatSend_Click(object sender, RoutedEventArgs e) => SendChat();

    private void ChatInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SendChat(); e.Handled = true; }
    }

    private void SendChat()
    {
        var text = ChatInput.Text.Trim();
        if (text.Length == 0) return;
        _ = _guest.SendChat(text);
        AddChat(LocalizationService.T("Yo: ") + text);
        ConfigStore.AddChatMessage(_guest.HostId, "out", text);
        ChatInput.Clear();
    }

    private void OnChat(string text)
    {
        ConfigStore.AddChatMessage(_guest.HostId, "in", text);
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                AddChat(RemoteName.Text + ": " + text);
                if (ChatPanel.Visibility != Visibility.Visible || !IsActive)
                {
                    if (ConfigStore.Config.NotifyChat)
                    {
                        AlertSound.ChatMessage();
                        if (!IsActive || WindowState == WindowState.Minimized)
                            App.Tray?.ShowBalloon("Mensaje de " + RemoteName.Text, text);
                    }
                }
            }));
        }
        catch { }
    }

    private void AddChat(string line, bool scroll = true, DateTime? when = null)
    {
        var stamp = when ?? DateTime.Now;
        var prefix = stamp.Year > 2000 ? $"[{stamp:HH:mm}] " : "";
        ChatList.Items.Add(prefix + line);
        if (scroll && ChatList.Items.Count > 0) ChatList.ScrollIntoView(ChatList.Items[^1]);
    }

    private void ChatSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = ChatSearch.Text.Trim();
        if (query.Length == 0) return;
        // Del más reciente al más antiguo: selecciona y muestra la primera coincidencia.
        for (var i = ChatList.Items.Count - 1; i >= 0; i--)
        {
            if (ChatList.Items[i] is string line &&
                line.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                ChatList.SelectedIndex = i;
                ChatList.ScrollIntoView(ChatList.Items[i]);
                break;
            }
        }
    }

    private void CopySelectedChat()
    {
        if (ChatList.SelectedItem is not string line) return;
        try
        {
            Clipboard.SetText(line);
        }
        catch (Exception ex)
        {
            Log.Write("Portapapeles: " + ex.Message);
            Ui.Status(StatusText, LocalizationService.Format("No se pudo copiar al portapapeles: {0}", ex.Message));
        }
    }

    private void ChatClear_Click(object sender, RoutedEventArgs e)
    {
        if (ChatList.Items.Count == 0) return;
        if (Ui.Alert(this, "¿Borrar el historial de chat con este equipo?", "MiDesk",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ChatList.Items.Clear();
        ConfigStore.ClearChatHistory(_guest.HostId);
    }

    // ---------- Archivos ----------

    private void Files_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new WinForms.OpenFileDialog
        {
            Title = "Enviar archivo al equipo remoto",
            Filter = "Todos los archivos|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;

        QueueSendFiles(dlg.FileNames);
    }

    /// <summary>Abre el selector de archivos para enviarlos (también desde «Sesiones recientes»).</summary>
    public void StartFileTransfer() => Files_Click(this, new RoutedEventArgs());

    /// <summary>Envía estos archivos al equipo remoto (usado por el historial de transferencias).</summary>
    public void SendFiles(IEnumerable<string> paths) => QueueSendFiles(paths);

    private void QueueSendFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) _fileQueue.Enqueue(path);
        }
        if (!_fileQueueRunning && _fileQueue.Count > 0) _ = ProcessFileQueueAsync();
    }

    private async Task ProcessFileQueueAsync()
    {
        if (_fileQueueRunning) return;
        _fileQueueRunning = true;
        try
        {
            while (_fileQueue.Count > 0 && !_closed)
            {
                var path = _fileQueue.Dequeue();
                if (!File.Exists(path)) continue;
                try
                {
                    await _guest.SendFile(path);
                    TransferHistory.Add("out", _guest.HostId, path);
                    if (!_closed) AddChat($"[Archivo enviado: {Path.GetFileName(path)}]");
                }
                catch (OperationCanceledException)
                {
                    if (!_closed)
                        await Dispatcher.BeginInvoke(() => Ui.Status(StatusText, "Transferencia cancelada."));
                }
                catch (Exception ex)
                {
                    Log.Write("Envío de archivo: " + ex.Message);
                    if (!_closed)
                        await Dispatcher.BeginInvoke(() => Ui.Alert(this, ex.Message, "MiDesk"));
                }
            }
        }
        finally
        {
            _fileQueueRunning = false;
        }
    }

    private void FileCancelButton_Click(object sender, RoutedEventArgs e)
    {
        _fileQueue.Clear();
        _guest.CancelFileTransfer();
    }

    private void OnFileProgress(FileProgressInfo info)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                ApplyFileProgress(info);
            }));
        }
        catch { }
    }

    private void ApplyFileProgress(FileProgressInfo info)
    {
        if (info.Done)
        {
            Ui.Status(StatusText, (info.Incoming ? "Archivo recibido: " : "Archivo enviado: ") + info.Name);
            HideFilePanelSoon();
            return;
        }
        if (info.Cancelled)
        {
            Ui.Status(StatusText, "Transferencia cancelada.");
            AddChat($"[Transferencia cancelada: {info.Name}]");
            FilePanel.Visibility = Visibility.Collapsed;
            return;
        }

        var now = Environment.TickCount64;
        if (_fileTransferName != info.Name || _fileIncoming != info.Incoming || now - _fileLastTicks > 2000)
        {
            _fileTransferName = info.Name;
            _fileIncoming = info.Incoming;
            _fileLastTicks = now;
            _fileLastBytes = info.Transferred;
            _fileSpeed = 0;
        }
        else if (now > _fileLastTicks)
        {
            var dt = (now - _fileLastTicks) / 1000.0;
            if (dt >= 0.4)
            {
                _fileSpeed = Math.Max(0, (info.Transferred - _fileLastBytes) / dt);
                _fileLastBytes = info.Transferred;
                _fileLastTicks = now;
            }
        }

        var pct = info.Total > 0 ? Math.Clamp(info.Transferred * 100.0 / info.Total, 0, 100) : 0;
        FileProgressBar.Value = pct;
        var verb = info.Incoming ? "Recibiendo" : "Enviando";
        var speed = _fileSpeed > 0 ? $" · {FormatBytes((long)_fileSpeed)}/s" : "";
        FileTransferText.Text = $"{verb} {info.Name}: {pct:0}% " +
                                $"({FormatBytes(info.Transferred)} de {FormatBytes(info.Total)}){speed}";
        FileCancelButton.Visibility = info.Incoming ? Visibility.Collapsed : Visibility.Visible;
        _filePanelVersion++;
        FilePanel.Visibility = Visibility.Visible;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
    }

    private void HideFilePanelSoon()
    {
        var version = ++_filePanelVersion;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2.5));
                await Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_closed && version == _filePanelVersion)
                        FilePanel.Visibility = Visibility.Collapsed;
                }));
            }
            catch { }
        });
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) QueueSendFiles(files);
        e.Handled = true;
    }

    private void SendClipboardImage()
    {
        try
        {
            if (!Clipboard.ContainsImage())
            {
                NotAvailable("No hay imagen en el portapapeles");
                return;
            }
            var image = Clipboard.GetImage();
            if (image is null) return;
            var dir = Path.Combine(Path.GetTempPath(), "MiDesk");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, UniqueFileName("portapapeles") + ".png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(path)) encoder.Save(fs);
            QueueSendFiles(new[] { path });
            AddChat("[Imagen del portapapeles enviada]");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "MiDesk");
        }
    }

    // ---------- Captura ----------

    private void SaveScreenshot()
    {
        if (_currentFrame is null) return;
        var dir = ConfigStore.Config.ScreenshotPath;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, UniqueFileName("midesk") + ".png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(_currentFrame));
        using var fs = File.Create(path);
        enc.Save(fs);
        Ui.Alert(this, LocalizationService.T("Captura guardada en:\n") + path, "MiDesk");
    }

    private static string UniqueFileName(string prefix)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
        var id = Guid.NewGuid().ToString("N")[..8];
        return $"{prefix}_{stamp}_{id}";
    }

    // ---------- Menús ----------

    private void ShowMenu(FrameworkElement anchor, params (string Text, Action Action)[] items)
    {
        _menu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);

        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom,
            // Deja margen arriba y abajo; si no cabe, el menu se desplaza.
            MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 120)
        };

        foreach (var (text, action) in items)
        {
            var item = new MenuItem
            {
                Header = LocalizationService.T(text),
                Padding = new Thickness(10, 7, 10, 7),
                MinWidth = 220
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        _menu = menu;
        menu.IsOpen = true;
    }

    private void Actions_Click(object sender, RoutedEventArgs e) =>
        ShowActionMenu((FrameworkElement)sender, ActionItems());

    private (string Text, Action Action)[] ActionItems() => new (string, Action)[]
    {
        ("Crear captura de pantalla", SaveScreenshot),
        ("Transferir archivos", () => Files_Click(this, new RoutedEventArgs())),
        ("Descargar archivo del host…", DownloadFromHost),
        ("Enviar archivos del portapapeles", SendClipboardFiles),
        ("Imprimir archivo en el remoto…", PrintFileOnHost),
        ("Insertar desde el portapapeles", SendClipboardImage),
        ("Bloquear dispositivo", () => _ = _guest.SendSystemAction("lock")),
        ("Cerrar la sesión del usuario", ConfirmAndRun("logoff", "¿Cerrar la sesión del usuario remoto?")),
        ("Reiniciar ordenador", ConfirmAndRun("restart", "¿Reiniciar el equipo remoto?")),
        ("Cambiar de usuario", ConfirmAndRun("switch_user", "¿Cambiar de usuario en el equipo remoto?")),
        ("Solicitar derechos ampliados", () => _ = _guest.SendSystemAction("elevate")),
        ("Remote Shell", OpenShell),
        ("Configurar túnel TCP", OpenTunnel),
        ("Activar sonido remoto", () => _ = _guest.SendAudioStart()),
        ("Silenciar sonido remoto", StopRemoteAudio),
        ("Activar micrófono", StartMicrophone),
        ("Desactivar micrófono", StopMicrophone),
        ("Grabar / detener sesión (MP4)", ToggleRecording),
        ("Pizarra: activar/desactivar", ToggleWhiteboard),
        ("Limpiar pizarra", ClearWhiteboard),
        ("Activar modo privacidad", () => _ = _guest.SendPrivacy(true)),
        ("Desactivar modo privacidad", () => _ = _guest.SendPrivacy(false)),
        ("Proxy SOCKS5 (VPN de aplicaciones)", ToggleSocks),
        ("VPN WireGuard (red del host)", StartWireGuardVpn),
        ("Quitar VPN WireGuard", RemoveWireGuardVpn)
    };

    private void ShowActionMenu(FrameworkElement anchor, (string Text, Action Action)[] items,
        bool includeSearch = true)
    {
        var list = new List<(string Text, Action Action)>();
        if (includeSearch)
            list.Add(("Buscar en Acciones...", () => SearchActions(anchor, ActionItems())));
        list.AddRange(items);
        ShowMenu(anchor, list.ToArray());
    }

    private void SearchActions(FrameworkElement anchor, (string Text, Action Action)[] items)
    {
        var query = PromptWindow.Ask(this, "Buscar en Acciones",
            "Escriba parte del nombre de la acción (por ejemplo: archivo, VPN, sonido):");
        if (string.IsNullOrWhiteSpace(query)) return;
        var term = query.Trim();
        var filtered = items.Where(item =>
            LocalizationService.T(item.Text).Contains(term, StringComparison.OrdinalIgnoreCase) ||
            item.Text.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (filtered.Length == 0)
        {
            NotAvailable("Ninguna acción coincide con «" + term + "»");
            return;
        }
        ShowActionMenu(anchor, filtered, includeSearch: false);
    }

    private void Monitors_Click(object sender, RoutedEventArgs e)
    {
        if (_guest.Monitors.Count == 0)
        {
            NotAvailable("Lista de monitores aún no recibida");
            return;
        }
        var items = _guest.Monitors
            .Select(m => ($"Monitor {m.Index + 1} ({m.Width}x{m.Height})", (Action)(() => _ = _guest.SelectMonitor(m.Index))))
            .ToArray();
        ShowMenu((FrameworkElement)sender, items);
    }

    private void View_Click(object sender, RoutedEventArgs e) => ShowMenu((FrameworkElement)sender,
        ("Ajustar (mantener proporción)", () => RemoteImage.Stretch = System.Windows.Media.Stretch.Uniform),
        ("Estirar", () => RemoteImage.Stretch = System.Windows.Media.Stretch.Fill),
        ("Tamaño original", () => RemoteImage.Stretch = System.Windows.Media.Stretch.None),
        ("Pantalla completa (F11)", ToggleFullscreen));

    private void Quality_Click(object sender, RoutedEventArgs e) => ShowMenu((FrameworkElement)sender,
        ("De rápida reacción (40 %, 20 fps)", () => SetQuality(40, 20)),
        ("Equilibrado (60 %, 15 fps)", () => SetQuality(60, 15)),
        ("Fiel al original (80 %, 10 fps)", () => SetQuality(80, 10)),
        ("Conservar detalles (90 %, 6 fps)", () => SetQuality(90, 6)),
        ("Adaptativo (70 %, 15 fps)", () => SetQuality(70, 15, adaptive: true)));

    private void SetQuality(int quality, int fps, bool adaptive = false)
    {
        _qualityTarget = quality;
        _fpsTarget = fps;
        _adaptiveQuality = adaptive;
        _adaptiveLastChange = Environment.TickCount64;
        _ = _guest.SetQuality(quality, fps);
        Ui.Status(StatusText, $"Calidad: {quality} % · {fps} fps" + (adaptive ? " · adaptativa" : ""));
    }

    private void Keyboard_Click(object sender, RoutedEventArgs e) => ShowMenu((FrameworkElement)sender,
        ("Ctrl + Alt + Del", () => _ = _guest.SendSystemAction("sas")));

    private void OpenShell()
    {
        var window = new ShellWindow(_guest) { Owner = this };
        window.Show();
    }

    private void OnAudioFormat(AudioFormatMsg format)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                _player?.Dispose();
                _player = PcmPlayer.TryCreate(message => Ui.Status(StatusText, message));
                Ui.Status(StatusText, $"Audio remoto: {format.Rate} Hz · {format.Bits} bits · {format.Channels} canales");
            }));
        }
        catch { }
    }

    private void OnAudioBlock(AudioPacket packet, byte[] pcm)
    {
        _player?.Add(pcm);
        if (_recordingSession && _sessionRecorder is not null)
        {
            var mixed = _mixer.AddHost(pcm);
            if (mixed is not null) _sessionRecorder.AddAudio(mixed);
        }
    }

    private void OnWallpaperData(byte[] jpeg) => SessionThumbnails.Save(_guest.HostId, jpeg);

    private void OnFrameData(byte[] jpeg, FrameInfo info)
    {
        _lastFrameJpeg = jpeg;
        BitmapImage image;
        try { image = ScreenCapturer.DecodeJpeg(jpeg); }
        catch { return; }

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                _currentFrame = image;
                RemoteImage.Source = image;
                Interlocked.Increment(ref _frames);
            }));
        }
        catch { }

        if (!_recordingSession) return;

        try
        {
            var width = image.PixelWidth;
            var height = image.PixelHeight;
            if ((width & 1) != 0 || (height & 1) != 0) return;

            if (_sessionRecorder is not null &&
                (_sessionRecorderWidth != width || _sessionRecorderHeight != height))
            {
                // La pantalla cambió de tamaño (otro monitor o nueva resolución): el grabador
                // actual no acepta otro tamaño; se cierra y se abre uno nuevo.
                Log.Write($"Grabación de sesión: tamaño cambiado a {width}x{height}; se abre un grabador nuevo.");
                CloseRecorder();
                _sessionRecordingPath = null;
            }

            if (_sessionRecorder is null)
            {
                var directory = ConfigStore.Config.RecordingPath;
                _sessionRecordingPath = RecordingPaths.Build(directory,
                    ConfigStore.Config.RecordingNamePrefix, "sesion");

                var withAudio = _player is not null || ConfigStore.Config.TransmitSound || ConfigStore.Config.Microphone;
                _sessionRecorder = Mp4Recorder.TryCreate(_sessionRecordingPath, width, height,
                    _fpsTarget, withAudio,
                    message =>
                    {
                        if (!_closed)
                            Dispatcher.BeginInvoke(new Action(() => Ui.Status(StatusText, message)));
                    });

                if (_sessionRecorder is null)
                {
                    _recordingSession = false;
                    Dispatcher.BeginInvoke(() => RecordingBadge.Visibility = Visibility.Collapsed);
                    return;
                }
                RecordingRegistry.Add(_sessionRecorder);
                _sessionRecorderWidth = width;
                _sessionRecorderHeight = height;
                if (withAudio) _sessionRecorder.AddAudio(new byte[AudioBlock.BlockBytes]);
            }

            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);
            _sessionRecorder.AddVideoFrame(pixels, width, height);
        }
        catch (Exception ex)
        {
            Log.Write("Grabación de sesión: " + ex.Message);
        }
    }

    private void DownloadFromHost()
    {
        var path = PromptWindow.Ask(this, "Descargar archivo",
            "Ruta completa del archivo en el equipo remoto (por ejemplo C:\\Users\\...\\documento.pdf):");
        if (string.IsNullOrWhiteSpace(path)) return;
        _ = _guest.SendFileRequest(path.Trim());
        Ui.Status(StatusText, "Solicitando archivo al host…");
    }

    private void PrintFileOnHost()
    {
        var dialog = new WinForms.OpenFileDialog
        {
            Title = "Imprimir en el equipo remoto",
            Filter = "Todos los archivos|*.*"
        };
        if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;

        _ = _guest.SendFile(dialog.FileName, print: true);
        Ui.Status(StatusText, "Enviando a imprimir: " + Path.GetFileName(dialog.FileName));
    }

    private void SendClipboardFiles()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList())
            {
                NotAvailable("No hay archivos en el portapapeles");
                return;
            }

            var files = Clipboard.GetFileDropList();
            var paths = new List<string>();
            foreach (var entry in files)
            {
                if (entry is string file && File.Exists(file)) paths.Add(file);
            }
            foreach (var path in paths) _ = _guest.SendFile(path, clipboard: true);
            Ui.Status(StatusText, $"Enviando {paths.Count} archivo(s) del portapapeles.");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, ex.Message, "MiDesk");
        }
    }

    private void ToggleWhiteboard()
    {
        _whiteboardActive = !_whiteboardActive;
        _drawing = false;
        _strokePoints.Clear();
        Ui.Status(StatusText, _whiteboardActive
            ? "Pizarra activa: dibuje con el botón izquierdo."
            : "Pizarra desactivada.");
    }

    private void ClearWhiteboard()
    {
        WhiteboardCanvas.Children.Clear();
        _strokePoints.Clear();
        _ = _guest.SendWhiteboardClear();
    }

    private void FinishStroke()
    {
        if (_strokePoints.Count < 2) return;

        var stroke = new WhiteboardStroke
        {
            Points = _strokePoints.Select(point => new[] { point.X, point.Y }).ToArray(),
            Color = "#E5484D",
            Width = 2
        };
        _ = _guest.SendWhiteboardStroke(stroke);

        if (RemoteImage.Source is not BitmapSource source) return;
        var layout = ImageMapping.ComputeLayout(RemoteImage.Stretch, RemoteImage.ActualWidth,
            RemoteImage.ActualHeight, source.PixelWidth, source.PixelHeight);
        if (layout.DrawWidth <= 0 || layout.DrawHeight <= 0) return;

        var polyline = new System.Windows.Shapes.Polyline
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
            StrokeThickness = 2,
            Points = new PointCollection(_strokePoints.Select(point =>
                new Point(layout.OffsetX + point.X * layout.DrawWidth,
                    layout.OffsetY + point.Y * layout.DrawHeight)))
        };
        WhiteboardCanvas.Children.Add(polyline);
        _strokePoints.Clear();
    }

    private void ToggleRecording()
    {
        if (_recordingSession)
        {
            StopRecording();
            return;
        }

        var directory = ConfigStore.Config.RecordingPath;
        Directory.CreateDirectory(directory);

        try
        {
            var root = Path.GetPathRoot(directory);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.AvailableFreeSpace < 200L * 1024 * 1024)
                {
                    Ui.Alert(this, "Espacio libre insuficiente (mínimo 200 MB).", "MiDesk");
                    return;
                }
            }
        }
        catch
        {
            // sin comprobación de espacio
        }

        _recordingSession = true;
        _sessionRecorder = null;
        _sessionRecordingPath = null;
        _mixer.Clear();
        RecordingBadge.Visibility = Visibility.Visible;
        Ui.Status(StatusText, "Grabando sesión…");
    }

    private void StopRecording()
    {
        _recordingSession = false;
        RecordingBadge.Visibility = Visibility.Collapsed;
        var path = _sessionRecordingPath;
        CloseRecorder();
        Ui.Status(StatusText, path is null ? "Grabación detenida" : "Grabación guardada: " + path);
    }

    /// <summary>Finaliza el MP4 en curso (lo quite el usuario o la aplicación).</summary>
    private void CloseRecorder()
    {
        if (_sessionRecorder is null) return;
        RecordingRegistry.Remove(_sessionRecorder);
        try { _sessionRecorder.Dispose(); } catch { }
        _sessionRecorder = null;
        _sessionRecorderWidth = 0;
        _sessionRecorderHeight = 0;
    }

    private Action ConfirmAndRun(string action, string question) => () =>
    {
        if (Ui.Alert(this, question, "MiDesk", MessageBoxButton.YesNo, MessageBoxImage.Warning)
            != MessageBoxResult.Yes)
            return;
        _ = _guest.SendSystemAction(action);
    };

    private void OnSystemActionResult(SystemActionResult result)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                Ui.Status(StatusText, result.Message);
                if (!result.Ok)
                    Ui.Alert(this, result.Message, "Acción no realizada", MessageBoxButton.OK, MessageBoxImage.Warning);
            }));
        }
        catch { }
    }

    private void StopRemoteAudio()
    {
        _ = _guest.SendAudioStop();
        _player?.Dispose();
        _player = null;
        Ui.Status(StatusText, "Audio remoto silenciado");
    }

    private void StartMicrophone()
    {
        _audioEngine.StartMicrophone(ConfigStore.Config.AudioCaptureDevice);
        _ = _guest.SendMicStart();
    }

    private void StopMicrophone()
    {
        _audioEngine.StopMicrophone();
        _ = _guest.SendMicStop();
    }

    private void OpenTunnel()
    {
        var window = new TunnelWindow(_guest) { Owner = this };
        window.Show();
    }

    /// <summary>Abre la ventana de túneles TCP (también desde «Sesiones recientes»).</summary>
    public void OpenTunnelWindow() => OpenTunnel();

    private SocksProxy? _socks;

    /// <summary>Proxy SOCKS5 local que envía el tráfico por el túnel de la sesión.</summary>
    private async void ToggleSocks()
    {
        if (_socks is not null)
        {
            _socks.Status -= OnSocksStatus;
            await _socks.DisposeAsync();
            _socks = null;
            Ui.Status(StatusText, "Proxy SOCKS5 detenido.");
            return;
        }

        var proxy = new SocksProxy(_guest, ConfigStore.Config.SocksPort);
        proxy.Status += OnSocksStatus;
        try
        {
            proxy.Start();
        }
        catch (Exception ex)
        {
            proxy.Status -= OnSocksStatus;
            await proxy.DisposeAsync();
            Ui.Alert(this, "No se pudo abrir el proxy SOCKS5 en 127.0.0.1:" +
                ConfigStore.Config.SocksPort + "\n\n" + ex.Message,
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _socks = proxy;
        Ui.Alert(this, "Proxy SOCKS5 activo en 127.0.0.1:" + proxy.BoundPort +
            ".\n\nConfigure el programa que quiera usar (navegador, correo...) con proxy " +
            "SOCKS5 en esa dirección. El tráfico saldrá por el equipo remoto y viajará " +
            "cifrado dentro de la sesión.",
            "MiDesk");
    }

    private PrintBridge? _printBridge;

    /// <summary>Envía a imprimir lo que aparezca en la carpeta vigilada (impresora virtual).</summary>
    private void StartPrintBridge()
    {
        var folder = ConfigStore.Config.PrintWatchFolder;
        if (!ConfigStore.Config.PrintWatchEnabled || string.IsNullOrWhiteSpace(folder)) return;

        try
        {
            var bridge = new PrintBridge(folder, path => _guest.SendFile(path, print: true));
            bridge.Status += message => Dispatcher.BeginInvoke(() => Ui.Status(StatusText, message));
            bridge.Start();
            _printBridge = bridge;
        }
        catch (Exception ex)
        {
            Ui.Status(StatusText, "Impresora virtual: " + ex.Message);
        }
    }

    private void OnSocksStatus(string message) =>
        Dispatcher.BeginInvoke(() => Ui.Status(StatusText, message));

    /// <summary>Pide al host un túnel WireGuard y deja el invitado dentro de su red (10.9.0.x).</summary>
    private async void StartWireGuardVpn()
    {
        if (!WireGuardService.IsInstalled)
        {
            Ui.Alert(this, "WireGuard no está instalado en este equipo.\n\n" +
                "Instálelo desde wireguard.com y vuelva a intentarlo.",
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (WireGuardService.IsRunning)
        {
            Ui.Alert(this, "El túnel VPN ya está activo (10.9.0.2 → 10.9.0.1).",
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var reply = new TaskCompletionSource<WgReplyMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnReply(WgReplyMsg message) => reply.TrySetResult(message);
        _guest.WgReplied += OnReply;
        Ui.Status(StatusText, "Preparando VPN WireGuard…");
        try
        {
            var keys = await Task.Run(WireGuardService.NewKeyPair);
            await _guest.SendWgRequest(keys.PublicKey, WireGuardService.DefaultPort);
            var answer = await reply.Task.WaitAsync(TimeSpan.FromSeconds(180));
            if (answer.Error.Length > 0)
                throw new InvalidOperationException(answer.Error);

            await Task.Run(() => WireGuardService.ConfigureGuest(
                answer.PublicKey, answer.Endpoint, answer.Port, keys.PrivateKey));

            Ui.Status(StatusText, "VPN WireGuard activa.");
            Ui.Alert(this, "VPN activa: este equipo es 10.9.0.2 y el host 10.9.0.1.\n\n" +
                "Pruebe con: ping 10.9.0.1\n\n" +
                "Se retira desde «Acciones → Quitar VPN WireGuard».",
                "MiDesk");
        }
        catch (OperationCanceledException)
        {
            Ui.Alert(this, "No se pudo completar la VPN: se canceló el permiso de administrador.",
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Ui.Status(StatusText, "VPN WireGuard falló.");
            Ui.Alert(this, "No se pudo activar la VPN WireGuard:\n\n" + ex.Message,
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _guest.WgReplied -= OnReply;
        }
    }

    private void RemoveWireGuardVpn()
    {
        try
        {
            WireGuardService.Remove();
            Ui.Status(StatusText, "VPN WireGuard retirada.");
        }
        catch (Exception ex)
        {
            Ui.Alert(this, "No se pudo retirar el túnel:\n\n" + ex.Message,
                "MiDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void NotAvailable(string feature) =>
        Ui.Alert(this, LocalizationService.Format("«{0}» no está disponible en esta versión de MiDesk.",
                LocalizationService.T(feature)),
            "MiDesk", MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------- Ventana ----------

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleFullscreen()
    {
        _fullscreen = !_fullscreen;
        if (_fullscreen)
        {
            _restoreBounds = new Rect(Left, Top, Width, Height);
            WindowState = WindowState.Normal;

            // Maximizar una ventana sin borde cubre la barra de tareas y oculta la barra
            // de estado (fps, aviso de grabación). Ajustamos al área de trabajo real.
            var area = SystemParameters.WorkArea;
            Left = area.Left;
            Top = area.Top;
            Width = area.Width;
            Height = area.Height;
            ResizeMode = ResizeMode.NoResize;
        }
        else
        {
            WindowState = WindowState.Normal;
            if (_restoreBounds is { } bounds)
            {
                Left = bounds.X;
                Top = bounds.Y;
                Width = bounds.Width;
                Height = bounds.Height;
            }
            ResizeMode = ResizeMode.CanResize;
        }
    }

    private void CloseSession_Click(object sender, RoutedEventArgs e)
    {
        _userClosing = true;
        Close();
    }

    private async Task CleanupAsync()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            if (_userClosing)
            {
                AlertSound.SessionEnded();
                // También aviso cuando el cierre lo pide este equipo.
                Ui.Toast(LocalizationService.T("Conexión remota finalizada"));
            }

            // Guarda el último fotograma como miniatura si el host no envió su fondo de escritorio.
            if (!_guest.WallpaperReceived)
                SessionThumbnails.Save(_guest.HostId, _lastFrameJpeg);

            CloseChildWindows();
            _clipTimer.Stop();
            _statusTimer.Stop();

            _guest.AudioFormatReceived -= OnAudioFormat;
            _guest.AudioBlockReceived -= OnAudioBlock;
            _guest.FrameData -= OnFrameData;
            _guest.WallpaperData -= OnWallpaperData;
            _guest.SystemActionResultReceived -= OnSystemActionResult;
            _guest.FileReceived -= OnFileReceived;
            _guest.Disconnected -= OnDisconnected;
            _guest.ChatReceived -= OnChat;
            _guest.ClipboardReceived -= OnClipboard;
            _guest.FileProgress -= OnFileProgress;
            _guest.MonitorsReceived -= OnMonitorsReceived;

            if (_socks is not null)
            {
                _socks.Status -= OnSocksStatus;
                try { await _socks.DisposeAsync(); } catch { }
                _socks = null;
            }

            try { _printBridge?.Dispose(); } catch { }
            _printBridge = null;

            // Avisa al host de que el cierre es voluntario (no una caída de red).
            if (_userClosing)
            {
                try { await _guest.Bye(); } catch { }
            }

            _recordingSession = false;
            CloseRecorder();

            try { _ = _guest.SendAudioStop(); } catch { }
            try { _ = _guest.SendMicStop(); } catch { }
            try { _player?.Dispose(); } catch { }
            _player = null;
            try { _audioEngine.Dispose(); } catch { }

            try { await _guest.DisposeAsync(); } catch { }

            // Ajuste «Bloquear el puesto de trabajo al finalizar la sesión».
            if (ConfigStore.Config.LockAtEnd)
            {
                try
                {
                    var lockResult = SystemActions.Execute("lock");
                    if (!lockResult.Ok) Log.Write("Bloqueo al finalizar: " + lockResult.Message);
                }
                catch (Exception ex)
                {
                    Log.Write("Bloqueo al finalizar: " + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Cierre de sesión: " + ex.Message);
        }
    }
}

internal readonly record struct ImageLayout(
    double OffsetX, double OffsetY, double DrawWidth, double DrawHeight);

/// <summary>Calcula la posición y el tamaño dibujados de la imagen remota según su modo de vista.</summary>
internal static class ImageMapping
{
    public static ImageLayout ComputeLayout(Stretch stretch, double viewWidth, double viewHeight,
        double pixelWidth, double pixelHeight)
    {
        if (viewWidth <= 0 || viewHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
            return new ImageLayout(0, 0, 0, 0);

        switch (stretch)
        {
            case Stretch.Fill:
                return new ImageLayout(0, 0, viewWidth, viewHeight);
            case Stretch.None:
                return new ImageLayout((viewWidth - pixelWidth) / 2,
                    (viewHeight - pixelHeight) / 2, pixelWidth, pixelHeight);
            case Stretch.UniformToFill:
            {
                var scale = Math.Max(viewWidth / pixelWidth, viewHeight / pixelHeight);
                var drawWidth = pixelWidth * scale;
                var drawHeight = pixelHeight * scale;
                return new ImageLayout((viewWidth - drawWidth) / 2,
                    (viewHeight - drawHeight) / 2, drawWidth, drawHeight);
            }
            default:
            {
                var scale = Math.Min(viewWidth / pixelWidth, viewHeight / pixelHeight);
                var drawWidth = pixelWidth * scale;
                var drawHeight = pixelHeight * scale;
                return new ImageLayout((viewWidth - drawWidth) / 2,
                    (viewHeight - drawHeight) / 2, drawWidth, drawHeight);
            }
        }
    }

    public static (double X, double Y)? MapPoint(Stretch stretch, double viewWidth, double viewHeight,
        double pixelWidth, double pixelHeight, double x, double y)
    {
        var layout = ComputeLayout(stretch, viewWidth, viewHeight, pixelWidth, pixelHeight);
        if (layout.DrawWidth <= 0 || layout.DrawHeight <= 0) return null;
        var nx = (x - layout.OffsetX) / layout.DrawWidth;
        var ny = (y - layout.OffsetY) / layout.DrawHeight;
        if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return null;
        return (nx, ny);
    }
}
