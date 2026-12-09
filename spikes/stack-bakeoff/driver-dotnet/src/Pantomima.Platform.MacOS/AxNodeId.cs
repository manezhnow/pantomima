using Pantomima.Ports;
using Pantomima.Platform.MacOS.Native;

namespace Pantomima.Platform.MacOS;

/// A retained AXUIElementRef. Released (CFRelease) when the engine drops the last reference to it
/// and the GC finalizes the handle.
internal sealed class AxNodeId(int pid, CFRef element, string role) : NodeId
{
    public int Pid { get; } = pid;
    public CFRef Element { get; } = element;
    public string AxRole { get; } = role;

    public override string Describe() => $"{AxRole}@{Pid}";
}
