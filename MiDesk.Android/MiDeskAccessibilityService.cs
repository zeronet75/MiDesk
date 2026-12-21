using System;
using Android.AccessibilityServices;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Views.Accessibility;

namespace MiDesk.Droid;

/// <summary>
/// Servicio de accesibilidad que permite inyectar toques, desplazamientos y teclas
/// en el móvil cuando otro equipo lo controla.
/// </summary>
[Service(Permission = "android.permission.BIND_ACCESSIBILITY_SERVICE", Exported = true)]
[IntentFilter(new[] { "android.accessibilityservice.AccessibilityService" })]
[MetaData("android.accessibilityservice", Resource = "@xml/accessibility_service_config")]
public class MiDeskAccessibilityService : AccessibilityService
{
    public static MiDeskAccessibilityService? Instance { get; private set; }

    protected override void OnServiceConnected()
    {
        Instance = this;
        base.OnServiceConnected();
    }

    public override void OnAccessibilityEvent(AccessibilityEvent? e)
    {
    }

    public override void OnInterrupt()
    {
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Instance, this)) Instance = null;
        base.OnDestroy();
    }

    /// <summary>Toque en coordenadas físicas.</summary>
    public void Tap(float x, float y, long durationMs = 60)
    {
        var path = new Android.Graphics.Path();
        path.MoveTo(x, y);
        Dispatch(path, 0, durationMs);
    }

    /// <summary>Arrastre de un punto a otro.</summary>
    public void Swipe(float fromX, float fromY, float toX, float toY, long durationMs = 200)
    {
        var path = new Android.Graphics.Path();
        path.MoveTo(fromX, fromY);
        path.LineTo(toX, toY);
        Dispatch(path, 0, durationMs);
    }

    private void Dispatch(Android.Graphics.Path path, long startMs, long durationMs)
    {
        var builder = new GestureDescription.Builder();
        builder.AddStroke(new GestureDescription.StrokeDescription(path, startMs, Math.Max(50, durationMs)));
        var gesture = builder.Build();
        if (gesture is null) return;
        var bounds = new Android.Graphics.RectF();
        path.ComputeBounds(bounds, true);
        var ok = DispatchGesture(gesture, null, null);
        global::Android.Util.Log.Info("MiDesk",
            $"gesto ({bounds.Left},{bounds.Top})-({bounds.Right},{bounds.Bottom}) dur={durationMs} enviado={ok}");
    }

    private string _textBuffer = "";
    private string _textBufferField = "";

    /// <summary>
    /// Escribe una tecla en el campo de texto enfocado con ACTION_SET_TEXT.
    /// Devuelve false si no hay campo editable (entonces se prueba la acción global).
    /// </summary>
    public bool TypeKey(int vk, bool shift, bool down)
    {
        if (!down) return false;
        var root = RootInActiveWindow;
        if (root is null) return false;
        var node = FindFocusedEditable(root);
        if (node is null) return false;

        // En campos de contraseña el texto no se puede leer: se lleva un búfer propio,
        // que se reinicia al cambiar de campo (si no, el texto se compondría sobre el otro).
        var field = (node.ViewIdResourceName ?? "") + "|" + node.WindowId;
        if (field != _textBufferField)
        {
            _textBuffer = "";
            _textBufferField = field;
        }
        var text = node.Password ? _textBuffer : node.Text ?? "";
        if (vk == 0x08) // Retroceso
        {
            if (text.Length == 0) return true;
            text = text[..^1];
        }
        else if (vk == 0x0D) // Intro
        {
            _textBuffer = "";
            // La binding no expone ACTION_IME_ENTER: queda pendiente enviar formularios.
            return false;
        }
        else if (VkToChar(vk, shift) is { } ch)
        {
            text += ch;
        }
        else
        {
            return false;
        }

        _textBuffer = node.Password ? text : "";
        var args = new global::Android.OS.Bundle();
        args.PutCharSequence("ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE", text);
        var ok = node.PerformAction(global::Android.Views.Accessibility.Action.SetText, args);
        global::Android.Util.Log.Info("MiDesk", $"texto vk=0x{vk:X2} len={text.Length} ok={ok}");
        return ok;
    }

    /// <summary>
    /// Desplaza la lista que esté bajo ese punto con ACTION_SCROLL, ascendiendo
    /// desde el nodo más profundo hasta encontrar uno desplazable.
    /// </summary>
    public bool ScrollAt(int x, int y, bool forward)
    {
        var root = RootInActiveWindow;
        if (root is null) return false;
        var node = FindDeepest(root, x, y);
        while (node is not null && !node.Scrollable) node = node.Parent;
        if (node is null) return false;
        var ok = node.PerformAction(forward
            ? global::Android.Views.Accessibility.Action.ScrollForward
            : global::Android.Views.Accessibility.Action.ScrollBackward);
        global::Android.Util.Log.Info("MiDesk", $"scroll ({x},{y}) fwd={forward} ok={ok}");
        return ok;
    }

    /// <summary>Recicla un nodo que no se devuelve (en API 33+ Recycle ya es no-op).</summary>
    private static void RecycleIfUnused(AccessibilityNodeInfo node, AccessibilityNodeInfo? kept)
    {
        if (ReferenceEquals(node, kept)) return;
#pragma warning disable CA1422 // obsoleto en 33+, donde no hace nada; antes libera recursos nativos
        node.Recycle();
#pragma warning restore CA1422
    }

    private static AccessibilityNodeInfo? FindDeepest(AccessibilityNodeInfo node, int x, int y)
    {
        var rect = new Android.Graphics.Rect();
        node.GetBoundsInScreen(rect);
        if (!rect.Contains(x, y)) return null;
        AccessibilityNodeInfo? deepest = node;
        for (var i = 0; i < node.ChildCount; i++)
        {
            var child = node.GetChild(i);
            if (child is null) continue;
            var found = FindDeepest(child, x, y);
            RecycleIfUnused(child, found);
            if (found is not null) deepest = found;
        }
        return deepest;
    }

    private static AccessibilityNodeInfo? FindFocusedEditable(AccessibilityNodeInfo node)    {
        if (node.Editable && node.Focused) return node;
        for (var i = 0; i < node.ChildCount; i++)
        {
            var child = node.GetChild(i);
            if (child is null) continue;
            var found = FindFocusedEditable(child);
            RecycleIfUnused(child, found);
            if (found is not null) return found;
        }
        return null;
    }

    private static char? VkToChar(int vk, bool shift) => vk switch
    {
        >= 0x41 and <= 0x5A => (char)(shift ? vk : vk + 32),                    // A-Z
        >= 0x30 and <= 0x39 => shift ? ")!@#$%^&*("[vk - 0x30] : (char)vk,     // 0-9
        0x20 => ' ',
        0xBE => shift ? '>' : '.',
        0xBC => shift ? '<' : ',',
        0xBD => shift ? '_' : '-',
        0xBB => shift ? '+' : '=',
        0xBA => shift ? ':' : ';',
        0xDE => shift ? '"' : '\'',
        0xBF => shift ? '?' : '/',
        0xC0 => shift ? '~' : '`',
        0xDB => shift ? '{' : '[',
        0xDD => shift ? '}' : ']',
        0xDC => shift ? '|' : '\\',
        _ => null
    };

    /// <summary>Acciones globales de Android para teclas especiales del invitado.</summary>
    public void PerformGlobalActionForKey(int vk)    {
        GlobalAction? action = vk switch
        {
            0x1B or 0xA6 => GlobalAction.Back,   // Escape / Atrás
            0x5B => GlobalAction.Recents,        // Win
            0x24 => GlobalAction.Home,          // Inicio
            0x23 => GlobalAction.Notifications, // Fin
            _ => null
        };
        if (action is { } a) PerformGlobalAction(a);
    }

    /// <summary>
    /// Hace clic sobre el elemento clicable que está en ese punto usando el árbol
    /// de accesibilidad (ACTION_CLICK). Devuelve false si no hay ningún elemento.
    /// </summary>
    public bool ClickAt(int x, int y)
    {
        var root = RootInActiveWindow;
        if (root is null) return false;
        var node = FindClickable(root, x, y);
        if (node is null) return false;
        var ok = node.PerformAction(global::Android.Views.Accessibility.Action.Click);
        global::Android.Util.Log.Info("MiDesk",
            $"nodo ({x},{y}) clase={node.ClassName} clic={ok}");
        return ok;
    }

    private static AccessibilityNodeInfo? FindClickable(AccessibilityNodeInfo node, int x, int y)
    {
        var rect = new Android.Graphics.Rect();
        node.GetBoundsInScreen(rect);
        if (!rect.Contains(x, y)) return null;

        AccessibilityNodeInfo? deepest = null;
        for (var i = 0; i < node.ChildCount; i++)
        {
            var child = node.GetChild(i);
            if (child is null) continue;
            deepest = FindClickable(child, x, y);
            if (deepest is not null) break;
        }
        if (deepest is not null) return deepest;
        return node.Clickable ? node : null;
    }
}
