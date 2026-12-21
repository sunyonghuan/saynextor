using Netor.Saynextor.Core;

namespace Netor.Saynextor.Providers.Moss;

// A voice sample that uses the live session path, so what the user hears is exactly
// what a conversation will sound like: same endpoint, same model, same change_voice.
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
                ["action"] = "response.create",
                ["event_id"] = "sample-" + Guid.NewGuid().ToString("N"),
                ["response"] = new JsonObject { ["speech"] = text, ["interrupt"] = false }
            }, stop.Token);
            Phase(VoiceStage.WelcomeSent);
            while (!closed && !closing)
            {
                stop.Token.ThrowIfCancellationRequested();
                pending ??= Receive();
                if (pending.IsCompleted) await Handle(await Next(stop.Token));
                await Progress();
                // The run retires once every chunk has been played and acknowledged.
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
