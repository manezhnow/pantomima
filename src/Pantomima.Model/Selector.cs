namespace Pantomima.Model;

/// `{ role?, name?, testId?, text? }`, combined with AND. `name` and `testId` are exact, `text` is a
/// case-sensitive substring of `name` or `value`.
public sealed record Selector(Role? Role = null, string? Name = null, string? TestId = null, string? Text = null)
{
    public bool IsEmpty => Role is null && Name is null && TestId is null && Text is null;

    public override string ToString()
    {
        var parts = new List<string>(4);
        if (Role is { } r) parts.Add("role=" + r.WireName());
        if (Name is not null) parts.Add($"name=\"{Name}\"");
        if (TestId is not null) parts.Add($"testId=\"{TestId}\"");
        if (Text is not null) parts.Add($"text~\"{Text}\"");
        return "{" + string.Join(", ", parts) + "}";
    }
}

/// `locator.expect` conditions.
public enum Condition
{
    Visible,
    Hidden,
    Enabled,
    Text,
    Count,
}
