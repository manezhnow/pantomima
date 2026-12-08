using System.Diagnostics;
using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Platform.Fake;

/// The state of one simulated copy of the WPF fixture (fixtures/wpf): the General tab with the
/// editor, Save/Cancel/Publish, the Word wrap checkbox and the status line, and the Catalog tab with
/// 1500 items. Publish turns on 800 ms after start, as in the real fixture.
internal sealed class FakeFixtureApp(int pid)
{
    public const int CatalogCount = 1500;
    private static readonly string[] Tabs = ["General", "Widgets", "Orders", "Catalog"];
    private readonly Stopwatch _age = Stopwatch.StartNew();

    public int Pid { get; } = pid;
    public string Text { get; set; } = "";
    public string Status { get; set; } = "Ready";
    public bool WordWrap { get; set; }
    public string SelectedTab { get; set; } = "General";
    public bool CanPublish => _age.ElapsedMilliseconds >= 800;
    public bool HasWindow => _age.ElapsedMilliseconds >= 100;

    /// One element of the simulated UI, built afresh on every read.
    internal sealed record El(string Key, Role Role, string? Name, string? TestId)
    {
        public string? Value { get; init; }
        public bool Enabled { get; init; } = true;
        public bool? Checked { get; init; }
        public bool? Selected { get; init; }
        public bool Offscreen { get; init; }
        public Bounds Bounds { get; init; } = new(0, 0, 100, 20);
        public List<El> Children { get; } = [];
    }

    public El Build()
    {
        var window = new El("window", Role.Window, "Pantomima Test App", "") { Bounds = new Bounds(100, 100, 720, 640) };
        var menu = new El("menu", Role.Menubar, "Main menu", "menu");
        menu.Children.Add(new El("menu/edit", Role.Menuitem, "Edit", ""));
        window.Children.Add(menu);
        var tabs = new El("sections", Role.Tab, "Sections", "sections");
        foreach (var t in Tabs)
            tabs.Children.Add(new El("tab/" + t, Role.Tabitem, t, t.ToLowerInvariant() + "Tab") { Selected = t == SelectedTab });
        window.Children.Add(tabs);
        var page = tabs.Children.Single(t => t.Name == SelectedTab);
        if (SelectedTab == "General")
        {
            page.Children.Add(new El("editor", Role.Textbox, "Text editor", "editor") { Value = Text });
            page.Children.Add(new El("save", Role.Button, "Save", "save"));
            page.Children.Add(new El("cancel", Role.Button, "Cancel", "cancel") { Enabled = false });
            page.Children.Add(new El("publish", Role.Button, "Publish", "publish") { Enabled = CanPublish });
            page.Children.Add(new El("wrap", Role.Checkbox, "Word wrap", "wrap") { Checked = WordWrap });
            page.Children.Add(new El("colorTile", Role.Other, "Color tile", "colorTile"));
        }
        else if (SelectedTab == "Catalog")
        {
            var list = new El("catalog", Role.List, "Catalog", "catalog");
            for (var i = 1; i <= CatalogCount; i++)
            {
                var name = "Part " + i.ToString("D4", CultureInfo.InvariantCulture);
                // WPF reports scrolled-out items as on screen (IsOffscreenBehavior.Default: !IsVisible).
                list.Children.Add(new El("catalog/" + i.ToString(CultureInfo.InvariantCulture), Role.Listitem, name, ""));
            }
            page.Children.Add(list);
        }
        window.Children.Add(new El("status", Role.Text, Status, "status") { Value = Status });
        return window;
    }

    public El? Find(string key)
    {
        var stack = new Stack<El>();
        stack.Push(Build());
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.Key == key) return e;
            foreach (var c in e.Children) stack.Push(c);
        }
        return null;
    }
}
