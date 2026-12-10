using Pantomima.Testkit;

namespace Pantomima.Platform.MacOS.Contract;

/// The e2e environment (rule 13 of ADR 0006): without PANTOMIMA_E2E_PLATFORM=macos the suite is ignored
/// (Linux, Windows, a developer Mac); with it, a missing driver or scene is a failure, never a skip.
internal static class E2E
{
    public static string Driver => Required("PANTOMIMA_DRIVER", File.Exists);

    /// The scene's .app bundle.
    public static string Scene => Required("PANTOMIMA_SCENE_MAC", Directory.Exists);

    /// The scene's executable inside the bundle, for tests that start it without the driver.
    public static string SceneExecutable => Path.Combine(Scene, "Contents", "MacOS", "PantomimaSceneMac");

    public static void Require() => _ = Required("PANTOMIMA_SCENE_MAC", Directory.Exists);

    private static string Required(string variable, Func<string, bool> exists)
    {
        if (Environment.GetEnvironmentVariable("PANTOMIMA_E2E_PLATFORM") != "macos")
            Assert.Ignore("set PANTOMIMA_E2E_PLATFORM=macos, PANTOMIMA_DRIVER and PANTOMIMA_SCENE_MAC to run the macOS e2e suite");
        var path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path) || !exists(path))
            Assert.Fail($"PANTOMIMA_E2E_PLATFORM=macos, but {variable} ('{path}') does not exist");
        return path!;
    }

    /// On the faults screen the slow button delays every AX read of it by --slow-ms (1 s by default), so
    /// every read of that window would be Busy; the contract tests there are about hangs, the pointer
    /// and input, so the button answers in 20 ms.
    /// The faults screen: a slow button of 20 ms, so that a whole-window read fits a 1 s budget, and a hang of
    /// 10 s. The hang test makes four calls of 1 s each after the press, each allowed 1.5 s: with the
    /// default 5 s the hang can end before the last call when the press itself waits out its second.
    public static string LaunchParams(string screen) =>
        $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(Scene)}},"args":["--screen",{{System.Text.Json.JsonSerializer.Serialize(screen)}}{{(screen == "faults" ? ",\"--slow-ms\",\"20\",\"--hang-ms\",\"10000\"" : "")}}]}""";

    public static DriverSession Session() => new ProcessSession(Driver);
}
