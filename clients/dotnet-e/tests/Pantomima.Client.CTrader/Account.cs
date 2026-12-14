using Pantomima.Model;

namespace Pantomima.Client.CTrader;

/// What the top-right account selector of cTrader says about the active account: the type ("Demo", "Live", "Free":
/// the text before the bullet of "Demo • ") and the label, which is the account's nickname when it has one and its
/// number otherwise, spaces dropped. Null means "not readable" (cTrader leaves the label empty when the privacy
/// setting hides account numbers).
public sealed record AccountSeen(string? Type, string? Number)
{
    public override string ToString() => $"{Type ?? "?"} {Mask(Number)}";

    /// "5123456" → "…456": enough to tell accounts apart in a log, not enough to identify one.
    public static string Mask(string? number) =>
        number is { Length: > 3 } n ? "…" + n[^3..] : number ?? "?";
}

/// The one rule every cTrader run obeys before it clicks or presses anything: the active account is a demo
/// account, and it is the demo account the stand was set up with (<c>PANTOMIMA_CTRADER_ACCOUNT</c>).
/// A pin rather than "any demo": a demo account of the same login can carry a cloud cBot or another person's
/// positions, and only the pinned one is known to be ours. Everything here fails closed: an unreadable type,
/// two copies that disagree or no number make the verdict a refusal.
public static class AccountGuard
{
    /// The only account type the suite works on. cTrader writes "Demo" and "Live"; anything else is refused.
    public const string Demo = "Demo";

    /// The environment variable that pins the demo account number for the stand.
    public const string PinVariable = "PANTOMIMA_CTRADER_ACCOUNT";

    /// Reads the type and the number from every copy of the selector in the tree (cTrader keeps hidden copies).
    /// Null fields mean "not readable"; disagreeing copies make both fields null.
    public static AccountSeen Read(Node root)
    {
        // cTrader for Mac: one selector, its texts in one group (MacAccount).
        if (MacAccount.Present(root))
            return new AccountSeen(TypeOf(MacAccount.Type(root)), LabelOf(MacAccount.Number(root)));
        var types = Distinct(Tree.ById(root, Ids.AccountType).Select(n => TypeOf(n.Name ?? n.Value)));
        var numbers = Distinct(Tree.ById(root, Ids.AccountNumber).Select(n => LabelOf(n.Name ?? n.Value)));
        return new AccountSeen(types.Count == 1 ? types[0] : null, numbers.Count == 1 ? numbers[0] : null);
    }

    /// Null when it is safe to act on <paramref name="seen"/> with <paramref name="pin"/>; otherwise why not.
    public static string? Refusal(AccountSeen seen, string? pin)
    {
        if (seen.Type is null)
            return "the account type in the top-right selector is unreadable or its copies disagree";
        if (!string.Equals(seen.Type, Demo, StringComparison.Ordinal))
            return $"the active account is '{seen.Type}', not {Demo}";
        if (LabelOf(pin) is not { } want)
            return $"{PinVariable} is not set: pin the demo account of this stand (the active one is {seen})";
        if (seen.Number is null)
            return "the account number in the top-right selector is unreadable or its copies disagree";
        if (!string.Equals(seen.Number, want, StringComparison.Ordinal))
            return $"the active demo account is {AccountSeen.Mask(seen.Number)}, the stand is pinned to {AccountSeen.Mask(want)}";
        return null;
    }

    /// "Demo • " → "Demo"; null for no text.
    public static string? TypeOf(string? text) =>
        text?.Split('•')[0].Trim() is { Length: > 0 } t ? t : null;

    /// "5 123 456 • " → "5123456", "Pantomima tests" → "Pantomimatests": the text before the bullet with every kind of
    /// space dropped, so a number cTrader groups with spaces still matches a pin written without them.
    public static string? LabelOf(string? text)
    {
        var label = string.Concat((text ?? "").Split('•')[0].Where(c => !char.IsWhiteSpace(c)));
        return label.Length > 0 ? label : null;
    }

    private static List<string?> Distinct(IEnumerable<string?> values) =>
        values.Distinct(StringComparer.Ordinal).ToList();

    internal static string? PinFromEnvironment() =>
        Environment.GetEnvironmentVariable(PinVariable) is { Length: > 0 } s ? s.Trim() : null;
}
