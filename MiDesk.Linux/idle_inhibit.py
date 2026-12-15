#!/usr/bin/env python3
"""Inhibe el blanqueo y la suspensión por inactividad de GNOME mientras siga vivo.

Uso: python3 idle_inhibit.py
Mantiene viva la conexión D-Bus con org.gnome.SessionManager.Inhibit; al terminar
el proceso se libera el inhibidor automáticamente.
"""
import os
import signal
import sys
import time

try:
    import gi
    gi.require_version("GLib", "2.0")
    from gi.repository import Gio, GLib
except Exception as exc:
    print("inhibit_error:" + str(exc), flush=True)
    sys.exit(1)


def main():
    try:
        bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        reply = bus.call_sync(
            "org.gnome.SessionManager",
            "/org/gnome/SessionManager",
            "org.gnome.SessionManager",
            "Inhibit",
            GLib.Variant("(susu)", ("MiDesk", 0, "Sesión remota MiDesk activa", 12)),
            GLib.VariantType.new("(u)"),
            Gio.DBusCallFlags.NONE,
            3000,
            None,
        )
        cookie = reply.unpack()[0]
        print(f"COOKIE={cookie}", flush=True)
    except Exception as exc:
        print("inhibit_error:" + str(exc), flush=True)
        return 1

    running = True
    parent = os.getppid()

    def stop(_signum, _frame):
        nonlocal running
        running = False

    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)
    try:
        while running and os.getppid() == parent:
            time.sleep(0.5)
    finally:
        try:
            bus.call_sync(
                "org.gnome.SessionManager",
                "/org/gnome/SessionManager",
                "org.gnome.SessionManager",
                "Uninhibit",
                GLib.Variant("(u)", (cookie,)),
                None,
                Gio.DBusCallFlags.NONE,
                1000,
                None,
            )
        except Exception:
            pass
    return 0


if __name__ == "__main__":
    sys.exit(main())
