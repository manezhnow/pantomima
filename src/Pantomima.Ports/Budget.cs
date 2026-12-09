namespace Pantomima.Ports;

/// What is left of the caller's deadline when the engine calls the port (ADR 0006, rule 21). Adapters
/// set their IPC timeouts from it (UIA connection and transaction timeouts, AX messaging timeout) and
/// never wait longer.
public readonly record struct Budget(TimeSpan Remaining)
{
    public static Budget Of(TimeSpan remaining) => new(remaining);

    public static Budget FromMilliseconds(double ms) => new(TimeSpan.FromMilliseconds(ms));
}

/// A generation of reads. The engine starts one per call and tells the adapter, with
/// <see cref="IPlatform.Release"/>, which older generations nobody holds any more, so the adapter
/// can drop its caches and native handles (COM RCWs, AXUIElementRefs).
public readonly record struct Epoch(long Value) : IComparable<Epoch>
{
    public static Epoch First => new(1);

    public Epoch Next() => new(Value + 1);

    public int CompareTo(Epoch other) => Value.CompareTo(other.Value);

    public static bool operator <(Epoch a, Epoch b) => a.Value < b.Value;
    public static bool operator >(Epoch a, Epoch b) => a.Value > b.Value;
    public static bool operator <=(Epoch a, Epoch b) => a.Value <= b.Value;
    public static bool operator >=(Epoch a, Epoch b) => a.Value >= b.Value;
}

/// What differs between platforms in how input and coordinates are expressed.
public sealed record Conventions(string Name, ModifierKey PrimaryModifier, CoordinateUnits Units);

/// The modifier of shortcuts like copy and select-all: Control on Windows, Command on macOS.
public enum ModifierKey
{
    Control,
    Command,
}

/// What a bounds or pointer coordinate counts: physical pixels (Windows, per-monitor DPI aware) or
/// points (macOS).
public enum CoordinateUnits
{
    PhysicalPixels,
    Points,
}
