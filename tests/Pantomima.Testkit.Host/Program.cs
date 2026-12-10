using Pantomima.Engine;
using Pantomima.Mcp;
using Pantomima.Rpc;
using Pantomima.Testkit;

// pantomima-testkit-host [--real-clock] [rpc|mcp] [--socket PATH] | exit
//   --real-clock  wall-clock time instead of the fake clock, for tests about cancellation and timing
//   rpc (default), mcp, --socket  as pantomima-driver: JSON-RPC or MCP on stdio, JSON-RPC on the socket,
//              over the scene platform and the fake clock (the same StdioHost: stdin close, signals and
//              crashes end it the way they end the driver)
//   exit       write a line to stderr and exit with code 3, like a driver that cannot start
if (args is ["exit"])
{
    Console.Error.WriteLine("pantomima-testkit-host: asked to exit");
    return 3;
}
var realClock = args is ["--real-clock", ..];
if (realClock) args = args[1..];
if (DriverCommand.Parse(args) is not { } command)
{
    Console.Error.WriteLine(DriverCommand.Usage);
    return 2;
}

Pantomima.Ports.IClock clock = realClock ? new RealClock() : new FakeClock();
var scene = new ScenePlatform(clock);
var automation = new Automation(scene, scene.Processes, clock, EngineOptions.Default);
return StdioHost.Run(automation, "pantomima-testkit-host", command.Socket, command.Mode == DriverMode.Mcp ? McpStdio.Serve : null);
