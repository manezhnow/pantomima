using System.Globalization;
using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// Screen "form" of the scene (fixtures/scene/scene.json): the editor, Save/Cancel/Publish, Word
/// wrap, Size, Volume and the status line. Publish turns on 800 ms after launch, as in the real scene.
internal sealed class SceneForm(int pid, IClock clock, SceneOptions? options = null) : SceneScreen(pid, clock)
{
    public const string FormTitle = "Pantomima Scene: form";

    private readonly SceneOptions _options = options ?? SceneOptions.Parse([]);
    private readonly List<(TimeSpan At, Action Apply)> _pending = [];

    /// Effects land late (`--effect-delay-ms`) or never (`--noop-effects`), as rule 14 needs.
    private void Effect(Action apply)
    {
        if (_options.NoopEffects) return;
        if (_options.EffectDelayMs <= 0) apply();
        else _pending.Add((Clock.Now + TimeSpan.FromMilliseconds(_options.EffectDelayMs), apply));
    }

    private void Settle()
    {
        foreach (var p in _pending.Where(p => Clock.Now >= p.At).ToList())
        {
            p.Apply();
            _pending.Remove(p);
        }
    }

    public string Text { get; set; } = "";
    public string Status { get; set; } = "Ready";
    public bool WordWrap { get; set; }
    public string Size { get; set; } = "Small";
    public int Volume { get; set; } = 20;
    public bool CanPublish => Age >= TimeSpan.FromMilliseconds(800);

    /// Control+A in the editor: the next typed text or Backspace replaces all of it, as in a WPF TextBox.
    private bool _allSelected;

    public override Delivered Focus(NodeId node, SceneEl el)
    {
        if (Focused != el.Key) _allSelected = false;
        return base.Focus(node, el);
    }

    public override void Press(Chord chord)
    {
        if (Focused != "editor") return;
        switch (chord)
        {
            case { Modifiers: KeyModifiers.Control, Key: Key.A }:
                _allSelected = Text.Length > 0;
                break;
            case { Modifiers: KeyModifiers.None, Key: Key.Backspace }:
                Text = _allSelected || Text.Length == 0 ? "" : Text[..^1];
                _allSelected = false;
                break;
            case { Key: Key.ArrowLeft or Key.ArrowRight or Key.Home or Key.End }:
                _allSelected = false;
                break;
        }
    }

    public override void Type(string text)
    {
        if (Focused != "editor") return;
        Text = _allSelected ? text : Text + text;
        _allSelected = false;
    }

    public override string Title => FormTitle;

    public override SceneEl Build()
    {
        Settle();
        var window = new SceneEl("window", Role.Window, Title, "") { Bounds = new Bounds(100, 100, 480, 360) };
        var y = 140;
        void Add(SceneEl e)
        {
            window.Children.Add(e with { Bounds = new Bounds(120, y, 200, 24) });
            y += 32;
        }
        Add(new SceneEl("editor", Role.Textbox, "Text editor", "editor") { Value = Text });
        Add(new SceneEl("save", Role.Button, "Save", "save"));
        Add(new SceneEl("cancel", Role.Button, "Cancel", "cancel") { Enabled = false });
        Add(new SceneEl("publish", Role.Button, "Publish", "publish") { Enabled = CanPublish });
        Add(new SceneEl("wrap", Role.Checkbox, "Word wrap", "wrap") { Checked = WordWrap });
        Add(new SceneEl("size", Role.Combobox, "Size", "size") { Value = Size });
        Add(new SceneEl("volume", Role.Slider, "Volume", "volume") { Value = Volume.ToString(CultureInfo.InvariantCulture) });
        Add(new SceneEl("status", Role.Text, Status, "status") { Value = Status });
        return window;
    }

    public override Delivered Activate(NodeId node, SceneEl el)
    {
        if (!el.Enabled) throw new PlatformException(PlatformFailure.NotActionable, $"{el.Name} is disabled");
        switch (el.Role)
        {
            case Role.Button:
                if (el.Key == "save") Effect(() => Status = "Saved: " + Text);
                if (el.Key == "publish") Effect(() => Status = "Published");
                return Delivered.Unprovable(Route.Invoke);
            case Role.Checkbox:
                var wrap = !WordWrap;
                Effect(() =>
                {
                    WordWrap = wrap;
                    Status = wrap ? "Word wrap: on" : "Word wrap: off";
                });
                return Delivered.Proven(Route.Toggle, new Proof(node, ProofField.Checked, wrap ? "true" : "false"));
            default:
                return base.Activate(node, el);
        }
    }

    public override Delivered SetValue(NodeId node, SceneEl el, string value)
    {
        if (el.Role != Role.Textbox) return base.SetValue(node, el, value);
        Effect(() => Text = value);
        return Delivered.Proven(Route.Value, new Proof(node, ProofField.Value, value));
    }
}
