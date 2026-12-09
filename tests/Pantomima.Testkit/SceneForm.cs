using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// One simulated copy of the scene's `form` screen (fixtures/scene/scene.json): the editor,
/// Save/Cancel/Publish, Word wrap, Size, Volume and the status line. Publish turns on 800 ms after
/// launch and the window shows after 100 ms, as in the real scene. Time comes from the clock the
/// engine uses, so a fake clock makes it deterministic.
internal sealed class SceneForm(int pid, IClock clock)
{
    public const string Title = "Pantomima Scene: form";
    private readonly TimeSpan _born = clock.Now;

    public int Pid { get; } = pid;
    public string Text { get; set; } = "";
    public string Status { get; set; } = "Ready";
    public bool WordWrap { get; set; }
    public string Size { get; set; } = "Small";
    public int Volume { get; set; } = 20;

    /// The key of the element with the keyboard focus inside this window, if any.
    public string? Focused { get; set; }

    /// Control+A in the editor: the next typed text replaces it.
    public bool EditorAllSelected { get; set; }
    public bool CanPublish => clock.Now - _born >= TimeSpan.FromMilliseconds(800);
    public bool HasWindow => clock.Now - _born >= TimeSpan.FromMilliseconds(100);

    /// One element of the simulated UI, built afresh on every read.
    internal sealed record El(string Key, Role Role, string? Name, string? TestId)
    {
        public string? Value { get; init; }
        public bool Enabled { get; init; } = true;
        public bool? Checked { get; init; }
        public Bounds Bounds { get; init; } = new(0, 0, 100, 24);
        public List<El> Children { get; } = [];
    }

    public El Build()
    {
        var window = new El("window", Role.Window, Title, "") { Bounds = new Bounds(100, 100, 480, 360) };
        var y = 140;
        El Add(El e)
        {
            var placed = e with { Bounds = new Bounds(120, y, 200, 24) };
            y += 32;
            window.Children.Add(placed);
            return placed;
        }
        Add(new El("editor", Role.Textbox, "Text editor", "editor") { Value = Text });
        Add(new El("save", Role.Button, "Save", "save"));
        Add(new El("cancel", Role.Button, "Cancel", "cancel") { Enabled = false });
        Add(new El("publish", Role.Button, "Publish", "publish") { Enabled = CanPublish });
        Add(new El("wrap", Role.Checkbox, "Word wrap", "wrap") { Checked = WordWrap });
        Add(new El("size", Role.Combobox, "Size", "size") { Value = Size });
        Add(new El("volume", Role.Slider, "Volume", "volume") { Value = Volume.ToString(CultureInfo.InvariantCulture) });
        Add(new El("status", Role.Text, Status, "status") { Value = Status });
        return window;
    }

    public El? Find(string key) => key == "window" ? Build() : Build().Children.FirstOrDefault(c => c.Key == key);
}
