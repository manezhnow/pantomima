namespace Pantomima.Platform.Windows.Contract;

/// The e2e environment (rule 13 of ADR 0006): without PANTOMIMA_E2E_PLATFORM the suite is ignored (a
/// developer machine); with it, a missing driver or scene is a failure, never a skip.
internal static class E2E
{
    public static string Driver => Required("PANTOMIMA_DRIVER");
    public static string Scene => Required("PANTOMIMA_SCENE_WPF");

    private static string Required(string variable)
    {
        if (Environment.GetEnvironmentVariable("PANTOMIMA_E2E_PLATFORM") != "windows")
            Assert.Ignore("set PANTOMIMA_E2E_PLATFORM=windows, PANTOMIMA_DRIVER and PANTOMIMA_SCENE_WPF to run the Windows e2e suite");
        var path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            Assert.Fail($"PANTOMIMA_E2E_PLATFORM=windows, but {variable} ('{path}') is not a file");
        return path!;
    }
}
