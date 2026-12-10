using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client;

/// A connection to one Pantomima driver: the entry point of the client.
/// <code>
/// await using var desktop = await Desktop.LaunchAsync();
/// var app = await desktop.LaunchAppAsync(@"C:\Apps\Scene.exe");
/// await app.GetByTestId("save").ClickAsync();
/// await app.GetByTestId("status").ExpectTextAsync("Saved");
/// </code>
public sealed class Desktop : IAsyncDisposable
{
    private readonly Connection _connection;
    private readonly DriverProcess? _process;

    private Desktop(Connection connection, DriverProcess? process, HelloResult hello)
    {
        _connection = connection;
        _process = process;
        Driver = hello;
    }

    /// What the driver reported in `hello`: name, version, platform and capabilities.
    public HelloResult Driver { get; }

    /// Starts the driver and talks to it over its stdin and stdout.
    public static async Task<Desktop> LaunchAsync(DriverOptions? options = null, CancellationToken ct = default)
    {
        var process = DriverProcess.Start(options ?? new DriverOptions());
        var connection = new Connection(process.FromDriver, process.ToDriver, process.DescribeEndAsync);
        try
        {
            var hello = (HelloResult)await connection.CallAsync(Wire.Hello, new NoParams(), ct).ConfigureAwait(false);
            return new Desktop(connection, process, hello);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            await process.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// Talks to a driver over streams the caller opened (a socket, a pipe). Disposing the desktop
    /// closes <paramref name="toDriver"/>.
    public static async Task<Desktop> ConnectAsync(Stream fromDriver, Stream toDriver, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fromDriver);
        ArgumentNullException.ThrowIfNull(toDriver);
        var connection = new Connection(fromDriver, toDriver);
        try
        {
            var hello = (HelloResult)await connection.CallAsync(Wire.Hello, new NoParams(), ct).ConfigureAwait(false);
            return new Desktop(connection, null, hello);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// Starts an app (an executable on Windows, a `.app` bundle on macOS) and waits for its window.
    public async Task<App> LaunchAppAsync(string path, IReadOnlyList<string>? args = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var r = await CallAsync<LaunchResult>(Wire.Launch, new LaunchParams(path, args, Ms(timeout)), ct).ConfigureAwait(false);
        return new App(this, r.AppId, r.Pid);
    }

    /// Starts a packaged app (Windows MSIX or Store) by its AUMID and waits for its window. Fails with
    /// <c>not_owned</c> when the app is already open: the driver never takes the user's copy.
    public async Task<App> ActivateAppAsync(string aumid, IReadOnlyList<string>? args = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(aumid);
        var r = await CallAsync<LaunchResult>(Wire.Activate, new ActivateParams(aumid, args, Ms(timeout)), ct).ConfigureAwait(false);
        return new App(this, r.AppId, r.Pid);
    }

    /// Drives a running process without owning it: the driver never closes it.
    public async Task<App> AttachAsync(int pid, CancellationToken ct = default)
    {
        var r = await CallAsync<AttachResult>(Wire.Attach, new AttachParams(pid), ct).ConfigureAwait(false);
        return new App(this, r.AppId, pid);
    }

    /// The foreground window and the cursor position.
    public Task<ForegroundResult> ForegroundAsync(CancellationToken ct = default) =>
        CallAsync<ForegroundResult>(Wire.Foreground, new NoParams(), ct);

    /// The driver's own memory and handle counts.
    public Task<StatsResult> StatsAsync(CancellationToken ct = default) =>
        CallAsync<StatsResult>(Wire.Stats, new NoParams(), ct);

    /// Sees every later call: Pantomima.Client.NUnit turns them into Allure steps. Null follows nothing.
    public ICallObserver? Observer { get; set; }

    internal async Task<T> CallAsync<T>(MethodSpec method, object @params, CancellationToken ct, Selector? target = null)
    {
        var scope = Observer?.Started(method, @params, target);
        if (scope is null) return (T)await _connection.CallAsync(method, @params, ct).ConfigureAwait(false);
        object result;
        try
        {
            result = await _connection.CallAsync(method, @params, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            scope.Failed(e);
            throw;
        }
        scope.Succeeded(result);
        return (T)result;
    }

    /// Milliseconds on the wire; null leaves the driver's default.
    internal static int? Ms(TimeSpan? timeout) => timeout is { } t
        ? t >= TimeSpan.Zero ? checked((int)Math.Ceiling(t.TotalMilliseconds)) : throw new ArgumentOutOfRangeException(nameof(timeout), "a timeout is not negative")
        : null;

    private int _disposed;

    /// Closes the connection; the driver then closes every app it launched and exits. A second call does nothing.
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _connection.DisposeAsync().ConfigureAwait(false);
        if (_process is not null) await _process.DisposeAsync().ConfigureAwait(false);
    }
}
