using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Netor.Saynextor.PluginRuntime;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

// MCP 设置页：列出所有 MCP 配置，提供添加、编辑、单个删除与批量删除。
// 宿主不读写 MCP 配置文件，所有读取与写入都经 mcp 插件 CLI 完成。
internal sealed partial class MainWindow
{
    private sealed record McpEntry(string Id, string Name, bool Enabled);
    private sealed class McpDraft
    {
        public string? OriginalId;
        public string Id = "", DisplayName = "", Transport = "stdio", Command = "";
        public string Arguments = "", WorkingDirectory = "", Environment = "";
        public string Url = "", Authorization = "";
        public bool Enabled = true;
    }

    private const string IconAdd = "M12 5 V19 M5 12 H19";
    private const string IconEdit = "M4 20 H8 L20 8 L16 4 L4 14 Z M14 6 L18 10";
    private const string IconTrash = "M4 7 H20 M9 7 V4 H15 V7 M6 7 L7 21 H17 L18 7";
    private const string IconCheck = "M4 12 L10 18 L20 6";
    private const string IconClose = "M6 6 L18 18 M18 6 L6 18";
    private const string IconBolt = "M4 13 H8 L11 4 L15 20 L17 13 H21";
    private const string IconRefresh = "M20 12 A8 8 0 1 1 17 6 M20 3 V8 H15";
    private const string IconBoxOff = "M5 5 H19 V19 H5 Z";
    private const string IconBoxOn = "M5 5 H19 V19 H5 Z M8 12 L11 15 L16 9";

    private Grid? _mcpNavItem;
    private List<McpEntry> _mcpEntries = [];
    private bool _mcpLoaded, _mcpLoading, _mcpWorking;
    private bool _mcpSelecting;
    private Border? _mcpOverlay;
    private HashSet<string> _mcpSelected = new(StringComparer.Ordinal);
    private McpDraft? _mcpDraft;
    private string[] _mcpPendingDelete = [];
    private string _mcpNotice = "";
    private bool _mcpNoticeError;

    private Plugin? McpPlugin => _catalog.For("tools").FirstOrDefault(p => p.Id == "mcp");

    // 一级导航「MCP 设置」仅在 mcp 工具已安装且已启用时显示。
    private bool McpAvailable => McpPlugin is not null && Prefs.EnabledTools.Contains("mcp");

    private void RefreshMcpNavigation()
    {
        if (_mcpNavItem is not null) _mcpNavItem.IsVisible = McpAvailable;
    }

    private static Control McpField(string label, Control field, Control? action = null)
    {
        if (action != null) action.Margin = new Thickness(8, 0, 0, 0);
        return Columns("98,*,Auto", Copy(label), field, action ?? new Border());
    }

    private static TextBox McpBox(string label, string text, bool multiline = false, bool secret = false)
    {
        var box = new TextBox
        {
            Text = text, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            PlaceholderText = label,
            PasswordChar = secret ? '●' : '\0', RevealPassword = false
        };
        CompactField(box);
        AutomationProperties.SetName(box, label);
        return box;
    }

    private async void RefreshMcpList()
    {
        var plugin = McpPlugin;
        if (plugin is null || _mcpLoading) return;
        _mcpLoading = true;
        var result = await McpCli.RunAsync(plugin, ["list"], null, 8000, _window.Token);
        _mcpLoading = false;
        if (_closing) return;
        if (result.ExitCode == 0)
        {
            var entries = new List<McpEntry>();
            var diagnostics = new List<string>();
            foreach (var raw in result.StdOut.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var parts = line.Split('\t');
                if (parts.Length == 3) entries.Add(new(parts[0], parts[1], bool.TryParse(parts[2], out var on) && on));
                else if (parts.Length == 2 && parts[0] == "diagnostic") diagnostics.Add(parts[1]);
            }
            _mcpEntries = entries;
            _mcpLoaded = true;
            _mcpSelected.IntersectWith(entries.Select(e => e.Id));
            if (_mcpSelecting && entries.Count == 0) _mcpSelecting = false;
            _mcpNotice = diagnostics.Count == 0 ? "" : $"有 {diagnostics.Count} 个配置文件无法读取：{string.Join("、", diagnostics)}";
            _mcpNoticeError = diagnostics.Count > 0;
        }
        else
        {
            // Mark loaded so rebuilding the page does not retry in a loop; the refresh button retries.
            _mcpLoaded = true;
            _mcpNotice = "读取配置失败：" + McpCli.Explain(result.StdErr.Length == 0 ? "io_error" : result.StdErr);
            _mcpNoticeError = true;
        }
        if (_page == PageMcp) Navigate(PageMcp);
    }

