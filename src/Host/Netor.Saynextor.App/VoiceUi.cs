using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Netor.EventHub;
using Netor.EventHub.Interfaces;
using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow
{
    private VoiceSession _voice = null!;
    private VoiceView _snapshot = null!;
    private UsageRecorder _usage = null!;
    // Resident tools (mcp) are started at host startup so their catalog is ready before any session.
    private ToolRegistry _tools = null!;
    private int _page, _generation, _refreshPending;
    private TextBlock? _meter;
    private bool _closing;
    private Plugin? _validated;
    private JsonObject? _config;
    private Plugin? SelectedProvider => _catalog.For("provider").SingleOrDefault(p => p.Id == Prefs.ProviderId);
    private readonly CancellationTokenSource _window = new();
    private readonly HashSet<Task> _operations = new();

    private string StateLabel => _snapshot.State switch
    {
        "starting" => "启动中", "stopping" => "挂断中", "recovering" => "恢复中",
        _ => Poses[(int)_pose]
    };
    private string ConnectionLabel => _snapshot.Connection switch
    {
        "connecting" => "连接中", "connected" => "已连接", "failed" => "连接失败",
        "reconnecting" => "重连中", _ => "未连接"
    };

    private void UpdateLevel()
    {
        if (_meter != null) _meter.Text = Idle ? _wakeState : $"麦克风音量 · {_snapshot.Level:P0}";
    }

    private void BindVoice()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEventHub();
        var provider = services.BuildServiceProvider();
        _voice = new(provider.GetRequiredService<IPublisher>());
        _tools = new ToolRegistry(message => Dispatcher.UIThread.Post(() => _notice.Text = message));
        _tools.Changed += id => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && !_reloadingTools && _page == PageTools && Prefs.EnabledTools.Contains(id))
                Navigate(PageTools);
        });
        _voice.Registry = _tools;
        _snapshot = _voice.Current;
        _usage = new UsageRecorder(AppContext.BaseDirectory);
        var bus = provider.GetRequiredService<ISubscriber>();
        var subscription = bus.Subscribe<VoiceView>(VoiceSession.Topic, (_, view) =>
        {
            _usage.Provider(Prefs.ProviderId);   // cheap set; the recorder reads it when a session starts
        _usage.Observe(view);   // synchronous, lock-only, never blocks the publisher
            if (Interlocked.Exchange(ref _refreshPending, 1) == 0) Dispatcher.UIThread.Post(RefreshVoice);
            return Task.FromResult(false);
        });
        // Showing a hidden window must not start another capture or animation.
        bool initialized = false;
        Opened += (_, _) =>
        {
            if (_closing || initialized) return;
            initialized = true;
            InitializeTray();
            SelectAnimation(Prefs.AnimationId);
            StartResidentTools();
            if (_capture == null && Idle) Listen();
        };
        bool complete = false;
        Closing += async (_, args) =>
        {
            if (complete) return;
            args.Cancel = true;
            if (_closing) return;
            var userClose = !exitRequested && args.CloseReason == WindowCloseReason.WindowClosing;
            if (background.Close(userClose, userClose && CanHideToTray()) == CloseDisposition.Hide)
            {
                StopTest();
                Hide();
                return;
            }
            _closing = true;
            // Leave Closing before initiating final Close, even if all work is synchronous.
            await Task.Yield();
            var failed = false;
            void Cleanup(Action action)
            {
                try { action(); }
                catch (Exception) { failed = true; }
            }
            async Task Drain(Func<Task> action)
            {
                try { await action(); }
                catch (Exception) { failed = true; }
            }
            Cleanup(DisposeTray);
            Cleanup(() => IsEnabled = false);
            Cleanup(CancelCapture);
            Cleanup(_window.Cancel);
            Cleanup(() => _tools.Dispose());
            // Independent cleanup: a failed device release must not strand a plugin.
            await Task.WhenAll(Drain(() => _released), Drain(_voice.StopAsync),
                Drain(() => SwitchAnimation(null)), Drain(() => Task.WhenAll(_operations.ToArray())));
            Cleanup(() => bus.Unsubscribe(subscription));
            await Drain(() => provider.DisposeAsync().AsTask());
            _config = null;
            complete = true;
            Close();
            if (Avalonia.Application.Current?.ApplicationLifetime is
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime lifetime)
                lifetime.Shutdown(failed || animationExitUnconfirmed ? 1 : 0);
        };
    }

    // Resident plugins run from startup, not per session: a session's first tools snapshot is complete.
    internal void StartResidentTools()
    {
        foreach (var tool in _catalog.For("tools"))
            if (Prefs.EnabledTools.Contains(tool.Id)) _tools.Start(tool);
    }

    private void RefreshVoice()
    {
        Interlocked.Exchange(ref _refreshPending, 0);
        if (_closing) return;
        var last = _snapshot;
        _snapshot = _voice.Current;
        if (last.Revision != _snapshot.Revision && Idle && _capture == null) Listen();
        _pose = _snapshot.State switch
        {
            "speaking" => VoicePose.Speaking, "thinking" => VoicePose.Thinking,
            "listening" => VoicePose.Listening, _ => VoicePose.Idle
        };
        if (last.State != _snapshot.State || last.Connection != _snapshot.Connection || last.Note != _snapshot.Note)
        {
            UpdateTray();
            if (_page is PageOverview or PageProvider or PageTools or PageAnimation) Navigate(_page);
            // A finished session lands in usage.jsonl; let the today view pick it up immediately.
            else if (_page == PageUsage && last.State != "idle" && _snapshot.State == "idle") Navigate(_page);
            if (last.State != "idle" && _snapshot.State == "idle") _toolCounts.Clear();
        }
        else UpdateLevel();
    }
}
