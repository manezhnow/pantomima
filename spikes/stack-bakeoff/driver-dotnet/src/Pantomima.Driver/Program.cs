using System.Diagnostics;
using Pantomima.Engine;
using Pantomima.Mcp;
using Pantomima.Platform.Fake;
using Pantomima.Platform.MacOS;
using Pantomima.Ports;
using Pantomima.Rpc;
#if PANTOMIMA_WINDOWS
using Pantomima.Platform.Windows;
#endif

namespace Pantomima.Driver;

/// The composition root: picks the platform adapter for the OS, wires the engine to it and serves
/// JSON-RPC (`rpc`, the default) or MCP (`mcp`) on stdio.
public static class Program
{
    /// Hidden: `PANTOMIMA_SPIKE_PLATFORM=fake` selects the in-memory platform that simulates the
    /// WPF fixture (Linux smoke tests). Without it the real adapter of the OS is used.
    private const string PlatformVariable = "PANTOMIMA_SPIKE_PLATFORM";

    public static int Main(string[] args)
    {
        var mode = args.Length > 0 ? args[0] : "rpc";
        if (mode is not ("rpc" or "mcp"))
        {
            Console.Error.WriteLine("usage: pantomima-spike [rpc|mcp]");
            return 2;
        }

        IPlatform platform;
        try
        {
            platform = CreatePlatform();
        }
        catch (PlatformException e)
        {
            Console.Error.WriteLine($"pantomima-spike: {e.Message}{(e.Hint is null ? "" : " (" + e.Hint + ")")}");
            return 3;
        }

        var options = EngineOptions.Default with
        {
            Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            Name = platform is FakePlatform ? "pantomima-spike (fake platform)" : "pantomima-spike",
        };
        var automation = new Automation(platform, new SystemClock(), options);

        if (mode == "mcp")
        {
            McpStdioServer.RunAsync(automation, options.Version).GetAwaiter().GetResult();
            return 0;
        }

        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        new JsonRpcServer(automation, stdin, stdout, Console.Error).Run();
        return 0;
    }

    private static IPlatform CreatePlatform()
    {
        if (Environment.GetEnvironmentVariable(PlatformVariable) == "fake") return new FakePlatform();
#if PANTOMIMA_WINDOWS
        if (OperatingSystem.IsWindows()) return new WindowsPlatform();
#endif
        if (OperatingSystem.IsMacOS()) return new MacPlatform();
        throw new PlatformException(PlatformFailure.Unsupported,
            $"no platform adapter for {System.Runtime.InteropServices.RuntimeInformation.OSDescription} in this build",
            OperatingSystem.IsWindows() ? "publish with -r win-x64 or -r win-arm64" : null);
    }
}

/// The real clock: monotonic, and the only place the engine's sleeps become thread sleeps.
internal sealed class SystemClock : IClock
{
    public TimeSpan Now => Stopwatch.GetElapsedTime(0);

    public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
}
