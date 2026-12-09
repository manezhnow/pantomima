using Pantomima.Model;

namespace Pantomima.Client.E2E;

/// The phase 1 gate from the client's side (ADR 0006): a click on the WPF scene from C#, through the
/// release driver (NativeAOT in CI), every ring and the UIA adapter.
[TestFixture]
[Category("e2e")]
[NonParallelizable]
public sealed class WpfSceneTests
{
    private Desktop _desktop = null!;
    private App _app = null!;

    [SetUp]
    public async Task Open()
    {
        var scene = Required("PANTOMIMA_SCENE_WPF");
        _desktop = await Desktop.LaunchAsync(new DriverOptions { Path = Required("PANTOMIMA_DRIVER") });
        _app = await _desktop.LaunchAppAsync(scene, ["--screen", "form"]);
    }

    [TearDown]
    public async Task Close()
    {
        if (_desktop is not null) await _desktop.DisposeAsync();
    }

    [Test]
    public void Hello_reports_windows() => Assert.That(_desktop.Driver.Platform, Is.EqualTo("windows"));

    [Test]
    public async Task Fill_and_click_save_through_every_ring()
    {
        await _app.GetByTestId("editor").FillAsync("hello");
        await _app.GetByRole(Role.Button, "Save").ClickAsync();
        await _app.GetByTestId("status").ExpectTextAsync("Saved: hello");
    }

    [Test]
    public async Task Click_on_the_checkbox_is_confirmed()
    {
        var click = await _app.GetByTestId("wrap").ClickAsync();
        Assert.That(click.Effect, Is.EqualTo(Effect.Confirmed));
        await _app.GetByTestId("status").ExpectTextAsync("Word wrap: on");
    }

    [Test]
    public async Task Click_waits_until_publish_is_enabled()
    {
        // By role too: on WPF the button's caption is a text element with the same name (fact win.uia.raw-view-only-content).
        await _app.GetByRole(Role.Button, "Publish").ClickAsync(TimeSpan.FromSeconds(5));
        await _app.GetByTestId("status").ExpectTextAsync("Published");
    }

    [Test]
    public async Task The_form_has_three_buttons() => Assert.That(await _app.GetByRole(Role.Button).CountAsync(), Is.EqualTo(3));

    [Test]
    public void A_disabled_button_times_out_as_an_exception_with_its_kind()
    {
        var e = Assert.ThrowsAsync<PantomimaException>(() => _app.GetByTestId("cancel").ClickAsync(TimeSpan.FromMilliseconds(500)));
        Assert.That(e!.Kind, Is.EqualTo(ErrorKind.Timeout));
    }

    /// Rule 13: off without PANTOMIMA_E2E_PLATFORM; with it, a missing file fails.
    private static string Required(string variable)
    {
        if (Environment.GetEnvironmentVariable("PANTOMIMA_E2E_PLATFORM") != "windows")
            Assert.Ignore("set PANTOMIMA_E2E_PLATFORM=windows, PANTOMIMA_DRIVER and PANTOMIMA_SCENE_WPF to run the client e2e suite");
        var path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            Assert.Fail($"PANTOMIMA_E2E_PLATFORM=windows, but {variable} ('{path}') is not a file");
        return path!;
    }
}
