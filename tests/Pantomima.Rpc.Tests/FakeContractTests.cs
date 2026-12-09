using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// The platform contract on the in-memory scene, through every ring in this process.
[TestFixture]
public sealed class FakeContractTests : PlatformContract
{
    protected override DriverSession Open()
    {
        var clock = new FakeClock();
        return InProcessSession.OnScene(clock);
    }

    protected override string LaunchParams(string screen) => $$$"""{"path":"{{{ScenePlatform.ScenePath}}}","args":["--screen","{{{screen}}}"]}""";

    protected override string ExpectedPlatform => "fake";
}
