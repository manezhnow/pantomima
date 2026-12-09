using System.Reflection;
using Pantomima.Client;

namespace Pantomima.Client.Tests;

/// Starts tests/Pantomima.Testkit.Host, the driver on the fake platform, through `dotnet`.
internal static class TestHost
{
    /// The launch path the scene platform recognizes (ScenePlatform.ScenePath).
    public const string Scene = "pantomima-scene";

    public static string Dll =>
        Path.GetFullPath(typeof(TestHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "TestHost").Value!);

    public static DriverOptions Options(params string[] hostArgs) => new()
    {
        Path = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet : "dotnet",
        Arguments = [Dll, .. hostArgs],
    };

    public static Task<Desktop> LaunchAsync(params string[] hostArgs) => Desktop.LaunchAsync(Options(hostArgs));
}
