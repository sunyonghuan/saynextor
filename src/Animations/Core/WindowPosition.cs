using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;

namespace Netor.Saynextor.Animations.Core;

// Persist the screen-pixel anchor, not the top left of the expanding caption.
internal sealed class WindowPosition(string id)
{
    // The host executable was renamed to Saynextor; keep the old probes so a leftover
    // Saynextor host still resolves the shared data/<id>/config.json location.
    private static bool BesideHost(string root) =>
        File.Exists(Path.Combine(root, OperatingSystem.IsWindows() ? "Saynextor.exe" : "Saynextor")) ||
        File.Exists(Path.Combine(root, "Saynextor.dll")) ||
        File.Exists(Path.Combine(root, OperatingSystem.IsWindows() ? "Saynextor.exe" : "Saynextor")) ||
        File.Exists(Path.Combine(root, "Saynextor.dll"));

    private readonly string file = BesideHost(AppContext.BaseDirectory)
        ? Path.Combine(AppContext.BaseDirectory, "data", id, "config.json")
        : Path.Combine(AppContext.BaseDirectory, "config.json");

    private JsonObject ReadConfig()
    {
        if (!File.Exists(file)) return new();
        return JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? new();
    }

    internal PixelPoint? Load()
    {
        try
        {
            if (ReadConfig()["position"] is JsonObject pos &&
                pos["x"] is JsonValue x && x.TryGetValue<int>(out var left) &&
                pos["y"] is JsonValue y && y.TryGetValue<int>(out var top))
                return new PixelPoint(left, top);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return null;
    }

    internal void Save(PixelPoint center)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            JsonObject config;
            try { config = ReadConfig(); }
            catch (JsonException) { config = new(); }
            config["position"] = new JsonObject { ["x"] = center.X, ["y"] = center.Y };
            File.WriteAllText(temp, config.ToJsonString());
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // A read-only installation must not interrupt the active session.
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}