    private async void LoadMcpForm(McpEntry? entry)
    {
        if (entry is null)
        {
            _mcpDraft = new McpDraft();
            _mcpPendingDelete = [];
            Navigate(PageMcp);
            return;
        }
        var plugin = McpPlugin;
        if (plugin is null || _mcpWorking) return;
        _mcpWorking = true;
        var result = await McpCli.RunAsync(plugin, ["show", entry.Id], null, 8000, _window.Token);
        _mcpWorking = false;
        if (_closing || _page != PageMcp) return;
        if (result.ExitCode != 0 || JsonNode.Parse(result.StdOut) is not JsonObject node)
        {
            Toast("读取该配置失败：" + McpCli.Explain(result.StdErr.Length == 0 ? "io_error" : result.StdErr), ToastKind.Error);
            Navigate(PageMcp);
            return;
        }
        KeepMcpDraft(node, entry.Id);
        Navigate(PageMcp);
    }

    private void KeepMcpDraft(JsonObject node, string id)
    {
        string Text(string key) => node[key]?.GetValue<string>() ?? "";
        var arguments = node["Arguments"] as JsonArray;
        var environment = node["Environment"] as JsonObject;
        _mcpDraft = new McpDraft
        {
            OriginalId = id,
            Id = id,
            DisplayName = Text("DisplayName"),
            Enabled = node["Enabled"]?.GetValue<bool>() ?? true,
            Transport = Text("Transport") == "http" ? "http" : "stdio",
            Command = Text("Command"),
            Arguments = arguments is null ? "" : string.Join("\n", arguments.Select(a => a?.GetValue<string>() ?? "")),
            WorkingDirectory = Text("WorkingDirectory"),
            Environment = environment is null ? "" : string.Join("\n", environment.Select(pair => pair.Key + "=" + (pair.Value?.GetValue<string>() ?? ""))),
            Url = Text("Url"),
            Authorization = Text("Authorization")
        };
        _mcpPendingDelete = [];
    }

    private static bool TryBuildMcpJson(McpDraft draft, out JsonObject json, out string error)
    {
        json = new JsonObject
        {
            ["Version"] = 1, ["Id"] = draft.Id.Trim(), ["DisplayName"] = draft.DisplayName.Trim(),
            ["Enabled"] = draft.Enabled, ["Transport"] = draft.Transport
        };
        var environment = new JsonObject();
        foreach (var raw in draft.Environment.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            int separator = line.IndexOf('=');
            if (separator <= 0 || separator == line.Length - 1)
            {
                error = "环境变量每行需为 KEY=VALUE";
                return false;
            }
            var key = line[..separator].Trim();
            if (key.Length == 0) { error = "环境变量名不能为空"; return false; }
            environment[key] = (JsonNode)line[(separator + 1)..].Trim();
        }
        if (draft.Transport == "stdio")
        {
            json["Command"] = draft.Command.Trim();
            var arguments = new JsonArray();
            foreach (var raw in draft.Arguments.Replace("\r\n", "\n").Split('\n'))
            {
                var argument = raw.Trim();
                if (argument.Length > 0) arguments.Add((JsonNode)argument);
            }
            json["Arguments"] = arguments;
            if (!string.IsNullOrWhiteSpace(draft.WorkingDirectory)) json["WorkingDirectory"] = draft.WorkingDirectory.Trim();
        }
        else
        {
            json["Url"] = draft.Url.Trim();
            if (!string.IsNullOrWhiteSpace(draft.Authorization)) json["Authorization"] = draft.Authorization.Trim();
        }
        json["Environment"] = environment;
        error = "";
        return true;
    }

