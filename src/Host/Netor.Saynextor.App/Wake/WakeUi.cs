using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Netor.Saynextor.Core;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow
{
    // UI thread owns intent. Each replacement chains behind the previous worker's disposal.
    private CancellationTokenSource? _capture, _launch;
    private Task _released = Task.CompletedTask;
    private bool _testing;
    private TextBlock? _wakeLabel;
    private Button? _testButton;
    // 唤醒词测试按钮的动效：点击后变成均衡器并带外扩光环，与概述说话按钮同一套表现。
    private TalkHalo? _wakeHalo;
    private readonly ScaleTransform _wakeZoom = new(1, 1);
    private bool _wakeWasTesting;
    private bool WakeAnimate() => !_still && IsVisible && WindowState != WindowState.Minimized;
    private static readonly IBrush WakeInk = new SolidColorBrush(Color.Parse("#19152B"));
    private string _wakeState = "已释放", _testResult = "";
    // 语音设置页注册：测试结束时回传 (错误, 命中词)，用于输入框着色与 Toast。
    private Action<string?, string?>? _wakeTestDone;
    private bool Idle => !_closing && _launch == null && _voice.Current.State == "idle";

    private string WakeText => _testResult == "" && _wakeState == "已释放"
        ? "点击麦克风，测试当前唤醒词" : _testResult + _wakeState;

    private void WakeStatus(string state)
    {
        _wakeState = state;
        if (_closing) return;
        if (_page == 0 && Idle) UpdateLevel();
        if (_wakeLabel != null) _wakeLabel.Text = WakeText;
        if (_testButton != null)
        {
            var label = _testing ? "停止测试唤醒词" : "测试唤醒词";
            _testButton.Content = _testing
                ? new Equalizer(WakeAnimate, 16, WakeInk)
                : Ui.Glyph(Ui.Mic);
            _testButton.Background = new SolidColorBrush(Color.Parse(_testing ? "#FF868D" : "#99232838"));
            _testButton.BorderBrush = new SolidColorBrush(Color.Parse(_testing ? "#FF909C" : "#54CBD2E5"));
            Avalonia.Automation.AutomationProperties.SetName(_testButton, label);
            ToolTip.SetTip(_testButton, label);
            if (_testing != _wakeWasTesting)
            {
                _wakeWasTesting = _testing;
                if (WakeAnimate()) Pulse(_wakeZoom, 220, .16);
            }
            _wakeHalo?.Notify();
        }
        UpdateTray();
    }

    private void CancelCapture()
    {
        var old = _capture;
        _capture = null;
        old?.Cancel();
        _testing = false;
    }

    private void StopTest()
    {
        if (!_testing) return;
        _testResult = "";
        Listen();
    }

    private void Listen(string[]? trial = null)
    {
        CancelCapture();
        if (!Idle || (trial == null && !(Prefs.Standby && Prefs.WakeConsent)))
        {
            WakeStatus(Idle ? "已释放" : "唤醒暂停");
            return;
        }
        _testing = trial != null;
        var source = _capture = new CancellationTokenSource();
        WakeStatus("准备中");
        _released = CaptureAsync(_released, source, trial ?? Prefs.WakeWords, _testing);
    }

    private async Task CaptureAsync(Task previous, CancellationTokenSource source, string[] words, bool test)
    {
        await Task.Yield();
        string? hit = null, error = null;
        try
        {
            await previous;
            if (_capture != source) return;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(source.Token);
            if (test) budget.CancelAfter(TimeSpan.FromSeconds(15));
            void Progress(int seconds) => Dispatcher.UIThread.Post(() =>
            {
                if (_capture == source) WakeStatus(test ? $"聆听中 · {seconds} 秒" : "待机监听");
            });
            hit = await Task.Run(() => OfflineWake.Listen(words, test, seconds =>
            {
                if (test) budget.CancelAfter(Timeout.Infinite);
                Progress(seconds);
            }, budget.Token));
        }
        catch (OperationCanceledException) { error = "准备超时"; }
        catch (InvalidDataException e) { error = e.Message; }
        catch (Exception) { error = "唤醒不可用，请检查模型、原生库、麦克风及权限"; }
        finally { source.Dispose(); }
        if (_capture != source || _closing) return;
        _capture = null;
        _testing = false;
        if (test)
        {
            _testResult = (error ?? (hit == null ? "超时未匹配" : "✓ 匹配：" + hit)) + " · ";
            _wakeTestDone?.Invoke(error, hit);
            Listen();
        }
        else if (error != null) WakeStatus(error);
        else if (Idle && Prefs.Standby && Prefs.WakeConsent && !string.IsNullOrWhiteSpace(hit))
        {
            VoiceLog.Mark(VoiceStage.Wake);
            _voice.Events.WakeDetected();
            BeginVoice(true);
        }
    }

    private void Hangup()
    {
        _launch?.Cancel();
        _ = _voice.StopAsync();
    }

    private async void BeginVoice(bool automatic = false)
    {
        if (!Idle) return;
        if (_previewTask is { IsCompleted: false })
        {
            VoiceLog.Mark(VoiceStage.PreviewBusy);
            if (_meter != null) _meter.Text = "试听中，请稍后重试";
            if (automatic) { _voice.Events.ResetWake(); Listen(); }
            return;
        }
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
        _launch = attempt;
        string? failure = null;
        var provider = SelectedProvider;
        CancelCapture();
        WakeStatus("启动中");
        if (_page == 0) Navigate(0);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _operations.Add(done.Task);
        try
        {
            await _released;
            VoiceLog.Mark(VoiceStage.Released);
            if (attempt.IsCancellationRequested || provider != SelectedProvider || _voice.Current.State != "idle") return;
            if (provider != null && provider == _validated && _config != null)
            {
                VoiceLog.Mark(VoiceStage.ConfigReady);
                await _voice.StartAsync(provider, _config, _catalog.For("tools").Where(t => Prefs.EnabledTools.Contains(t.Id)).ToArray());
            }
            else if (provider != null && IsBundledMoss(provider) && Prefs.Voice.TryGetValue(provider.Id, out var saved) && !string.IsNullOrWhiteSpace(saved?.ApiKey))
                await RestoreAndStart(provider, saved, attempt.Token);
            else
            {
                VoiceLog.Mark(VoiceStage.ConfigMissing, "invalid_argument");
                failure = "当前目录未配置语音，请在供应商页校验并保存";
                if (!automatic) Navigate(1);
            }
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { VoiceLog.Mark(VoiceStage.RestoreCancelled); }
        catch (Exception ex)
        {
            VoiceLog.Mark(VoiceStage.Restore, ex is InvalidDataException ? "invalid_argument" : ex.Message);
            failure = "启动失败，请检查供应商配置";
        }
        finally
        {
            if (automatic) _voice.Events.ResetWake();
            _launch = null;
            done.TrySetResult();
            _operations.Remove(done.Task);
            if (Idle && _capture == null) Listen();
            if (!_closing && (_page == 0 || (_page == 1 && Idle))) Navigate(_page);
            if (!_closing && failure != null) _notice.Text = failure;
            UpdateTray();
        }
    }
}
