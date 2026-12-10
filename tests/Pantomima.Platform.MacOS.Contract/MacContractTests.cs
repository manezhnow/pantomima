using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// The platform contract on the AppKit scene through the published driver over stdio: the release
/// shape (NativeAOT osx-arm64 in CI, fact mac.dotnet.native-aot). Includes rule 22 (no focus steal) and
/// rule 21 (a hung app: AXError -25204 is Busy, not Gone).
[TestFixture]
[Category("e2e")]
[NonParallelizable]
[Fact("mac.ax.cannot-complete-busy")]
[Fact("mac.ax.messaging-timeout")]
[Fact("mac.dotnet.native-aot")]
public sealed class MacContractTests : PlatformContract
{
    /// Ignored before any test starts off macOS, so the base class's per-test teardown never runs there.
    [OneTimeSetUp]
    public void RequireMacOS() => _ = E2E.Driver + E2E.Scene;

    protected override DriverSession Open() => E2E.Session();

    protected override string LaunchParams(string screen) => E2E.LaunchParams(screen);

    protected override string ExpectedPlatform => "macos";

    /// AX has no list item role: which AX element the scene's `listitem` becomes needs a decision on the
    /// role vocabulary (ADR 0008) before the AppKit scene can have this screen.
    protected override IReadOnlyDictionary<string, string> MissingScreens { get; } = new Dictionary<string, string>
    {
        ["effects"] = "AX has no list item role; the AppKit scene needs a decision on what `listitem` is in AX (ADR 0008)",
    };

    /// Fact mac.ax.no-row-virtualization (pending): a view-based NSTableView has no cells, and so no
    /// names, for rows off screen; finding one by name needs an IItemLookup on macOS.
    protected override string? NoItemLookup => "no IItemLookup on macOS yet (fact mac.ax.no-row-virtualization, pending.md)";
}
