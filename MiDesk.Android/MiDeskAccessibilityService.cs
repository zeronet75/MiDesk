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
        var gesture = new GestureDescription.Builder()
            .AddStroke(new GestureDescription.StrokeDescription(path, startMs, Math.Max(50, durationMs)))
            .Build();
        var bounds = new Android.Graphics.RectF();
        path.ComputeBounds(bounds, true);
        var ok = DispatchGesture(gesture, null, null);
        global::Android.Util.Log.Info("MiDesk",
            $"gesto ({bounds.Left},{bounds.Top})-({bounds.Right},{bounds.Bottom}) dur={durationMs} enviado={ok}");
    }

    /// <summary>Acciones globales de Android para teclas especiales del invitado.</summary>
    public void PerformGlobalActionForKey(int vk)
    {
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
