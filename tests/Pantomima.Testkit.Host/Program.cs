using Pantomima.Engine;
using Pantomima.Rpc;
using Pantomima.Testkit;

// pantomima-testkit-host [exit]
//   (no args)  serve JSON-RPC on stdio over the scene platform and the fake clock, like pantomima-driver
//   exit       write a line to stderr and exit with code 3, like a driver that cannot start
if (args is ["exit"])
{
    Console.Error.WriteLine("pantomima-testkit-host: asked to exit");
    return 3;
}

var clock = new FakeClock();
var automation = new Automation(new ScenePlatform(clock), clock, EngineOptions.Default);
using var stdin = Console.OpenStandardInput();
using var stdout = Console.OpenStandardOutput();
new JsonRpcServer(automation, stdin, stdout, Console.Error).Run();
return 0;
