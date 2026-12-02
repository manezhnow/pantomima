"""A small GTK 3 app for testing the Linux AT-SPI backend.

Run with python3 and PyGObject (Debian/Ubuntu: python3-gi gir1.2-gtk-3.0).
"""

import gi

gi.require_version("Gdk", "3.0")
gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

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


def event_tile(name):
    """A plain widget with a name and no accessibility action."""
    widget = Gtk.EventBox()
    widget.add(Gtk.Label(label=name))
    widget.set_size_request(120, 30)
    widget.get_accessible().set_name(name)
    return widget


# Reports pointer gestures on its own label, so a pointer left over the pad by an
# earlier test cannot change the status: hover, right and double click, and the wheel.
gestures = Gtk.Label(label="Not hovered")
pad = event_tile("Pointer pad")
pad.add_events(
    Gdk.EventMask.ENTER_NOTIFY_MASK | Gdk.EventMask.LEAVE_NOTIFY_MASK | Gdk.EventMask.SCROLL_MASK
)
scrolled = {"lines": 0}


def on_pad_press(_widget, event):
    if event.type == Gdk.EventType._2BUTTON_PRESS:
        gestures.set_text("Double clicked")
    elif event.type == Gdk.EventType.BUTTON_PRESS and event.button == 3:
        gestures.set_text("Right clicked")


def on_pad_scroll(_widget, event):
    step = {Gdk.ScrollDirection.DOWN: 1, Gdk.ScrollDirection.UP: -1}.get(event.direction, 0)
    scrolled["lines"] += step
    gestures.set_text("Scrolled %d" % scrolled["lines"])


pad.connect("enter-notify-event", lambda *_: gestures.set_text("Hovered"))
pad.connect("leave-notify-event", lambda *_: gestures.set_text("Not hovered"))
pad.connect("button-press-event", on_pad_press)
pad.connect("scroll-event", on_pad_scroll)

# Drag the source onto the target: the source keeps the pointer grab while the button
# is down, so it sees the release and checks where it happened.
drag_source = event_tile("Drag source")
drop_target = event_tile("Drop target")


def on_drag_release(_widget, event):
    _, tx, ty = drop_target.get_window().get_origin()
    size = drop_target.get_allocation()
    if tx <= event.x_root < tx + size.width and ty <= event.y_root < ty + size.height:
        gestures.set_text("Dropped on target")


drag_source.connect("button-release-event", on_drag_release)
drag_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=40)
drag_row.add(drag_source)
drag_row.add(drop_target)

for widget in (editor, save, cancel, publish, wrap, tile, pad, drag_row, gestures, status):
    box.add(widget)

window.add(box)
window.connect("destroy", Gtk.main_quit)
window.show_all()
Gtk.main()
