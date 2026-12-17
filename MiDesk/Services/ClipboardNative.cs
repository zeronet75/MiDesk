// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MiDesk.Services;

/// <summary>
/// Portapapeles por Win32. <see cref="System.Windows.Clipboard"/> exige un hilo STA y la
/// sesión del host corre en el pool (MTA), donde lanza ThreadStateException.
/// </summary>
internal static class ClipboardNative
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int MaxAttempts = 5;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    /// <summary>Coloca <paramref name="text"/> como texto Unicode en el portapapeles.</summary>
    public static bool TrySetText(string text)
    {
        if (text is null) return false;

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(20);
                continue;
            }

            try
            {
                if (!EmptyClipboard()) return false;

                var bytes = (text.Length + 1) * sizeof(char);
                var handle = GlobalAlloc(GmemMoveable, (UIntPtr)(uint)bytes);
                if (handle == IntPtr.Zero) return false;

                var target = GlobalLock(handle);
                if (target == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }

                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                    Marshal.WriteInt16(target, text.Length * sizeof(char), 0);
                }
                finally
                {
                    GlobalUnlock(handle);
                }

                if (SetClipboardData(CfUnicodeText, handle) == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    return false;
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }

    /// <summary>Lee el texto Unicode del portapapeles, si lo hay.</summary>
    public static bool TryGetText(out string text)
    {
        text = "";
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(20);
                continue;
            }

            try
            {
                var handle = GetClipboardData(CfUnicodeText);
                if (handle == IntPtr.Zero) return false;

                var source = GlobalLock(handle);
                if (source == IntPtr.Zero) return false;

                try
                {
                    var byteCount = GlobalSize(handle).ToUInt64();
                    if (byteCount == 0) return false;

                    var charCount = byteCount / sizeof(char);
                    if (charCount > int.MaxValue) charCount = int.MaxValue;
                    if (charCount == 0)
                    {
                        text = "";
                        return true;
                    }

                    var buffer = new char[(int)charCount];
                    Marshal.Copy(source, buffer, 0, buffer.Length);
                    var length = Array.IndexOf(buffer, '\0');
                    text = length < 0 ? new string(buffer) : new string(buffer, 0, length);
                }
                finally
                {
                    GlobalUnlock(handle);
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }
}