    // 页头右侧的三个图标按钮：多选/反选（一个按钮两种状态）、添加、删除。
    private Control McpHeaderActions()
    {
        if (!_mcpLoaded && !_mcpLoading && !_mcpWorking) RefreshMcpList();
        bool has = _mcpEntries.Count > 0;
        bool selecting = _mcpSelecting && has;
        int selected = _mcpSelected.Count;
        var pick = IconAction(selecting ? IconBoxOn : IconBoxOff,
            selecting ? $"已选 {selected} 项 · 点击反选" : "批量多选",
            () =>
            {
                if (_mcpWorking || _mcpEntries.Count == 0) return;
                if (!_mcpSelecting)
                {
                    _mcpSelecting = true;
                    _mcpSelected = _mcpEntries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
                }
                else
                {
                    _mcpSelected = _mcpEntries.Where(e => !_mcpSelected.Contains(e.Id)).Select(e => e.Id)
                        .ToHashSet(StringComparer.Ordinal);
                }
                Navigate(PageMcp);
            });
        if (selecting)
        {
            pick.Background = Selected;
            pick.BorderBrush = Lavender;
        }
        var add = IconAction(IconAdd, "添加 MCP", () => { if (!_mcpWorking) LoadMcpForm(null); });
        var removeSel = IconAction(IconTrash, selected == 0 ? "删除（先多选）" : $"删除所选 {selected} 项", () =>
        {
            if (_mcpWorking || _mcpSelected.Count == 0) return;
            _mcpPendingDelete = _mcpEntries.Where(e => _mcpSelected.Contains(e.Id)).Select(e => e.Id).ToArray();
            _mcpDraft = null;
            Navigate(PageMcp);
        });
        removeSel.IsEnabled = selected > 0 && !_mcpWorking;
        var actions = Across(pick, add, removeSel);
        actions.Spacing = 6;
        actions.VerticalAlignment = VerticalAlignment.Center;
        return actions;
    }

    private Control McpSettings()
    {
        if (!_mcpLoaded && !_mcpLoading && !_mcpWorking) RefreshMcpList();
        var rows = new List<Control>();
        if (_mcpNotice.Length > 0)
        {
            var notice = Copy(_mcpNotice, 12, Muted);
            if (_mcpNoticeError) notice.Foreground = new SolidColorBrush(Color.Parse("#FFBF92"));
            rows.Add(notice);
        }


        if (_mcpPendingDelete.Length > 0)
        {
            string id = _mcpPendingDelete[0];
            string label = _mcpPendingDelete.Length == 1
                ? $"确认删除「{_mcpEntries.FirstOrDefault(e => e.Id == id)?.Name ?? id}」？"
                : $"确认删除所选 {_mcpPendingDelete.Length} 个 MCP 配置？";
            var confirm = IconAction(IconCheck, "确认删除", () => _ = DeleteMcpAsync(_mcpPendingDelete));
            var cancel = IconAction(IconClose, "取消删除", () => { _mcpPendingDelete = []; Navigate(PageMcp); });
            confirm.Background = Selected;
            var confirmRow = Across(confirm, cancel);
            confirmRow.Spacing = 6;
            rows.Add(new Border
            {
                MinHeight = 40, Padding = new Thickness(6, 4), Child = Columns("*,Auto", Copy(label), confirmRow)
            });
        }

        if (_mcpLoading && !_mcpLoaded)
            rows.Add(Pad(Copy("正在读取 MCP 列表…", 12, Muted)));
        else if (_mcpEntries.Count == 0)
            rows.Add(Pad(Stack(Copy("尚未添加 MCP 服务", 12, Muted), Copy("点击右上角加号添加一个，或让 AI 运行 mcp 插件 CLI 添加。", 12, Muted))));
        else
        {
            if (_mcpPendingDelete.Length == 0 && rows.Count > 0)
                rows.Add(new Border { Height = 1, Background = Rule });
            foreach (var entry in _mcpEntries)
            {
                var item = entry;
                Control row;
                var title = Stack(Copy(item.Name.Length == 0 ? item.Id : item.Name),
                    Describe($"{item.Id} · {(item.Enabled ? "已启用" : "已禁用")}"));
                title.Spacing = 3;
                title.VerticalAlignment = VerticalAlignment.Center;
                var edit = IconAction(IconEdit, "编辑 " + item.Name, () => { if (!_mcpWorking) LoadMcpForm(item); });
                var delete = IconAction(IconTrash, "删除 " + item.Name, () =>
                {
                    if (_mcpWorking) return;
                    _mcpDraft = null;
                    _mcpPendingDelete = [item.Id];
                    Navigate(PageMcp);
                });
                var buttons = Across(edit, delete);
                buttons.Spacing = 6;
                if (_mcpSelecting)
                {
                    var pick = new CheckBox
                    {
                        IsChecked = _mcpSelected.Contains(item.Id), MinWidth = 0, MinHeight = 0, Height = 28,
                        Padding = default, Width = 28, HorizontalAlignment = HorizontalAlignment.Left
                    };
                    AutomationProperties.SetName(pick, "选择 " + item.Name);
                    ToolTip.SetTip(pick, "选择");
                    pick.Click += (_, _) =>
                    {
                        if (pick.IsChecked == true) _mcpSelected.Add(item.Id);
                        else _mcpSelected.Remove(item.Id);
                        Navigate(PageMcp);
                    };
                    row = new Border { MinHeight = 62, Padding = new Thickness(6, 6), Child = Columns("28,*,Auto", pick, title, buttons) };
                }
                else
                {
                    row = new Border { MinHeight = 62, Padding = new Thickness(6, 6), Child = Columns("*,Auto", title, buttons) };
                }
                rows.Add(HoverRow(row));
            }
        }
        return Card(rows.ToArray());
    }

