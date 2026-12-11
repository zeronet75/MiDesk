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

    private WasapiLoopbackCapture? _loopback;
    private WasapiCapture? _microphone;
    private PcmNormalizer? _loopNormalizer;
    private PcmNormalizer? _micNormalizer;
    private MMDevice? _loopDevice;
    private MMDevice? _micDevice;
    private string? _loopDeviceId;
    private string? _micDeviceId;

    public event Action<AudioBlock>? LoopbackBlock;
    public event Action<AudioBlock>? MicrophoneBlock;
    public event Action<string>? Status;

    public bool LoopbackActive => _loopback is not null;
    public bool MicrophoneActive => _microphone is not null;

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
        return devices;
    }

    public void StartLoopback(string? deviceId = null)
    {
        StopLoopback();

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
            StopLoopback();
        }
    }

    public void StopLoopback()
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
        try { _loopDevice?.Dispose(); } catch { }
        _loopDevice = null;
    }

    public void StartMicrophone(string? deviceId = null)
    {
        StopMicrophone();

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
            StopMicrophone();
        }
    }

    public void StopMicrophone()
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
        try { _micDevice?.Dispose(); } catch { }
        _micDevice = null;
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        try
        {
            if (_loopNormalizer is null) return;
            foreach (var block in _loopNormalizer.Process(e.Buffer, e.BytesRecorded))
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
            if (_micNormalizer is null) return;
            foreach (var block in _micNormalizer.Process(e.Buffer, e.BytesRecorded))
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

    internal void OnDeviceLost(string deviceId)
    {
        if (string.Equals(deviceId, _loopDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            StopLoopback();
            Status?.Invoke("El dispositivo de audio se ha desconectado.");
        }

        if (string.Equals(deviceId, _micDeviceId, StringComparison.OrdinalIgnoreCase))
        {
            StopMicrophone();
            Status?.Invoke("El micrófono se ha desconectado.");
        }
    }

    internal void OnDefaultChanged(DataFlow flow, string deviceId)
    {
        if (flow == DataFlow.Render && _loopback is not null)
            StartLoopback(deviceId);
        else if (flow == DataFlow.Capture && _microphone is not null)
            StartMicrophone(deviceId);
    }

    public void Dispose()
    {
        StopLoopback();
        StopMicrophone();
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
