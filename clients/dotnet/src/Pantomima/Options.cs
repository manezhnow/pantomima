namespace Pantomima;

/// <summary>Options for <see cref="LocatorScope.GetByRole"/>.</summary>
public sealed record GetByRoleOptions
{
    /// <summary>Accessible name to match. Default: a case-insensitive substring.</summary>
    public string? Name { get; init; }
    /// <summary>Match <see cref="Name"/> whole and case-sensitively.</summary>
    public bool Exact { get; init; }
}

/// <summary>Options for <see cref="LocatorScope.GetByText"/> and <see cref="Desktop.Window"/>.</summary>
public sealed record TextOptions
{
    /// <summary>Match the whole string, case-sensitively. Default: a case-insensitive substring.</summary>
    public bool Exact { get; init; }
}

/// <summary>Options for actions and reads that wait for their element.</summary>
public sealed record TimeoutOptions
{
    /// <summary>Milliseconds to wait. Default 5000; 0 for actions means one attempt.</summary>
    public int? Timeout { get; init; }
}

/// <summary>The states <see cref="Locator.WaitForAsync"/> can wait for.</summary>
public enum WaitForState
{
    /// <summary>The element exists, visible or not.</summary>
    Attached,
    /// <summary>No element matches.</summary>
    Detached,
    /// <summary>The element exists and is visible.</summary>
    Visible,
    /// <summary>No visible element matches.</summary>
    Hidden,
}

/// <summary>Options for <see cref="Locator.WaitForAsync"/>.</summary>
public sealed record WaitForOptions
{
    /// <summary>The state to wait for. Default <see cref="WaitForState.Visible"/>.</summary>
    public WaitForState State { get; init; } = WaitForState.Visible;
    /// <summary>Milliseconds to wait. Default 5000.</summary>
    public int? Timeout { get; init; }
}

/// <summary>Options for <see cref="Desktop.LaunchAsync"/>.</summary>
public sealed record LaunchOptions
{
    /// <summary>Command-line arguments.</summary>
    public IReadOnlyList<string> Args { get; init; } = [];
    /// <summary>Working directory.</summary>
    public string? Cwd { get; init; }
    /// <summary>Extra environment variables for the app.</summary>
    public IReadOnlyDictionary<string, string>? Env { get; init; }
    /// <summary>How long to wait for the first window, in ms. Default 30000.</summary>
    public int? Timeout { get; init; }
    /// <summary>Wait for a visible window before returning. Default true.</summary>
    public bool WaitForWindow { get; init; } = true;
    /// <summary>Keep the app running after the desktop is closed. Default false.</summary>
    public bool Detach { get; init; }
}

/// <summary>Options for <see cref="Desktop.SnapshotAsync"/>.</summary>
public sealed record SnapshotOptions
{
    /// <summary>Limit the snapshot to the subtree of this locator.</summary>
    public Locator? Scope { get; init; }
    /// <summary>Levels below the scope (or the windows) to include.</summary>
    public int? Depth { get; init; }
}

/// <summary>Options for <see cref="Locator.ScreenshotAsync"/> and <see cref="Locator.WindowScreenshotAsync"/>.</summary>
public sealed record ScreenshotOptions
{
    /// <summary>Also write the PNG to this file.</summary>
    public string? Path { get; init; }
    /// <summary>Milliseconds to wait for one visible match. Default 5000.</summary>
    public int? Timeout { get; init; }
}

/// <summary>Options for <see cref="Locator.CaptureAsync"/>.</summary>
public sealed record CaptureOptions
{
    /// <summary>Capture the whole top-level window or dialog the locator matches.</summary>
    public bool Window { get; init; }
    /// <summary>Milliseconds to wait for one visible match. Default 5000.</summary>
    public int? Timeout { get; init; }
}
