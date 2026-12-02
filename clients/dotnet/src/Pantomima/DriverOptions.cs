namespace Pantomima;

/// <summary>Which accessibility backend the driver uses.</summary>
public enum Backend
{
    /// <summary>The backend for the current OS.</summary>
    Auto,
    /// <summary>A JSON fixture; needs <see cref="DriverOptions.Fixture"/>. Runs anywhere.</summary>
    Mock,
    /// <summary>UI Automation on Windows.</summary>
    WindowsUia,
    /// <summary>The Accessibility API on macOS.</summary>
    MacosAx,
    /// <summary>AT-SPI on Linux.</summary>
    LinuxAtspi,
}

/// <summary>How to start <c>pantomima-driver</c>.</summary>
public sealed record DriverOptions
{
    /// <summary>The backend. Default <see cref="Backend.Auto"/>.</summary>
    public Backend Backend { get; init; } = Backend.Auto;

    /// <summary>Path to a mock fixture (JSON), for <see cref="Backend.Mock"/>.</summary>
    public string? Fixture { get; init; }

    /// <summary>
    /// Path to the driver binary. When unset: <c>PANTOMIMA_DRIVER</c>, then a binary next to
    /// the app (<c>runtimes/&lt;rid&gt;/native</c> or the output folder), then a local
    /// <c>target/debug</c> or <c>target/release</c> build above it, then <c>PATH</c>.
    /// </summary>
    public string? DriverPath { get; init; }

    /// <summary>
    /// Options from <c>PANTOMIMA_BACKEND</c> (auto, mock, windows-uia, macos-ax, linux-atspi),
    /// <c>PANTOMIMA_FIXTURE</c> and <c>PANTOMIMA_DRIVER</c>, so CI can switch them without code.
    /// </summary>
    public static DriverOptions FromEnvironment()
    {
        var backend = Environment.GetEnvironmentVariable("PANTOMIMA_BACKEND");
        return new DriverOptions
        {
            Backend = string.IsNullOrEmpty(backend) ? Backend.Auto : ParseBackend(backend),
            Fixture = NullIfEmpty(Environment.GetEnvironmentVariable("PANTOMIMA_FIXTURE")),
            DriverPath = NullIfEmpty(Environment.GetEnvironmentVariable("PANTOMIMA_DRIVER")),
        };
    }

    internal static string BackendName(Backend backend) => backend switch
    {
        Backend.Auto => "auto",
        Backend.Mock => "mock",
        Backend.WindowsUia => "windows-uia",
        Backend.MacosAx => "macos-ax",
        Backend.LinuxAtspi => "linux-atspi",
        _ => throw new ArgumentOutOfRangeException(nameof(backend)),
    };

    internal static Backend ParseBackend(string name)
    {
        foreach (var b in Enum.GetValues<Backend>())
        {
            if (string.Equals(BackendName(b), name.Trim(), StringComparison.OrdinalIgnoreCase)) return b;
        }
        throw new ArgumentException($"unknown backend \"{name}\"; use auto, mock, windows-uia, macos-ax or linux-atspi", nameof(name));
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
