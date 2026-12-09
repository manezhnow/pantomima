using Pantomima.Ports;

namespace Pantomima.Engine;

/// The wire methods a platform supports: every method the engine implements on any platform, plus
/// those that need an optional capability the adapter offers (rule 7: declared means implemented).
public static class Capabilities
{
    public static IReadOnlyList<string> Always { get; } =
    [
        "hello", "app.launch", "app.attach", "app.close", "snapshot", "locator.count", "locator.click", "locator.fill",
        "locator.expect", "system.foreground", "driver.stats",
    ];

    /// `locator.click` with `via: pointer`, and the pointer fallback of `via: auto`.
    public const string PointerInput = "pointer";

    public static IReadOnlyList<string> Of(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var caps = new List<string>(Always);
        if (platform.Capture is not null) caps.Add("window.screenshot");
        if (platform.Pointer is not null) caps.Add(PointerInput);
        return caps;
    }
}
