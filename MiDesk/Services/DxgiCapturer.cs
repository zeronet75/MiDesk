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

    public BitmapSource? TryCapture(MonitorInfo monitor)
    {
        lock (_gate)
        {
            if (DateTime.UtcNow < _disabledUntil) return null;

            try
            {
                var state = GetOrCreate(monitor);
                return state?.Capture();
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

                        var output1 = output.QueryInterface<IDXGIOutput1>();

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

    public void Dispose()
    {
        lock (_gate)
        {
            Reset();
            _disabledUntil = DateTime.MaxValue;
        }
    }

    private static readonly string[] CursorShape =
    {
        "X           ",
        "XX          ",
        "XXX         ",
        "XXXX        ",
        "XXXXX       ",
        "XXXXXX      ",
        "XXXXXXX     ",
        "XXXXXXXX    ",
        "XXXXXXXXX   ",
        "XXXXXXXXXX  ",
        "XXXXX       ",
        "XX XX       ",
        "X   XX      ",
        "     XX     ",
        "      XX    ",
        "       XX   ",
        "        XX  ",
        "         XX ",
        "          XX"
    };

    private static void DrawCursor(byte[] data, int width, int height, int x, int y)
    {
        for (var row = 0; row < CursorShape.Length; row++)
        {
            for (var col = 0; col < CursorShape[row].Length; col++)
            {
                if (CursorShape[row][col] != 'X') continue;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                    SetPixel(data, width, height, x + col + dx, y + row + dy, 255, 255, 255);
            }
        }

        for (var row = 0; row < CursorShape.Length; row++)
        {
            for (var col = 0; col < CursorShape[row].Length; col++)
            {
                if (CursorShape[row][col] == 'X')
                    SetPixel(data, width, height, x + col, y + row, 0, 0, 0);
            }
        }
    }

    private static void SetPixel(byte[] data, int width, int height, int x, int y, byte b, byte g, byte r)
    {
        if (x < 0 || y < 0 || x >= width || y >= height) return;
        var index = (y * width + x) * 4;
        data[index] = b;
        data[index + 1] = g;
        data[index + 2] = r;
        data[index + 3] = 255;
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

        public BitmapSource? Capture()
        {
            var result = _duplication.AcquireNextFrame(50, out var frameInfo, out var resource);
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

                        if (frameInfo.PointerPosition.Visible)
                        {
                            DrawCursor(data, _width, _height,
                                frameInfo.PointerPosition.Position.X - _offsetX,
                                frameInfo.PointerPosition.Position.Y - _offsetY);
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