    private static Control Pad(Control content)
    {
        var border = new Border { Padding = new Thickness(6, 8), Child = content };
        return border;
    }

    // 表单本身：只返回内容（字段 + 底栏），外层的浮动卡片与遮罩由 UpdateMcpOverlay 负责。
    private Control McpDraftContent(McpDraft draft)
    {
        bool adding = draft.OriginalId is null;
        var status = Copy("", 12, Muted);

        void SetStatus(string text, Brush color) { status.Text = text; status.Foreground = color; }

        var idBox = McpBox("ID，小写字母、数字和连字符", draft.Id);
        idBox.IsReadOnly = !adding;
        idBox.IsEnabled = adding;
        if (!adding) ToolTip.SetTip(idBox, "ID 与配置文件名绑定，新增后不可修改；如需更换请删除后重新添加。");
        idBox.TextChanged += (_, _) => draft.Id = idBox.Text ?? "";

        var nameBox = McpBox("显示名称", draft.DisplayName);
        nameBox.TextChanged += (_, _) => draft.DisplayName = nameBox.Text ?? "";

        var enabled = new CheckBox { IsChecked = draft.Enabled, MinHeight = 0, Height = 28, Content = "启用" };
        enabled.Click += (_, _) => draft.Enabled = enabled.IsChecked == true;

        var transport = SelectField("传输方式", ["stdio", "http"], draft.Transport == "http" ? 1 : 0);
        transport.SelectionChanged += (_, _) => draft.Transport = transport.SelectedIndex == 1 ? "http" : "stdio";

        var command = McpBox("可执行名或路径，如 npx、python", draft.Command);
        command.TextChanged += (_, _) => draft.Command = command.Text ?? "";
        var arguments = McpBox("参数，每行一个", draft.Arguments, multiline: true);
        arguments.TextChanged += (_, _) => draft.Arguments = arguments.Text ?? "";
        var workdir = McpBox("工作目录（可选）", draft.WorkingDirectory);
        workdir.TextChanged += (_, _) => draft.WorkingDirectory = workdir.Text ?? "";
        var url = McpBox("http 或 https 地址", draft.Url);
        url.TextChanged += (_, _) => draft.Url = url.Text ?? "";
        var token = McpBox("授权令牌（可选）", draft.Authorization, secret: true);
        token.TextChanged += (_, _) => draft.Authorization = token.Text ?? "";
        var environment = McpBox("环境变量，每行 KEY=VALUE", draft.Environment, multiline: true);
        environment.TextChanged += (_, _) => draft.Environment = environment.Text ?? "";

        var stdio = Stack(McpField("命令", command), McpField("参数", arguments), McpField("工作目录", workdir));
        var http = Stack(McpField("地址", url), McpField("授权令牌", token));
        void RenderTransport()
        {
            bool useHttp = draft.Transport == "http";
            stdio.IsVisible = !useHttp;
            http.IsVisible = useHttp;
        }
        RenderTransport();
        bool switching = false;
        transport.SelectionChanged += (_, _) =>
        {
            if (switching) return;
            switching = true;
            RenderTransport();
            switching = false;
        };

        var test = IconAction(IconBolt, "测试连接（不保存）");
        test.Click += async (_, _) =>
        {
            if (_mcpWorking) return;
            var plugin = McpPlugin;
            if (plugin is null) return;
            if (!TryBuildMcpJson(draft, out var json, out var error))
            {
                SetStatus(error, new SolidColorBrush(Color.Parse("#FFBF92")));
                return;
            }
            if (string.IsNullOrWhiteSpace(draft.Id)) { SetStatus("请先填写 ID", new SolidColorBrush(Color.Parse("#FFBF92"))); return; }
            _mcpWorking = true;
            test.Content = new Spinner(() => !_still && IsActive && WindowState != WindowState.Minimized, 16);
            SetStatus("正在测试连接…", Lavender);
            var result = await McpCli.RunAsync(plugin, ["test", "-", "--timeout", "20"], json.ToJsonString(), 30000, _window.Token);
            _mcpWorking = false;
            test.Content = Glyph(IconBolt);
            if (_closing || _page != PageMcp) return;
            if (result.ExitCode == 0 && JsonNode.Parse(result.StdOut) is JsonObject outcome && outcome["ok"]?.GetValue<bool>() == true)
            {
                int tools = outcome["tools"]?.GetValue<int>() ?? 0;
                SetStatus($"连接成功 · 发现 {tools} 个工具", Success);
            }
            else
            {
                string code = result.StdErr;
                if (code.Length == 0 && JsonNode.Parse(result.StdOut) is JsonObject failure)
                    code = failure["code"]?.GetValue<string>() ?? "";
                SetStatus("连接失败：" + McpCli.Explain(code.Length == 0 ? "start_failed" : code), new SolidColorBrush(Color.Parse("#FFBF92")));
            }
        };

        var save = IconAction(IconCheck, "保存 MCP 配置", () => { });
        save.Background = Brush.Parse("#AC98FF");
        save.BorderBrush = Brush.Parse("#C7BDFF");
        save.Resources["ButtonBackgroundPointerOver"] = save.BorderBrush;
        save.Resources["ButtonBackgroundPressed"] = Lavender;
        save.Content = Glyph(IconCheck, stroke: Brush.Parse("#19152B"));
        var cancel = IconAction(IconClose, "取消编辑", () => { _mcpDraft = null; Navigate(PageMcp); });
        save.Click += async (_, _) =>
        {
            if (_mcpWorking) return;
            var plugin = McpPlugin;
            if (plugin is null) return;
            if (!TryBuildMcpJson(draft, out var json, out var error))
            {
                SetStatus(error, new SolidColorBrush(Color.Parse("#FFBF92")));
                return;
            }
            if (string.IsNullOrWhiteSpace(draft.Id) || string.IsNullOrWhiteSpace(draft.DisplayName))
            {
                SetStatus("请填写 ID 和显示名称", new SolidColorBrush(Color.Parse("#FFBF92")));
                return;
            }
            if (draft.Transport == "stdio" && string.IsNullOrWhiteSpace(draft.Command))
            {
                SetStatus("stdio 传输需要填写命令", new SolidColorBrush(Color.Parse("#FFBF92")));
                return;
            }
            if (draft.Transport == "http" && string.IsNullOrWhiteSpace(draft.Url))
            {
                SetStatus("http 传输需要填写地址", new SolidColorBrush(Color.Parse("#FFBF92")));
                return;
            }
            _mcpWorking = true;
            save.Content = new Spinner(() => !_still && IsActive && WindowState != WindowState.Minimized, 16, Brush.Parse("#19152B"));
            var result = await McpCli.RunAsync(plugin, ["add", "-"], json.ToJsonString(), 10000, _window.Token);
            _mcpWorking = false;
            if (_closing) return;
            if (result.ExitCode != 0) save.Content = Glyph(IconCheck, stroke: Brush.Parse("#19152B"));
            if (result.ExitCode == 0)
            {
                _mcpDraft = null;
                _mcpPendingDelete = [];
                _toolCounts.Remove("mcp");
                Toast(adding ? "已添加 MCP" : "已保存 MCP", ToastKind.Success);
                RefreshMcpList();
                if (_page == PageMcp) Navigate(PageMcp);
            }
            else
            {
                SetStatus("保存失败：" + McpCli.Explain(result.StdErr.Length == 0 ? "invalid_config" : result.StdErr), new SolidColorBrush(Color.Parse("#FFBF92")));
            }
        };

        var footer = Columns("*,28,28,28", status, test, cancel, save);
        footer.Height = 36;
        footer.Margin = new Thickness(0, 4, 0, 0);

        var form = Stack(
            McpField("ID", idBox), McpField("显示名称", nameBox), McpField("状态", enabled),
            McpField("传输方式", transport), stdio, http,
            McpField("环境变量", environment), footer);
        form.Spacing = 6;
        return form;
    }

