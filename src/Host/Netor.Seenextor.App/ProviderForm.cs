using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Seenextor.Core;
using Netor.Seenextor.PluginRuntime;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    private Task? _previewTask;
    private readonly Dictionary<(string Provider,int Version), JsonObject> _drafts = new();
    private readonly Dictionary<(string Provider,string Id), string> _voiceNames = new();
    private Action? _rememberForm;
    private readonly Dictionary<string,string> _commonDraft = new();

    private static async Task<string> PlaySample(Plugin provider, string id, CancellationToken token)
    {
        try
        {
            await using var peer = await Task.Run(() => PluginPeer.OpenAsync(provider, token: token), token);
            string request = Guid.NewGuid().ToString("N");
            var result = await peer.CallAsync("provider.voices.preview", new() { ["voiceId"] = id, ["requestId"] = request },
                timeout: 20000, token: token);
            if (result["requestId"]?.GetValue<string>() != request || result["completed"]?.GetValue<bool>() != true)
                throw new InvalidDataException();
            return "试听结束。";
        }
        catch (Exception error)
        {
            return error switch
            {
                RpcFault { Message: "device_unavailable" } => "无法打开输出设备，请检查声卡和 SDL2。",
                RpcFault { Message: "unsupported_capability" } => "该音色没有可用样音。",
                RpcFault { Message: "timeout" } or TimeoutException or OperationCanceledException => "试听超时。",
                _ => "试听失败，请检查网络、样音格式和输出设备。"
            };
        }
    }

    // A fresh install can display the bundled schema without activating or saving a provider.
    private Plugin? FormProvider => Prefs.ProviderId == null && !_explicitNone
        ? _catalog.For("provider").FirstOrDefault(IsBundledMoss) : SelectedProvider;
    private bool _explicitNone;

    private Control Provider()
    {
        if (!Idle)
            return Stack(Copy("请先挂断再修改供应商"), Line(StateLabel, Copy(ConnectionLabel),
                IconAction(Stop, "挂断", Hangup)));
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
        var form = Stack();
        var fieldPanel = Stack();
        fieldPanel.IsVisible = false;
        CancellationTokenSource? pending = null;
        CancellationTokenSource? playing = null;
        var cancel = IconAction(Stop, "取消刷新");
        cancel.IsVisible = false;
        cancel.Click += (_, _) => pending?.Cancel();
        form.DetachedFromVisualTree += (_, _) => pending?.Cancel();
        var status = Copy("切换供应商后，表单随之更新。请只使用真实配置。", 12, Muted);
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
                fieldPanel.IsEnabled = form.IsEnabled = load.IsEnabled = false;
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
                status.Text = "读取或校验失败，请检查插件版本和字段内容后重试。";
            }
            finally
            {
                busy = false;
                _operations.Remove(done.Task);
                done.TrySetResult();
                if (Current()) fieldPanel.IsEnabled = form.IsEnabled = load.IsEnabled = true;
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
            // Only the bundled MOSS schema has a fixed upstream and a known API-key slot.
            bool persistKey = IsBundledMoss(selected) &&
                fields["apiKey"]?["format"]?.GetValue<string>() == "secret" &&
                !fields.ContainsKey("endpoint") && !fields.ContainsKey("url");
            string restoredKey = persistKey && saved?.Version == version ? saved?.ApiKey ?? "" : "";
            var values = new Dictionary<string, Func<string>>();
            var secrets = new HashSet<string>();
            var rows = new List<Control>();
            var extrasPanel = new List<Control>();
            if (persistKey)
            {
                var endpoint = new TextBox { Text = "wss://api.mosi.cn/v1/realtime", IsReadOnly = true };
                CompactField(endpoint);
                AutomationProperties.SetName(endpoint, "服务地址（固定）");
                rows.Add(FieldRow("服务地址", endpoint));
            }
            var capabilities = description["capabilities"] as JsonArray ?? throw new InvalidDataException();
            bool supportsPreview = capabilities.Any(n => n?.GetValue<string>() == "voices.preview");
            bool directory = capabilities.Any(n => n?.GetValue<string>() == "voices.list");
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
            foreach (var (key, node) in fields)
            {
                var spec = node!.AsObject();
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
                    var search = new TextBox { PlaceholderText = "按名称或 ID 搜索已加载音色" };
                    CompactField(search);
                    AutomationProperties.SetName(search, "搜索已加载音色");
                    var summary = Copy("请先刷新音色目录。", 12, Muted);
                    void Filter()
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
                        summary.Text = $"匹配 {count} / 已加载 {catalog.Count}" + (catalog.Cursor == null ? "" : " · 可加载下一页");
                    }
                    search.TextChanged += (_, _) => Filter();
                    var hint = Copy("", 12, Muted);
                    Button play = null!;
                    play = IconAction(playIcon, "试听音色", () => ToggleSample());
                    void RenderSample()
                    {
                        bool active = playing != null;
                        string action = active ? "停止试听" : "试听音色";
                        play.Content = Glyph(active ? Stop : playIcon);
                        AutomationProperties.SetName(play, action);
                        ToolTip.SetTip(play, action);
                        play.IsEnabled = active || supportsPreview && catalog.HasSample(SelectedId());
                        hint.Text = active ? "正在加载或播放样音…" : !supportsPreview ? "该供应商不支持试听。" :
                            SelectedId().Length == 0 ? "请刷新目录并选择具体音色。" :
                            play.IsEnabled ? "点击试听将联网读取公开样音。" : "目录未确认该音色有样音。";
                    }
                    async void ToggleSample()
                    {
                        if (playing != null) { playing.Cancel(); return; }
                        if (!Current() || _snapshot.State != "idle" || !supportsPreview || !catalog.HasSample(SelectedId())) return;
                        if (!Idle || _previewTask is { IsCompleted: false }) { hint.Text = "上次试听正在停止，请稍后重试。"; return; }
                        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
                        playing = stop;
                        RenderSample();
                        var task = PlaySample(selected, SelectedId(), stop.Token);
                        _previewTask = task;
                        _operations.Add(task);
                        var outcome = await task;
                        _operations.Remove(task);
                        playing = null;
                        if (!Current()) return;
                        RenderSample();
                        if (!stop.IsCancellationRequested) hint.Text = outcome;
                    }
                    box.DetachedFromVisualTree += (_, _) => playing?.Cancel();
                    box.SelectionChanged += (_, _) => { playing?.Cancel(); RenderSample(); };
                    RenderSample();
                    Button more = null!;
                    JsonObject? previous = null;
                    async void Load(bool append) => await Track("provider-voices", async () =>
                    {
                        if (pending != null || !Current()) return;
                        var config = ReadConfig();
                        if (required.Any(k => k != key && string.IsNullOrWhiteSpace(config[k]?.GetValue<string>())))
                        {
                            status.Text = "请先填写密钥等必填项。";
                            return;
                        }
                        config.Remove(key);
                        if (append && (catalog.Cursor == null || !JsonNode.DeepEquals(config, previous)))
                        {
                            status.Text = "配置已变更，请刷新音色目录。";
                            return;
                        }
                        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_window.Token);
                        pending = stop;
                        cancel.IsVisible = true;
                        status.Text = "正在联网加载音色…";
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
                            Filter();
                            RenderSample();
                            more.IsEnabled = catalog.Cursor != null;
                            status.Text = catalog.Count == 0 ? "目录为空，已保留当前选择。" :
                                catalog.Cursor == null ? "音色已全部加载。" : "可继续加载下一页。";
                        }
                        catch (Exception error)
                        {
                            if (Current()) status.Text = stop.IsCancellationRequested ? "刷新已取消，选择未变。" : error switch
                            {
                                RpcFault { Message: "busy" } => "音色服务繁忙，请稍后重试。",
                                RpcFault { Message: "auth_failed" } => "音色鉴权失败，请检查密钥和权限后重试。",
                                RpcFault { Message: "timeout" } or TimeoutException or OperationCanceledException => "加载音色超时，请重试。",
                                _ => "音色加载失败，选择未变。请检查配置和网络后重试。"
                            };
                        }
                        finally { pending = null; if (Current()) cancel.IsVisible = false; }
                    });
                    box.DropDownOpened += (_, _) =>
                    {
                        var config = ReadConfig();
                        config.Remove(key);
                        if (previous == null || !JsonNode.DeepEquals(config, previous)) Load(false);
                    };
                    more = IconAction("M5 9 H19 M5 15 H19 M9 19 L12 22 L15 19", "加载下一页音色", () => Load(true));
                    more.IsEnabled = false;
                    var refresh = IconAction("M20 11 A8 8 0 1 0 18 17 M20 4 V11 H13", "刷新音色首页", () => Load(false));
                    var find = IconAction("M17 10 A7 7 0 1 1 3 10 A7 7 0 1 1 17 10 M15 15 L22 22", "搜索音色", Filter);
                    play.HorizontalAlignment = refresh.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
                    rows.Add(Stack(FieldRow("会话音色", Columns("*,36,36", box, play, refresh)), hint));
                    extrasPanel.Add(Stack(FieldRow("搜索音色", Columns("*,36,36", search, find, more)), summary));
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
                    bool multi = !secret && key is "welcomeText" or "instructions";
                    TextBox box = multi ? new TextBox { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap } : new TextBox
                    {
                        PlaceholderText = secret ? "请输入密钥" : label,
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
                }
                AutomationProperties.SetName(field, label);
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
                else (shared ? sharedRows : persistKey && key == "model" ? extrasPanel : rows).Add(FieldRow(shared ? key == "instructions" ? "系统提示词" : "欢迎语" : label, field));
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
                    status.Text = "请填写必填项。";
                    return;
                }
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
                    values.ContainsKey("instructions") ? Public("instructions") ?? "" : Prefs.Common?.Instructions);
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
                status.Text = persistKey ? "已通过本地校验。开启语音可能计费。" : "已通过本地校验。";
            });
            StartupCrash.Stage = "provider-mount";
            var probe = IconAction("M4 13h4l3-9 4 16 2-7h4", "未提供连接测试，仅支持本地校验");
            probe.IsEnabled = false;
            var actions = Columns("*,36,28", new Border(), probe, apply);
            actions.Height = 38;
            actions.Margin = new Avalonia.Thickness(0, -8, 0, -8);
            rows.Add(actions);
            fieldPanel.Children.Clear();
            foreach (var row in rows) fieldPanel.Children.Add(row);
            fieldPanel.IsVisible = true;
            form.Children.Clear();
            load.IsVisible = false;
            if (extrasPanel.Count > 0)
            {
                var extra = Stack(extrasPanel.ToArray());
                extra.Margin = new Avalonia.Thickness(0, 8);
                form.Children.Add(new Expander
                {
                    Header = Copy("更多供应商参数 · 按声明显示", 12, Muted),
                    Background = Brushes.Transparent, BorderThickness = default,
                    Content = Card(extra), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
                });
            }
            if (sharedRows.Count > 0)
            {
                form.Children.Add(Copy("公共设置 · 所有供应商"));
                var sharedFields = Stack(sharedRows.ToArray());
                sharedFields.Margin = new Avalonia.Thickness(0, 8);
                form.Children.Add(new Expander
                {
                    Header = Copy("公共设置 · 欢迎语与系统提示词", 12, Muted),
                    Background = Brushes.Transparent, BorderThickness = default,
                    Content = Card(sharedFields), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
                });
            }
            status.Text = "字段和密钥仅在本机配置中读取；刷新音色不会启动通话。";
        });
        load.Click += async (_, _) => await Describe();
        load.IsVisible = false;
        if (selected != null)
        {
            status.Text = "正在读取本地配置字段…";
            form.Loaded += async (_, _) => { if (!fieldPanel.IsVisible) await Describe(); };
        }
        if (selected == null) status.Text = "选择供应商后自动读取本地配置字段。";
        load.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        var inputs = Stack(Columns("98,*,Auto", Copy("供应商"), choice, load), fieldPanel);
        inputs.Margin = new Avalonia.Thickness(0, 8);
        return Stack(status, Heading("语音服务"), Card(inputs), cancel, form);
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
        var config = new JsonObject { ["apiKey"] = saved.ApiKey };
        if (saved.Model != null) config["model"] = saved.Model;
        var common = Prefs.Resolve(saved);
        if (common.WelcomeText != null) config["welcomeText"] = common.WelcomeText;
        if (!string.IsNullOrWhiteSpace(common.Instructions)) config["instructions"] = common.Instructions;
        if (saved.VoiceId != null) config["voiceId"] = saved.VoiceId;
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
            var reply = await peer.CallAsync("provider.configure", new() { ["config"] = config.DeepClone() }, token: token);
            if (reply["valid"]?.GetValue<bool>() != true) throw new InvalidDataException();
        }
        CheckCurrent();
        VoiceLog.Mark(VoiceStage.ConfigReady);
        _validated = provider;
        _config = config;
        await _voice.StartAsync(provider, config, _catalog.For("tools").Where(t => Prefs.EnabledTools.Contains(t.Id)).ToArray());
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
