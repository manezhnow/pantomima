using Pantomima.Testkit;

namespace Pantomima.Rpc.Tests;

/// The platform contract on the in-memory scene, through every ring in this process.
[TestFixture, Ignore("gate check")]
public sealed class FakeContractTests : PlatformContract
{
    protected override DriverSession Open()
    {
        var clock = new FakeClock();
        return new InProcessSession(new ScenePlatform(clock), clock);
    }

    protected override string LaunchSceneParams => $$$"""{"path":"{{{ScenePlatform.ScenePath}}}"}""";

    protected override string ExpectedPlatform => "fake";
}
