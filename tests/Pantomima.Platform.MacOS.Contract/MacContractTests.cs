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

}
