"""Synthetic records program (GTK 3). Made-up data only. argv: number of result rows."""
import sys, gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk
rows = int(sys.argv[1]) if len(sys.argv) > 1 else 40
w = Gtk.Window(title="Synthetic Records"); w.set_default_size(1200, 900)
outer = Gtk.Box(orientation=1); w.add(outer)
def frame(name, parent=outer):
    f = Gtk.Frame(label=name); f.get_accessible().set_name(name); g = Gtk.Grid(column_spacing=8); f.add(g); parent.add(f); return g
def field(grid, r, name, value="", edit=True):
    grid.attach(Gtk.Label(label=name), 0, r, 1, 1)
    e = Gtk.Entry(text=value, editable=edit); e.get_accessible().set_name(name); grid.attach(e, 1, r, 1, 1); return e
p = frame("Patient")
for i, (k, v) in enumerate([("Name", "Testa Synthetic"), ("MRN", "SYN-000123"), ("Date of birth", "01/02/1960")]): field(p, i, k, v, False)
for name in ("Vitals today", "Vitals last visit"):
    g = frame(name)
    for i, k in enumerate(("Systolic", "Diastolic", "Pulse", "Temperature", "Weight")): field(g, i, k, "" if "today" in name else str(120 + i))
status = Gtk.Label(label="Vitals not saved"); b = Gtk.Button(label="Save vitals"); b.connect("clicked", lambda _: status.set_text("Vitals saved")); outer.add(b); outer.add(status)
n = frame("Visit note"); field(n, 0, "Note"); pw = field(n, 1, "Password", "synthetic"); pw.set_visibility(False)
sc = Gtk.ScrolledWindow(vexpand=True); outer.add(sc); g = Gtk.Grid(column_spacing=8); sc.add(g)
for r in range(rows):
    for c, t in enumerate((f"Result {r}", f"{3 + r / 10:.1f}", "mmol/L", "11/02/2026")): g.attach(Gtk.Label(label=t), c, r, 1, 1)
w.connect("destroy", Gtk.main_quit); w.show_all(); Gtk.main()
