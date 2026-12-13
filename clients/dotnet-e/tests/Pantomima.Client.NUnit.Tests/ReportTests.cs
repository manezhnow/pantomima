using Allure.Net.Commons;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client.NUnit.Tests;

/// The fixture base as a scenario suite uses it: every client call is an Allure step of the running test,
/// a failing step captures the app's tree and screen once, and the evidence also lands in NUnit's files.
public sealed class ReportTests : PantomimaTest
{
    private Desktop _desktop = null!;
    private App? _app;

    protected override App? AppUnderTest => _app;

    [SetUp]
    public async Task Open()
    {
        _desktop = await TestHost.LaunchAsync();
        _app = await _desktop.LaunchAppAsync(TestHost.Scene);
        _desktop.Observer = new AllureSteps();
    }

    [TearDown]
    public async Task Close() => await _desktop.DisposeAsync();

    [Test]
    public async Task Every_client_call_is_a_passed_step_with_its_params_and_effect()
    {
        Assert.That(Report.InAllureTest, "PantomimaTest carries [AllureNUnit] to derived fixtures");
        await _app!.GetByTestId("editor").FillAsync("hello");
        await _app.GetByRole(Role.Button, "Save").ClickAsync();
        await _app.GetByTestId("status").ExpectTextAsync("Saved: hello");

        var steps = Steps();
        Assert.That(steps.Select(s => s.name), Is.EqualTo(new[]
        {
            "fill {testId=\"editor\"} with \"hello\"",
            "click {role=button, name=\"Save\"}",
            "expect {testId=\"status\"} text \"Saved: hello\"",
        }));
        Assert.That(steps.Select(s => s.status), Is.All.EqualTo(Status.passed));
        Assert.That(Param(steps[1], "result"), Is.EqualTo("invoke, confirmed").Or.EqualTo("invoke, unverified"));
        Assert.That(Param(steps[1], "params"), Does.Contain("\"testId\":null").Or.Contain("\"role\":\"button\""));
    }

    [Test]
    public async Task A_named_step_holds_its_calls()
    {
        await Step("save the text", async () =>
        {
            await _app!.GetByTestId("editor").FillAsync("hi");
            await _app.GetByRole(Role.Button, "Save").ClickAsync();
        });

        var step = Steps().Single();
        Assert.That(step.name, Is.EqualTo("save the text"));
        Assert.That(step.steps.Select(s => s.name), Is.EqualTo(new[] { "fill {testId=\"editor\"} with \"hi\"", "click {role=button, name=\"Save\"}" }));
    }

