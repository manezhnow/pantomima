using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pantomima.Model;

/// The normalized role vocabulary of SPEC section 3. Serialized lowercase ("listitem", "tabitem").
[JsonConverter(typeof(LowercaseEnumConverter<Role>))]
public enum Role
{
    Application,
    Window,
    Button,
    Checkbox,
    Textbox,
    Text,
    List,
    Listitem,
    Table,
    Row,
    Cell,
    Tab,
    Tabitem,
    Menu,
    Menubar,
    Menuitem,
    Combobox,
    Slider,
    Group,
    Image,
    Scrollbar,
    Other,
}

public static class Roles
{
    /// The wire name of a role.
    public static string WireName(this Role role) => role.ToString().ToLowerInvariant();

    private static readonly Dictionary<string, Role> ByWireName =
        Enum.GetValues<Role>().ToDictionary(r => r.WireName(), StringComparer.Ordinal);

    /// Parses a wire role name (exact, lowercase); false for anything outside the vocabulary.
    public static bool TryParse(string? text, out Role role) => ByWireName.TryGetValue(text ?? "", out role);
}

/// Enum to its lowercase member name ("Listitem" to "listitem").
public sealed class LowercaseEnumConverter<T> : JsonStringEnumConverter<T> where T : struct, Enum
{
    public LowercaseEnumConverter() : base(new LowercasePolicy(), allowIntegerValues: false) { }

    private sealed class LowercasePolicy : JsonNamingPolicy
    {
        public override string ConvertName(string name) => name.ToLowerInvariant();
    }
}

/// Enum to snake_case ("NotFound" to "not_found").
public sealed class SnakeEnumConverter<T> : JsonStringEnumConverter<T> where T : struct, Enum
{
    public SnakeEnumConverter() : base(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) { }
}
