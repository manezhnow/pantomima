namespace Pantomima;

/// <summary>
/// One running app. Locators from an app search only its own windows and dialogs, so two
/// apps with the same button names never clash.
/// </summary>
public sealed class App : LocatorScope, IAsyncDisposable
{
    private readonly bool _owned;
    private int _closed;

    internal App(Connection connection, int pid, ElementInfo? launchWindow, bool owned) : base(connection)
    {
        Pid = pid;
        LaunchWindow = launchWindow;
        _owned = owned;
    }

    /// <summary>The process id.</summary>
    public int Pid { get; }

    /// <summary>The first window, as it was when the app was launched.</summary>
    public ElementInfo? LaunchWindow { get; }

    private protected override Locator Child(string selector) => new(Connection, $"app={Pid} >> {selector}");

    /// <summary>The app's top-level window or dialog; strict, so it fails if the app has several.</summary>
    public Locator Window() => new(Connection, $"app={Pid}");

    /// <summary>A PNG of the app's top-level window or dialog; strict, like <see cref="Window"/>.</summary>
    public Task<byte[]> ScreenshotAsync(ScreenshotOptions? options = null) => Window().WindowScreenshotAsync(options);

    /// <summary>The app's top-level windows and dialogs, right now.</summary>
    public async Task<IReadOnlyList<ElementInfo>> WindowsAsync()
    {
        var all = await Connection.SendAsync<IReadOnlyList<ElementInfo>>("windows.list").ConfigureAwait(false);
        return all.Where(w => w.Pid == Pid).ToList();
    }

    /// <summary>Stop the app. Only apps this desktop launched (and did not detach) can be closed.</summary>
    public Task<Closed> CloseAsync()
    {
        Interlocked.Exchange(ref _closed, 1);
        return Connection.SendAsync<Closed>("app.close", new { pid = Pid });
    }

    /// <summary>Stop the app if this desktop launched it and it is still running.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_owned || Interlocked.Exchange(ref _closed, 1) == 1) return;
        try
        {
            await Connection.SendAsync<Closed>("app.close", new { pid = Pid }).ConfigureAwait(false);
        }
        catch (PantomimaException)
        {
            // Already exited, or the driver is gone, which stops its apps too.
        }
    }
}
