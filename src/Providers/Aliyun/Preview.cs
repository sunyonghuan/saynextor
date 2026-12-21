namespace Netor.Saynextor.Providers.Aliyun;

internal sealed partial class Program
{
    private Task preview = Task.CompletedTask;

    private void CancelPreview()
    {
        foreach (var r in requests.Values)
            if (r.Name == "provider.voices.preview" && !r.Done.Task.IsCompleted) r.Cancel();
    }

    // Standalone process: the host starts it and returns immediately, so playback is
    // never cut short by an RPC deadline and never blocks the settings UI. The sample
    // goes through the exact live path: same endpoint, same session.update voice.
    public static async Task<int> PreviewOnce()
    {
        JsonObject config;
        try
        {
            config = await Task.Run(() => Lines(true).First()).WaitAsync(TimeSpan.FromSeconds(5));
            if (config["apiKey"]?.GetValue<string>() is not { Length: > 0 } ||
                config["voiceId"]?.GetValue<string>() is not { Length: > 0 } ||
                config.Any(pair => pair.Key is not ("apiKey" or "voiceId" or "model" or "welcomeText"))) return 2;
            Config(new() { ["config"] = config.DeepClone() });
        }
        catch { return 2; }
        using var request = new Request(new()
        {
            ["timeoutMs"] = 20000,
            ["payload"] = new JsonObject
            {
                ["mode"] = "voice", ["inputDeviceId"] = "default", ["outputDeviceId"] = "default",
                ["config"] = config.DeepClone()
            }
        }, _ => { });
        return await new Live(request, (_, _, _) => { }, "你好，我是你的语音助手 Saynextor，很高兴为您服务。").Sample();
    }
}
