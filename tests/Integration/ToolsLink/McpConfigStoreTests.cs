using Netor.Saynextor.Tools.Mcp;

public static class McpConfigStoreTests
{
    public static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "mcp-config-store-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new McpConfigStore(root);
            string directory = Path.Combine(root, "data", "mcp");
            File.WriteAllText(Path.Combine(directory, "broken.json"), "{ not-json");
            File.WriteAllText(Path.Combine(directory, "other.json"), """
                { "Version": 1, "Id": "actual", "DisplayName": "Actual", "Enabled": true,
                  "Transport": "stdio", "Command": "cmd" }
                """);
            File.WriteAllText(Path.Combine(directory, "secret.json"), """
                { "Version": 1, "Id": "secret", "DisplayName": "Secret", "Enabled": true,
                  "Transport": "stdio", "Command": "cmd", "Environment": { "TOKEN": "super-secret-token" } }
                """);

            store.Write(Config("good", "Good"));
            var loaded = store.LoadAll();
            Assert(loaded.Count == 2 && loaded.Any(config => config.Id == "good") && loaded.Any(config => config.Id == "secret"), "Valid good.json and secret.json are loaded while invalid files are isolated.");

            Assert(store.LastLoadDiagnostics.Any(d => d.ErrorCode == "invalid_json" && d.FileName == "broken.json"), "Bad JSON diagnostic is recorded.");
            Assert(store.LastLoadDiagnostics.Any(d => d.ErrorCode == "identity_mismatch" && d.FileName == "other.json"), "ID/filename mismatch is diagnosed.");
            Assert(store.LastLoadDiagnostics.All(d => !d.ToString()!.Contains("super-secret-token", StringComparison.Ordinal)), "Sensitive values do not appear in diagnostics.");

            File.Delete(Path.Combine(directory, "broken.json"));
            File.Delete(Path.Combine(directory, "other.json"));
            File.Delete(Path.Combine(directory, "secret.json"));
            File.Delete(Path.Combine(directory, "good.json"));
            var first = Config("alpha", "First");
            store.Write(first);
            Assert(store.LoadAll().Single().DisplayName == "First", "Write then reload persists configuration.");
            store.Write(Config("alpha", "Updated"));
            Assert(store.LoadAll().Count == 1 && store.LoadAll().Single().DisplayName == "Updated", "Write with same ID updates item.");
            store.Write(Config("beta", "Second"));
            Assert(store.Delete("alpha"), "Delete reports successful removal.");
            Assert(store.LoadAll().Single().Id == "beta", "Delete removes only the specified item.");
            Assert(!store.Delete("alpha"), "Delete missing item returns false.");

            bool rejected = false;
            try { store.Write(Config("bad id", "Invalid")); }
            catch (ArgumentException) { rejected = true; }
            Assert(rejected, "Invalid configuration is rejected by Write.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static McpConfig Config(string id, string name) => new()
    {
        Id = id,
        DisplayName = name,
        Command = "example-command"
    };

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
