namespace Pantomima.Model;

/// `{ role?, name?, testId?, text?, within? }`, combined with AND. `name` and `testId` are exact,
/// `text` is a case-sensitive substring of `name` or `value`. `within` scopes the search to the
/// descendants of exactly one on-screen element that matches it: none is waited for, two or more
/// is a strict error naming the parent. Chains nest (`within` may have its own `within`). `has` keeps
/// only elements with at least one descendant that matches it (on screen or not); it has no `within`.
public sealed record Selector(Role? Role = null, string? Name = null, string? TestId = null, string? Text = null, Selector? Within = null, Selector? Has = null)
{
    public bool IsEmpty => Role is null && Name is null && TestId is null && Text is null;

    public override string ToString()
    {
        var parts = new List<string>(4);
        if (Role is { } r) parts.Add("role=" + r.WireName());
        if (Name is not null) parts.Add($"name=\"{Name}\"");
        if (TestId is not null) parts.Add($"testId=\"{TestId}\"");
        if (Text is not null) parts.Add($"text~\"{Text}\"");
        if (Has is not null) parts.Add($"has={Has}");
        var own = "{" + string.Join(", ", parts) + "}";
        return Within is null ? own : $"{own} within {Within}";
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
