using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Netor.Seenextor.Core;
using Netor.Seenextor.PluginRuntime;
using Arc = TKCode.Arc;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    private Task? _previewTask;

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

    private Control Provider()
    {
        if (!Idle)
            return Stack(Copy("请先挂断再修改供应商"), Line(StateLabel, Copy(ConnectionLabel),
                IconAction(Stop, "挂断", Hangup)));
        var choice = PluginChoice("provider", "供应商", Prefs.ProviderId, id =>
        {
            if (id == Prefs.ProviderId) return;
            _validated = null;
            _config = null;
            Prefs.ProviderId = id;
            Navigate(1);
        });
        var form = Stack();
        CancellationTokenSource? pending = null;
        CancellationTokenSource? playing = null;
        var cancel = new Arc.Button { Content = "取消刷新", IsVisible = false };
        cancel.Click += (_, _) => pending?.Cancel();
        form.DetachedFromVisualTree += (_, _) => pending?.Cancel();
        var status = Copy("读取字段和校验仅在本地进行，不测试上游鉴权。", 12, Muted);
        var selected = SelectedProvider;
        int generation = _generation;
        bool Current() => !_closing && generation == _generation && SelectedProvider == selected;
        var load = new Arc.Button { Content = "读取配置", IsEnabled = selected != null };
        async void Track(Func<Task> action)
        {
            if (!Current() || selected == null) return;
            async Task Run()
            {
                playing?.Cancel();
                form.IsEnabled = load.IsEnabled = false;
                try { await action(); }
                catch { if (Current()) status.Text = "读取或校验失败，请检查插件版本和字段内容。"; }
                finally { form.IsEnabled = load.IsEnabled = true; }
            }
            var task = Run();
            _operations.Add(task);
            await task;
            _operations.Remove(task);
        }
        load.Click += (_, _) => Track(async () =>
        {
            await using var client = await Task.Run(() => PluginPeer.OpenAsync(selected!, token: _window.Token));
            var description = await client.CallAsync("provider.describe", new(), token: _window.Token);
            if (!Current()) return;
            client.CheckIdentity(description, false);
            var version = description["configVersion"]!.GetValue<int>();
            if (version < 1) throw new InvalidDataException();
            var schema = description["configSchema"]!.AsObject();
            var fields = schema["properties"]!.AsObject();
            if (fields.Count > 64 || schema["type"]?.GetValue<string>() != "object") throw new InvalidDataException();
            var required = schema["required"]?.AsArray().Select(n => n!.GetValue<string>()).ToHashSet() ?? new HashSet<string>();
            var saved = Prefs.Voice.GetValueOrDefault(selected!.Id);
            if (saved?.Version != version) saved = null;
            // Only the bundled MOSS schema has a fixed upstream and a known API-key slot.
            bool persistKey = IsBundledMoss(selected) &&
                fields["apiKey"]?["format"]?.GetValue<string>() == "secret" &&
                !fields.ContainsKey("endpoint") && !fields.ContainsKey("url");
            string restoredKey = persistKey ? saved?.ApiKey ?? "" : "";
            var values = new Dictionary<string, Func<string>>();
            var secrets = new HashSet<string>();
            var rows = new List<Control>();
            bool supportsPreview = description["capabilities"]!.AsArray().Any(n => n?.GetValue<string>() == "voices.preview");
            bool directory = description["capabilities"]!.AsArray().Any(n => n?.GetValue<string>() == "voices.list");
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
                if (spec["type"]?.GetValue<string>() != "string") throw new InvalidDataException();
                var label = (spec["title"]?.GetValue<string>() ?? key) + (required.Contains(key) ? " *" : "");
                bool secret = key == "apiKey" || spec["format"]?.GetValue<string>() == "secret";
                if (secret) secrets.Add(key);
                string? preference = key switch
                {
                    "model" => saved?.Model, "voiceId" => saved?.VoiceId, "instructions" => saved?.Instructions,
                    "welcomeText" => saved?.WelcomeText, _ => null
                };
                var value = (_validated == selected ? _config?[key]?.GetValue<string>() : null)
                    ?? (secret ? (key == "apiKey" ? restoredKey : "") : preference ?? spec["default"]?.GetValue<string>() ?? "");
                Control field;
                if (!secret && spec["x-source"]?.GetValue<string>() == "provider.voices.list" && directory)
                {
                    var box = SelectField(label, [], -1);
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
                            names.Add("未在目录中确认 · " + keep);
                        }
                        foreach (var (id, name) in voices)
                        {
                            ids.Add(id);
                            names.Add(name == id ? id : $"{name} · {id}");
                        }
                        box.ItemsSource = names.ToArray();
                        box.SelectedIndex = ids.IndexOf(keep);
                    }
                    Populate(new(), value);
                    const string playIcon = "M6 4 L20 12 L6 20 Z";
                    var catalog = new VoiceDirectory();
                    var search = new Arc.Input { Size = Arc.ControlSize.Small, Placeholder = "按名称或 ID 搜索已加载音色" };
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
                    TKCode.Arc.Button play = null!;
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
                    TKCode.Arc.Button more = null!;
                    JsonObject? previous = null;
                    void Load(bool append) => Track(async () =>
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
                        finally { pending = null; cancel.IsVisible = false; }
                    });
                    more = IconAction("M12 4 V20 M4 12 H20", "加载下一页音色", () => Load(true));
                    more.IsEnabled = false;
                    var refresh = IconAction("M20 11 A8 8 0 1 0 18 17 M20 4 V11 H13", "刷新音色首页", () => Load(false));
                    rows.Add(Stack(FieldRow("搜索音色", Columns("*,36", search, more)), summary));
                    rows.Add(Stack(FieldRow(label, Columns("*,36,36", box, play, refresh)), hint));
                    continue;
                }
                if (!secret && spec["enum"] is JsonArray options)
                {
                    var names = options.Select(x => x!.GetValue<string>()).ToArray();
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
                    TextBox box = multi ? new Arc.Textarea() : new Arc.Input
                    {
                        Size = Arc.ControlSize.Small, Placeholder = secret ? "请输入密钥" : label,
                        PasswordChar = secret ? '●' : '\0', RevealPassword = false, IsUndoEnabled = !secret
                    };
                    box.MinWidth = 140;
                    if (multi) box.MinHeight = 64;
                    else CompactField(box);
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
                else rows.Add(FieldRow(label, field));
            }
            var apply = new Arc.Button { Content = "校验并保存" };
            apply.Click += (_, _) => Track(async () =>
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
                if (!Current() || result["valid"]?.GetValue<bool>() != true) throw new InvalidDataException();
                string? Public(string key) => secrets.Contains(key) ? null : config[key]?.GetValue<string>();
                Prefs.Voice[selected.Id] = new VoiceOptions(version, Public("model"), Public("welcomeText"), Public("instructions"), Public("voiceId"),
                    persistKey ? config["apiKey"]?.GetValue<string>() : null);
                _validated = selected;
                _config = config;
                Save();
                status.Text = _settings.Warning ?? (persistKey
                    ? "已通过本地校验，密钥已明文保存。开启语音可能计费。"
                    : "已通过本地校验，密钥仅本次有效。");
            });
            form.Children.Clear();
            form.Children.Add(Card(rows.ToArray()));
            form.Children.Add(apply);
            status.Text = persistKey ? "密钥将明文保存至启动目录 settings/settings.json，刷新音色不会启动通话。" : "密钥仅保留在本次内存中，刷新音色不会启动通话。";
        });
        return Stack(Card(Line("供应商", choice, load)), status, cancel, form);
    }

    private static Control FieldRow(string label, Control field, Control? action = null)
    {
        var row = Stack(Copy(label), action == null ? field : Columns("*,36", field, action));
        row.Margin = new Avalonia.Thickness(0, 6);
        return row;
    }

    private static bool IsBundledMoss(Plugin plugin) => plugin.Id == "moss" &&
        Path.GetFullPath(plugin.EntryPath).StartsWith(
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "plugins", "moss")) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);


    private async Task RestoreAndStart(Plugin provider, VoiceOptions saved, CancellationToken token)
    {


        int generation = _generation;
        bool Current() => !token.IsCancellationRequested && !_closing && generation == _generation && SelectedProvider == provider && _snapshot.State == "idle";
        try
        {
            var config = new JsonObject { ["apiKey"] = saved.ApiKey };
            if (saved.Model != null) config["model"] = saved.Model;
            if (saved.WelcomeText != null) config["welcomeText"] = saved.WelcomeText;
            if (saved.Instructions != null) config["instructions"] = saved.Instructions;
            if (saved.VoiceId != null) config["voiceId"] = saved.VoiceId;
            await using (var peer = await PluginPeer.OpenAsync(provider, token: token))
            {
                var desc = await peer.CallAsync("provider.describe", new(), token: token);
                if (!Current()) return;
                peer.CheckIdentity(desc, false);
                var fields = desc["configSchema"]?["properties"]?.AsObject();
                if (desc["configVersion"]?.GetValue<int>() != saved.Version || fields == null ||
                    fields["apiKey"]?["format"]?.GetValue<string>() != "secret" ||
                    fields.ContainsKey("endpoint") || fields.ContainsKey("url"))
                    throw new InvalidDataException();
                var reply = await peer.CallAsync("provider.configure", new() { ["config"] = config.DeepClone() }, token: token);
                if (reply["valid"]?.GetValue<bool>() != true) throw new InvalidDataException();
            }
            if (!Current()) return;
            _validated = provider;
            _config = config;
            await _voice.StartAsync(provider, config, _catalog.For("tools").Where(t => Prefs.EnabledTools.Contains(t.Id)).ToArray());
        }
        catch (Exception) { if (Current()) Navigate(1); }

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
