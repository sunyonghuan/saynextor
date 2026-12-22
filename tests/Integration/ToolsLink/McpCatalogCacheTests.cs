using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Netor.Saynextor.Tools.Mcp;

public static class McpCatalogCacheTests
{
    public static void Run()
    {
        SaveThenLoadRoundTrips();
        RemoveDropsOnlyOneServer();
        CorruptFileLoadsAsNull();
        InvalidEntriesAreSkipped();
        MissingFileLoadsAsNull();
    }

    private static void SaveThenLoadRoundTrips()
    {
        using var dir = new TempDir();
        var items = new[]
        {
            new McpToolCatalogItem("mcp_8_connapse_search", "Search", JsonNode.Parse("""{"type":"object"}""")!),
            new McpToolCatalogItem("mcp_8_connapse_list", "List", JsonNode.Parse("""{"type":"object","properties":{"q":{"type":"string"}}}""")!)
        };
        McpCatalogCache.Save(dir.Path, "connapse", 3, items);
        var loaded = McpCatalogCache.Load(dir.Path, "connapse");
        Assert(loaded is not null, "A saved catalog must load back.");
        Assert(loaded!.Revision == 3, "Revision round-trips.");
        Assert(loaded.Items.Count == 2, "All items round-trip.");
        Assert(loaded.Items[1].InputSchema["properties"]!["q"]!["type"]!.GetValue<string>() == "string", "Schema survives the round trip.");
        Assert(!ReferenceEquals(loaded.Items[0].InputSchema, items[0].InputSchema), "Loaded schema must not alias the saved instance.");
    }

    private static void RemoveDropsOnlyOneServer()
    {
        using var dir = new TempDir();
        McpCatalogCache.Save(dir.Path, "a", 1, [new("mcp_1_a_x", "x", JsonNode.Parse("""{"type":"object"}""")!)]);
        McpCatalogCache.Save(dir.Path, "b", 2, [new("mcp_1_b_y", "y", JsonNode.Parse("""{"type":"object"}""")!)]);
        McpCatalogCache.Remove(dir.Path, "a");
        Assert(McpCatalogCache.Load(dir.Path, "a") is null, "Removed server must be gone.");
        Assert(McpCatalogCache.Load(dir.Path, "b") is { Revision: 2 }, "Other servers stay.");
        McpCatalogCache.Remove(dir.Path, "never-existed");
        Assert(McpCatalogCache.Load(dir.Path, "b") is not null, "Removing an unknown id is a no-op.");
    }

    private static void CorruptFileLoadsAsNull()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.GetDirectoryName(McpCatalogCache.PathFor(dir.Path))!);
        File.WriteAllText(McpCatalogCache.PathFor(dir.Path), "{ not json", new System.Text.UTF8Encoding(false));
        Assert(McpCatalogCache.Load(dir.Path, "a") is null, "A corrupt cache must not throw.");
        McpCatalogCache.Save(dir.Path, "a", 1, []);
        Assert(McpCatalogCache.Load(dir.Path, "a") is { Items.Count: 0 }, "Save overwrites a corrupt file.");
    }

    private static void InvalidEntriesAreSkipped()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.GetDirectoryName(McpCatalogCache.PathFor(dir.Path))!);
        File.WriteAllText(McpCatalogCache.PathFor(dir.Path), """
            {"s":{"Revision":1,"Items":[{"Name":"bad name","Description":"d","InputSchema":{"type":"object"}},
             {"Name":"ok_tool","Description":"d","InputSchema":{"type":"object"}},
             {"Name":"no_schema","Description":"d"}]}}
            """, new System.Text.UTF8Encoding(false));
        var loaded = McpCatalogCache.Load(dir.Path, "s");
        Assert(loaded is { Items.Count: 1 } && loaded.Items[0].Name == "ok_tool", "Only publishable, schema-bearing entries load.");
        Assert(McpCatalogCache.Load(dir.Path, "s")!.Revision == 1, "Revision is kept even when entries are skipped.");
    }

    private static void MissingFileLoadsAsNull()
    {
        using var dir = new TempDir();
        Assert(McpCatalogCache.Load(dir.Path, "x") is null, "No file means no cache.");
        Assert(McpCatalogCache.Load(Path.Combine(dir.Path, "no", "such", "dir"), "x") is null, "A missing directory is not an error.");
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mcp-cache-" + Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
