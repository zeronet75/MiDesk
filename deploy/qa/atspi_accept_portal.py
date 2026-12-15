#!/usr/bin/env python3
"""Acepta el diálogo de xdg-desktop-portal-gnome (ScreenCast) vía AT-SPI.

Uso: atspi_accept_portal.py [timeout_segundos]
Marca "Recordar esta decisión" si no está marcado, selecciona el primer monitor y
pulsa "Compartir". Solo para pruebas automatizadas de QA en un escritorio de pruebas.
"""
import gi
import sys
import time

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi


def walk_objs(root):
    nodes = []
    stack = [root]
    while stack:
        obj = stack.pop()
        try:
            nodes.append(obj)
            cnt = obj.get_child_count()
            for j in range(min(cnt, 40) - 1, -1, -1):
                ch = obj.get_child_at_index(j)
                if ch:
                    stack.append(ch)
        except Exception:
            pass
    return nodes


def find_portal_frame():
    desktop = Atspi.get_desktop(0)
    for i in range(desktop.get_child_count()):
        app = desktop.get_child_at_index(i)
        if not app:
            continue
        if "portal-gnome" not in (app.get_name() or ""):
            continue
        for o in walk_objs(app):
            try:
                if o.get_role_name() == "frame" and "Compartici" in (o.get_name() or ""):
                    return app, o
            except Exception:
                pass
    return None, None


def state(obj, st):
    try:
        return obj.get_state_set().contains(st)
    except Exception:
        return False


def sensitive(obj):
    return state(obj, Atspi.StateType.SENSITIVE) or state(obj, Atspi.StateType.ENABLED)


def click(obj):
    try:
        ai = obj.get_action_iface()
        if ai and ai.get_n_actions() > 0:
            return bool(ai.do_action(0))
    except Exception:
        pass
    return False


def press_space(obj):
    try:
        obj.get_component_iface().grab_focus()
        time.sleep(0.15)
        Atspi.generate_keyboard_event(32, None, Atspi.KeySynthType.PRESSRELEASE)
        return True
    except Exception as e:
        print("space err", e)
        return False


def main():
    timeout = float(sys.argv[1]) if len(sys.argv) > 1 else 25.0
    deadline = time.time() + timeout
    app = frame = None
    while time.time() < deadline:
        app, frame = find_portal_frame()
        if frame is not None:
            break
        time.sleep(0.35)
    if frame is None:
        print("NO_FRAME")
        return 1
    print("FRAME", app.get_name(), repr(frame.get_name()))
    time.sleep(0.5)
    nodes = walk_objs(frame)

    remember = next((o for o in nodes if o.get_role_name() == "check box"
                     and ("Recordar" in (o.get_name() or "") or "Remember" in (o.get_name() or ""))), None)
    if remember is not None and not state(remember, Atspi.StateType.CHECKED):
        press_space(remember)
        time.sleep(0.4)

    monitor = next((o for o in walk_objs(frame) if o.get_role_name() == "toggle button"
                    and (o.get_name() or "")), None)
    if monitor is not None:
        pressed = state(monitor, Atspi.StateType.PRESSED) or state(monitor, Atspi.StateType.CHECKED)
        if not pressed:
            if not click(monitor):
                press_space(monitor)
            time.sleep(0.6)

    share = None
    for _ in range(40):
        nodes = walk_objs(frame)
        for label in ("Compartir", "Share"):
            btn = [o for o in nodes if o.get_role_name() == "push button" and (o.get_name() or "") == label]
            if btn and sensitive(btn[0]):
                share = btn[0]
                break
        if share is not None:
            break
        monitor = next((o for o in nodes if o.get_role_name() == "toggle button"
                        and (o.get_name() or "")), None)
        if monitor is not None and not (state(monitor, Atspi.StateType.PRESSED) or state(monitor, Atspi.StateType.CHECKED)):
            click(monitor)
        time.sleep(0.25)
    if share is None:
        print("NO_SHARE")
        return 2
    print("SHARE", share.get_name())
    click(share)
    print("DONE")
    return 0


if __name__ == "__main__":
    sys.exit(main())
