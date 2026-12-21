// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using Drawing = System.Drawing;
using MiDesk.Services;
using WinForms = System.Windows.Forms;

namespace MiDesk;

/// <summary>Icono de bandeja con menú y notificaciones.</summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private WinForms.ContextMenuStrip? _menu;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? ScreenRecordingRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _icon = new WinForms.NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "MiDesk",
            Visible = true
        };

        RefreshMenu();
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    /// <summary>Reconstruye el menú con el idioma activo (se llama al cambiar de idioma).</summary>
    public void RefreshMenu()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(LocalizationService.T("Abrir MiDesk"), null, (_, _) => OpenRequested?.Invoke());
        menu.Items.Add(LocalizationService.T("Configuración"), null, (_, _) => SettingsRequested?.Invoke());
        menu.Items.Add(LocalizationService.T("Grabar pantalla"), null, (_, _) => ScreenRecordingRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(LocalizationService.T("Salir"), null, (_, _) => ExitRequested?.Invoke());

        var previous = _menu;
        _menu = menu;
        _icon.ContextMenuStrip = menu;
        try { previous?.Dispose(); } catch { }
    }

    public void ShowBalloon(string title, string text)
    {
        try
        {
            _icon.ShowBalloonTip(4000, LocalizationService.T(title), LocalizationService.T(text),
                WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    private static Drawing.Icon CreateIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(Drawing.Color.Transparent);
            using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(229, 72, 77));
            graphics.FillEllipse(brush, 1, 1, 30, 30);
            using var font = new Drawing.Font("Segoe UI", 16, Drawing.FontStyle.Bold);
            using var text = new Drawing.SolidBrush(Drawing.Color.White);
            var format = new Drawing.StringFormat
            {
                Alignment = Drawing.StringAlignment.Center,
                LineAlignment = Drawing.StringAlignment.Center
            };
            graphics.DrawString("M", font, text, new Drawing.RectangleF(0, 0, 32, 32), format);
        }

        var handle = bitmap.GetHicon();
        try
        {
            // FromHandle no se queda el HICON: se clona y se destruye el temporal.
            using var temp = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip = null;
        try { _menu?.Dispose(); } catch { }
        _menu = null;
        _icon.Dispose();
    }
}
