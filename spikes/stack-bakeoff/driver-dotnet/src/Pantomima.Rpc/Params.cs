using System.Text.Json;
using Pantomima.Model;

namespace Pantomima.Rpc;

/// Typed access to `params`; every problem is a -32602.
internal readonly struct Params(JsonElement? element)
{
    private JsonElement? Get(string name)
    {
        if (element is not { ValueKind: JsonValueKind.Object } o) return null;
        return o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
    }

    public string String(string name) =>
        OptionalString(name) ?? throw new InvalidParamsException($"params.{name} is required");

    public string? OptionalString(string name) => Get(name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        _ => throw new InvalidParamsException($"params.{name} must be a string"),
    };

    public int? OptionalInt(string name) => Get(name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.Number } v when v.TryGetInt32(out var i) => i,
        _ => throw new InvalidParamsException($"params.{name} must be an integer"),
    };

    public int Int(string name) => OptionalInt(name) ?? throw new InvalidParamsException($"params.{name} is required");

    public IReadOnlyList<string>? OptionalStrings(string name)
    {
        if (Get(name) is not { } v) return null;
        if (v.ValueKind != JsonValueKind.Array) throw new InvalidParamsException($"params.{name} must be an array of strings");
        return v.EnumerateArray()
            .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : throw new InvalidParamsException($"params.{name} must be an array of strings"))
            .ToList();
    }

    public Selector Selector()
    {
        if (Get("selector") is not { ValueKind: JsonValueKind.Object } s)
            throw new InvalidParamsException("params.selector is required and must be an object");
        var p = new Params(s);
        Role? role = null;
        if (p.OptionalString("role") is { } r)
        {
            if (!Roles.TryParse(r, out var parsed))
                throw new InvalidParamsException($"selector.role \"{r}\" is not a role; roles: {string.Join(", ", Enum.GetValues<Role>().Select(x => x.WireName()))}");
            role = parsed;
        }
        var selector = new Selector(role, p.OptionalString("name"), p.OptionalString("testId"), p.OptionalString("text"));
        return selector.IsEmpty ? throw new InvalidParamsException("selector needs at least one of role, name, testId, text") : selector;
    }

    public Prop Props()
    {
        if (OptionalStrings("props") is not { } names) return Prop.All;
        var props = Prop.None;
        foreach (var n in names)
            props |= Model.Props.TryParse(n, out var p)
                ? p
                : throw new InvalidParamsException($"props: unknown property \"{n}\"; known: {string.Join(", ", Model.Props.WireNames)}");
        return props;
    }

    public Condition Condition()
    {
        var c = String("condition");
        return c switch
        {
            "visible" => Model.Condition.Visible,
            "hidden" => Model.Condition.Hidden,
            "enabled" => Model.Condition.Enabled,
            "text" => Model.Condition.Text,
            "count" => Model.Condition.Count,
            _ => throw new InvalidParamsException($"condition \"{c}\" is not one of visible, hidden, enabled, text, count"),
        };
    }
}
