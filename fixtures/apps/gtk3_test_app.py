"""A small GTK 3 app for testing the Linux AT-SPI backend.

Run with python3 and PyGObject (Debian/Ubuntu: python3-gi gir1.2-gtk-3.0).
"""

import gi

gi.require_version("Gtk", "3.0")
from gi.repository import GLib, Gtk  # noqa: E402

window = Gtk.Window(title="Pantomima Test App")
window.set_default_size(480, 640)
outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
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

# Richer widgets, after the status label: a menu, a list, a combobox, tabs and a slider.
# Each reports what happened in the status label.
menubar = Gtk.MenuBar()
edit_item = Gtk.MenuItem(label="Edit")
edit_menu = Gtk.Menu()
for label in ("Copy", "Paste"):
    item = Gtk.MenuItem(label=label)
    item.connect("activate", lambda w: status.set_text("Menu: " + w.get_label()))
    edit_menu.append(item)
edit_item.set_submenu(edit_menu)
menubar.append(edit_item)

fruits = Gtk.ListBox()
fruits.get_accessible().set_name("Fruits")
for label in ("Apple", "Banana", "Cherry"):
    row = Gtk.ListBoxRow()
    row.add(Gtk.Label(label=label))
    row.get_accessible().set_name(label)
    fruits.add(row)
fruits.connect(
    "row-selected", lambda _, row: row and status.set_text("Fruit: " + row.get_accessible().get_name())
)

size = Gtk.ComboBoxText()
size.get_accessible().set_name("Size")
for label in ("Small", "Medium", "Large"):
    size.append_text(label)
size.set_active(0)
size.connect("changed", lambda c: status.set_text("Size: " + c.get_active_text()))

tabs = Gtk.Notebook()
tabs.get_accessible().set_name("Sections")
for title in ("General", "Advanced"):
    tabs.append_page(Gtk.Label(label=title + " settings"), Gtk.Label(label=title))

volume = Gtk.Scale.new_with_range(Gtk.Orientation.HORIZONTAL, 0, 100, 1)
volume.get_accessible().set_name("Volume")
volume.set_value(20)
volume.connect("value-changed", lambda s: status.set_text("Volume: %d" % s.get_value()))

for widget in (editor, save, cancel, publish, wrap, tile, status, fruits, size, tabs, volume):
    box.add(widget)

outer.add(menubar)
outer.add(box)
window.add(outer)
window.connect("destroy", Gtk.main_quit)
window.show_all()
# Connected once shown: showing the notebook switches to its first page.
tabs.connect("switch-page", lambda _n, _p, i: status.set_text("Tab: " + ("General", "Advanced")[i]))
Gtk.main()
