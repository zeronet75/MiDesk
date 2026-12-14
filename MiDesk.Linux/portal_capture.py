#!/usr/bin/env python3
"""Captura de pantalla Wayland mediante xdg-desktop-portal ScreenCast + GStreamer.

Uso: python3 portal_capture.py <ancho> <alto> <fps>
Escribe frames BGRA crudos por stdout para el cliente MiDesk Linux.
"""
import os
import signal
import subprocess
import sys
import time

import gi

gi.require_version("GLib", "2.0")
gi.require_version("Gio", "2.0")
from gi.repository import Gio, GLib

DEST = "org.freedesktop.portal.Desktop"
OBJ = "/org/freedesktop/portal/desktop"
IFACE = "org.freedesktop.portal.ScreenCast"

WIDTH = int(sys.argv[1]) if len(sys.argv) > 1 else 1920
HEIGHT = int(sys.argv[2]) if len(sys.argv) > 2 else 1080
FPS = int(sys.argv[3]) if len(sys.argv) > 3 else 15

bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
SENDER = bus.get_unique_name()[1:].replace(".", "_")
_counter = 0
_child = None


def log(msg):
    sys.stderr.write("portal_capture: " + msg + "\n")
    sys.stderr.flush()


def token():
    global _counter
    _counter += 1
    return f"midesk_{os.getpid()}_{_counter}"


def portal_request(iface, method, build_params):
    tok = token()
    request_path = f"{OBJ}/request/{SENDER}/{tok}"
    loop = GLib.MainLoop()
    result = {}

    def on_response(conn, sender_name, obj_path, iface_name, signal_name, params):
        response, results = params.unpack()
        result["response"] = response
        result["results"] = results
        loop.quit()

    sub = bus.signal_subscribe(
        None,
        "org.freedesktop.portal.Request",
        "Response",
        request_path,
        None,
        Gio.DBusSignalFlags.NONE,
        on_response,
    )
    try:
        params = build_params(tok)
        reply = bus.call_sync(
            DEST, OBJ, iface, method, params,
            GLib.VariantType.new("(o)"),
            Gio.DBusCallFlags.NONE, 5000, None,
        )
        actual = reply.unpack()[0]
        if actual != request_path:
            log(f"ruta de peticion distinta: {actual} != {request_path}")
        loop.run()
    finally:
        bus.signal_unsubscribe(sub)

    if result.get("response") != 0:
        raise RuntimeError(f"{method}: respuesta {result.get('response')}")
    return result.get("results", {})


def main():
    global _child
    session_token = token()
    log("CreateSession")
    res = portal_request(
        IFACE, "CreateSession",
        lambda tok: GLib.Variant("(a{sv})", ({
            "handle_token": GLib.Variant("s", tok),
            "session_handle_token": GLib.Variant("s", session_token),
        },)),
    )
    session = res.get("session_handle")
    if not session:
        raise RuntimeError(f"CreateSession sin session_handle: {res}")
    if isinstance(session, GLib.Variant):
        session = session.unpack()
    log(f"session={session}")

    log("SelectSources")
    portal_request(
        IFACE, "SelectSources",
        lambda tok: GLib.Variant("(oa{sv})", (session, {
            "handle_token": GLib.Variant("s", tok),
            "types": GLib.Variant("u", 1),      # monitor
            "multiple": GLib.Variant("b", False),
        })),
    )

    log("Start (se mostrara el dialogo de compartir pantalla)")
    res = portal_request(
        IFACE, "Start",
        lambda tok: GLib.Variant("(osa{sv})", (session, "", {
            "handle_token": GLib.Variant("s", tok),
        })),
    )
    streams = res.get("streams") or []
    if isinstance(streams, GLib.Variant):
        streams = streams.unpack()
    if not streams:
        raise RuntimeError(f"Start sin streams: {res}")
    node_id = int(streams[0][0])
    log(f"stream node={node_id}, iniciando captura {WIDTH}x{HEIGHT}@{FPS}")

    log("OpenPipeWireRemote")
    reply, fd_list = bus.call_with_unix_fd_list_sync(
        DEST, OBJ, IFACE, "OpenPipeWireRemote",
        GLib.Variant("(oa{sv})", (session, {})),
        GLib.VariantType.new("(h)"),
        Gio.DBusCallFlags.NONE, 5000, None, None,
    )
    fd_index = reply.unpack()[0]
    fd = fd_list.get(fd_index)
    log(f"fd={fd}")

    cmd = [
        "gst-launch-1.0", "-q",
        "pipewiresrc", f"path={node_id}", f"fd={fd}",
        "!", "videoconvert",
        "!", "videoscale",
        "!", "videorate",
        "!", f"video/x-raw,format=BGRA,width={WIDTH},height={HEIGHT},framerate={FPS}/1",
        "!", "fdsink", "fd=1", "sync=false",
    ]

    def stop(_signum, _frame):
        try:
            if _child is not None and _child.poll() is None:
                _child.terminate()
        except Exception:
            pass
        sys.exit(0)

    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)

    _child = subprocess.Popen(cmd, stdout=sys.stdout.fileno(), stderr=sys.stderr, pass_fds=(fd,))
    try:
        rc = _child.wait()
    finally:
        if _child.poll() is None:
            _child.terminate()
    return rc


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as exc:
        log("ERROR: " + str(exc))
        sys.exit(1)
