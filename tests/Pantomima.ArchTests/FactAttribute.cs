namespace Pantomima.ArchTests;

/// Marks a test that proves a platform fact (rule 10 of ADR 0006), as Pantomima.Testkit's attribute
/// of the same name does; ArchTests link no test kit (they read the rings' outputs, not link them).
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class FactAttribute(string id) : PropertyAttribute("Fact", id)
{
    public string Id { get; } = id;
}
