using System.Text.Json;
using Pantomima.Testkit;

namespace Pantomima.Platform.Windows.Contract;

/// The platform contract on the WPF scene's form screen, through the published driver over stdio:
/// the release shape (NativeAOT win-x64 in CI). Includes rule 22 (no focus steal).
[TestFixture]
[Category("e2e")]
[NonParallelizable]
[Fact("win.uia.auto-set-focus")]
[Fact("win.input.semantic-no-cursor")]
[Fact("win.uia.titlebar-chrome")]
[Fact("win.wpf.slider-parts")]
[Fact("win.wpf.virtualized-rows")]
[Fact("win.window.transparent-overlay")]
[Fact("win.input.dpi")]
[Fact("win.uia.timeouts")]
[Fact("win.uia.invoke-silent-noop")]
public sealed class WindowsContractTests : PlatformContract
{
    private string _scene = "";

    protected override DriverSession Open()
    {
        _scene = E2E.Scene;
        return new ProcessSession(E2E.Driver);
    }

    protected override string LaunchParams(string screen) =>
        $$"""{"path":{{JsonSerializer.Serialize(_scene)}},"args":["--screen",{{JsonSerializer.Serialize(screen)}}]}""";

    protected override string ExpectedPlatform => "windows";
}
