// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MiDesk.Services;

namespace MiDesk.Linux;

/// <summary>
/// Inyección de entrada a nivel de kernel mediante /dev/uinput.
/// Funciona en sesiones Wayland (donde XTest/XWarpPointer no mueve el puntero nativo)
/// y también en X11. Crea un ratón absoluto y un teclado virtuales.
/// </summary>
internal sealed class LinuxUInput
{
    public static LinuxUInput Instance { get; } = new();

    private const int O_WRONLY = 1;
    private const int O_NONBLOCK = 0x800;

    private const nuint UI_DEV_CREATE = 0x5501;       // _IO('U', 1)
    private const nuint UI_DEV_DESTROY = 0x5502;      // _IO('U', 2)
    private const nuint UI_DEV_SETUP = 0x405c5503;    // _IOW('U', 3, struct uinput_setup) 92 bytes
    private const nuint UI_ABS_SETUP = 0x401c5504;    // _IOW('U', 4, struct uinput_abs_setup) 28 bytes
    private const nuint UI_SET_EVBIT = 0x40045564;    // _IOW('U', 100, int)
    private const nuint UI_SET_KEYBIT = 0x40045565;   // _IOW('U', 101, int)
    private const nuint UI_SET_RELBIT = 0x40045566;   // _IOW('U', 102, int)
    private const nuint UI_SET_ABSBIT = 0x40045567;   // _IOW('U', 103, int)

    private const ushort EV_SYN = 0;
    private const ushort EV_KEY = 1;
    private const ushort EV_REL = 2;
    private const ushort EV_ABS = 3;
    private const ushort SYN_REPORT = 0;
    private const ushort REL_WHEEL = 8;
    private const ushort ABS_X = 0;
    private const ushort ABS_Y = 1;
    private const ushort BTN_LEFT = 0x110;
    private const ushort BTN_RIGHT = 0x111;
    private const ushort BTN_MIDDLE = 0x112;

