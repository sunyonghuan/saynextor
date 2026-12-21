using System;
using System.Linq;
using System.Text.Json.Nodes;
using Netor.Saynextor.Tools.Mcp;

public static class McpToolCatalogTests
{
    public static void Run()
    {
        SameToolNamesAcrossServersCoexistAndMap();
        DuplicateToolNameRejectsWholeServerGroup();
        InvalidIdentifiersAreNotRenamed();
        SchemasAreDeepCloned();
    }

    private static void SameToolNamesAcrossServersCoexistAndMap()
    {
        var result = McpToolCatalog.Create(new[]
        {
            Tool("alpha", "search", "Alpha search"),
            Tool("beta", "search", "Beta search")
        });

        Assert(result.Items.Count == 2, "Same original tool name on different servers must coexist.");
        Assert(result.Mappings.Count == 2, "Each public catalog entry must have a mapping.");
        Assert(result.Mappings["mcp.alpha.search"] == new McpToolMapping("alpha", "search"), "Alpha public name maps to its server and original name.");
        Assert(result.Mappings["mcp.beta.search"] == new McpToolMapping("beta", "search"), "Beta public name maps to its server and original name.");
    }

    private static void DuplicateToolNameRejectsWholeServerGroup()
    {
        var result = McpToolCatalog.Create(new[]
        {
            Tool("alpha", "search", "First"),
            Tool("alpha", "search", "Duplicate"),
            Tool("alpha", "status", "Also omitted"),
            Tool("beta", "search", "Kept")
        });

        Assert(result.RejectedServers.Contains("alpha"), "Server with duplicate original names is rejected.");
        Assert(result.Items.Count == 1 && result.Items[0].Name == "mcp.beta.search", "All entries from rejected server are omitted, other servers remain.");
        Assert(result.Mappings.Count == 1 && result.Mappings.ContainsKey("mcp.beta.search"), "Mappings omit the entire rejected server group.");
    }

    private static void InvalidIdentifiersAreNotRenamed()
    {
        var result = McpToolCatalog.Create(new[]
        {
            Tool("BadServer", "valid", "Uppercase server"),
            Tool("good", "BadTool", "Uppercase tool"),
            Tool("good", "bad-name", "Punctuation"),
            Tool("good", "valid", "Valid")
        });

        Assert(result.Items.Count == 1 && result.Items[0].Name == "mcp.good.valid", "Invalid casing and characters are rejected, not normalized into names.");
        Assert(result.Mappings.Count == 1 && result.Mappings.ContainsKey("mcp.good.valid"), "No mapping is produced for invalid identifiers.");
    }

    private static void SchemasAreDeepCloned()
    {
        var source = JsonNode.Parse("""{"type":"object","properties":{"query":{"type":"string"}}}""")!;
        var result = McpToolCatalog.Create(new[] { ("alpha", "search", "Search", source) });
        var catalogSchema = result.Items.Single().InputSchema;

        Assert(!ReferenceEquals(source, catalogSchema), "Catalog schema root must not share the source node.");
        Assert(!ReferenceEquals(source["properties"], catalogSchema["properties"]), "Catalog schema descendants must be cloned, not shared.");
        catalogSchema["properties"]!["query"]!["type"] = "integer";
        Assert(source["properties"]!["query"]!["type"]!.GetValue<string>() == "string", "Mutating catalog schema must not mutate source schema.");
    }

    private static (string ServerId, string OriginalToolName, string Description, JsonNode InputSchema) Tool(string server, string name, string description) =>
        (server, name, description, JsonNode.Parse("{\"type\":\"object\"}")!);

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}