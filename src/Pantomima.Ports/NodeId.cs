namespace Pantomima.Ports;

/// An adapter's handle on one native element (a UIA element, an AXUIElementRef). Opaque to the
/// engine: it only hands it back to the adapter that made it. Lifetime is the GC's: when the engine
/// drops the last reference (a newer snapshot replaced the refs), the adapter's subclass releases
/// the native object.
public abstract class NodeId
{
    /// For logs and error messages only.
    public abstract string Describe();

    public override string ToString() => Describe();
}