    [StructLayout(LayoutKind.Sequential)]
    private struct InputId
    {
        public ushort bustype;
        public ushort vendor;
        public ushort product;
        public ushort version;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct UinputSetup
    {
        public InputId id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string name;
        public uint ff_effects_max;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputAbsInfo
    {
        public int value;
        public int minimum;
        public int maximum;
        public int fuzz;
        public int flat;
        public int resolution;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UinputAbsSetup
    {
        public ushort code;
        public InputAbsInfo absinfo;
    }

    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi,
        BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern int open(string pathname, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern int ioctl(int fd, nuint request, IntPtr arg);

    private readonly object _gate = new();
    private int _mouseFd = -1;
    private int _keyboardFd = -1;
    private int _width;
    private int _height;

    public bool HasMouse
    {
        get { lock (_gate) return _mouseFd >= 0; }
    }

    public bool Initialize(int width, int height)
    {
        lock (_gate)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (_mouseFd >= 0 && _width == width && _height == height) return true;
            CloseLocked();
            _width = width;
            _height = height;
            try
            {
                _mouseFd = CreateMouse(width, height);
            }
            catch (Exception ex)
            {
                Log.Write("Entrada Linux: /dev/uinput no disponible (" + ex.Message +
                          "). Instale deploy/linux/60-midesk-uinput.rules; usando X11/XTest.");
                CloseLocked();
                return false;
            }
            try
            {
                _keyboardFd = CreateKeyboard();
            }
            catch (Exception ex)
            {
                Log.Write("Entrada Linux: teclado uinput no disponible (" + ex.Message + ").");
                _keyboardFd = -1;
            }
            return true;
        }
    }

    public bool MoveTo(int x, int y)
    {
        lock (_gate)
        {
            if (_mouseFd < 0) return false;
            x = Math.Clamp(x, 0, Math.Max(0, _width - 1));
            y = Math.Clamp(y, 0, Math.Max(0, _height - 1));
            WriteEventsLocked(_mouseFd,
                Event(EV_ABS, ABS_X, x),
                Event(EV_ABS, ABS_Y, y),
                Event(EV_SYN, SYN_REPORT, 0));
            return true;
        }
    }

    public bool Button(string button, bool down)
    {
        lock (_gate)
        {
            if (_mouseFd < 0) return false;
            var code = button switch
            {
                "right" => BTN_RIGHT,
                "middle" => BTN_MIDDLE,
                _ => BTN_LEFT
            };
            WriteEventsLocked(_mouseFd,
                Event(EV_KEY, code, down ? 1 : 0),
                Event(EV_SYN, SYN_REPORT, 0));
            return true;
        }
    }

    public bool Wheel(int delta)
    {
        lock (_gate)
        {
            if (_mouseFd < 0) return false;
            var steps = Math.Clamp(delta / 120, -5, 5);
            if (steps == 0) steps = Math.Sign(delta);
            if (steps == 0) return true;
            WriteEventsLocked(_mouseFd,
                Event(EV_REL, REL_WHEEL, steps),
                Event(EV_SYN, SYN_REPORT, 0));
            return true;
        }
    }

    public bool Key(int vk, bool down)
    {
        lock (_gate)
        {
            if (_keyboardFd < 0) return false;
            if (!KeyCode(vk, out var code)) return false;
            WriteEventsLocked(_keyboardFd,
                Event(EV_KEY, code, down ? 1 : 0),
                Event(EV_SYN, SYN_REPORT, 0));
            return true;
        }
    }

    private static int CreateMouse(int width, int height)
    {
        var fd = OpenUInput();
        try
        {
            SetBit(fd, UI_SET_EVBIT, EV_KEY);
            SetBit(fd, UI_SET_EVBIT, EV_REL);
            SetBit(fd, UI_SET_EVBIT, EV_ABS);
            foreach (var code in new[] { BTN_LEFT, BTN_RIGHT, BTN_MIDDLE })
                SetBit(fd, UI_SET_KEYBIT, code);
            SetBit(fd, UI_SET_RELBIT, REL_WHEEL);
            SetBit(fd, UI_SET_ABSBIT, ABS_X);
            SetBit(fd, UI_SET_ABSBIT, ABS_Y);
            SetupAbs(fd, ABS_X, 0, width - 1);
            SetupAbs(fd, ABS_Y, 0, height - 1);
            SetupDevice(fd, "MiDesk Virtual Mouse", 0x4D44, 0x0001);
            return fd;
        }
        catch
        {
            try { _ = close(fd); } catch { }
            throw;
        }
    }

    private static int CreateKeyboard()
    {
        var fd = OpenUInput();
        try
        {
            SetBit(fd, UI_SET_EVBIT, EV_KEY);
            var keys = new HashSet<ushort>();
            foreach (var key in VkToKey.Values) keys.Add(key);
            foreach (var key in keys) SetBit(fd, UI_SET_KEYBIT, key);
            SetupDevice(fd, "MiDesk Virtual Keyboard", 0x4D44, 0x0002);
            return fd;
        }
        catch
        {
            try { _ = close(fd); } catch { }
            throw;
        }
    }

    private static int OpenUInput()
    {
        var fd = open("/dev/uinput", O_WRONLY | O_NONBLOCK);
        if (fd < 0)
            throw new IOException("open /dev/uinput errno " + Marshal.GetLastPInvokeError());
        return fd;
    }

    private static void SetBit(int fd, nuint request, int bit)
    {
        if (ioctl(fd, request, (IntPtr)bit) < 0)
            throw new IOException($"ioctl 0x{request:X} bit {bit} errno {Marshal.GetLastPInvokeError()}");
    }

    private static void SetupAbs(int fd, ushort axis, int min, int max)
    {
        var setup = new UinputAbsSetup
        {
            code = axis,
            absinfo = new InputAbsInfo { value = 0, minimum = min, maximum = max }
        };
        var size = Marshal.SizeOf<UinputAbsSetup>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(setup, ptr, false);
            if (ioctl(fd, UI_ABS_SETUP, ptr) < 0)
                throw new IOException($"UI_ABS_SETUP errno {Marshal.GetLastPInvokeError()}");
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static void SetupDevice(int fd, string name, ushort vendor, ushort product)
    {
        var setup = new UinputSetup
        {
            id = new InputId { bustype = 0x03, vendor = vendor, product = product, version = 1 },
            name = name,
            ff_effects_max = 0
        };
        var size = Marshal.SizeOf<UinputSetup>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(setup, ptr, false);
            if (ioctl(fd, UI_DEV_SETUP, ptr) < 0)
                throw new IOException($"UI_DEV_SETUP errno {Marshal.GetLastPInvokeError()}");
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        if (ioctl(fd, UI_DEV_CREATE, IntPtr.Zero) < 0)
            throw new IOException($"UI_DEV_CREATE errno {Marshal.GetLastPInvokeError()}");
        // Dar tiempo a udev/libinput a abrir el dispositivo antes del primer evento.
        Thread.Sleep(200);
    }

    private static (ushort Type, ushort Code, int Value) Event(ushort type, ushort code, int value) =>
        (type, code, value);

    private static void WriteEventsLocked(int fd, params (ushort Type, ushort Code, int Value)[] events)
    {
        var buffer = new byte[24 * events.Length];
        for (var i = 0; i < events.Length; i++)
        {
            var span = buffer.AsSpan(i * 24, 24);
            // struct input_event { timeval(16), type(u16), code(u16), value(s32) }
            BinaryPrimitives.WriteInt64LittleEndian(span[..8], 0);
            BinaryPrimitives.WriteInt64LittleEndian(span.Slice(8, 8), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(16, 2), events[i].Type);
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(18, 2), events[i].Code);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(20, 4), events[i].Value);
        }
        var written = write(fd, buffer, (nuint)buffer.Length);
        if (written < 0)
            Log.Write("uinput write errno " + Marshal.GetLastPInvokeError());
    }

    private void CloseLocked()
    {
        if (_mouseFd >= 0)
        {
            try { _ = ioctl(_mouseFd, UI_DEV_DESTROY, IntPtr.Zero); } catch { }
            try { _ = close(_mouseFd); } catch { }
            _mouseFd = -1;
        }
        if (_keyboardFd >= 0)
        {
            try { _ = ioctl(_keyboardFd, UI_DEV_DESTROY, IntPtr.Zero); } catch { }
            try { _ = close(_keyboardFd); } catch { }
            _keyboardFd = -1;
        }
    }

    private static readonly Dictionary<int, ushort> VkToKey = BuildKeyMap();

    private static Dictionary<int, ushort> BuildKeyMap()
    {
        var map = new Dictionary<int, ushort>
        {
            [0x41] = 30, [0x42] = 48, [0x43] = 46, [0x44] = 32, [0x45] = 18, [0x46] = 33,
            [0x47] = 34, [0x48] = 35, [0x49] = 23, [0x4A] = 36, [0x4B] = 37, [0x4C] = 38,
            [0x4D] = 50, [0x4E] = 49, [0x4F] = 24, [0x50] = 25, [0x51] = 16, [0x52] = 19,
            [0x53] = 31, [0x54] = 20, [0x55] = 22, [0x56] = 47, [0x57] = 17, [0x58] = 45,
            [0x59] = 21, [0x5A] = 44,
            [0x30] = 11, [0x31] = 2, [0x32] = 3, [0x33] = 4, [0x34] = 5, [0x35] = 6,
            [0x36] = 7, [0x37] = 8, [0x38] = 9, [0x39] = 10,
            [0x60] = 82, [0x61] = 79, [0x62] = 80, [0x63] = 81, [0x64] = 75,
            [0x65] = 76, [0x66] = 77, [0x67] = 71, [0x68] = 72, [0x69] = 73,
            [0x6A] = 55, [0x6B] = 78, [0x6D] = 74, [0x6E] = 83, [0x6F] = 98,
            [0x08] = 14, [0x09] = 15, [0x0D] = 28, [0x13] = 56, [0x14] = 58,
            [0x1B] = 1, [0x20] = 57, [0x21] = 104, [0x22] = 109, [0x23] = 107,
            [0x24] = 102, [0x25] = 105, [0x26] = 103, [0x27] = 106, [0x28] = 108,
            [0x2C] = 99, [0x2D] = 110, [0x2E] = 111, [0x5B] = 125, [0x5C] = 126,
            [0x5D] = 127, [0x90] = 69, [0x91] = 70,
            [0x10] = 42, [0xA0] = 42, [0xA1] = 54,
            [0x11] = 29, [0x12] = 29, [0xA2] = 29, [0xA3] = 97,
            [0xA4] = 56, [0xA5] = 100,
            [0xBA] = 39, [0xBB] = 13, [0xBC] = 51, [0xBD] = 12, [0xBE] = 52,
            [0xBF] = 53, [0xC0] = 41, [0xDB] = 26, [0xDC] = 43, [0xDD] = 27,
            [0xDE] = 40
        };
        ushort[] fkeys = { 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 87, 88 };
        for (var i = 0; i < fkeys.Length; i++) map[0x70 + i] = fkeys[i];
        return map;
    }

    private static bool KeyCode(int vk, out ushort code) => VkToKey.TryGetValue(vk, out code);
}
