using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Netor.EventHub;
using Netor.EventHub.Interfaces;
using Netor.Seenextor.Core;
using Netor.Seenextor.PluginRuntime;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    private VoiceSession _voice = null!;
    private VoiceView _snapshot = null!;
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
        _snapshot = _voice.Current;
        var bus = provider.GetRequiredService<ISubscriber>();
        var subscription = bus.Subscribe<VoiceView>(VoiceSession.Topic, (_, _) =>
        {
            if (Interlocked.Exchange(ref _refreshPending, 1) == 0) Dispatcher.UIThread.Post(RefreshVoice);
            return Task.FromResult(false);
        });
        Opened += (_, _) => { InitializeTray(); SelectAnimation(Prefs.AnimationId); if (_capture == null && Idle) Listen(); };
        bool complete = false;
        Closing += async (_, args) =>
        {
            if (complete) return;
            args.Cancel = true;
            var disposition = background.Close(!exitRequested && args.CloseReason == WindowCloseReason.WindowClosing,
                tray is { IsVisible: true } && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()));
            if (disposition == CloseDisposition.Ignore) return;
            if (disposition == CloseDisposition.Hide)
            {
                StopTest();
                Hide();
                return;
            }
            _closing = true;
            tray?.Dispose();
            tray = null;
            IsEnabled = false;
            CancelCapture();
            _window.Cancel();
            await _released;
            await Task.Yield();
            await _voice.StopAsync();
            await SwitchAnimation(null);
            await Task.WhenAll(_operations.ToArray());
            bus.Unsubscribe(subscription);
            await provider.DisposeAsync();
            _config = null;
            complete = true;
            Close();
        };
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
            if (_page <= 3) Navigate(_page);
        }
        else UpdateLevel();
    }
}
