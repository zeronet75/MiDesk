#!/usr/bin/env python3
"""Comprueba si está abierto el diálogo ScreenCast de xdg-desktop-portal-gnome."""
import gi
import sys

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi

desktop = Atspi.get_desktop(0)
for i in range(desktop.get_child_count()):
    app = desktop.get_child_at_index(i)
    if not app or "portal-gnome" not in (app.get_name() or ""):
        continue
    stack = [app]
    while stack:
        o = stack.pop()
        try:
            if o.get_role_name() == "frame" and "Compartici" in (o.get_name() or ""):
                print("DIALOG_FRAME_PRESENT", repr(o.get_name()))
                sys.exit(0)
            for j in range(o.get_child_count()):
                ch = o.get_child_at_index(j)
                if ch:
                    stack.append(ch)
        except Exception:
            pass
print("NO_DIALOG_FRAME")
