using Netor.Saynextor.Core;

namespace Netor.Saynextor.Providers.Aliyun;

// A voice sample that uses the live session path, so what the user hears is exactly
// what a conversation will sound like: same endpoint, same model, same voice.
internal sealed partial class Live
{
    public async Task<int> Sample()
    {
        var text = sampleText is { Length: > 0 } s ? s : "你好，我是你的语音助手 Saynextor，很高兴为您服务。";
        stop.CancelAfter(20000);
        try
        {
            await Initialize(stop.Token);
            active = true;
            Phase(VoiceStage.Welcome);
            await Control(new()
            {
                ["type"] = "conversation.item.create",
                ["item"] = new JsonObject
                {
                    ["type"] = "message", ["role"] = "user",
                    ["content"] = new JsonArray((JsonNode)new JsonObject
                    {
                        ["type"] = "input_text",
                        ["text"] = "（系统指令：这是一次音色试听。请一字不差地朗读下面这句话，不要添加任何其他内容。）" + text
                    })
                }
            }, stop.Token);
            await Control(new() { ["type"] = "response.create" }, stop.Token);
            Phase(VoiceStage.WelcomeSent);
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                pending ??= Receive();
                if (pending.IsCompleted) await Handle(await Next(stop.Token));
                await Progress();
                // The run retires once generation is done and the queue has drained.
                if (retired.Count != 0) break;
                if (pending != null) await Task.Delay(4, stop.Token);
            }
        }
        catch { return 5; }
        finally
        {
            try { await Finish(); }
            finally { ws.Dispose(); audio.Dispose(); }
        }
        return 0;
    }
}