    [Test]
    public async Task A_failing_step_is_failed_and_the_test_gets_the_tree_and_a_screenshot_once()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() =>
            Step("press cancel", () => _app!.GetByTestId("cancel").ClickAsync(TimeSpan.FromMilliseconds(300))));
        Assert.That(e!.Kind, Is.EqualTo(ErrorKind.Timeout));

        var outer = Steps().Single();
        Assert.That(outer.status, Is.EqualTo(Status.failed));
        Assert.That(outer.steps.Single().name, Is.EqualTo("click {testId=\"cancel\"}"));
        Assert.That(outer.steps.Single().status, Is.EqualTo(Status.failed), "a domain error: the app did not do what the test expected");
        Assert.That(outer.steps.Single().statusDetails.message, Does.Contain("timed out").And.Contain("disabled"));

        var attachments = Attachments();
        Assert.That(attachments.Select(a => a.name), Is.EquivalentTo(new[] { "failure: tree", "failure: snapshot", "failure: screenshot" }));
        Assert.That(attachments.Single(a => a.name == "failure: screenshot").type, Is.EqualTo("image/png"));
        Assert.That(Steps(), Has.Count.EqualTo(1), "the capture's own snapshot and screenshot are not steps");

        var tree = File.ReadAllText(NUnitFile("*tree.txt"));
        Assert.That(tree, Does.Contain("testId=cancel"));
        Assert.That(File.ReadAllBytes(NUnitFile("*screenshot.png"))[1..4], Is.EqualTo("PNG"u8.ToArray()));

        // A second failure in the same test does not capture again.
        Assert.ThrowsAsync<PantomimaException>(() => Step("again", () => _app!.GetByTestId("cancel").ClickAsync(TimeSpan.FromMilliseconds(100))));
        Assert.That(Attachments(), Has.Count.EqualTo(3));
    }

    [Test]
    public async Task A_broken_connection_is_a_broken_step_and_the_capture_does_not_throw()
    {
        var app = _app!;
        await _desktop.DisposeAsync();
        Assert.ThrowsAsync<DriverConnectionException>(() => app.GetByTestId("save").ClickAsync());
        Assert.That(Steps().Single().status, Is.EqualTo(Status.broken), "the driver failed, not the app");

        await Report.CaptureAsync(app, "after the driver exited");
        Assert.That(Attachments().Select(a => a.name), Is.EquivalentTo(new[]
        {
            "after the driver exited: tree not read", "after the driver exited: screenshot not taken",
        }));
    }

    [Test]
    public void The_tree_outline_names_role_name_test_id_state_and_bounds()
    {
        var root = new Node
        {
            Ref = "1",
            Role = Role.Window,
            Name = "Scene",
            Children =
            [
                new Node { Ref = "2", Role = Role.Button, Name = "Save", TestId = "save", Enabled = false, Bounds = new Bounds(10, 20, 80, 24) },
                new Node { Ref = "3", Role = Role.Textbox, TestId = "editor", Value = "hi", Focused = true },
            ],
        };
        Assert.That(TreeOutline.Render(root), Is.EqualTo(
            "window \"Scene\"\n" +
            "  button \"Save\" testId=save [disabled] @(10,20 80x24)\n" +
            "  textbox testId=editor value=\"hi\" [focused]\n"));
    }

    [Test]
    public void Step_names_say_what_was_done()
    {
        var target = new Selector(TestId: "x");
        string Name(string method, object p) => StepName.Of(Registry.Find(method)!, p, target);
        Assert.Multiple(() =>
        {
            Assert.That(Name("locator.click", new ClickParams("a", new SelectorParams(), Via: "pointer")), Is.EqualTo("click {testId=\"x\"} via pointer"));
            Assert.That(Name("locator.focus", new ClickParams("a", new SelectorParams())), Is.EqualTo("focus {testId=\"x\"}"));
            Assert.That(Name("locator.press", new PressParams("a", new SelectorParams(), "Escape")), Is.EqualTo("press Escape on {testId=\"x\"}"));
            Assert.That(Name("locator.expect", new ExpectParams("a", new SelectorParams(), "visible")), Is.EqualTo("expect {testId=\"x\"} visible"));
            Assert.That(StepName.Of(Registry.Find("keyboard.press")!, new KeyboardPressParams("a", "Control+Q"), null), Is.EqualTo("press Control+Q"));
            Assert.That(StepName.Of(Registry.Find("snapshot")!, new SnapshotParams("a"), null), Is.EqualTo("snapshot"));
        });
    }

    private static List<StepResult> Steps()
    {
        List<StepResult> steps = [];
        AllureLifecycle.Instance.UpdateTestCase(t => steps = [.. t.steps]);
        return steps;
    }

    private static List<Attachment> Attachments()
    {
        List<Attachment> a = [];
        AllureLifecycle.Instance.UpdateTestCase(t => a = [.. t.attachments]);
        return a;
    }

    private static string Param(StepResult s, string name) => s.parameters.Single(p => p.name == name).value;

    /// The file Report.Attach wrote for this test under NUnit's work directory.
    private static string NUnitFile(string pattern)
    {
        var dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "pantomima");
        var test = TestContext.CurrentContext.Test.Name;
        return Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Single(f => f.Contains(test, StringComparison.Ordinal));
    }
}
