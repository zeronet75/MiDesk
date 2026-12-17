// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace MiDesk.Services;

/// <summary>
/// Captura por DXGI Desktop Duplication. Devuelve null si el monitor no se puede
/// duplicar (RDP, GPU no disponible, acceso perdido); el llamante usa GDI.
/// </summary>
public sealed class DxgiCapturer : IDisposable
{
    private static readonly FeatureLevel[] Levels =
    {
        FeatureLevel.Level_11_1,
        FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1,
        FeatureLevel.Level_10_0
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, OutputState> _outputs = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _disabledUntil = DateTime.MinValue;
    private bool _missingLogged;

    public BitmapSource? TryCapture(MonitorInfo monitor, bool drawCursor = true, int waitMs = 50)
    {
        lock (_gate)
        {
            if (DateTime.UtcNow < _disabledUntil) return null;

            try
            {
                var state = GetOrCreate(monitor);
                return state?.Capture(drawCursor, waitMs);
            }
            catch (Exception ex)
            {
                Log.Write("DXGI: " + ex.Message);
                Reset();
                _disabledUntil = DateTime.UtcNow.AddSeconds(30);
                return null;
            }
        }
    }

    private OutputState? GetOrCreate(MonitorInfo monitor)
    {
        if (_outputs.TryGetValue(monitor.Name, out var existing)) return existing;

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

        for (uint adapterIndex = 0; ; adapterIndex++)
        {
            if (factory.EnumAdapters1(adapterIndex, out var adapter).Failure) break;

            using (adapter)
            {
                for (uint outputIndex = 0; ; outputIndex++)
                {
                    if (adapter.EnumOutputs(outputIndex, out var output).Failure) break;

                    using (output)
                    {
                        var description = output.Description;
                        if (!string.Equals(description.DeviceName, monitor.Name, StringComparison.OrdinalIgnoreCase))
                            continue;

                        using var output1 = output.QueryInterface<IDXGIOutput1>();

                        ID3D11Device? device = null;
                        ID3D11DeviceContext? context = null;
                        var result = D3D11.D3D11CreateDevice(
                            adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, Levels,
                            out device, out context);

                        if (result.Failure || device is null || context is null)
                        {
                            device?.Dispose();
                            context?.Dispose();
                            return null;
                        }

                        var createdDevice = device;
                        var createdContext = context;

                        try
                        {
                            var duplication = output1.DuplicateOutput(createdDevice);
                            var state = new OutputState(createdDevice, createdContext, duplication,
                                monitor.X, monitor.Y);
                            _outputs[monitor.Name] = state;
                            Log.Write($"DXGI activo en {monitor.Name} ({state.Width}x{state.Height})");
                            return state;
                        }
                        catch (Exception ex)
                        {
                            Log.Write($"DXGI DuplicateOutput en {monitor.Name}: {ex.Message}");
                            createdDevice.Dispose();
                            createdContext.Dispose();
                            return null;
                        }
                    }
                }
            }
        }

        if (!_missingLogged)
        {
            _missingLogged = true;
            Log.Write($"DXGI sin salida para {monitor.Name}; se usará GDI.");
        }
        return null;
    }

    private void Reset()
    {
        foreach (var state in _outputs.Values)
        {
            try { state.Dispose(); } catch { }
        }
        _outputs.Clear();
    }

    internal static bool TryMapFormat(Format format, out bool swapRedBlue)
    {
        switch (format)
        {
            case Format.B8G8R8A8_UNorm:
                swapRedBlue = false;
                return true;
            case Format.R8G8B8A8_UNorm:
                swapRedBlue = true;
                return true;
            default:
                swapRedBlue = false;
                return false;
        }
    }

    internal static void SwapRedBlue(byte[] data)
    {
        for (var i = 0; i + 3 < data.Length; i += 4)
        {
            (data[i], data[i + 2]) = (data[i + 2], data[i]);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Reset();
            _disabledUntil = DateTime.MaxValue;
        }
    }

    private sealed class OutputState : IDisposable
    {
        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly IDXGIOutputDuplication _duplication;
        private readonly int _offsetX;
        private readonly int _offsetY;
        private ID3D11Texture2D? _staging;
        private BitmapSource? _last;
        private int _width;
        private int _height;

        public OutputState(ID3D11Device device, ID3D11DeviceContext context, IDXGIOutputDuplication duplication,
            int offsetX, int offsetY)
        {
            _device = device;
            _context = context;
            _duplication = duplication;
            _offsetX = offsetX;
            _offsetY = offsetY;
            Width = (int)duplication.Description.ModeDescription.Width;
            Height = (int)duplication.Description.ModeDescription.Height;
        }

        public int Width { get; }
        public int Height { get; }

        public BitmapSource? Capture(bool drawCursor, int waitMs)
        {
            var result = _duplication.AcquireNextFrame((uint)waitMs, out var frameInfo, out var resource);
            if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout) return _last;
            if (result.Failure) throw new InvalidOperationException("AcquireNextFrame: " + result);

            try
            {
                using (resource)
                using (var texture = resource.QueryInterface<ID3D11Texture2D>())
                {
                    var description = texture.Description;
                    var width = (int)description.Width;
                    var height = (int)description.Height;

                    if (!TryMapFormat(description.Format, out var swapRedBlue))
                        throw new InvalidOperationException(
                            $"DXGI: formato {description.Format} no soportado; se usará GDI.");

                    if (_staging is null || _width != width || _height != height)
                    {
                        _staging?.Dispose();
                        var stagingDescription = description;
                        stagingDescription.Usage = ResourceUsage.Staging;
                        stagingDescription.BindFlags = BindFlags.None;
                        stagingDescription.CPUAccessFlags = CpuAccessFlags.Read;
                        stagingDescription.MiscFlags = ResourceOptionFlags.None;
                        _staging = _device.CreateTexture2D(in stagingDescription);
                        _width = width;
                        _height = height;
                    }

                    _context.CopyResource(_staging!, texture);

                    var mapped = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        var data = new byte[_width * _height * 4];
                        for (var y = 0; y < _height; y++)
                        {
                            Marshal.Copy(IntPtr.Add(mapped.DataPointer, y * (int)mapped.RowPitch),
                                data, y * _width * 4, _width * 4);
                        }

                        if (swapRedBlue) SwapRedBlue(data);

                        if (drawCursor)
                        {
                            CursorRenderer.Draw(data, _width, _height, _offsetX, _offsetY);
                        }

                        var bitmap = BitmapSource.Create(_width, _height, 96, 96,
                            PixelFormats.Bgra32, null, data, _width * 4);
                        bitmap.Freeze();
                        _last = bitmap;
                        return bitmap;
                    }
                    finally
                    {
                        _context.Unmap(_staging!, 0);
                    }
                }
            }
            finally
            {
                _duplication.ReleaseFrame();
            }
        }

        public void Dispose()
        {
            try { _staging?.Dispose(); } catch { }
            try { _duplication.Dispose(); } catch { }
            try { _context.Dispose(); } catch { }
            try { _device.Dispose(); } catch { }
        }
    }
}
