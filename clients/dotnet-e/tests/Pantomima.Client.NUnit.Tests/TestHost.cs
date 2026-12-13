using System.Reflection;

namespace Pantomima.Client.NUnit.Tests;

/// Starts tests/Pantomima.Testkit.Host, the driver on the fake platform, through `dotnet`.
internal static class TestHost
{
    /// The launch path the scene platform recognizes (ScenePlatform.ScenePath).
    public const string Scene = "pantomima-scene";

    private static string Dll =>
        Path.GetFullPath(typeof(TestHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "TestHost").Value!);

    public static Task<Desktop> LaunchAsync() => Desktop.LaunchAsync(new DriverOptions
    {
        Path = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet : "dotnet",
        Arguments = [Dll],
    });
}
