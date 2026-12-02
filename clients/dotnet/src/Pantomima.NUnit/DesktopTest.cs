using NUnit.Framework;

namespace Pantomima.NUnit;

/// <summary>
/// A base class with one driver per test fixture. Options come from the environment
/// (<see cref="DriverOptions.FromEnvironment"/>) unless <see cref="CreateDriverOptions"/> is overridden.
/// </summary>
public abstract class DesktopTest
{
    private Desktop? _desktop;

    /// <summary>The connected desktop.</summary>
    public Desktop Desktop => _desktop ?? throw new InvalidOperationException("the desktop is not connected yet");

    /// <summary>The driver options.</summary>
    protected virtual DriverOptions CreateDriverOptions() => DriverOptions.FromEnvironment();

    /// <summary>Retrying assertions on a locator.</summary>
    protected static LocatorAssertions Expect(Locator locator) => Assertions.Expect(locator);

    /// <summary>Connects the desktop.</summary>
    [OneTimeSetUp]
    public async Task PantomimaDesktopSetUp() => _desktop = await Desktop.ConnectAsync(CreateDriverOptions()).ConfigureAwait(false);

    /// <summary>Stops the driver, and with it every app it launched.</summary>
    [OneTimeTearDown]
    public async Task PantomimaDesktopTearDown()
    {
        if (_desktop is not null) await _desktop.DisposeAsync().ConfigureAwait(false);
        _desktop = null;
    }
}

/// <summary>
/// A base class that launches a fresh app before each test and stops it after. Set <see cref="AppPath"/>.
/// </summary>
public abstract class AppTest : DesktopTest
{
    private App? _app;

    /// <summary>The executable to start. Relative paths resolve against the test output folder.</summary>
    protected abstract string AppPath { get; }

    /// <summary>Arguments, environment and timeouts for the launch.</summary>
    protected virtual LaunchOptions LaunchOptions => new();

    /// <summary>The app launched for the current test.</summary>
    public App App => _app ?? throw new InvalidOperationException("the app is not launched yet");

    /// <summary>Launches the app.</summary>
    [SetUp]
    public async Task PantomimaAppSetUp()
    {
        var path = Path.IsPathRooted(AppPath) ? AppPath : Path.GetFullPath(AppPath, AppContext.BaseDirectory);
        _app = await Desktop.LaunchAsync(path, LaunchOptions).ConfigureAwait(false);
    }

    /// <summary>Stops the app.</summary>
    [TearDown]
    public async Task PantomimaAppTearDown()
    {
        if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
        _app = null;
    }
}
