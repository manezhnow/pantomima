namespace Pantomima.Testkit;

/// Marks the test that proves a platform fact (rule 10 of ADR 0006): the id is a heading in
/// docs/platform-facts/*.md. The id shows up as the NUnit property "Fact" in test results;
/// tests/Pantomima.ArchTests checks that every id in use exists in the catalogue.
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class FactAttribute(string id) : PropertyAttribute("Fact", id)
{
    public string Id { get; } = id;
}
