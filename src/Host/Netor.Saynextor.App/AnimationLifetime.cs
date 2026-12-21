using Netor.Saynextor.PluginRuntime;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow
{
    // Selection and continuations run on the window dispatcher. Cancel before queuing:
    // an earlier open may still own the gate and must finish cleanup before replacement.
    private readonly SemaphoreSlim animationSwitch = new(1, 1);
    private readonly Dictionary<string, AnimationRestartBudget> animationBudgets = new();
    private CancellationTokenSource? animationSelection;
    private PluginPeer? animationPeer;
    private Plugin? lastAnimation;
    private bool animationExitUnconfirmed;

    private void SelectAnimation(string? id)
    {
        if (!_closing) _ = SwitchAnimation(_catalog.For("animation").SingleOrDefault(p => p.Id == id));
    }

    private async Task SwitchAnimation(Plugin? selected)
    {
        var old = animationSelection;
        var selection = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
        animationSelection = selection;
        var token = selection.Token;
        old?.Cancel();
        old?.Dispose();
        await animationSwitch.WaitAsync();
        try
        {
            if (selection != animationSelection || animationExitUnconfirmed) return;
            var previous = animationPeer;
            if (previous != null)
            {
                if (!token.IsCancellationRequested && previous.Manifest == selected && !previous.Exited.IsCompleted)
                {
                    _ = WatchAnimation(previous, token);
                    return;
                }
                animationPeer = null;
                await CloseAnimation(previous);
            }
            if (selection != animationSelection || animationExitUnconfirmed) return;
            if (selected == null) { lastAnimation = null; return; }
            if (token.IsCancellationRequested) return;

            var opened = await TryOpenAnimation(selected, token);
            var fallback = lastAnimation;
            if (opened.Peer == null && fallback != null && fallback != selected &&
                !animationExitUnconfirmed && !token.IsCancellationRequested)
            {
                opened = await TryOpenAnimation(fallback, token);
                if (opened.Peer != null && !token.IsCancellationRequested && Prefs.AnimationId == selected.Id)
                {
                    Prefs.AnimationId = fallback.Id;
                    Save();
                }
            }
            if (opened.Peer != null)
            {
                animationPeer = opened.Peer;
                lastAnimation = opened.Peer.Manifest;
                _ = WatchAnimation(opened.Peer, token);
            }
            else if (!token.IsCancellationRequested) lastAnimation = null;
        }
        finally { animationSwitch.Release(); }
    }

    private async Task WatchAnimation(PluginPeer peer, CancellationToken token)
    {
        var plugin = peer.Manifest;
        if (!animationBudgets.TryGetValue(plugin.Id, out var budget))
            animationBudgets.Add(plugin.Id, budget = new AnimationRestartBudget());
        try
        {
            if (!await peer.Exited.WaitAsync(token)) return;
            while (!token.IsCancellationRequested && animationPeer == peer && Prefs.AnimationId == plugin.Id)
            {
                var delay = budget.NextDelay(Environment.TickCount64);
                if (delay == null)
                {
                    _notice.Text = "动画反复退出，已停止自动重启。请切回内置后重新选择动画。";
                    return;
                }
                await Task.Delay(delay.Value, token);
                await animationSwitch.WaitAsync(token);
                try
                {
                    if (token.IsCancellationRequested || animationPeer != peer || Prefs.AnimationId != plugin.Id ||
                        animationExitUnconfirmed || !budget.TryStart(Environment.TickCount64)) return;
                    var opened = await TryOpenAnimation(plugin, token);
                    if (opened.Peer == null)
                    {
                        if (!opened.Retry || animationExitUnconfirmed) return;
                        continue;
                    }
                    animationPeer = opened.Peer;
                    peer = opened.Peer;
                }
                finally { animationSwitch.Release(); }
                if (!await peer.Exited.WaitAsync(token)) return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task CloseAnimation(PluginPeer peer)
    {
        await peer.DisposeAsync();
        if (!await peer.Exited) animationExitUnconfirmed = true;
    }

    private async Task<(PluginPeer? Peer, bool Retry)> TryOpenAnimation(Plugin plugin, CancellationToken token)
    {
        try
        {
            var peer = await Task.Run(() => PluginPeer.OpenAsync(plugin, token: token,
                subscriptions: _voice.Events));
            if (!peer.NeedsSnapshot && !token.IsCancellationRequested) return (peer, false);
            try
            {
                await Task.WhenAny(peer.FirstSnapshotWritten, peer.Exited)
                    .WaitAsync(TimeSpan.FromSeconds(5), token);
                if (!token.IsCancellationRequested && peer.FirstSnapshotWritten.IsCompletedSuccessfully &&
                    !peer.Exited.IsCompleted) return (peer, false);
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException) { }
            await CloseAnimation(peer);
            return (null, !token.IsCancellationRequested);
        }
        catch (RpcFault e) when (e.Message == "exit_unconfirmed") { animationExitUnconfirmed = true; }
        catch (RpcFault e) when (e.Message == "plugin_exited") { return (null, true); }
        catch (TimeoutException) { return (null, true); }
        catch (Exception) { }
        return (null, false);
    }
}
