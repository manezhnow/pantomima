using Pantomima.Model;
using Pantomima.Ports;

namespace Pantomima.Testkit;

/// Screen "effects" of the scene (fixtures/scene/scene.json): list items whose semantic Select
/// answers success and selects nothing (fact win.uia.invoke-silent-noop); a left click selects.
internal sealed class SceneEffects(int pid, IClock clock) : SceneScreen(pid, clock)
{
    private static readonly string[] Names = ["Alpha", "Beta"];

    public string? Picked { get; private set; }

    public string Status { get; private set; } = "Ready";

    public override string Title => "Pantomima Scene: effects";

    public override SceneEl Build()
    {
        var window = new SceneEl("window", Role.Window, Title, null) { Bounds = new Bounds(100, 100, 320, 240) };
        var picker = new SceneEl("picker", Role.List, "Picker", "picker") { Bounds = new Bounds(116, 116, 200, 60) };
        for (var i = 0; i < Names.Length; i++)
        {
            var name = Names[i];
            picker.Children.Add(new SceneEl("pick-" + name.ToLowerInvariant(), Role.Listitem, name, "pick-" + name.ToLowerInvariant())
            {
                Bounds = new Bounds(116, 118 + i * 28, 200, 24),
                Selected = Picked == name,
            });
        }
        window.Children.Add(picker);
        window.Children.Add(new SceneEl("status", Role.Text, Status, "status") { Bounds = new Bounds(116, 184, 200, 20), Value = Status });
        return window;
    }

    /// Success without effect: the route answers, the proof will not hold.
    public override Delivered Activate(NodeId node, SceneEl el) =>
        el.Role == Role.Listitem
            ? Delivered.Proven(Route.Select, new Proof(node, ProofField.Selected, "true"))
            : base.Activate(node, el);

    public override void PointerClick(int x, int y, NodeId at)
    {
        if (At(x, y) is not { Role: Role.Listitem, Name: { } name }) return;
        Picked = name;
        Status = "Picked: " + name;
    }
}
