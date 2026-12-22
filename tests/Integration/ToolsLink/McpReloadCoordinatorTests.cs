using System.Text.Json;
using System.Text.Json.Nodes;
using Netor.Saynextor.Tools.Mcp;

internal sealed class McpReloadCoordinatorTests : IMcpToolSession
{
    public Task<JsonDocument> CallToolAsync(string toolName, JsonObject arguments, CancellationToken token = default)
    {
        if (toolName != "echo") throw new InvalidDataException();
        return Task.FromResult(JsonDocument.Parse("{\"result\":42}"));
    }

    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "mcp-swap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new McpConfigStore(root);
            store.Write(new McpConfig { Id = "demo", DisplayName = "Demo", Command = "unused" });
            var catalog = McpToolCatalog.Create([("demo", "echo", "Echo", JsonNode.Parse("{\"type\":\"object\"}")!)]);
            McpCatalogCache.Save(root, "demo", 1, catalog.Items);
            int disposed = 0, published = 0;
            var router = new McpToolRouter(catalog, new Dictionary<string, IMcpToolSession> { ["demo"] = new McpReloadCoordinatorTests() });
            await using (var coordinator = new McpReloadCoordinator(store,
                (_, _) => Task.FromResult(new McpReloadCoordinator.ServerHandle(catalog, router, () => disposed++)),
                (_, _, _) => { published++; return Task.FromResult(true); }, _ => { }, cacheRoot: root))
            {
                await coordinator.ReloadConfigAsync();
                if (!await coordinator.ApplyAsync() || !coordinator.ActiveServers["demo"].FromCache) throw new Exception("seed");
                if (!await coordinator.ApplyAsync() || coordinator.ActiveServers["demo"].FromCache) throw new Exception("connect");
                using var response = await coordinator.ActiveServers["demo"].Router.InvokeAsync(catalog.Items.Single().Name, new());
                if (response.RootElement.GetProperty("result").GetInt32() != 42 || disposed != 0 || published != 1)
                    throw new Exception("live handle ownership");
            }
            if (disposed != 1) throw new Exception("shutdown");
            Console.WriteLine("PASS cached MCP -> identical live catalog -> invoke -> dispose once");
        }
        finally { Directory.Delete(root, true); }
    }
}
