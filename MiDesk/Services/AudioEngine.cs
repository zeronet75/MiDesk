// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using MiDesk.Services.Audio;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace MiDesk.Services;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>
/// Motor de audio WASAPI: loopback del sistema y micrófono, con selección de dispositivo
/// y notificaciones de cambio/desconexión. Normaliza a 48 kHz, 16 bits, estéreo.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly NotificationClient _notifications;
    private readonly object _gate = new();

    private WasapiLoopbackCapture? _loopback;
    private WasapiCapture? _microphone;
    private PcmNormalizer? _loopNormalizer;
    private PcmNormalizer? _micNormalizer;
    private MMDevice? _loopDevice;
    private MMDevice? _micDevice;
    private string? _loopDeviceId;
    private string? _micDeviceId;
    private bool _loopbackExplicit;
    private bool _micExplicit;

    public event Action<AudioBlock>? LoopbackBlock;
    public event Action<AudioBlock>? MicrophoneBlock;
    public event Action<string>? Status;

    public bool LoopbackActive
    {
        get { lock (_gate) return _loopback is not null; }
    }

    public bool MicrophoneActive
    {
        get { lock (_gate) return _microphone is not null; }
    }

    public AudioEngine()
    {
        _notifications = new NotificationClient(this);
        try
        {
            _enumerator.RegisterEndpointNotificationCallback(_notifications);
        }
        catch (Exception ex)
        {
            Log.Write("Audio: no se pudo registrar la notificación de dispositivos: " + ex.Message);
        }
    }

    public IReadOnlyList<AudioDevice> GetRenderDevices() => GetDevices(DataFlow.Render);
    public IReadOnlyList<AudioDevice> GetCaptureDevices() => GetDevices(DataFlow.Capture);

    private List<AudioDevice> GetDevices(DataFlow flow)
    {
        var devices = new List<AudioDevice>();
        lock (_gate)
        {
            try
            {
                string? defaultId = null;
                try
                {
                    using var defaultDevice = _enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                    defaultId = defaultDevice.ID;
                }
                catch
                {
                    // sin dispositivo predeterminado
                }

                foreach (var device in _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    using (device)
                    {
                        devices.Add(new AudioDevice(device.ID, device.FriendlyName, device.ID == defaultId));
                    }
                }
            }
            catch (Exception ex)
            {
                Status?.Invoke("No se pudieron enumerar los dispositivos de audio: " + ex.Message);
            }
        }
        return devices;
    }

    public void StartLoopback(string? deviceId = null)
    {
        lock (_gate) StartLoopbackLocked(deviceId, !string.IsNullOrWhiteSpace(deviceId));
    }

    private void StartLoopbackLocked(string? deviceId, bool explicitChoice)
    {
        StopLoopbackLocked();

        try
        {
            _loopDevice = string.IsNullOrWhiteSpace(deviceId)
                ? _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : _enumerator.GetDevice(deviceId);

            if (_loopDevice is null)
            {
                Status?.Invoke("No hay dispositivo de reproducción.");
                return;
            }

            _loopDeviceId = _loopDevice.ID;
            _loopbackExplicit = explicitChoice;
            _loopback = new WasapiLoopbackCapture(_loopDevice);
            var format = _loopback.WaveFormat;
            _loopNormalizer = new PcmNormalizer(format.SampleRate, format.Channels,
                format.BitsPerSample, format.Encoding == WaveFormatEncoding.IeeeFloat);

            _loopback.DataAvailable += OnLoopbackData;
            _loopback.RecordingStopped += OnLoopbackStopped;
            _loopback.StartRecording();
            Status?.Invoke("Audio del sistema activo.");
        }
        catch (Exception ex)
        {
            Status?.Invoke("No se pudo iniciar el audio del sistema: " + ex.Message);
            StopLoopbackLocked();
        }
    }

    public void StopLoopback()
    {
        lock (_gate) StopLoopbackLocked();
    }

    private void StopLoopbackLocked()
    {
        if (_loopback is not null)
        {
            _loopback.DataAvailable -= OnLoopbackData;
            _loopback.RecordingStopped -= OnLoopbackStopped;
            try { _loopback.StopRecording(); } catch { }
            try { _loopback.Dispose(); } catch { }
            _loopback = null;
        }

        _loopNormalizer = null;
        _loopDeviceId = null;
        _loopbackExplicit = false;
        try { _loopDevice?.Dispose(); } catch { }
        _loopDevice = null;
    }

    public void StartMicrophone(string? deviceId = null)
    {
        lock (_gate) StartMicrophoneLocked(deviceId, !string.IsNullOrWhiteSpace(deviceId));
    }

    private void StartMicrophoneLocked(string? deviceId, bool explicitChoice)
    {
        StopMicrophoneLocked();

        try
        {
            _micDevice = string.IsNullOrWhiteSpace(deviceId)
                ? _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia)
                : _enumerator.GetDevice(deviceId);

            if (_micDevice is null)
            {
                Status?.Invoke("No hay micrófono.");
                return;
            }

            _micDeviceId = _micDevice.ID;
            _micExplicit = explicitChoice;
            _microphone = new WasapiCapture(_micDevice);
            var format = _microphone.WaveFormat;
            _micNormalizer = new PcmNormalizer(format.SampleRate, format.Channels,
                format.BitsPerSample, format.Encoding == WaveFormatEncoding.IeeeFloat);

            _microphone.DataAvailable += OnMicrophoneData;
            _microphone.RecordingStopped += OnMicrophoneStopped;
            _microphone.StartRecording();
            Status?.Invoke("Micrófono activo.");
        }
        catch (Exception ex)
        {
            Status?.Invoke("No se pudo iniciar el micrófono: " + ex.Message);
            StopMicrophoneLocked();
        }
    }

    public void StopMicrophone()
    {
        lock (_gate) StopMicrophoneLocked();
    }

    private void StopMicrophoneLocked()
    {
        if (_microphone is not null)
        {
            _microphone.DataAvailable -= OnMicrophoneData;
            _microphone.RecordingStopped -= OnMicrophoneStopped;
            try { _microphone.StopRecording(); } catch { }
            try { _microphone.Dispose(); } catch { }
            _microphone = null;
        }

        _micNormalizer = null;
        _micDeviceId = null;
        _micExplicit = false;
        try { _micDevice?.Dispose(); } catch { }
        _micDevice = null;
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        try
        {
            var normalizer = _loopNormalizer;
            if (normalizer is null) return;
            foreach (var block in normalizer.Process(e.Buffer, e.BytesRecorded))
                LoopbackBlock?.Invoke(block);
        }
        catch (Exception ex)
        {
            Log.Write("Audio loopback: " + ex.Message);
        }
    }

    private void OnMicrophoneData(object? sender, WaveInEventArgs e)
    {
        try
        {
            var normalizer = _micNormalizer;
            if (normalizer is null) return;
            foreach (var block in normalizer.Process(e.Buffer, e.BytesRecorded))
                MicrophoneBlock?.Invoke(block);
        }
        catch (Exception ex)
        {
            Log.Write("Audio micrófono: " + ex.Message);
        }
    }

    private void OnLoopbackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            Status?.Invoke("Audio del sistema detenido: " + e.Exception.Message);
    }

    private void OnMicrophoneStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            Status?.Invoke("Micrófono detenido: " + e.Exception.Message);
    }

    internal static bool ShouldFollowDefault(bool active, bool explicitChoice) =>
        active && !explicitChoice;

    internal void OnDeviceLost(string deviceId)
    {
        string? loopMessage = null;
        string? micMessage = null;
        lock (_gate)
        {
            if (string.Equals(deviceId, _loopDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                StopLoopbackLocked();
                loopMessage = "El dispositivo de audio se ha desconectado.";
            }

            if (string.Equals(deviceId, _micDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                StopMicrophoneLocked();
                micMessage = "El micrófono se ha desconectado.";
            }
        }

        if (loopMessage is not null) Status?.Invoke(loopMessage);
        if (micMessage is not null) Status?.Invoke(micMessage);
    }

    internal void OnDefaultChanged(DataFlow flow, string deviceId)
    {
        lock (_gate)
        {
            if (flow == DataFlow.Render && ShouldFollowDefault(_loopback is not null, _loopbackExplicit))
                StartLoopbackLocked(deviceId, false);
            else if (flow == DataFlow.Capture && ShouldFollowDefault(_microphone is not null, _micExplicit))
                StartMicrophoneLocked(deviceId, false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            StopLoopbackLocked();
            StopMicrophoneLocked();
        }

        // Fuera del lock: podrían estar entrando callbacks COM que también lo piden.
        try { _enumerator.UnregisterEndpointNotificationCallback(_notifications); } catch { }
        try { _enumerator.Dispose(); } catch { }
    }

    private sealed class NotificationClient : IMMNotificationClient
    {
        private readonly AudioEngine _engine;
        public NotificationClient(AudioEngine engine) => _engine = engine;

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            if ((newState & (DeviceState.Disabled | DeviceState.NotPresent | DeviceState.Unplugged)) != 0)
                _engine.OnDeviceLost(deviceId);
        }

        public void OnDeviceAdded(string deviceId) { }

        public void OnDeviceRemoved(string deviceId) => _engine.OnDeviceLost(deviceId);

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (role == Role.Multimedia) _engine.OnDefaultChanged(flow, defaultDeviceId);
        }

        public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }
    }
}
