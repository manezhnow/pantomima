using Xunit;

namespace Pantomima.Xunit;

/// <summary>
/// A driver for one test class. Use it with <c>IClassFixture&lt;DesktopFixture&gt;</c>, or derive
/// from it to change the options. By default the options come from the environment
/// (<see cref="DriverOptions.FromEnvironment"/>).
/// </summary>
public class DesktopFixture : IAsyncLifetime
{
    private Desktop? _desktop;

    /// <summary>The connected desktop.</summary>
    public Desktop Desktop => _desktop ?? throw new InvalidOperationException("the fixture is not initialized yet");

    /// <summary>The driver options. Override to use the mock backend, a fixture or a driver path.</summary>
    protected virtual DriverOptions CreateDriverOptions() => DriverOptions.FromEnvironment();

    /// <inheritdoc/>
    public virtual async ValueTask InitializeAsync() => _desktop = await Desktop.ConnectAsync(CreateDriverOptions()).ConfigureAwait(false);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Stops the driver, and with it every app it launched. Override to clean up more first.</summary>
    protected virtual async ValueTask DisposeAsyncCore()
    {
        if (_desktop is not null) await _desktop.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// A driver and one launched app for a test class. Derive from it and set <see cref="AppPath"/>:
/// <code>
/// public sealed class MyAppFixture : AppFixture
/// {
///     protected override string AppPath => @"..\..\..\..\MyApp\bin\Debug\net10.0-windows\MyApp.exe";
/// }
/// public sealed class SaveTests(MyAppFixture fx) : IClassFixture&lt;MyAppFixture&gt; { ... }
/// </code>
/// The app stops when the class's tests are done.
/// </summary>
public abstract class AppFixture : DesktopFixture
{
    private App? _app;

    /// <summary>The executable to start. Relative paths resolve against the test output folder.</summary>
    protected abstract string AppPath { get; }

    /// <summary>Arguments, environment and timeouts for the launch.</summary>
    protected virtual LaunchOptions LaunchOptions => new();

    /// <summary>The launched app.</summary>
    public App App => _app ?? throw new InvalidOperationException("the fixture is not initialized yet");

    /// <inheritdoc/>
    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync().ConfigureAwait(false);
        var path = Path.IsPathRooted(AppPath) ? AppPath : Path.GetFullPath(AppPath, AppContext.BaseDirectory);
        _app = await Desktop.LaunchAsync(path, LaunchOptions).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async ValueTask DisposeAsyncCore()
    {
        if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsyncCore().ConfigureAwait(false);
    }
}
