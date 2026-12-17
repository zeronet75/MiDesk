// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System.Runtime.InteropServices;

namespace MiDesk.Services;

public static class InputInjector
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private static readonly object StateGate = new();
    private static readonly HashSet<ushort> PressedKeys = new();
    private static bool _leftDown;
    private static bool _rightDown;
    private static bool _middleDown;

    internal static int InputSize => Marshal.SizeOf<INPUT>();

    internal static bool NeedsExtendedKey(ushort vk) =>
        vk is (>= 0x21 and <= 0x28) or 0x2C or 0x2D or 0x2E or 0x5B or 0x5C
            or 0x6F or 0x90 or 0x91 or 0xA3 or 0xA5;

    public static void MoveTo(int x, int y) => SetCursorPos(x, y);

    public static void Button(string button, bool down)
    {
        var flag = button switch
        {
            "right" => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            "middle" => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
            _ => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP
        };

        lock (StateGate)
        {
            switch (button)
            {
                case "right":
                    _rightDown = down;
                    break;
                case "middle":
                    _middleDown = down;
                    break;
                default:
                    _leftDown = down;
                    break;
            }
            mouse_event(flag, 0, 0, 0, IntPtr.Zero);
        }
    }

    public static void Wheel(int delta) => mouse_event(MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)delta), IntPtr.Zero);

    public static void Key(ushort vk, bool down)
    {
        lock (StateGate)
        {
            if (!SendKey(vk, down)) return;
            if (down) PressedKeys.Add(vk);
            else PressedKeys.Remove(vk);
        }
    }

    /// <summary>Libera todas las teclas y botones que se hayan pulsado desde este proceso.</summary>
    public static void ReleaseAll()
    {
        ushort[] keys;
        bool left, right, middle;

        lock (StateGate)
        {
            keys = PressedKeys.ToArray();
            PressedKeys.Clear();
            left = _leftDown;
            right = _rightDown;
            middle = _middleDown;
            _leftDown = _rightDown = _middleDown = false;

            foreach (var vk in keys) _ = SendKey(vk, false);
            if (left) mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
            if (right) mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, IntPtr.Zero);
            if (middle) mouse_event(MOUSEEVENTF_MIDDLEUP, 0, 0, 0, IntPtr.Zero);
        }
    }

    private static bool SendKey(ushort vk, bool down)
    {
        var flags = down ? 0u : KEYEVENTF_KEYUP;
        if (NeedsExtendedKey(vk)) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags
                }
            }
        };
        return SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) != 0;
    }
}
