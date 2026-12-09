using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Pantomima.Client;

/// How to start the driver.
public sealed record DriverOptions
{
    /// The driver executable. Default: the `PANTOMIMA_DRIVER` environment variable, else
    /// `pantomima-driver` from PATH.
    public string? Path { get; init; }

    /// Arguments before the driver's own (for example the `.dll` when <see cref="Path"/> is `dotnet`).
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// How long <see cref="Desktop.DisposeAsync"/> lets the driver close its apps before it is killed.
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(10);

    internal string ResolvedPath =>
        Path ?? (Environment.GetEnvironmentVariable("PANTOMIMA_DRIVER") is { Length: > 0 } fromEnv ? fromEnv : "pantomima-driver");
}

/// A driver process with JSON-RPC on its stdin and stdout. Its stderr (the driver's log) is kept, the
/// last few kilobytes, to explain an unexpected exit.
internal sealed class DriverProcess : IAsyncDisposable
{
    private const int StderrTail = 4096;

    private readonly Process _process;
    private readonly TimeSpan _shutdownTimeout;
    private readonly StringBuilder _stderr = new();
    private readonly Task _stderrPump;

    private DriverProcess(Process process, TimeSpan shutdownTimeout)
    {
        _process = process;
        _shutdownTimeout = shutdownTimeout;
        _stderrPump = Task.Run(PumpStderrAsync);
    }

    public static DriverProcess Start(DriverOptions options)
    {
        var path = options.ResolvedPath;
        var psi = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in options.Arguments) psi.ArgumentList.Add(a);
        try
        {
            var process = Process.Start(psi) ?? throw new DriverConnectionException($"could not start the driver {path}");
            return new DriverProcess(process, options.ShutdownTimeout);
        }
        catch (Win32Exception e)
        {
            throw new DriverConnectionException(
                $"could not start the driver {path}: {e.Message} (set DriverOptions.Path or the PANTOMIMA_DRIVER environment variable)", e);
        }
    }

    public Stream FromDriver => _process.StandardOutput.BaseStream;

    public Stream ToDriver => _process.StandardInput.BaseStream;

    private async Task PumpStderrAsync()
    {
        var buffer = new char[1024];
        int n;
        while ((n = await _process.StandardError.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            lock (_stderr)
            {
                _stderr.Append(buffer, 0, n);
                if (_stderr.Length > StderrTail) _stderr.Remove(0, _stderr.Length - StderrTail);
            }
        }
    }

    /// Why the driver's output ended: its exit code and the end of its log.
    public async Task<string> DescribeEndAsync()
    {
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await _process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
            await _stderrPump.WaitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return "the driver is still running" + StderrText();
        }
        return $"the driver exited with code {_process.ExitCode}" + StderrText();
    }

    private string StderrText()
    {
        string text;
        lock (_stderr) text = _stderr.ToString().Trim();
        return text.Length == 0 ? "" : $"; driver stderr: {text}";
    }

    /// Waits for the driver to exit after its input was closed; kills it after the shutdown timeout.
    public async ValueTask DisposeAsync()
    {
        using (var timeout = new CancellationTokenSource(_shutdownTimeout))
        {
            try
            {
                await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        await _stderrPump.ConfigureAwait(false);
        _process.Dispose();
    }
}