    // 添加 / 编辑浮动层：盖在页面内容之上，不占用列表空间。
    private void UpdateMcpOverlay()
    {
        if (_mcpOverlay is null) return;
        var draft = _page == PageMcp ? _mcpDraft : null;
        if (draft is null)
        {
            _mcpOverlay.IsVisible = false;
            _mcpOverlay.Child = null;
            return;
        }
        bool adding = draft.OriginalId is null;
        var title = Copy(adding ? "添加 MCP" : $"编辑 MCP · {draft.OriginalId}", 15);
        title.FontWeight = Avalonia.Media.FontWeight.Bold;
        var close = IconAction(IconClose, "关闭", () => { _mcpDraft = null; Navigate(PageMcp); });
        var head = Columns("*,28", title, close);
        var body = McpDraftContent(draft);
        var panel = new Border
        {
            Width = 560,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            CornerRadius = Compact,
            BorderThickness = new Thickness(1),
            BorderBrush = Avalonia.Media.Brush.Parse("#54CBD2E5"),
            Background = new Avalonia.Media.LinearGradientBrush
            {
                EndPoint = new Avalonia.RelativePoint(1, .45, Avalonia.RelativeUnit.Relative),
                GradientStops =
                {
                    new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse("#F2545863"), 0),
                    new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse("#F21D212B"), .36),
                    new Avalonia.Media.GradientStop(Avalonia.Media.Color.Parse("#F22E3044"), 1)
                }
            },
            BoxShadow = Avalonia.Media.BoxShadows.Parse("inset 0 1 0 #21EEF1FA, 0 12 34 #660E1119"),
            Padding = new Thickness(16, 12, 16, 14),
            Child = Stack(head, body)
        };
        ((Avalonia.Controls.StackPanel)panel.Child!).Spacing = 8;
        var scroller = new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Margin = new Thickness(20)
        };
        _mcpOverlay.Child = scroller;
        _mcpOverlay.IsVisible = true;
    }

    private async Task DeleteMcpAsync(string[] ids)
    {
        if (_mcpWorking || ids.Length == 0) return;
        var plugin = McpPlugin;
        if (plugin is null) return;
        _mcpWorking = true;
        var result = await McpCli.RunAsync(plugin, ["remove", .. ids], null, 10000, _window.Token);
        _mcpWorking = false;
        if (_closing) return;
        _mcpPendingDelete = [];
        _mcpSelected.Clear();
        _toolCounts.Remove("mcp");
        if (result.ExitCode == 0) Toast(ids.Length == 1 ? "已删除 MCP" : $"已删除 {ids.Length} 个 MCP", ToastKind.Success);
        else Toast("删除失败：" + McpCli.Explain(result.StdErr.Length == 0 ? "io_error" : result.StdErr), ToastKind.Error);
        RefreshMcpList();
        if (_page == PageMcp) Navigate(PageMcp);
    }
}
