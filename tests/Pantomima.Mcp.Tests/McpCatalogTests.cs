using System.Text.RegularExpressions;
using Pantomima.Protocol;
using Pantomima.Rpc;

namespace Pantomima.Mcp.Tests;

/// The rule of phase 3 (ADR 0006): every method of the registry is an MCP tool or an explicit
/// exclusion with a reason, and the MCP server has no tool the registry or the MCP-only list does not
/// account for. A new protocol method fails here until it is given a tool or a reason.
public sealed partial class McpCatalogTests
{
    [Test]
    public void Every_registry_method_is_a_tool_or_an_explicit_exclusion()
    {
        var served = McpCatalog.All.Where(t => t.Method is not null).Select(t => t.Method!).ToHashSet();
        var missing = Registry.Methods.Select(m => m.Name).Where(m => !served.Contains(m) && !McpCatalog.Exclusions.ContainsKey(m)).ToList();
        Assert.That(missing, Is.Empty, "give the method a tool (generic, or an override in McpCatalog) or an exclusion with the reason");
    }

    [Test]
    public void Exclusions_and_overrides_name_registry_methods_and_do_not_overlap()
    {
        Assert.Multiple(() =>
        {
            Assert.That(McpCatalog.Exclusions.Keys.Where(m => Registry.Find(m) is null), Is.Empty, "an exclusion of a method that does not exist");
            Assert.That(McpCatalog.Overrides.Keys.Where(m => Registry.Find(m) is null), Is.Empty, "an override of a method that does not exist");
            Assert.That(McpCatalog.Exclusions.Keys.Intersect(McpCatalog.Overrides.Keys), Is.Empty, "a method is either a tool or excluded");
            Assert.That(McpCatalog.Exclusions.Values, Has.All.Length.GreaterThan(20), "an exclusion says why");
            Assert.That(McpCatalog.All.Where(t => t.Method is not null && McpCatalog.Exclusions.ContainsKey(t.Method)), Is.Empty);
        });
    }

    [Test]
    public void Every_tool_is_a_registry_method_or_mcp_only()
    {
        var unaccounted = McpCatalog.All.Where(t => t.Method is null && !McpCatalog.McpOnly.Contains(t)).Select(t => t.Tool.Name).ToList();
        Assert.That(unaccounted, Is.Empty);
        Assert.That(McpCatalog.All.Where(t => t.Method is { } m && !Bindings.IsBound(m)).Select(t => t.Method), Is.Empty,
            "a tool's method is served by the same bindings as JSON-RPC");
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ToolName();

    [Test]
    public void Tool_names_are_unique_and_every_client_accepts_them()
    {
        var names = McpCatalog.All.Select(t => t.Tool.Name).ToList();
        Assert.That(names, Is.Unique);
        Assert.That(names.Where(n => !ToolName().IsMatch(n)), Is.Empty);
    }

    [Test]
    public void Every_input_schema_is_an_object_schema()
    {
        foreach (var t in McpCatalog.All)
            Assert.That(t.Tool.InputSchema.GetProperty("type").GetString(), Is.EqualTo("object"), t.Tool.Name);
    }

    [Test]
    public void Not_in_0_1_0_record_inspect_and_codegen()
    {
        var names = McpCatalog.All.Select(t => t.Tool.Name).ToList();
        Assert.That(names.Where(n => n.Contains("record", StringComparison.Ordinal) || n.Contains("inspect", StringComparison.Ordinal)
                                     || n.Contains("codegen", StringComparison.Ordinal)), Is.Empty);
    }
}
