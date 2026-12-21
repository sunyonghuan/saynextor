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
        Assert(result.Mappings["mcp_5_alpha_search"] == new McpToolMapping("alpha", "search"), "Alpha public name maps to its server and original name.");
        Assert(result.Mappings["mcp_4_beta_search"] == new McpToolMapping("beta", "search"), "Beta public name maps to its server and original name.");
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
        Assert(result.Items.Count == 1 && result.Items[0].Name == "mcp_4_beta_search", "All entries from rejected server are omitted, other servers remain.");
        Assert(result.Mappings.Count == 1 && result.Mappings.ContainsKey("mcp_4_beta_search"), "Mappings omit the entire rejected server group.");
    }

    private static void InvalidIdentifiersAreNotRenamed()
    {
        var result = McpToolCatalog.Create(new[]
        {
            Tool("1bad", "valid", "Leading digit server"),
            Tool("Good_Server", "valid", "Uppercase and underscore server"),
            Tool("good", "bad.name", "Dot tool"),
            Tool("good", "bad name", "Space tool"),
            Tool("good", "1bad", "Leading digit tool"),
            Tool("", "valid", "Empty server"),
            Tool("good", "", "Empty tool"),
            Tool("good", "valid", "Valid"),
            Tool("my-server", "Valid_Tool", "Hyphenated server with mixed-case tool")
        });

        Assert(result.Items.Count == 2, "Only valid ASCII identifiers are accepted; invalid identifiers are rejected, not normalized into names.");
        Assert(result.Items.Any(item => item.Name == "mcp_4_good_valid"), "Lowercase valid identifier is accepted.");
        Assert(result.Items.Any(item => item.Name == "mcp_9_my_server_Valid_Tool"), "A hyphenated server id is encoded while the tool name keeps its exact casing.");
        Assert(result.Mappings.Count == 2, "No mapping is produced for invalid identifiers.");
        Assert(result.Mappings["mcp_4_good_valid"] == new McpToolMapping("good", "valid"), "Valid lowercase mapping matches original identifiers.");
        Assert(result.Mappings["mcp_9_my_server_Valid_Tool"] == new McpToolMapping("my-server", "Valid_Tool"), "Hyphenated server mapping restores the original server id.");
        Assert(McpToolCatalog.DecodePublicLocal("mcp_9_my_server_Valid_Tool") == ("my-server", "Valid_Tool"), "The encoded local name decodes back to the original pair even though the tool name contains underscores.");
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