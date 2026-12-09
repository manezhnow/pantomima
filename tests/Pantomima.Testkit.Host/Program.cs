using Pantomima.Engine;
using Pantomima.Rpc;
using Pantomima.Testkit;

// pantomima-testkit-host [exit]
//   (no args)  serve JSON-RPC on stdio over the scene platform and the fake clock, like pantomima-driver
//              (the same StdioHost: stdin close, signals and crashes end it the way they end the driver)
//   exit       write a line to stderr and exit with code 3, like a driver that cannot start
if (args is ["exit"])
{
    Console.Error.WriteLine("pantomima-testkit-host: asked to exit");
    return 3;
}

var clock = new FakeClock();
var scene = new ScenePlatform(clock);
var automation = new Automation(scene, scene.Processes, clock, EngineOptions.Default);
return StdioHost.Run(automation, "pantomima-testkit-host");
