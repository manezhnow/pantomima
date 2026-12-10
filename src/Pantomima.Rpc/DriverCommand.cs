namespace Pantomima.Rpc;

/// What the driver serves on stdio.
public enum DriverMode
{
    /// JSON-RPC (the default).
    Rpc,

    /// MCP (Pantomima.Mcp); JSON-RPC only on the socket, if any.
    Mcp,
}

/// The driver's command line: `pantomima-driver [rpc|mcp] [--socket PATH]`. Parsed here, not in the
/// composition root (rule 5).
public sealed record DriverCommand(DriverMode Mode, string? Socket)
{
    public const string Usage = "usage: pantomima-driver [rpc|mcp] [--socket PATH]";

    /// The command, or null when the arguments are not one (print <see cref="Usage"/>, exit 2).
    public static DriverCommand? Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var mode = DriverMode.Rpc;
        string? socket = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "rpc" when i == 0:
                    break;
                case "mcp" when i == 0:
                    mode = DriverMode.Mcp;
                    break;
                case "--socket" when i + 1 < args.Count && socket is null && args[i + 1].Length > 0:
                    socket = args[++i];
                    break;
                default:
                    return null;
            }
        }
        return new DriverCommand(mode, socket);
    }
}
