#!/usr/bin/env python3
# Copyright (c) Files Community
# Licensed under the MIT License.
#
# A second program for the UI scenarios: a small GTK window that offers files as an XDND drag source, so a drop on
# the Files window comes from another application. Usage: xdnd-source.py X Y LISTFILE (LISTFILE: one absolute path per line;
# the paths may contain spaces and any characters except a newline). It offers copy, move and link, like a file manager.
import os
import sys

os.environ.setdefault("GDK_BACKEND", "x11")

import gi

gi.require_version("Gdk", "3.0")
gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

x, y = int(sys.argv[1]), int(sys.argv[2])
with open(sys.argv[3], encoding="utf-8") as listing:
    paths = [line.rstrip("\n") for line in listing if line.strip()]
uris = [GLib.filename_to_uri(path, None) for path in paths]

window = Gtk.Window(title="dragsrc")
window.set_default_size(300, 150)
window.move(x, y)
box = Gtk.EventBox()
box.add(Gtk.Label(label="drag source (other program)"))
window.add(box)
box.drag_source_set(Gdk.ModifierType.BUTTON1_MASK, [Gtk.TargetEntry.new("text/uri-list", 0, 0)], Gdk.DragAction.COPY | Gdk.DragAction.MOVE | Gdk.DragAction.LINK)


def log(text):
    print(text, flush=True)


def on_get(widget, context, data, info, time):
    log("drag-data-get")
    data.set_uris(uris)


box.connect("drag-data-get", on_get)
box.connect("drag-begin", lambda widget, context: log("drag-begin"))
box.connect("drag-end", lambda widget, context: log("drag-end"))
box.connect("drag-failed", lambda widget, context, result: log(f"drag-failed {result}") or False)
box.connect("drag-data-delete", lambda widget, context: log("drag-data-delete"))
window.connect("destroy", Gtk.main_quit)
window.show_all()
Gtk.main()
