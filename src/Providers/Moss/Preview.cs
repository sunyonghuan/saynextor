using System.Buffers.Binary;

namespace Netor.Seenextor.Providers.Moss;

internal sealed partial class Program
{
    private Task preview = Task.CompletedTask;

    private void CancelPreview()
    {
        foreach (var r in requests.Values)
            if (r.Name == "provider.voices.preview" && !r.Done.Task.IsCompleted) r.Cancel();
    }

    // Standalone process: the host starts it and returns immediately, so playback is
    // never cut short by an RPC deadline and never blocks the settings UI.
    public static async Task<int> PreviewOnce()
    {
        JsonObject config;
        try
        {
            config = await Task.Run(() => Lines(true).First()).WaitAsync(TimeSpan.FromSeconds(5));
            if (config["apiKey"]?.GetValue<string>() is not { Length: > 0 } ||
                config["voiceId"]?.GetValue<string>() is not { Length: > 0 } ||
                config.Count != 2) return 2;
        }
        catch { return 2; }
        try
        {
            using var content = new System.Net.Http.StringContent(
                new JsonObject
                {
                    ["model"] = "moss-tts-1.5-flash",
                    ["input"] = "你好，我是你的语音助手，很高兴为你朗读这一小段示例。",
                    ["voice_id"] = config["voiceId"]!.GetValue<string>(),
                    ["response_format"] = "pcm"
                }.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            using var post = new HttpRequestMessage(HttpMethod.Post, "https://api.mosi.cn/v1/audio/speech") { Content = content };
            post.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", config["apiKey"]!.GetValue<string>());
            using var response = await DirectoryClient.SendAsync(post);
            if (!response.IsSuccessStatusCode) return 3;
            byte[] pcm = await response.Content.ReadAsByteArrayAsync();
            if (pcm.Length == 0 || pcm.Length % 2 != 0) return 4;
            // Same output path as a live session: the device opens at the default 48 kHz.
            // Forcing 24 kHz here doubled the playback duration and dropped the pitch.
            using var audio = new Audio();
            audio.Start(playbackOnly: true);
            audio.Play(pcm);
            while (audio.Remaining != 0) await Task.Delay(20);
            await Task.Delay(45);
            return 0;
        }
        catch { return 5; }
    }
}
