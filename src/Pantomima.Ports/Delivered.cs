using Pantomima.Model;

namespace Pantomima.Ports;

/// An action the adapter delivered through a semantic route, with what should now hold if it
/// worked. The adapter never waits for the effect: the engine re-reads until the proof holds.
public sealed record Delivered(Route Route, IReadOnlyList<Proof> Proofs)
{
    /// A route whose effect no re-read can prove (an Invoke): the effect stays unverified.
    public static Delivered Unprovable(Route route) => new(route, []);

    public static Delivered Proven(Route route, Proof proof) => new(route, [proof]);
}

/// "After the action, field `Field` of `Target` reads `Expected`". Checked by
/// `Pantomima.Engine.Decisions.ProofHolds` over a fresh read.
public sealed record Proof(NodeId Target, ProofField Field, string Expected);

public enum ProofField
{
    Checked,
    Value,
    Selected,
    Expanded,
    Focused,
}

/// A PNG of a window.
public sealed record Png(byte[] Bytes, int Width, int Height);

/// The foreground window and the cursor (`system.foreground`).
public sealed record ForegroundInfo(int Pid, string Title, int CursorX, int CursorY);

/// The driver process's own resources.
public sealed record SelfStats(long RssBytes, int? HandleCount);
