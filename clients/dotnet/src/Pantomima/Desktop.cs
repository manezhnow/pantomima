namespace Pantomima;

/// <summary>The whole desktop of one machine, reached through one driver.</summary>
/// <example>
/// <code>
/// await using var desktop = await Desktop.ConnectAsync();
/// await using var app = await desktop.LaunchAsync(@"C:\MyApp\MyApp.exe");
/// await app.GetByTestId("editor").FillAsync("hello");
/// await app.GetByRole(Role.Button, new() { Name = "Save" }).ClickAsync();
/// await Assertions.Expect(app.GetByTestId("status")).ToHaveTextAsync("Saved: hello");
/// </code>
/// </example>
public sealed class Desktop : LocatorScope, IAsyncDisposable
{
    private Desktop(Connection connection, Hello hello) : base(connection) => Hello = hello;

    /// <summary>What the driver said when it started.</summary>
    public Hello Hello { get; }

    /// <summary>Start a driver and connect to this machine's desktop.</summary>
    public static async Task<Desktop> ConnectAsync(DriverOptions? options = null)
    {
        var connection = Connection.Start(options);
        try
        {
            var hello = await connection.SendAsync<Hello>("hello").ConfigureAwait(false);
            if (hello.ProtocolVersion != Protocol.Version)
            {
                throw new PantomimaException(
                    $"pantomima-driver {hello.DriverVersion} speaks protocol {hello.ProtocolVersion}, this client speaks {Protocol.Version}",
                    hint: "use a driver and a client from the same release");
            }
            return new Desktop(connection, hello);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private protected override Locator Child(string selector) => new(Connection, selector);

    /// <summary>Top-level windows and dialogs, as the platform reports them.</summary>
    public Task<IReadOnlyList<ElementInfo>> WindowsAsync() => Connection.SendAsync<IReadOnlyList<ElementInfo>>("windows.list");

    /// <summary>
    /// A top-level window or dialog whose title contains <paramref name="title"/> (or equals it,
    /// with <c>Exact</c>). Only top-level elements are checked, so this is fast on busy desktops.
    /// </summary>
    public Locator Window(string title, TextOptions? options = null) =>
        Child($"window{Selectors.Op(options?.Exact == true)}{Selectors.Quote(title)}");

    /// <summary>
    /// Start an app and wait for its first window. The app belongs to this desktop and stops
    /// with it, unless launched with <see cref="LaunchOptions.Detach"/>.
    /// </summary>
    public async Task<App> LaunchAsync(string path, LaunchOptions? options = null)
    {
        options ??= new LaunchOptions();
        var launched = await Connection.SendAsync<Launched>("app.launch", new
        {
            path,
            args = options.Args,
            cwd = options.Cwd,
            env = options.Env,
            timeoutMs = options.Timeout,
            waitForWindow = options.WaitForWindow,
            detach = options.Detach,
        }).ConfigureAwait(false);
        return new App(Connection, launched.Pid, launched.Window, owned: !options.Detach);
    }

    /// <summary>An app that is already running, by process id (see <see cref="ElementInfo.Pid"/>).</summary>
    public App App(int pid) => new(Connection, pid, null, owned: false);

    /// <summary>A YAML outline of the visible tree. Its refs work with <see cref="LocatorScope.GetByRef"/> until the next snapshot.</summary>
    public Task<Snapshot> SnapshotAsync(SnapshotOptions? options = null) =>
        Connection.SendAsync<Snapshot>("snapshot", new { scope = options?.Scope?.Selector, depth = options?.Depth });

    /// <summary>Stop the driver, and with it every app it launched.</summary>
    public ValueTask DisposeAsync() => Connection.DisposeAsync();
}
