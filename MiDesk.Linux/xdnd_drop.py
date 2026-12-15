#!/usr/bin/env python3
"""Ventana GTK3 X11 de destino XDND para MiDesk.

Uso: python3 xdnd_drop.py
Acepta archivos arrastrados (text/uri-list) y escribe en stdout una línea JSON
con las rutas locales recibidas. MiDesk las lee y las encola para enviarlas.
"""
import json
import os
import sys

import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk, Gdk, GLib


class DropWindow(Gtk.Window):
    def __init__(self):
        super().__init__(title="MiDesk - Soltar archivos aquí")
        self.set_default_size(440, 210)
        self.set_position(Gtk.WindowPosition.CENTER)
        self.set_keep_above(True)

        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10)
        box.set_margin_top(24)
        box.set_margin_bottom(24)
        box.set_margin_start(18)
        box.set_margin_end(18)

        title = Gtk.Label()
        title.set_markup("<b>Arrastre archivos aquí</b>")
        box.pack_start(title, False, False, 0)

        hint = Gtk.Label(
            label="Se enviarán al equipo remoto durante la sesión activa.\n"
                  "Puede soltar varios archivos; use «Archivo» para seleccionarlos."
        )
        hint.set_line_wrap(True)
        hint.set_justify(Gtk.Justification.CENTER)
        box.pack_start(hint, False, False, 0)

        self.status = Gtk.Label(label="Esperando archivos…")
        self.status.set_line_wrap(True)
        box.pack_start(self.status, False, False, 8)

        box.drag_dest_set(
            Gtk.DestDefaults.ALL,
            [Gtk.TargetEntry.new("text/uri-list", 0, 0)],
            Gdk.DragAction.COPY,
        )
        box.connect("drag-data-received", self.on_drop)
        self.add(box)
        self.connect("destroy", Gtk.main_quit)
        self.show_all()

    def on_drop(self, widget, context, x, y, selection, info, time):
        paths = []
        try:
            uris = selection.get_uris() or []
            for uri in uris:
                if not uri:
                    continue
                try:
                    local, _host = GLib.filename_from_uri(uri)
                except Exception:
                    local = uri[7:] if uri.startswith("file://") else uri
                if local and os.path.isfile(local):
                    paths.append(local)
        except Exception as exc:
            print("soltar: " + str(exc), file=sys.stderr, flush=True)
        try:
            context.finish(bool(paths), False, time)
        except Exception:
            pass
        if paths:
            self.status.set_text(f"{len(paths)} archivo(s) recibido(s), enviando…")
            print(json.dumps(paths, ensure_ascii=False), flush=True)
        else:
            self.status.set_text("No se recibieron archivos (solo se admiten archivos).")


if __name__ == "__main__":
    DropWindow()
    Gtk.main()
