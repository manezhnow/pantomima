using System.Diagnostics;
using Pantomima.Engine;
using Pantomima.Ports;
using Pantomima.Rpc;

namespace Pantomima.Driver;

/// The composition root (ADR 0006): picks the platform adapter for the OS, wires the engine to it and
/// serves JSON-RPC on stdio. No fake platform here (rule 1): tests drive the rings in process with
/// tests/Pantomima.Testkit.
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] != "rpc")
        {
            Console.Error.WriteLine("usage: pantomima-driver [rpc]");
            return 2;
        }

        IPlatform platform;
        IProcesses processes;
        try
        {
            (platform, processes) = CreatePlatform();
        }
        catch (PlatformException e)
        {
            Console.Error.WriteLine($"pantomima-driver: {e.Message}{(e.Hint is null ? "" : " (" + e.Hint + ")")}");
            return 3;
        }

        var options = EngineOptions.Default with
        {
            Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
        };
        var automation = new Automation(platform, processes, new SystemClock(), options);

        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        new JsonRpcServer(automation, stdin, stdout, Console.Error).Run();
        return 0;
    }

    /// The adapter choice: the only place that asks which OS this is (rule 5). The macOS (AX) adapter
    /// joins in its own pull request.
    private static (IPlatform, IProcesses) CreatePlatform()
    {
#if PANTOMIMA_WINDOWS
        if (OperatingSystem.IsWindows())
        {
            var processes = new Pantomima.Platform.Windows.WindowsProcesses();
            return (new Pantomima.Platform.Windows.WindowsPlatform(processes), processes);
        }
#endif
        throw new PlatformException(PlatformFailure.Unsupported,
            $"no platform adapter for {System.Runtime.InteropServices.RuntimeInformation.OSDescription} in this build",
            OperatingSystem.IsWindows() ? "build the driver for Windows (net10.0-windows, e.g. -r win-x64)" : null);
    }
}

/// The real clock: monotonic, and the only place the engine's sleeps become thread sleeps.
internal sealed class SystemClock : IClock
{
    public TimeSpan Now => Stopwatch.GetElapsedTime(0);

    public void Sleep(TimeSpan duration) => Thread.Sleep(duration);
}
