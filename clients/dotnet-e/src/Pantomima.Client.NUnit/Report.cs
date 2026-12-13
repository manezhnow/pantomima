using System.Text;
using System.Text.Json;
using Allure.Net.Commons;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client.NUnit;

/// Steps and attachments for the running test. Each attachment goes to the Allure result when the test
/// runs under <c>[AllureNUnit]</c>, and always to NUnit (a file under the test's work directory, listed
/// in the TRX), so a run without Allure keeps the evidence too.
public static class Report
{
    /// True inside a test, a set-up or a tear-down that Allure follows.
    public static bool InAllureTest
    {
        get
        {
            var c = AllureLifecycle.Instance.Context;
            return c.HasTest || c.HasFixture;
        }
    }

    /// Runs <paramref name="body"/> as a named step: the client calls inside become its sub-steps.
    /// The step is failed when the app did not do what the test expected (an assertion, a domain error
    /// such as a timeout or a strict violation) and broken when something else threw.
    public static async Task Step(string name, Func<Task> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!InAllureTest)
        {
            await body().ConfigureAwait(false);
            return;
        }
        ExtendedApi.StartStep(name);
        try
        {
            await body().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            EndStep(e);
            throw;
        }
        ExtendedApi.PassStep();
    }

    /// Stops the running step as failed or broken (see <see cref="Step"/>).
    internal static void EndStep(Exception e)
    {
        if (e is PantomimaException { Kind: not null }) ExtendedApi.FailStep(e);
        else ExtendedApi.ResolveStep(e);
    }

    /// Attaches the app's accessibility tree (an indented outline and the snapshot JSON) and a screenshot
    /// of its window. Never throws: a driver that cannot answer any more (the usual reason a test broke)
    /// leaves a note of what failed instead, and the test keeps its own error.
    public static async Task CaptureAsync(App app, string label = "failure", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        using var _ = AllureSteps.Mute();
        try
        {
            var snapshot = await app.SnapshotAsync(ct: ct).ConfigureAwait(false);
            Attach($"{label}: tree", "text/plain", Encoding.UTF8.GetBytes(TreeOutline.Render(snapshot.Tree)), "txt");
            var spec = Registry.Find("snapshot")!;
            Attach($"{label}: snapshot", "application/json", JsonSerializer.SerializeToUtf8Bytes(snapshot, spec.Result), "json");
        }
        catch (Exception e) when (e is PantomimaException or DriverConnectionException or OperationCanceledException)
        {
            Attach($"{label}: tree not read", "text/plain", Encoding.UTF8.GetBytes(e.ToString()), "txt");
        }
        try
        {
            var shot = await app.ScreenshotAsync(ct).ConfigureAwait(false);
            Attach($"{label}: screenshot", "image/png", Convert.FromBase64String(shot.PngBase64), "png");
        }
        catch (Exception e) when (e is PantomimaException or DriverConnectionException or OperationCanceledException)
        {
            Attach($"{label}: screenshot not taken", "text/plain", Encoding.UTF8.GetBytes(e.ToString()), "txt");
        }
    }

    /// One attachment, to Allure and to NUnit.
    public static void Attach(string name, string mimeType, byte[] content, string extension)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(content);
        if (InAllureTest) AllureApi.AddAttachment(name, mimeType, content, "." + extension);

        var test = TestContext.CurrentContext.Test;
        var dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "pantomima", Safe(test.FullName ?? test.Name ?? "run"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{Safe(name)}.{extension}");
        File.WriteAllBytes(path, content);
        TestContext.AddTestAttachment(path, name);
    }

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => bad.Contains(c) || c is ' ' or ':' ? '_' : c).ToArray();
        var name = new string(chars);
        return name.Length > 120 ? name[..120] : name;
    }
}
