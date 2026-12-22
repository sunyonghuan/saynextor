using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow
{
    private Task? _previewTask;
    private readonly Dictionary<(string Provider,int Version), JsonObject> _drafts = new();
    private readonly Dictionary<(string Provider,string Id), string> _voiceNames = new();
    private Action? _rememberForm;
    private readonly Dictionary<string,string> _commonDraft = new();

    private static async Task<string> PlaySample(Plugin provider, string id, CancellationToken token,
        Func<JsonObject?>? configReader = null, string? welcomeText = null)
    {
        // The provider plays in its own short-lived process: the RPC deadline can no
        // longer cut playback short, and the settings page stays responsive.
        var start = new System.Diagnostics.ProcessStartInfo(provider.EntryPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("preview-once");
        start.ArgumentList.Add("--allow-billing");
        start.ArgumentList.Add("--config-stdin");
        start.ArgumentList.Add("--json");
        using var process = System.Diagnostics.Process.Start(start);
        if (process == null) return "试听失败。";
        try
        {
            var config = configReader?.Invoke();
            if (config == null) { try { process.Kill(); } catch { } return "试听失败：未找到已保存的配置。"; }
            // Only what the sample needs. Never forward the whole settings blob, and never
            // invent a model: the provider's own default applies when none is saved.
            var safe = new JsonObject { ["apiKey"] = config["apiKey"]?.GetValue<string>(), ["voiceId"] = id };
            if (config["model"]?.GetValue<string>() is { Length: > 0 } model) safe["model"] = model;
            if (welcomeText is { Length: > 0 }) safe["welcomeText"] = welcomeText;
            await process.StandardInput.WriteLineAsync(safe.ToJsonString());
            process.StandardInput.Close();
            await process.StandardOutput.ReadToEndAsync(token);
            await process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0 ? "" : "试听失败，请检查网络、密钥或音色。";
        }
        catch (OperationCanceledException) { try { process.Kill(); } catch { } return "试听已停止。"; }
    }

    // A fresh install can display the bundled schema without activating or saving a provider.
    private Plugin? FormProvider => Prefs.ProviderId == null && !_explicitNone
        ? _catalog.For("provider").FirstOrDefault(IsBundledMoss) : SelectedProvider;
    private bool _explicitNone;

    private Control Provider()
    {
        if (!Idle)
        {
            // 通话中的挂断按钮：红色话机 + 呼吸光环提示“会话进行中”，点击弹性脉冲；
            // stopping/recovering 期间换成旋转指示并禁用，减少动态时全部静止。
            const string handset = "M2 15Q1 9 12 9Q23 9 22 15L17 16L15 13Q12 12 9 13L7 16Z";
            bool Animate() => !_still && IsVisible && WindowState != WindowState.Minimized;
            bool hanging = _snapshot.State is "recovering" or "stopping";
            var hangInk = new SolidColorBrush(Color.Parse("#FF909C"));
            var hang = IconAction(handset, hanging ? "挂断中" : "挂断当前会话", Hangup);
            hang.Content = hanging ? new Spinner(Animate, 16, hangInk) : Glyph(handset, 16, hangInk);
            hang.Background = new SolidColorBrush(Color.Parse("#33FF868D"));
            hang.BorderBrush = new SolidColorBrush(Color.Parse("#88FF909C"));
            hang.IsEnabled = !hanging;
            var zoom = new ScaleTransform(1, 1);
            hang.RenderTransform = zoom;
            hang.RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative);
            hang.Click += (_, _) => { if (Animate()) Pulse(zoom, 220, .16); };
            var halo = new TalkHalo(() => !Idle, Animate);
            var slot = new Grid { Width = 28, Height = 28, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
            slot.Children.Add(halo);
            slot.Children.Add(hang);
            halo.Notify();
            return Stack(Copy("请先挂断再修改供应商"), Line(StateLabel, Copy(ConnectionLabel), slot));
        }
        int generation = _generation;
        var selected = FormProvider;
        var choice = PluginChoice("provider", "供应商", selected?.Id ?? Prefs.ProviderId, id =>
        {
            _explicitNone = id == null;
            _validated = null;
            _config = null;
            Prefs.ProviderId = id;
            // Let the select finish its change notification before detaching it.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_closing && generation == _generation && Prefs.ProviderId == id) Navigate(1);
            });
        });
        var headerHost = new Grid();
        headerHost.Children.Add(choice);
        Control header = headerHost;
        var form = Stack();
        var fieldPanel = Stack();
        fieldPanel.IsVisible = false;
        CancellationTokenSource? pending = null;
        CancellationTokenSource? playing = null;
        form.DetachedFromVisualTree += (_, _) => pending?.Cancel();
        bool busy = false;
        bool Current() => !_closing && generation == _generation && FormProvider == selected;
        var load = IconAction("M3 6 H10 L12 8 H21 V20 H3 Z M12 10 V17 M9 14 L12 17 L15 14", "重试读取配置");
        load.IsEnabled = selected != null;
        async Task Track(string stage, Func<Task> action)
        {
            if (busy || !Current() || selected == null) return;
            busy = true;
            StartupCrash.Stage = stage;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _operations.Add(done.Task);
            try
            {
                playing?.Cancel();
                // Only the action buttons yield while a request runs. Disabling the whole
                // form would restyle every control and re-mask the key: that is the flash.
                load.IsEnabled = false;
                await action();
                if (Current()) StartupCrash.Stage = "provider-ready";
            }
            catch (Exception error) when (error is RpcFault or IOException or InvalidDataException or
                System.Text.Json.JsonException or TimeoutException or OperationCanceledException or
                System.ComponentModel.Win32Exception or UnauthorizedAccessException or FormatException or
                InvalidOperationException or ArgumentException)
            {
                if (!Current()) return;
                // Never include plugin messages, field names or values.
                StartupCrash.Stage = $"{StartupCrash.Stage}-failed-{error.HResult:X8}";
                load.IsVisible = !fieldPanel.IsVisible;
                Toast("读取或校验失败，请检查插件版本和字段内容后重试", ToastKind.Error);
            }
            finally
            {
                busy = false;
                _operations.Remove(done.Task);
                done.TrySetResult();
                if (Current()) load.IsEnabled = true;
            }
        }
        async Task Describe() => await Track("provider-open", async () =>
        {
            await using var client = await Task.Run(() => PluginPeer.OpenAsync(selected!, token: _window.Token));
            if (!Current()) return;
            StartupCrash.Stage = "provider-describe";
            var description = await client.CallAsync("provider.describe", new(), token: _window.Token);
            if (!Current()) return;
            StartupCrash.Stage = "provider-schema";
            client.CheckIdentity(description, false);
            var version = description["configVersion"]?.GetValue<int>() ?? 0;
            if (version < 1) throw new InvalidDataException();
            var schema = description["configSchema"] as JsonObject ?? throw new InvalidDataException();
            var (fields, required) = ProviderSchema.Read(schema);
            StartupCrash.Stage = "provider-fields";
            var saved = Prefs.Voice.GetValueOrDefault(selected!.Id);
            var common = Prefs.Resolve(saved);
            var draftKey = (selected.Id, version);
            var draft = _drafts.GetValueOrDefault(draftKey);
            var sharedRows = new List<Control>();
            // Persisted keys are restored for any provider exposing a secret apiKey slot
            // without a user-supplied endpoint; the fixed upstream row is MOSS-only.
            bool persistKey =
                fields["apiKey"]?["format"]?.GetValue<string>() == "secret" &&
                !fields.ContainsKey("endpoint") && !fields.ContainsKey("url");
            string restoredKey = persistKey && saved?.Version == version ? saved?.ApiKey ?? "" : "";
            var values = new Dictionary<string, Func<string>>();
            var secrets = new HashSet<string>();
            var rows = new List<Control>();
            Control? inlineField = null;
            string? inlineLabel = null;
            var extrasPanel = new List<Control>();
            Action? afterMount = null;
            if (persistKey && selected.Id == "moss")
            {
                var endpoint = new TextBox { Text = "wss://api.mosi.cn/v1/realtime", IsReadOnly = true };
                CompactField(endpoint);
                AutomationProperties.SetName(endpoint, "服务地址（固定）");
                rows.Add(FieldRow("服务地址", endpoint));
            }
            var capabilities = description["capabilities"] as JsonArray ?? throw new InvalidDataException();
            bool supportsPreview = capabilities.Any(n => n?.GetValue<string>() == "voices.preview");
            bool directory = capabilities.Any(n => n?.GetValue<string>() == "voices.list");
            bool modelDirectory = capabilities.Any(n => n?.GetValue<string>() == "models.list");
            JsonObject ReadConfig()
            {
                var config = new JsonObject();
                foreach (var (key, read) in values)
                {
                    var text = read();
                    if ((key is "instructions" or "welcomeText") && string.IsNullOrWhiteSpace(text)) text = "";
                    if (key is not ("instructions" or "voiceId") || text.Length > 0 || required.Contains(key)) config[key] = text;
                }
                return config;
            }
            Dictionary<string, Control>? combined = null;
            foreach (var (key, node) in fields)
            {
                var spec = node!.AsObject();
                bool optional = !required.Contains(key);
                var label = (spec["title"]?.GetValue<string>() ?? key) + (required.Contains(key) ? " *" : "");
                bool secret = key == "apiKey" || spec["format"]?.GetValue<string>() == "secret";
                if (secret) secrets.Add(key);
                string? preference = key switch
                {
                    "model" => saved?.Model, "voiceId" => saved?.VoiceId, "instructions" => common.Instructions,
                    "welcomeText" => common.WelcomeText, _ => saved?.Fields?.GetValueOrDefault(key)
                };
                bool shared = !secret && key is "instructions" or "welcomeText";
                var value = (shared ? _commonDraft.GetValueOrDefault(key) : draft?[key]?.GetValue<string>())
                    ?? (_validated == selected ? _config?[key]?.GetValue<string>() : null)
                    ?? (secret ? (key == "apiKey" ? restoredKey : "") : preference ?? spec["default"]?.GetValue<string>() ?? "");
                Control field;
                if (!secret && spec["x-source"]?.GetValue<string>() == "provider.voices.list" && directory)
                {
                    var box = SelectField(label, [], -1);
                    box.PlaceholderText = "请选择音色";
                    var ids = new List<string>();
                    string SelectedId() => box.SelectedIndex >= 0 && box.SelectedIndex < ids.Count ? ids[box.SelectedIndex] : "";
                    values[key] = SelectedId;
                    void Populate(Dictionary<string, string> voices, string keep)
                    {
                        ids = new List<string> { "" };
                        var names = new List<string> { "供应商默认" };
                        if (keep.Length > 0 && !voices.ContainsKey(keep))
                        {
                            ids.Add(keep);
                            names.Add(_voiceNames.GetValueOrDefault((selected.Id, keep)) ??
                                (saved?.VoiceId == keep ? saved.DisplayVoice : "已选音色（离线待确认）"));
                        }
                        foreach (var (id, name) in voices)
                        {
                            ids.Add(id);
                            names.Add(name == id ? "音色名称待确认" : name);
                        }
                        box.ItemsSource = names.ToArray();
                        box.SelectedIndex = ids.IndexOf(keep);
                    }
                    Populate(new(), value);
                    const string playIcon = "M6 4 L20 12 L6 20 Z";
                    var catalog = new VoiceDirectory();
                    var search = new TextBox { PlaceholderText = "输入名称或 ID 搜索音色" };
                    CompactField(search);
                    AutomationProperties.SetName(search, "音色搜索");
                    int Filter()
                    {
                        var selectedId = SelectedId();
                        var matches = catalog.Search(search.Text).ToDictionary(v => v.Id, v => v.Name);
                        int count = matches.Count;
                        if (selectedId.Length != 0 && !matches.ContainsKey(selectedId))
                        {
                            var old = catalog.Search(null).FirstOrDefault(v => v.Id == selectedId);
                            if (old != null) matches.Add(old.Id, old.Name + "（当前选择）");
                        }
                        Populate(matches, selectedId);
                        return count;
                    }
                    search.TextChanged += (_, _) => Filter();
                    var hint = Copy("", 12, Muted);
                    Button play = null!;
                    play = IconAction(playIcon, "试听音色", () => ToggleSample());
                    void RenderSample()
                    {
                        bool active = playing != null;
                        string action = active ? "停止试听" : "试听音色";
                        // While a preview runs the button itself shows a moving equalizer.
                        play.Content = active ? new Equalizer(() => !_still && IsActive && WindowState != WindowState.Minimized) : Glyph(playIcon);
                        AutomationProperties.SetName(play, action);
                        ToolTip.SetTip(play, action);
                        bool concrete = SelectedId().Length != 0;
                        play.IsEnabled = active || supportsPreview && concrete;
                        hint.Text = !active && !supportsPreview ? "该供应商不支持试听。" :
                            !active && !concrete ? "请刷新目录并选择具体音色。" : "";
                    }
                    async void ToggleSample()
                    {
                        if (playing != null) { playing.Cancel(); return; }
                        if (!Current() || _snapshot.State != "idle" || !supportsPreview || SelectedId().Length == 0) return;
                        if (!Idle || _previewTask is { IsCompleted: false }) { hint.Text = "上次试听正在停止，请稍后重试。"; return; }
                        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
                        playing = stop;
                        RenderSample();
                        var task = PlaySample(selected, SelectedId(), stop.Token,
                            () =>
                            {
                                if (Prefs.Voice.TryGetValue(selected.Id, out var saved) && !string.IsNullOrWhiteSpace(saved?.ApiKey))
                                    return new JsonObject { ["apiKey"] = saved!.ApiKey, ["model"] = saved.Model };
                                // 刚校验保存但尚未写入快照时用本页已验证配置兜底。
                                if (_validated == selected && _config?["apiKey"]?.GetValue<string>() is { Length: > 0 } key)
                                    return new JsonObject { ["apiKey"] = key, ["model"] = _config!["model"]?.GetValue<string>() };
                                return null;
                            },
                            Prefs.Common?.WelcomeText);
                        _previewTask = task;
                        _operations.Add(task);
                        var outcome = await task;
                        _operations.Remove(task);
                        playing = null;
                        if (!Current()) return;
                        RenderSample();
                        if (!stop.IsCancellationRequested && outcome.Length > 0) Toast(outcome, ToastKind.Error, "重试", () => { if (playing == null) ToggleSample(); });
                    }
                    box.DetachedFromVisualTree += (_, _) => playing?.Cancel();
                    box.SelectionChanged += (_, _) => { playing?.Cancel(); RenderSample(); };
                    RenderSample();
                    Button more = null!, refresh = null!, find = null!;
                    JsonObject? previous = null;
                    bool? loadingAppend = null;
                    void ReportSearchResult(int matched, bool afterLoad, bool append)
                    {
                        bool hasQuery = !string.IsNullOrWhiteSpace(search.Text);
                        bool hasMore = catalog.Cursor != null;
                        if (catalog.Count == 0)
                        {
                            Toast(afterLoad ? "音色目录为空，未获取到可用音色" : "尚未加载音色目录，请先点击下载", ToastKind.Info);
                            return;
                        }
                        if (!hasQuery)
                        {
                            if (afterLoad)
                                Toast(append ? $"已加载下一页，共 {catalog.Count} 个音色" : $"已加载 {catalog.Count} 个音色", ToastKind.Success);
                            else
                                Toast($"当前共 {catalog.Count} 个音色" + (hasMore ? "，可点击下一页继续加载" : ""), ToastKind.Info);
                            return;
                        }
                        if (matched > 0)
                            Toast($"搜索到 {matched} 个音色（已加载 {catalog.Count} 个）", ToastKind.Success);
                        else if (hasMore)
                            Toast("当前已加载目录未搜索到匹配音色，可点击下一页继续搜索", ToastKind.Info);
                        else
                            Toast("未搜索到匹配的音色，已加载全部目录", ToastKind.Info);
                    }
                    async void Load(bool append)
                    {
                        if (pending != null)
                        {
                            if (loadingAppend == append) pending.Cancel();
                            return;
                        }
                        await Track("provider-voices", async () =>
                        {
                            if (pending != null || !Current()) return;
                            var config = ReadConfig();
                            if (required.Any(k => k != key && string.IsNullOrWhiteSpace(config[k]?.GetValue<string>())))
                            {
                                Toast("请先填写密钥等必填项", ToastKind.Error);
                                return;
                            }
                            config.Remove(key);
                            if (append && (catalog.Cursor == null || !JsonNode.DeepEquals(config, previous)))
                            {
                                Toast("配置已变更，请重新加载音色目录", ToastKind.Error);
                                return;
                            }
                            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
                            pending = stop;
                            loadingAppend = append;
                            RenderLoading(true, append);
                            try
                            {
                                var target = append ? catalog : new VoiceDirectory();
                                await FetchVoicePage(selected, config, target, stop.Token);
                                stop.Token.ThrowIfCancellationRequested();
                                if (!Current()) return;
                                catalog = target;
                                foreach (var entry in catalog.Search(null))
                                    if (entry.Id != entry.Name && !string.IsNullOrWhiteSpace(entry.Name))
                                        _voiceNames[(selected.Id, entry.Id)] = entry.Name;
                                previous = config;
                                int matched = Filter();
                                RenderSample();
                                ReportSearchResult(matched, afterLoad: true, append);
                            }
                            catch (Exception error)
                            {
                                if (Current())
                                {
                                    if (stop.IsCancellationRequested) Toast(append ? "已停止搜索下一页，选择未变" : "已停止加载音色目录，选择未变", ToastKind.Info);
                                    else Toast(error switch
                                    {
                                        RpcFault { Message: "busy" } => "音色服务繁忙，请稍后重试",
                                        RpcFault { Message: "auth_failed" } => "音色鉴权失败，请检查密钥和权限",
                                        RpcFault { Message: "timeout" } or TimeoutException or OperationCanceledException => append ? "搜索下一页超时" : "加载音色目录超时",
                                        _ => append ? "搜索下一页失败，请检查网络或配置" : "音色目录加载失败，选择未变"
                                    }, ToastKind.Error, "重试", () => Load(append));
                                }
                            }
                            finally
                            {
                                pending = null;
                                loadingAppend = null;
                                if (Current()) RenderLoading(false, append);
                            }
                        });
                    }
                    // Search sits directly under the selector: type to filter, then pick a voice.
                    search.PlaceholderText = "输入名称或 ID 搜索音色";
                    search.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                    void RunSearch()
                    {
                        if (pending != null) { pending.Cancel(); return; }
                        if (catalog.Count == 0)
                        {
                            if (previous == null) Load(false);
                            else ReportSearchResult(0, afterLoad: false, append: false);
                            return;
                        }
                        int matched = Filter();
                        ReportSearchResult(matched, afterLoad: false, append: false);
                    }
                    search.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; RunSearch(); } };
                    box.DropDownOpened += (_, _) =>
                    {
                        var config = ReadConfig();
                        config.Remove(key);
                        if (previous == null || !JsonNode.DeepEquals(config, previous)) Load(false);
                    };
                    const string download = "M12 3 V15 M6 10 L12 16 L18 10 M4 20 H20";
                    const string nextPage = "M6 6 L12 12 L6 18 M13 6 L19 12 L13 18";
                    void SetActionTip(Button target, string label)
                    {
                        AutomationProperties.SetName(target, label);
                        ToolTip.SetTip(target, label);
                    }
                    void RenderLoading(bool active, bool append)
                    {
                        // The button that started the load shows a spinner and acts as stop when clicked again.
                        Func<bool> moving = () => !_still && IsActive && WindowState != WindowState.Minimized;
                        more.Content = active && append ? new Spinner(moving) : Glyph(nextPage);
                        refresh.Content = active && !append ? new Spinner(moving) : Glyph(download);
                        SetActionTip(more, active && append ? "停止搜索下一页" : "搜索下一页音色");
                        SetActionTip(refresh, active && !append ? "停止加载音色目录" : "加载音色目录");
                        more.IsEnabled = active ? append : catalog.Cursor != null;
                        refresh.IsEnabled = !active || !append;
                    }
                    more = IconAction(nextPage, "搜索下一页音色", () => Load(true));
                    more.IsEnabled = false;
                    find = IconAction("M17 10 A7 7 0 1 1 3 10 A7 7 0 1 1 17 10 M15 15 L22 22", "搜索音色", RunSearch);
                    refresh = IconAction(download, "加载音色目录", () => Load(false));
                    play.HorizontalAlignment = refresh.HorizontalAlignment = find.HorizontalAlignment = more.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
                    var voiceRow = Columns("*,36,36", box, play, refresh);
                    var searchRow = Columns("*,36,36", search, find, more);
                    rows.Add(Stack(FieldRow("音色搜索", searchRow), FieldRow("会话音色", voiceRow)));
                    continue;
                }
                if (!secret && spec["x-source"]?.GetValue<string>() == "provider.models.list" && modelDirectory)
                {
                    // 模型目录（Provider模型目录契约）：进页拉取一次 + 显式刷新，代次丢弃迟到。
                    // 显示名与模型 ID 分离：下拉显示 Label（名称+工具/价格标注），
                    // 绑定与保存一律用纯 ID；旧配置/默认值可能带拼名注释，先剥离。
                    string PureId(string text)
                    {
                        int cut = text.IndexOfAny(['（', '(', ' ', '\t']);
                        return cut < 0 ? text : text[..cut];
                    }
                    value = PureId(value);
                    var box = SelectField(label, [], -1);
                    box.PlaceholderText = "请选择模型";
                    var ids = new List<string>();
                    string SelectedId() => box.SelectedIndex >= 0 && box.SelectedIndex < ids.Count ? ids[box.SelectedIndex] : "";
                    values[key] = SelectedId;
                    var catalog = new ModelDirectory();
                    void Populate(string keep)
                    {
                        keep = PureId(keep);
                        ids = new List<string>();
                        var names = new List<string>();
                        if (keep.Length > 0 && catalog.Search(null).All(m => m.Id != keep))
                        {
                            ids.Add(keep);
                            names.Add(keep + "（不在当前目录，可能已下架）");
                        }
                        foreach (var item in catalog.Search(null))
                        {
                            ids.Add(item.Id);
                            names.Add(ModelDirectory.Label(item));
                        }
                        box.ItemsSource = names.ToArray();
                        box.SelectedIndex = ids.IndexOf(keep);
                    }
                    Populate(value);
                    Button refreshModels = null!;
                    CancellationTokenSource? loadingModels = null;
                    async void LoadModels()
                    {
                        if (loadingModels != null) { loadingModels.Cancel(); return; }
                        await Track("provider-models", async () =>
                        {
                            if (!Current()) return;
                            var config = ReadConfig();
                            config.Remove(key);
                            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
                            loadingModels = stop;
                            refreshModels.Content = new Spinner(() => !_still && IsActive && WindowState != WindowState.Minimized);
                            try
                            {
                                var target = new ModelDirectory();
                                string? cursor = null;
                                do
                                {
                                    var page = await FetchModelPage(selected, config, cursor, stop.Token);
                                    stop.Token.ThrowIfCancellationRequested();
                                    if (!Current()) return;
                                    target.Append(cursor, page.Items, page.Next, page.Source, page.UpdatedAt);
                                    cursor = page.Next;
                                } while (cursor != null);
                                catalog = target;
                                Populate(SelectedId() is { Length: > 0 } keep ? PureId(keep) : value);
                                Toast($"已加载 {catalog.Count} 个模型" + (catalog.Source == "static" ? "（静态镜像）" : ""), ToastKind.Success);
                            }
                            catch (Exception error)
                            {
                                if (Current())
                                {
                                    if (stop.IsCancellationRequested) Toast("已停止加载模型目录，选择未变", ToastKind.Info);
                                    else Toast(error switch
                                    {
                                        RpcFault { Message: "busy" } => "模型目录服务繁忙，请稍后重试",
                                        RpcFault { Message: "auth_failed" } => "模型目录鉴权失败，请检查密钥",
                                        RpcFault { Message: "timeout" } or TimeoutException or OperationCanceledException => "加载模型目录超时",
                                        _ => "模型目录加载失败，选择未变"
                                    }, ToastKind.Error, "重试", LoadModels);
                                    }
                            }
                            finally
                            {
                                loadingModels = null;
                                if (Current()) refreshModels.Content = Glyph("M12 3 V15 M6 10 L12 16 L18 10 M4 20 H20");
                            }
                        });
                    }
                    refreshModels = IconAction("M12 3 V15 M6 10 L12 16 L18 10 M4 20 H20", "刷新模型目录", LoadModels);
                    refreshModels.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
                    box.DetachedFromVisualTree += (_, _) => loadingModels?.Cancel();
                    // 进页拉取一次（契约：仅进页或显式刷新）；Describe 完成后再触发，避免 busy 拒绝。
                    if (catalog.Count == 0) afterMount = LoadModels;
                    rows.Add(FieldRow(label, Columns("*,36", box, refreshModels)));
                    continue;
                }
                if (!secret && spec["enum"] is JsonArray options)
                {
                    var names = options.Select(x => x?.GetValue<string>() ?? throw new InvalidDataException()).ToArray();
                    if (names.Length == 0) throw new InvalidDataException();
                    int index = Array.IndexOf(names, value);
                    if (index < 0 && spec["default"] is JsonNode fallback)
                        index = Array.IndexOf(names, fallback.GetValue<string>());
                    var box = SelectField(label, names, index);
                    values[key] = () => box.SelectedItem as string ?? "";
                    field = box;
                }
                else
                {
                    bool multi = !secret && key == "instructions";
                    TextBox box = multi ? new TextBox { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap } : new TextBox
                    {
                        PlaceholderText = secret ? "请输入密钥" : optional ? "选填" : label,
                        PasswordChar = secret ? '●' : '\0', RevealPassword = false, IsUndoEnabled = !secret
                    };
                    box.MinWidth = 140;
                    CompactField(box);
                    box.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                    box.Focusable = box.IsTabStop = true;
                    box.IsReadOnly = false;
                    box.AcceptsReturn = multi;
                    box.TextWrapping = multi ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap;
                    box.Text = value;
                    values[key] = () => box.Text ?? "";
                    field = box;
                    if (!secret && spec["x-placeholder"] is JsonValue schemaHint &&
                        schemaHint.TryGetValue<string>(out var schemaPlaceholder))
                        box.PlaceholderText = schemaPlaceholder;
                }
                AutomationProperties.SetName(field, label);
                if (spec["x-inline"]?.GetValue<string>() == "provider")
                {
                    // 与“供应商”同一行的字段（如协议）：不进字段列表。
                    inlineField = field;
                    inlineLabel = label;
                    continue;
                }
                if (secret && field is TextBox editor)
                {
                    const string eye = "M2 12 Q12 -2 22 12 Q12 26 2 12 Z M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12";
                    var reveal = IconAction(eye, "显示密钥", () => editor.RevealPassword = !editor.RevealPassword);
                    void UpdateIcon()
                    {
                        string tip = editor.RevealPassword ? "隐藏密钥" : "显示密钥";
                        reveal.Content = Glyph(editor.RevealPassword ? eye + " M3 3 L21 21" : eye);
                        ToolTip.SetTip(reveal, tip);
                        AutomationProperties.SetName(reveal, tip);
                    }
                    reveal.Click += (_, _) => { UpdateIcon(); editor.Focus(); };
                    editor.PropertyChanged += (_, e) =>
                    {
                        if (e.Property.Name == nameof(editor.IsEffectivelyEnabled) && !editor.IsEffectivelyEnabled)
                        {
                            editor.RevealPassword = false;
                            UpdateIcon();
                        }
                    };
                    editor.DetachedFromVisualTree += (_, _) => { editor.RevealPassword = false; UpdateIcon(); };
                    rows.Add(FieldRow(label, editor, reveal));
                }
                else if (!shared && key is "workspaceId" or "region")
                {
                    // 业务空间 ID 与地域合并为一行（两个字段都保留独立取值）。
                    combined ??= new Dictionary<string, Control>();
                    combined[key] = field;
                    AutomationProperties.SetName(field, label);
                    if (combined.ContainsKey("workspaceId") && combined.ContainsKey("region"))
                    {
                        var ws = combined["workspaceId"];
                        var rg = combined["region"];
                        ws.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                        rg.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                        rows.Add(Columns("98,*,8,140", Copy("业务空间 / 地域"), ws, new Border(), rg));
                    }
                }
                else (shared ? sharedRows : rows).Add(FieldRow(shared ? key == "instructions" ? "系统提示词" : "欢迎语" : label, field));
            }
            // 供应商与同行字段（如协议）共用一行：供应商下拉占剩余宽度，同行字段固定宽度。
            if (inlineField != null)
            {
                inlineField.MinWidth = 0;
                inlineField.Width = 140;
                headerHost.ColumnDefinitions = new ColumnDefinitions("*,Auto,140");
                var spacer = Copy(inlineLabel ?? "");
                spacer.Margin = new Avalonia.Thickness(8, 0, 8, 0);
                Grid.SetColumn(spacer, 1);
                Grid.SetColumn(inlineField, 2);
                headerHost.Children.Add(spacer);
                headerHost.Children.Add(inlineField);
            }
            var initial = values.ToDictionary(pair => pair.Key, pair => pair.Value());
            _rememberForm = () =>
            {
                var snapshot = new JsonObject();
                foreach (var (key, read) in values)
                {
                    if (!secrets.Contains(key) && key is "welcomeText" or "instructions")
                    {
                        if (read() != initial[key]) _commonDraft[key] = read();
                    }
                    else snapshot[key] = read();
                }
                _drafts[draftKey] = snapshot;
            };
            const string check = "M4 12l5 5L20 6";
            var apply = IconAction(check, "保存并使用");
            apply.Background = Brush.Parse("#AC98FF");
            apply.BorderBrush = Brush.Parse("#C7BDFF");
            apply.Resources["ButtonBackgroundPointerOver"] = apply.BorderBrush;
            apply.Resources["ButtonBackgroundPressed"] = Lavender;
            apply.Content = Glyph(check, stroke: Brush.Parse("#19152B"));
            apply.Click += async (_, _) => await Track("provider-configure", async () =>
            {
                var config = ReadConfig();
                if (required.Any(key => string.IsNullOrWhiteSpace(config[key]?.GetValue<string>())))
                {
                    Toast("请填写必填项", ToastKind.Error);
                    return;
                }
                apply.Content = new Spinner(() => !_still && IsActive && WindowState != WindowState.Minimized, stroke: Brush.Parse("#19152B"));
                try
                {
                    await using var validator = await Task.Run(() => PluginPeer.OpenAsync(selected, token: _window.Token));
                    if (!Current()) return;
                    var result = await validator.CallAsync("provider.configure", new() { ["config"] = config.DeepClone() }, token: _window.Token);
                    if (!Current()) return;
                    if (result["valid"]?.GetValue<bool>() != true) throw new InvalidDataException();
                    string? Public(string key) => secrets.Contains(key) ? null : config[key]?.GetValue<string>();
                    StartupCrash.Stage = "provider-save";
                    var id = Public("voiceId");
                    var extras = saved?.Fields == null ? new Dictionary<string,string>() : new(saved.Fields);
                    foreach (var k in values.Keys)
                        if (k is not ("model" or "voiceId" or "welcomeText" or "instructions" or "apiKey") && Public(k) is string v)
                            extras[k] = v;
                    Prefs.Common = new(values.ContainsKey("welcomeText") ? Public("welcomeText") ?? "" : Prefs.Common?.WelcomeText,
                        values.ContainsKey("instructions")
                            ? (string.IsNullOrWhiteSpace(Public("instructions")) ? null : Public("instructions"))
                            : Prefs.Common?.Instructions);
                    foreach (var key in values.Keys) _commonDraft.Remove(key);
                    foreach (var k in initial.Keys) initial[k] = values[k]();
                    Prefs.Voice[selected.Id] = new VoiceOptions(version, Public("model"), saved?.WelcomeText, saved?.Instructions, id,
                        persistKey ? config["apiKey"]?.GetValue<string>() : null)
                    {
                        Extra = saved?.Extra, Fields = extras,
                        VoiceName = id == null ? null : _voiceNames.GetValueOrDefault((selected.Id, id)) ??
                            (saved?.VoiceId == id ? saved.VoiceName : null)
                    };
                    Prefs.ProviderId = selected.Id;
                    _validated = selected;
                    _config = config;
                    Save();
                    Toast("已保存并通过本地校验", ToastKind.Success);
                }
                finally
                {
                    if (Current()) apply.Content = Glyph(check, stroke: Brush.Parse("#19152B"));
                }
            });
            StartupCrash.Stage = "provider-mount";
            var probe = IconAction("M4 13h4l3-9 4 16 2-7h4", "未提供连接测试，仅支持本地校验");
            probe.IsEnabled = false;
            var actions = Columns("*,36,28", new Border(), probe, apply);
            actions.Height = 38;
            fieldPanel.Children.Clear();
            foreach (var row in rows) fieldPanel.Children.Add(row);
            fieldPanel.IsVisible = true;
            form.Children.Clear();
            load.IsVisible = false;
            // 不再使用折叠面板：更多供应商参数、欢迎语与系统提示词都直接展开成一个面板，
            // 保存/测试按钮统一放到页面最下方。
            var sharedFields = new List<Control>();
            if (extrasPanel.Count > 0)
                sharedFields.Add(Card(Stack(extrasPanel.ToArray())));
            // 语音唤醒的开关与唤醒词并到欢迎语卡片上方，不再单独占一张卡。
            var wakeRows = WakeRows();
            if (sharedRows.Count > 0) sharedRows.InsertRange(0, wakeRows);
            else sharedRows.AddRange(wakeRows);
            if (sharedRows.Count > 0)
            {
                var sharedCard = Card(Stack(sharedRows.ToArray()));
                // 欢迎语与系统提示词卡片：内容上下留白，字段之间拉开距离，卡片下方留出间距。
                ((StackPanel)sharedCard.Child!).Spacing = 8;
                sharedCard.Padding = new Avalonia.Thickness(10, 8);
                sharedCard.Margin = new Avalonia.Thickness(0, 8, 0, 12);
                sharedFields.Add(sharedCard);
            }
            if (sharedFields.Count > 0)
            {
                var panel = Stack(sharedFields.ToArray());
                panel.Spacing = 6;
                panel.Margin = new Avalonia.Thickness(0, 4, 0, 4);
                form.Children.Add(panel);
            }
            // 底部两枚按钮的上边距按反馈调到 -16。
            actions.Margin = new Avalonia.Thickness(0, -16, 0, 0);
            form.Children.Add(actions);
            if (afterMount != null)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Current()) afterMount(); });
        });
        load.Click += async (_, _) => await Describe();
        load.IsVisible = false;
        if (selected != null)
        {
            form.Loaded += async (_, _) => { if (!fieldPanel.IsVisible) await Describe(); };
        }
        load.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        var inputs = Stack(Columns("98,*,Auto", Copy("供应商"), header, load), fieldPanel);
        inputs.Margin = new Avalonia.Thickness(0, 8);
        // 去掉“语音服务”标题行：供应商下拉与字段直接作为页面内容，不再独占一行。
        return Stack(Card(inputs), form);
    }

    private static Control FieldRow(string label, Control field, Control? action = null)
    {
        if (action != null) action.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        return Columns("98,*,Auto", Copy(label), field, action ?? new Border());
    }

    private static bool IsBundledMoss(Plugin plugin) => plugin.Id == "moss" &&
        Path.GetFullPath(plugin.EntryPath).StartsWith(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "plugins", "moss")) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);


    private async Task RestoreAndStart(Plugin provider, VoiceOptions saved, CancellationToken token)
    {
        VoiceLog.Mark(VoiceStage.Restore);
        void CheckCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (_closing || FormProvider != provider || _voice.Current.State != "idle" ||
                !Prefs.Voice.TryGetValue(provider.Id, out var current) || current != saved)
                throw new InvalidDataException();
        }
        JsonObject config;
        await using (var peer = await PluginPeer.OpenAsync(provider, token: token))
        {
            var desc = await peer.CallAsync("provider.describe", new(), token: token);
            CheckCurrent();
            peer.CheckIdentity(desc, false);
            var fields = desc["configSchema"]?["properties"]?.AsObject();
            if (desc["configVersion"]?.GetValue<int>() != saved.Version || fields == null ||
                fields["apiKey"]?["format"]?.GetValue<string>() != "secret" ||
                fields.ContainsKey("endpoint") || fields.ContainsKey("url"))
                throw new InvalidDataException();
            config = SavedConfig(fields, saved);
            var reply = await peer.CallAsync("provider.configure", new() { ["config"] = config.DeepClone() }, token: token);
            if (reply["valid"]?.GetValue<bool>() != true) throw new InvalidDataException();
        }
        CheckCurrent();
        VoiceLog.Mark(VoiceStage.ConfigReady);
        _validated = provider;
        _config = config;
        await _voice.StartAsync(provider, config, _catalog.For("tools").Where(t => Prefs.EnabledTools.Contains(t.Id)).ToArray());
    }

    // Rebuilds a saved configuration from the persisted secret and per-field values, so a
    // provider whose key slot is persisted can be restored after a restart without
    // knowing its schema in advance.
    private JsonObject SavedConfig(JsonObject fields, VoiceOptions saved)
    {
        var common = Prefs.Resolve(saved);
        var config = new JsonObject { ["apiKey"] = saved.ApiKey };
        foreach (var (key, _) in fields)
        {
            switch (key)
            {
                case "apiKey": break;
                case "model" when saved.Model != null: config[key] = saved.Model; break;
                case "voiceId" when saved.VoiceId != null: config[key] = saved.VoiceId; break;
                case "welcomeText" when common.WelcomeText != null: config[key] = common.WelcomeText; break;
                case "instructions" when !string.IsNullOrWhiteSpace(common.Instructions):
                    config[key] = common.Instructions; break;
                default:
                    if (key is not ("model" or "voiceId" or "welcomeText" or "instructions") &&
                        saved.Fields?.GetValueOrDefault(key) is { } value) config[key] = value;
                    break;
            }
        }
        return config;
    }

    private sealed record ModelPage(IReadOnlyList<ModelEntry> Items, string? Next, string Source, DateTimeOffset UpdatedAt);

    private static async Task<ModelPage> FetchModelPage(Plugin provider, JsonObject config,
        string? cursor, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = budget.Token;
        await using var peer = await Task.Run(() => PluginPeer.OpenAsync(provider, token: ct), ct);
        var request = new JsonObject { ["config"] = config.DeepClone() };
        if (cursor != null) request["cursor"] = cursor;
        var page = await peer.CallAsync("provider.models.list", request, timeout: 30000, token: ct);
        ct.ThrowIfCancellationRequested();
        var items = page["items"]!.AsArray().Select(item =>
        {
            var o = item!.AsObject();
            var pricing = (o["pricing"] as JsonArray ?? new JsonArray()).Select(p => new ModelPrice(
                p!["channel"]!.GetValue<string>(), p["amount"]!.GetValue<string>(),
                p["currency"]!.GetValue<string>(), p["unit"]!.GetValue<string>())).ToArray();
            return new ModelEntry(o["id"]!.GetValue<string>(), o["name"]!.GetValue<string>(),
                o["toolCalling"]?.GetValue<bool>(), o["recommended"]?.GetValue<bool>() == true,
                o["notes"]?.GetValue<string>(),
                (o["requiresConfig"] as JsonArray ?? new JsonArray()).Select(x => x!.GetValue<string>()).ToArray(),
                pricing);
        }).ToArray();
        string source = page["source"]!.GetValue<string>();
        var updated = DateTimeOffset.Parse(page["updatedAt"]!.GetValue<string>(),
            System.Globalization.CultureInfo.InvariantCulture);
        return new ModelPage(items, page["nextCursor"]?.GetValue<string>(), source, updated);
    }

    private static async Task FetchVoicePage(Plugin provider, JsonObject config,
        VoiceDirectory directory, CancellationToken token)
    {
        string? cursor = directory.Cursor;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = budget.Token;
        await using var peer = await Task.Run(() => PluginPeer.OpenAsync(provider, token: ct), ct);
        var request = new JsonObject { ["config"] = config.DeepClone() };
        if (cursor != null) request["cursor"] = cursor;
        var page = await peer.CallAsync("provider.voices.list", request, timeout: 10000, token: ct);
        ct.ThrowIfCancellationRequested();
        directory.Append(cursor, page["items"]!.AsArray().Select(item => new VoiceEntry(
            item!["id"]!.GetValue<string>(), item["name"]!.GetValue<string>(),
            item["preview"]?.GetValue<string>() == "provider.voices.preview")), page["nextCursor"]?.GetValue<string>());
    }
}
