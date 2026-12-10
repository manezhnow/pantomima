using System.Runtime.InteropServices;
using Pantomima.Engine;

namespace Pantomima.Rpc;

/// Serves JSON-RPC on the process's stdin and stdout and owns the process's end (rules 18 and 19):
///
/// - stdin closes: the launched apps are closed, exit code 0;
/// - SIGINT, SIGTERM, SIGHUP (Windows: Ctrl+C, shutdown, console close): the launched apps are
///   closed, exit code 128 + the signal number;
/// - a crash (an I/O error reading stdin, a bug outside a handler): the launched apps are closed,
///   exit code 1. Bad input is never a crash: it gets a JSON-RPC error (JsonRpcServer). A client that
///   stops reading is not a crash either: .NET's console stream drops writes to a broken pipe, and
///   the driver ends when stdin closes.
///
/// Used by the release driver and by the test host, so tests of this behaviour test the driver's.
public static class StdioHost
{
    /// How long a signal waits for the request in flight before it closes the apps anyway: past the
    /// default call timeout plus the slack of the last OS call.
    public static readonly TimeSpan RequestGrace = TimeSpan.FromSeconds(10);

    public static int Run(IAutomation automation, string name) => Run(automation, name, socket: null, serveStdio: null);

    /// The driver process: stdio serves `serveStdio` (JSON-RPC when null; MCP passes its server), and
    /// `socket`, when given, serves JSON-RPC to any number of clients next to it, on the same engine.
    /// The process lives as long as stdin: the socket's clients do not keep it alive.
    public static int Run(IAutomation automation, string name, string? socket, Action<EngineHost, Stream, Stream>? serveStdio)
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        return Run(automation, name, stdin, stdout, Console.Error, socket, serveStdio);
    }

    /// The same on given streams; returns the process's exit code.
    public static int Run(IAutomation automation, string name, Stream input, Stream output, TextWriter log,
        string? socket = null, Action<EngineHost, Stream, Stream>? serveStdio = null)
    {
        ArgumentNullException.ThrowIfNull(automation);
        ArgumentNullException.ThrowIfNull(log);
        using var host = new EngineHost(automation, log);
        SocketServer? server = null;

        var registrations = new List<PosixSignalRegistration>();
        foreach (var signal in new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP })
        {
            registrations.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true; // we exit ourselves, after closing the apps
                Volatile.Read(ref server)?.Dispose();
                _ = host.Shutdown(RequestGrace, SignalName(context.Signal), cancelRunning: true);
                log.Flush();
                Environment.Exit(ExitCode(context.Signal));
            }));
        }

        var reason = "input closed";
        try
        {
            if (socket is not null) Volatile.Write(ref server, SocketServer.Start(host, socket));
            if (serveStdio is null) new JsonRpcServer(host, input, output).Serve(input, output, cancelOnEnd: false);
            else serveStdio(host, input, output);
            return 0;
        }
#pragma warning disable CA1031 // the process ends here: report and exit non-zero, never 0
        catch (Exception e)
#pragma warning restore CA1031
        {
            reason = "crash";
            log.WriteLine($"{name}: fatal: {e.GetType().Name}: {e.Message}");
            return 1;
        }
        finally
        {
            server?.Dispose();
            host.Shutdown(Timeout.InfiniteTimeSpan, reason);
            foreach (var r in registrations) r.Dispose();
        }
    }

    /// 128 + the POSIX signal number, the shells' convention.
    public static int ExitCode(PosixSignal signal) => signal switch
    {
        PosixSignal.SIGHUP => 129,
        PosixSignal.SIGINT => 130,
        PosixSignal.SIGQUIT => 131,
        PosixSignal.SIGTERM => 143,
        _ => 1,
    };

    private static string SignalName(PosixSignal signal) => signal switch
    {
        PosixSignal.SIGHUP => "SIGHUP",
        PosixSignal.SIGINT => "SIGINT",
        PosixSignal.SIGQUIT => "SIGQUIT",
        PosixSignal.SIGTERM => "SIGTERM",
        _ => signal.ToString(),
    };
}
