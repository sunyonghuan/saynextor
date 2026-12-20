using System.Text;
using System.Threading.Channels;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Netor.Seenextor.PluginRuntime;

namespace Netor.Seenextor.Animations.Atom;

public sealed class AtomApp : Application
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<AtomApp>()
        .UsePlatformDetect().StartWithClassicDesktopLifetime(args);

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var pipe = new AtomPipe();
            var window = new AtomWindow(pipe);
            desktop.MainWindow = window;
            _ = Task.Run(async () =>
            {
                var exitCode = 0;
                try { await pipe.Run(); }
                catch (Exception) { exitCode = 1; }
                Dispatcher.UIThread.Post(() => desktop.Shutdown(exitCode));
            });
        }
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class AtomPipe
{
    private const long Max = 9007199254740991;
    private readonly AtomState model = new();
    private readonly Stream output = Console.OpenStandardOutput();
    private long sent, received;
    private string? pending, method;
    private volatile View? latest;
    internal View? Latest => latest;
    private JsonArray requested = AtomState.Topics;
    private readonly TaskCompletionSource subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource hello = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Channel<byte[]> replies = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(16)
        { SingleReader = true, SingleWriter = true });
    private int queuedBytes;

    private async Task Write()
    {
        await foreach (var bytes in replies.Reader.ReadAllAsync())
        {
            await Task.Run(() => { output.Write(bytes); output.Flush(); }).WaitAsync(TimeSpan.FromSeconds(2));
            Interlocked.Add(ref queuedBytes, -bytes.Length);
        }
    }

    internal async Task Run()
    {
        var writer = Write();
        var reader = Task.Run(() =>
        {
            Request("plugin.hello", new()
            {
                ["id"] = AnimationProfile.Id, ["role"] = "animation", ["version"] = typeof(AtomApp).Assembly.GetName().Version!.ToString(3),
                ["protocolMajor"] = 1, ["protocolMinor"] = 1, ["capabilities"] = new JsonArray("events.initialSnapshot")
            });
            return JsonLines.Read(Console.OpenStandardInput(), Route, CancellationToken.None);
        });
        foreach (var stage in new[] { hello.Task, subscribed.Task })
        {
            var finished = await Task.WhenAny(reader, writer, stage).WaitAsync(TimeSpan.FromSeconds(5));
            if (finished != stage) break;
        }
        if (await Task.WhenAny(reader, writer) == writer) await writer;
        await reader;
        replies.Writer.TryComplete();
        await writer;
    }

    // Only the reader sends. Replies are bounded control frames, never UI work.
    private string Send(JsonObject frame)
    {
        if (++sent > Max) throw new InvalidDataException();
        var id = $"p:{sent}";
        frame["id"] = id;
        var bytes = Encoding.UTF8.GetBytes(frame.ToJsonString() + "\n");
        if (bytes.Length > 1048577) throw new InvalidDataException();
        if (Interlocked.Add(ref queuedBytes, bytes.Length) > 2 * 1048576 || !replies.Writer.TryWrite(bytes))
            throw new InvalidDataException();
        return id;
    }

    private void Request(string name, JsonObject payload)
    {
        method = name;
        pending = Send(new() { ["kind"] = "command", ["name"] = name, ["timeoutMs"] = 5000, ["payload"] = payload });
    }

    private bool Route(JsonObject frame)
    {
        var id = frame["id"]!.GetValue<string>();
        var kind = frame["kind"]!.GetValue<string>();
        var name = frame["name"]!.GetValue<string>();
        var body = frame["payload"]!.AsObject();
        if (id.Length < 3 || !long.TryParse(id.AsSpan(2), out long number) || number <= received ||
            number > Max || id != $"h:{number}" || name.Length == 0 ||
            frame.ContainsKey("replyTo") != (kind is "result" or "error") ||
            frame.ContainsKey("seq") != (kind == "event") || frame.ContainsKey("timeoutMs") != (kind == "command"))
            throw new InvalidDataException();
        received = number;
        if (kind == "result")
        {
            if (pending == null || frame["replyTo"]!.GetValue<string>() != pending || name != method ||
                frame.ContainsKey("sessionId")) throw new InvalidDataException();
            pending = null;
            if (name == "plugin.hello")
            {
                if (string.IsNullOrWhiteSpace(body["instanceId"]?.GetValue<string>()) ||
                    body["protocolMajor"]!.GetValue<int>() != 1 || body["protocolMinor"]!.GetValue<int>() is < 0 or > 1 ||
                    body["capabilities"] is not JsonArray caps || caps.Any(c => c?.GetValue<string>() != "events.initialSnapshot")) throw new InvalidDataException();
                if (body["protocolMinor"]!.GetValue<int>() == 1) requested = AtomState.FeedbackTopics;
                hello.TrySetResult();
                Request("events.subscribe", new() { ["topics"] = requested.DeepClone() });
            }
            else
            {
                var topics = body["topics"]!.AsArray();
                if (topics.Count != requested.Count || !requested.All(t => topics.Any(n => JsonNode.DeepEquals(t, n))))
                    throw new InvalidDataException();
                model.Restore(body);
                latest = model.Current;
                subscribed.TrySetResult();
            }
            return true;
        }
        if (!hello.Task.IsCompleted) throw new InvalidDataException();
        if (kind == "event")
        {
            if (name == "rpc.cancel") return true;
            if (!subscribed.Task.IsCompleted || !requested.Any(t => t!.GetValue<string>() == name))
                throw new InvalidDataException();
            model.Accept(frame);
            latest = model.Current;
            return true;
        }
        if (kind != "command" || frame["timeoutMs"]!.GetValue<int>() is < 1 or > 120000)
            throw new InvalidDataException();
        var supported = name is "plugin.ping" or "plugin.shutdown";
        var reply = new JsonObject { ["kind"] = supported ? "result" : "error", ["replyTo"] = id,
            ["name"] = name, ["payload"] = supported ? new JsonObject() : new JsonObject
            {
                ["code"] = "unsupported_method", ["message"] = "unsupported_method",
                ["retryable"] = false, ["details"] = new JsonObject()
            } };
        if (frame["sessionId"] is { } sid) reply["sessionId"] = sid.DeepClone();
        Send(reply);
        return name != "plugin.shutdown";
    }
}
