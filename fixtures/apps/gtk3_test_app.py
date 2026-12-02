"""A small GTK 3 app for testing the Linux AT-SPI backend.

Run with python3 and PyGObject (Debian/Ubuntu: python3-gi gir1.2-gtk-3.0).
"""

import gi

gi.require_version("Gtk", "3.0")
from gi.repository import GLib, Gtk  # noqa: E402

window = Gtk.Window(title="Pantomima Test App")
box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)

editor = Gtk.Entry()
editor.get_accessible().set_name("Text editor")

status = Gtk.Label(label="Ready")

save = Gtk.Button(label="Save")
save.connect("clicked", lambda *_: status.set_text("Saved: " + editor.get_text()))
editor.connect("activate", lambda *_: status.set_text("Entered: " + editor.get_text()))

cancel = Gtk.Button(label="Cancel")
cancel.set_sensitive(False)

publish = Gtk.Button(label="Publish")
publish.set_sensitive(False)
GLib.timeout_add(800, lambda: publish.set_sensitive(True) and False)

wrap = Gtk.CheckButton(label="Word wrap")

# A widget with only a click handler and no accessibility action, like many custom
# controls: clicking it needs pointer input.
tile = Gtk.EventBox()
tile.add(Gtk.Label(label="Tile"))
tile.get_accessible().set_name("Color tile")
tile.connect("button-press-event", lambda *_: status.set_text("Tile clicked"))

for widget in (editor, save, cancel, publish, wrap, tile, status):
    box.add(widget)

window.add(box)
window.connect("destroy", Gtk.main_quit)
window.show_all()
Gtk.main()
