namespace Netor.Saynextor.Providers.Local.Runtime;

// Only the host executes tools. The model must match both fields of a registered descriptor.
internal sealed class HostTools(string sid, Func<ToolDirectory?> current,
    Func<string, JsonObject, int, CancellationToken, Task<JsonElement>> ask)
{
    // 长任务可能包含数分钟以上的工具执行，工具调用超时放宽到 24 小时。
    private const int ToolBudgetMs = 86_400_000;

    public ToolDirectory? Snapshot => current();

    public async Task<JsonObject> InvokeAsync(ToolDirectory? snapshot, JsonObject call, CancellationToken token)
    {
        string id = call.Need("toolId"), alias = call.Need("name"), callId = call.Need("callId");
        string text;
        bool success = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (snapshot == null || id != "host." + alias || !snapshot.Names.TryGetValue(id, out var qualified))
                throw new Fault("tool_not_found");
            if (current()?.Names.GetValueOrDefault(id) != qualified) throw new Fault("tool_disabled");
            var value = await ask(sid, new()
            {
                ["name"] = qualified, ["callId"] = callId, ["arguments"] = call["arguments"]!.DeepClone()
            }, ToolBudgetMs, token);
            text = value.GetRawText();
            success = true;
        }
        catch (Fault fault) { text = fault.Message; }
        return new()
        {
            ["type"] = "tool_result", ["callId"] = callId, ["toolId"] = id, ["success"] = success,
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text })
        };
    }
}
