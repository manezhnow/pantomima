// The C# protocol types are written by hand. These tests check them against
// protocol/pantomima.schema.json, which is generated from the Rust crate (the source of truth,
// ADR 0002), and against what the driver really sends.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Xunit;

namespace Pantomima.Tests;

public sealed partial class ProtocolTests(NotepadFixture fixture) : IClassFixture<NotepadFixture>
{
    private static readonly JsonNode Schema = JsonNode.Parse(File.ReadAllText(Repo.Path("protocol", "pantomima.schema.json")))!;

    private static JsonObject Def(string name) =>
        Schema["$defs"]?[name]?.AsObject() ?? throw new InvalidOperationException($"{name} is not a protocol type in the schema");

    [Fact]
    public void Protocol_version_matches_the_schema()
    {
        Assert.Equal(Protocol.Version, Schema["protocolVersion"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(typeof(Role))]
    [InlineData(typeof(ActionRoute))]
    [InlineData(typeof(Effect))]
    [InlineData(typeof(ErrorKind))]
    public void Enums_match_the_schema(Type type)
    {
        var expected = EnumValues(Def(type.Name)).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(expected);

        var actual = Enum.GetValues(type).Cast<object>().Select(v => JsonSerializer.Serialize(v, type).Trim('"')).ToList();
        if (type == typeof(ErrorKind)) actual.Remove("driver"); // Client-side only.
        Assert.Equal(expected, actual.Order(StringComparer.Ordinal));

        if (type == typeof(Role))
        {
            Assert.Equal(expected, Enum.GetValues<Role>().Select(Selectors.RoleName).Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData(typeof(Rect))]
    [InlineData(typeof(States))]
    [InlineData(typeof(ElementInfo))]
    [InlineData(typeof(ActionResult))]
    [InlineData(typeof(Snapshot))]
    [InlineData(typeof(Screenshot))]
    [InlineData(typeof(Hello))]
    [InlineData(typeof(Launched))]
    [InlineData(typeof(Closed))]
    public void Records_have_the_fields_of_the_schema(Type type)
    {
        var def = Def(type.Name);
        var fields = def["properties"]!.AsObject();
        var required = def["required"]?.AsArray().Select(r => r!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
        var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        Assert.Equal(
            fields.Select(f => f.Key).Order(StringComparer.Ordinal),
            props.Select(JsonName).Order(StringComparer.Ordinal));

        var nullability = new NullabilityInfoContext();
        foreach (var prop in props)
        {
            var name = JsonName(prop);
            // Optional fields may be missing, so they must be nullable here; required ones only when they can be null.
            var shouldBeNullable = !required.Contains(name) || AllowsNull(fields[name]!);
            var isNullable = nullability.Create(prop).ReadState == NullabilityState.Nullable;
            Assert.Equal((type.Name, prop.Name, Nullable: shouldBeNullable), (type.Name, prop.Name, Nullable: isNullable));
        }
    }

    [Fact]
    public void Calls_only_driver_methods()
    {
        var methods = Schema["methods"]!.AsObject();
        var called = Directory.EnumerateFiles(Repo.Path("clients", "dotnet", "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => MethodCall().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Assert.Contains("locator.click", called);
        foreach (var method in called)
        {
            Assert.True(methods.TryGetPropertyValue(method, out _), $"{method} is not a driver method in the schema");
        }
    }

    private static IEnumerable<string> EnumValues(JsonObject def)
    {
        if (def["enum"] is JsonArray values) return values.Select(v => v!.GetValue<string>());
        return def["oneOf"]!.AsArray().Select(o => o!["const"]!.GetValue<string>());
    }

    private static bool AllowsNull(JsonNode field) =>
        (field["type"] is JsonArray types && types.Any(t => t!.GetValue<string>() == "null"))
        || (field["anyOf"] is JsonArray any && any.Any(a => a!["type"]?.GetValue<string>() == "null"));

    private static string JsonName(PropertyInfo prop) =>
        prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(prop.Name);

    // SendAsync<T>("method", ...) and SendRawAsync("method", ...).
    [GeneratedRegex(@"Send\w*Async\b[^(;]*\(\s*""([a-z][A-Za-z.]*)""")]
    private static partial Regex MethodCall();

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
}
