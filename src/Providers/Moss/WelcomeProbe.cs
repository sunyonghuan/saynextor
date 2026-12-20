namespace Netor.Seenextor.Providers.Moss;

internal sealed partial class Live
{
    private JsonObject? probe;
    private int chunkSent;

    public static async Task<int> WelcomeOnce()
    {
        JsonObject config;
        try
        {
            config = await Task.Run(() => Program.Lines(true).Single()).WaitAsync(TimeSpan.FromSeconds(5));
            if (!config.ContainsKey("apiKey") || config.Any(pair => pair.Key is not ("apiKey" or "voiceId"))) return 2;
            Config(new() { ["config"] = config.DeepClone() });
        }
        catch { return 2; }
        using var request = new Request(new()
        {
            ["timeoutMs"] = 15000, ["payload"] = new JsonObject { ["config"] = config }
        }, _ => { });
        return await new Live(request, (_, _, _) => { }).Probe();
    }

    private async Task<int> Probe()
    {
        probe = new() { ["closeSent"] = false, ["completedSent"] = false };
        string stage = "output";
        long bytes = 0, firstMs = -1;
        int frames = 0, firstBytes = 0;
        uint peak = 0;
        bool success = false;
        stop.CancelAfter(15000);
        try
        {
            audio.Start(playbackOnly: true);
            stage = "attach";
            await Initialize(stop.Token);
            active = true;
            stage = "welcome";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Welcome(stop.Token);
            probe["welcomeSent"] = true;
            stage = "receive";
            while (!closed && !closing)
            {
                stop.Token.ThrowIfCancellationRequested();
                pending ??= Receive();
                if (pending.IsCompleted)
                {
                    var packet = await Next(stop.Token);
                    var elapsed = clock.ElapsedMilliseconds;
                    await Handle(packet);
                    if (packet.Audio is { } pcm)
                    {
                        if (frames++ == 0) { firstMs = elapsed; firstBytes = pcm.Length; }
                        bytes += pcm.Length;
                        peak = Math.Max(peak, audio.Remaining);
                    }
                }
                await Progress();
                if (retired.Count != 0)
                {
                    success = frames > 0 && frames == chunkSent && probe["completedSent"]!.GetValue<bool>();
                    stage = success ? "finished" : "incomplete";
                    break;
                }
                if (pending != null) await Task.Delay(4, stop.Token);
            }
        }
        catch (Exception ex)
        {
            probe["failure"] = ex switch
            {
                OperationCanceledException => "timeout",
                System.Net.WebSockets.WebSocketException => "websocket",
                HttpRequestException => "http",
                Fault => "provider",
                _ => "internal"
            };
            if (ws.HttpStatusCode is { } status) probe["httpStatus"] = (int)status;
        }
        finally
        {
            probe["timeout"] = stop.IsCancellationRequested;
            if (active) probe["queueBeforeDispose"] = audio.Remaining;
            try { await Finish(); }
            finally { ws.Dispose(); audio.Dispose(); }
        }
        probe["stage"] = stage;
        probe["voiceConfirmed"] = voiceConfirmed;
        probe["firstMs"] = firstMs;
        probe["firstBytes"] = firstBytes;
        probe["frames"] = frames;
        probe["pcmBytes"] = bytes;
        probe["peakQueued"] = peak;
        probe["chunksSent"] = chunkSent;
        probe["remoteClosed"] = closed;
        probe["usageReceived"] = Usage != null;
        Console.WriteLine(probe.ToJsonString());
        stop.Dispose();
        return success && closed ? 0 : 5;
    }
}
