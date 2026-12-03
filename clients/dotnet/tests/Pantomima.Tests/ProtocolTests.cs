// The C# protocol types are written by hand. These tests keep them in step with the Rust crate
// (the source of truth) and with what the driver really sends.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Pantomima.Tests;

public sealed partial class ProtocolTests(NotepadFixture fixture) : IClassFixture<NotepadFixture>
{
    private static readonly string RustProtocol = File.ReadAllText(Repo.Path("crates", "pantomima-protocol", "src", "lib.rs"));

    [Fact]
    public void Protocol_version_matches_the_rust_crate()
    {
        var version = Regex.Match(RustProtocol, @"PROTOCOL_VERSION: u32 = (\d+);").Groups[1].Value;
        Assert.Equal(version, Protocol.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("Role", typeof(Role), "lowercase")]
    [InlineData("ActionRoute", typeof(ActionRoute), "snake_case")]
    [InlineData("Effect", typeof(Effect), "snake_case")]
    [InlineData("ErrorKind", typeof(ErrorKind), "snake_case")]
    public void Enums_match_the_rust_crate(string rustName, Type type, string casing)
    {
        var body = Regex.Match(RustProtocol, $@"pub enum {rustName} \{{(?<body>[^}}]*)\}}").Groups["body"].Value;
        var expected = VariantPattern().Matches(body).Select(m => Wire(m.Groups[1].Value, casing)).ToList();
        Assert.NotEmpty(expected);

        var actual = Enum.GetValues(type).Cast<object>().Select(v => JsonSerializer.Serialize(v, type).Trim('"')).ToList();
        if (type == typeof(ErrorKind)) actual.Remove("driver"); // Client-side only.
        Assert.Equal(expected, actual);

        if (type == typeof(Role))
        {
            Assert.Equal(expected, Enum.GetValues<Role>().Select(Selectors.RoleName));
        }
    }

    [Fact]
    public async Task Element_info_round_trips_everything_the_driver_sends()
    {
        var raw = await fixture.Desktop.Connection.SendRawAsync("snapshot", null);
        Assert.Equal(JsonValueKind.Object, raw.ValueKind);

        var windows = await fixture.Desktop.Connection.SendRawAsync("windows.list");
        foreach (var window in windows.EnumerateArray())
        {
            AssertRoundTrips<ElementInfo>(window);
        }
        foreach (var testId in new[] { "editor", "save", "status" })
        {
            AssertRoundTrips<ElementInfo>(await fixture.Desktop.Connection.SendRawAsync("locator.info", new { selector = $"testid={testId}" }));
        }
        AssertRoundTrips<Hello>(await fixture.Desktop.Connection.SendRawAsync("hello"));
        AssertRoundTrips<Screenshot>(await fixture.Desktop.Connection.SendRawAsync("element.screenshot", new { selector = "testid=save" }));
    }

    [Fact]
    public void Quotes_selectors()
    {
        Assert.Equal("\"a \\\"b\\\" \\\\ c\"", Selectors.Quote("a \"b\" \\ c"));
        Assert.Equal("role=button[name~=\"Save\"]", Selectors.ByRole(Role.Button, new() { Name = "Save" }));
        Assert.Equal("role=menuitem[name=\"Open\"]", Selectors.ByRole(Role.MenuItem, new() { Name = "Open", Exact = true }));
        Assert.Equal("role=statusbar", Selectors.ByRole(Role.StatusBar));
        Assert.Equal("text=\"Hi\"", Selectors.ByText("Hi", new() { Exact = true }));
        var app = fixture.Desktop.App(7);
        Assert.Equal("app=7 >> role=button >> nth=-1", app.GetByRole(Role.Button).Last.Selector);
        Assert.Equal("window~=\"Notepad\" >> testid=\"save\"", fixture.Desktop.Window("Notepad").GetByTestId("save").Selector);
    }

    [Fact]
    public void Parses_backend_names()
    {
        Assert.Equal(Backend.WindowsUia, DriverOptions.ParseBackend("windows-uia"));
        Assert.Equal(Backend.MacosAx, DriverOptions.ParseBackend(" MACOS-AX "));
        Assert.Throws<ArgumentException>(() => DriverOptions.ParseBackend("x11"));
    }

    private static void AssertRoundTrips<T>(JsonElement raw)
    {
        var typed = raw.Deserialize<T>(Connection.Json);
        var back = JsonSerializer.SerializeToNode(typed, Connection.Json);
        Assert.True(
            JsonNode.DeepEquals(Normalize(JsonNode.Parse(raw.GetRawText())), Normalize(back)),
            $"{typeof(T).Name} drops or changes fields.\nDriver: {raw.GetRawText()}\nClient: {back?.ToJsonString()}");
    }

    // The client may write defaults the driver leaves out (false, empty); compare only what both know.
    private static JsonNode? Normalize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj.ToList())
                {
                    if (value is null || (value is JsonValue v && v.TryGetValue<bool>(out var b) && !b)) obj.Remove(key);
                    else Normalize(value);
                }
                break;
            case JsonArray arr:
                foreach (var item in arr) Normalize(item);
                break;
        }
        return node;
    }

    private static string Wire(string variant, string casing) =>
        casing == "lowercase" ? variant.ToLowerInvariant() : SnakeCase().Replace(variant, "$1_$2").ToLowerInvariant();

    [GeneratedRegex(@"^\s*([A-Z]\w*),", RegexOptions.Multiline)]
    private static partial Regex VariantPattern();

    [GeneratedRegex("([a-z])([A-Z])")]
    private static partial Regex SnakeCase();
}
