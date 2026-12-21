using System.Text.Json.Nodes;
using Netor.Saynextor.PluginRuntime;

namespace Netor.Saynextor.App;

// Short-lived handshake probe: start a tools plugin, read its first tools.catalog
// item count, then shut it down. Mirrors what ToolScope does at session start,
// without opening a voice session. Returns null when the plugin never reports a
// catalog within the deadline (UI shows "未知" rather than guessing).
internal static class ToolProbe
{
    private static readonly TimeSpan CatalogDeadline = TimeSpan.FromSeconds(12);

    public static async Task<int?> CountAsync(Plugin plugin, CancellationToken token)
    {
        var count = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(CatalogDeadline);
        PluginPeer? peer = null;
        try
        {
            peer = await PluginPeer.OpenAsync(plugin, (frame, ct) =>
            {
                if (frame["name"]?.GetValue<string>() == "tools.catalog" &&
                    frame["payload"] is JsonObject payload &&
                    payload["revision"] is JsonValue revision &&
                    revision.TryGetValue<long>(out var rev) &&
                    payload["items"] is JsonArray items)
                {
                    count.TrySetResult(items.Count);
                    return Task.FromResult(new JsonObject { ["revision"] = rev });
                }
                throw new RpcFault("unsupported_method");
            }, token: deadline.Token);
            await Task.WhenAny(count.Task, peer.Exited.WaitAsync(deadline.Token));
            if (!count.Task.IsCompleted) return null;
            return count.Task.Result;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (peer != null)
            {
                // DisposeAsync sends plugin.shutdown and waits up to 3s for exit.
                try { await peer.DisposeAsync(); } catch (Exception) { }
            }
        }
    }
}
