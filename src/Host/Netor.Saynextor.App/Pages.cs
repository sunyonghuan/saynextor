using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Animation;
using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow
{
    private static readonly string[] Poses = ["待机", "正在聆听", "思考中", "正在说话"];
    private readonly OrbClock _orb = new();
    private SoundRing Ring() => new(_orb, () => !Idle, () => IsVisible && !_still && WindowState != WindowState.Minimized);
    private bool _previewTalk;
    private Control Overview()
    {
        bool idle = Idle;
        var brand = Copy("Saynextor", 38);
        brand.Foreground = new SolidColorBrush(Color.Parse("#F6F6FF"));
        brand.FontWeight = FontWeight.Bold;
        // Idle shows the microphone; during a session the same button becomes a moving equalizer
        // (a square reads as a stalled media control) and a second click hangs up. Shape, label and
        // enabled state are derived from the real state again on every rebuild.
        bool AnimateTalk() => !_still && IsVisible && WindowState != WindowState.Minimized;
        var halo = new TalkHalo(() => !Idle, AnimateTalk);
        var talkInk = new SolidColorBrush(Color.Parse("#19152B"));
        var talk = IconAction(Mic, "", () =>
        {
            if (!Idle) Hangup(); else BeginVoice();
        });
        // 挂断按钮动效：麦克风 ↔ 均衡器切换时轻弹一下，红紫底色平滑过渡；
        // 挂断中显示旋转指示，替代不可点的均衡器。减少动态时全部退化为瞬时切换。
        var talkZoom = new ScaleTransform(1, 1);
        talk.RenderTransform = talkZoom;
        talk.RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative);
        talk.Transitions = new Transitions
        {
            new BrushTransition { Property = Button.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(240) },
            new BrushTransition { Property = Button.BorderBrushProperty, Duration = TimeSpan.FromMilliseconds(240) }
        };
        bool talkWasIdle = Idle;
        void RenderTalk()
        {
            bool on = Idle;
            bool busy = _snapshot.State is "recovering" or "stopping";
            string label = busy ? "挂断中" : on ? "开启语音（可能计费）" : "挂机 · 挂断当前会话";
            talk.Background = new SolidColorBrush(Color.Parse(on ? "#AC98FF" : "#FF868D"));
            talk.BorderBrush = new SolidColorBrush(Color.Parse(on ? "#C7BDFF" : "#FF909C"));
            talk.Content = busy ? new Spinner(AnimateTalk, 16, talkInk)
                : on ? Glyph(Mic, 16, talkInk) : new Equalizer(AnimateTalk, 16, talkInk);
            talk.IsEnabled = !busy;
            AutomationProperties.SetName(talk, label);
            ToolTip.SetTip(talk, label);
            if (on != talkWasIdle)
            {
                talkWasIdle = on;
                if (AnimateTalk()) Pulse(talkZoom, 220, .16);
            }
        }
        RenderTalk();
        halo.Notify();
        var interrupt = IconAction("M8 5 V19 M16 5 V19", "打断当前回答", () => _ = _voice.InterruptAsync());
        interrupt.IsEnabled = _snapshot.State is "thinking" or "speaking";
        _meter = Copy("", 12, Muted);
        UpdateLevel();
        brand.LetterSpacing = -1;
        brand.VerticalAlignment = VerticalAlignment.Center;
        brand.LineHeight = brand.FontSize * 1.45;
        var slogan = Copy("预言未来的人", 12, Muted);
        slogan.LetterSpacing = 4;
        slogan.Margin = new Thickness(0, 7, 0, 28);
        slogan.Foreground = new SolidColorBrush(Color.Parse("#C6C2E7"));
        interrupt.IsVisible = !idle;
        var line = Copy(idle ? (Prefs.Standby ? "唤醒词 · " + Prefs.WakeWord : "唤醒词已关闭") : _snapshot.Note, 12, Muted);
        line.Margin = new Thickness(0, 8, 0, 0);
        _meter.IsVisible = !idle;
        var talkSlot = new Grid { Width = 28, Height = 28 };
        talkSlot.Children.Add(halo);
        talkSlot.Children.Add(talk);
        var identity = Stack(brand, slogan, Across(talkSlot, Copy(StateLabel, 13, Mint), interrupt), line, _meter);
        identity.Spacing = 0;
        identity.VerticalAlignment = VerticalAlignment.Center;
        var orb = new Grid { Margin = new Thickness(0,-30,0,-8), Children = { Ring() },
            Background = new RadialGradientBrush { GradientStops = {
                new GradientStop(Color.Parse("#3D7769E8"),0),new GradientStop(Color.Parse("#007769E8"),1) } } };
        var hero = Columns("37*,63*", new Border(), orb);
        hero.Margin = new Thickness(0, 34, 0, 0);
        Grid.SetColumnSpan(identity, 2);
        hero.Children.Add(identity);
        void ResizeHero()
        {
            hero.Height = Math.Clamp(Math.Min(ClientSize.Height - 374, ClientSize.Width * .44), 150, 510);
            identity.Margin = new Thickness(Math.Max(0, ClientSize.Width - 184) * .04,0,0,0);
            brand.FontSize = Math.Clamp((ClientSize.Width - 2) * .043,24,38);
            brand.LineHeight = brand.FontSize * 1.45;
        }
        hero.Loaded += (_, _) => ResizeHero();
        ResizeHero();
        hero.AttachedToVisualTree += (_, _) => SizeChanged += Resize;
        hero.DetachedFromVisualTree += (_, _) => SizeChanged -= Resize;
        void Resize(object? sender, SizeChangedEventArgs e) => ResizeHero();

        var tools = _catalog.For("tools").ToArray();
        var enabled = tools.Count(p => Prefs.EnabledTools.Contains(p.Id));
        var heading = Heading("系统状态");
        heading.Margin = new Thickness(0, 0, 12, 0);
        var rule = new Border
        {
            Height = 1, Background = new LinearGradientBrush
            {
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#54CBD2E5"), 0),
                    new GradientStop(Color.Parse("#00CBD2E5"), .85), new GradientStop(Color.Parse("#55BAA9FF"), 1) }
            }
        };
        var section = Columns("Auto,*", heading, rule);
        section.Margin = new Thickness(0, 4, 0, 0);
        return Stack(hero, section, SystemStatus(idle, enabled, tools.Length), TodayStrip());
    }

    private static string AnimationName(string id) => id switch
    {
        "atom" => "微元 Atom",
        "blink" => "小眸 Blink",
        _ => id
    };

    private string Selection(string role, string? id)
    {
        if (id is null) return role == "animation" ? "内置 · 玻璃原子" : "未配置";
        return _catalog.For(role).Any(p => p.Id == id) ? $"已配置 · {id}" : $"{id} · 不可用";
    }

    private ComboBox Choice(string label, string[] options, int index, Action<int> change)
    {
        var box = SelectField(label, options, index);
        int generation = _generation;
        box.PropertyChanged += (_, e) =>
        {
            int next = box.SelectedIndex;
            if (_closing || generation != _generation || e.Property.Name != nameof(box.SelectedIndex) ||
                (uint)next >= (uint)options.Length || next == index) return;
            index = next;
            change(next);
            Save();
        };
        return box;
    }

    private Control PluginChoice(string role, string label, string? current, Action<string?> change)
    {
        var plugins = _catalog.For(role).ToArray();
        List<string> labels = [Selection(role, null)];
        labels.AddRange(plugins.Select(p => $"{(role == "animation" ? AnimationName(p.Id) : p.Id)} · {p.Version}"));
        int index = Array.FindIndex(plugins, p => p.Id == current) + 1;
        if (current != null && index == 0)
        {
            index = labels.Count;
            labels.Add(Selection(role, current));
        }
        return Choice(label, labels.ToArray(), index, i =>
            change(i == 0 ? null : i <= plugins.Length ? plugins[i - 1].Id : current));
    }

    // 开关样式（用于“待机时监听唤醒词”）：比复选框更直接地表达开/关两态，文字说明放进悬停提示。
    private ToggleSwitch Switch(string label, bool value, Action<bool> change)
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = value, MinWidth = 0, MinHeight = 0, Padding = default,
            OnContent = null, OffContent = null, FontSize = 12,
            // 固定宽度并贴右：Fluent 模板在开关右侧还给内容列留了空位，不固定宽度会多出一截空白。
            Width = 40, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            // 不写死高度：Fluent 的开关轨道比 24 高，写死会把下半截裁掉。
        };
        AutomationProperties.SetName(toggle, label);
        ToolTip.SetTip(toggle, label);
        ToolTip.SetShowDelay(toggle, 300);
        toggle.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != nameof(toggle.IsChecked)) return;
            change(toggle.IsChecked == true);
            Save();
        };
        return toggle;
    }

    private CheckBox Toggle(string label, bool value, Action<bool> change)
    {
        var toggle = new CheckBox { MinWidth = 0, MinHeight = 0, Height = 28, Padding = default, IsChecked = value, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(toggle, label);
        toggle.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != nameof(toggle.IsChecked)) return;
            change(toggle.IsChecked == true);
            Save();
        };
        return toggle;
    }

    // Plugin row: display name (fallback id), description in small muted text,
    // then version and the plugin's own tool count.
    private StackPanel PluginSummary(Plugin p)
    {
        var result = Stack(Copy(p.Name), Describe(string.IsNullOrWhiteSpace(p.Description) ? "未提供简介" : p.Description));
        var meta = Across(MetaItem(TagIcon, p.Version, "版本 " + p.Version), MetaItem(Wrench, ToolCountHint(p.Id), ToolCountTip(p.Id)));
        meta.Spacing = 12;
        meta.Margin = new Thickness(0, 4, 0, 0);
        result.Children.Add(meta);
        result.Spacing = 3;
        result.VerticalAlignment = VerticalAlignment.Center;
        return result;
    }

    // 列表行的悬停走马灯边框（工具插件、动画表现、MCP 设置共用）。
    private Control HoverRow(Control child)
    {
        // 透明底让整行（含内边距）都能命中指针，悬停走马灯才不会只在外层文字处响应。
        if (child is Border { Background: null } border) border.Background = Brushes.Transparent;
        return new MarqueeRow(() => _still, child);
    }

    // 列表里的说明文字：比主标题小两号，用蓝灰次级色与主题的淡金/淡紫区分，行间留出呼吸空间。
    internal static TextBlock Describe(string text)
    {
        var block = Copy(text, 11.5, Muted);
        block.Foreground = Subtle;
        block.Margin = new Thickness(0, 0, 0, 0);
        return block;
    }

    // 图标 + 数值：图标承担语义（标签=版本、扳手=工具数），不写“版本”“工具”字样。
    private static Control MetaItem(string icon, string text, string tip)
    {
        var glyph = Glyph(icon, 12, Secondary);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var row = Across(glyph, Copy(text, 12, Muted));
        row.Spacing = 4;
        row.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(row, tip);
        AutomationProperties.SetName(row, tip);
        return row;
    }

    private static StackPanel StackDescription(string title, string hint)
    {
        var result = Stack(Copy(title), Describe(hint));
        result.Spacing = 3;
        result.VerticalAlignment = VerticalAlignment.Center;
        return result;
    }

    // Per-plugin tool counts from a short-lived handshake probe; null = unknown.
    private bool _reloadingTools;
    private int _toolProbeGeneration;

    private async Task ReloadToolPluginsAsync()
    {
        if (_closing || _reloadingTools) return;
        bool CanReload()
        {
            if (!Idle) Toast("请先挂断当前会话，再刷新工具插件", ToastKind.Info);
            else if (_mcpLoading || _mcpWorking) Toast("请等待 MCP 操作完成后再刷新", ToastKind.Info);
            else return true;
            return false;
        }
        if (!CanReload()) return;
        _reloadingTools = true;
        try
        {
            Navigate(PageTools);
            var next = await Task.Run(_catalog.RescanTools);
            // A wake-up or navigation can occur while the disk scan is running.
            if (_closing || _page != PageTools || !CanReload()) return;
            foreach (var old in _catalog.For("tools"))
                if (ToolRegistry.IsResident(old.Id)) _tools.Stop(old.Id);
            _catalog = next;
            _toolProbeGeneration++;
            _toolCountPending.Clear();
            _toolCounts.Clear();
            _mcpLoaded = false;
            RefreshMcpNavigation();
            StartResidentTools();
            var message = $"已扫描到 {next.For("tools").Count()} 个工具插件";
            if (next.Issues.Count == 0) Toast(message, ToastKind.Success);
            else Toast($"{message}，插件目录有 {next.Issues.Count} 项异常，详见设置", ToastKind.Info);
        }
        catch (Exception)
        {
            if (!_closing) Toast("刷新工具插件失败，请检查插件目录", ToastKind.Error);
        }
        finally
        {
            _reloadingTools = false;
            if (!_closing && _page == PageTools) Navigate(PageTools);
        }
    }

    // Keeps the Tools page honest: no count is invented before the plugin reports.
    private readonly Dictionary<string, (int? Count, long At)> _toolCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _toolCountPending = new(StringComparer.Ordinal);
    private const long ToolCountFreshMs = 15000;

    // 数值文本：探测中 … ；未知 ? ；成功为数字。语义由扳手图标承担，文字只给值。
    private string ToolCountHint(string id)
    {
        if (ToolRegistry.IsResident(id) && Prefs.EnabledTools.Contains(id))
            return _tools.IsReady(id) ? _tools.Count(id).ToString() : "?";
        if (_toolCountPending.Contains(id)) return "…";
        if (!_toolCounts.TryGetValue(id, out var entry)) return "?";
        return entry.Count is int n ? n.ToString() : "?";
    }

    private string ToolCountTip(string id)
    {
        if (ToolRegistry.IsResident(id) && Prefs.EnabledTools.Contains(id))
            return _tools.IsReady(id) ? $"该插件提供 {_tools.Count(id)} 个工具" : "尚未收到常驻插件的工具列表";
        if (_toolCountPending.Contains(id)) return "正在获取工具数…";
        if (!_toolCounts.TryGetValue(id, out var entry)) return "工具数未知";
        return entry.Count is int n ? $"该插件提供 {n} 个工具" : "工具数未知";
    }

    private void ProbeToolCounts(Plugin[] tools)
    {
        // Probing starts the plugin process; never during an active session.
        if (_reloadingTools || !Idle) return;
        var generation = _toolProbeGeneration;
        long now = Environment.TickCount64;
        foreach (var p in tools)
        {
            // Use the live resident catalog instead of spawning a second MCP process.
            if (ToolRegistry.IsResident(p.Id) && Prefs.EnabledTools.Contains(p.Id)) continue;
            if (_toolCounts.TryGetValue(p.Id, out var cached) && now - cached.At < ToolCountFreshMs) continue;
            if (!_toolCountPending.Add(p.Id)) continue;
            var id = p.Id;
            _ = Task.Run(async () =>
            {
                int? n = await ToolProbe.CountAsync(p, _window.Token);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_closing || generation != _toolProbeGeneration) return;
                    _toolCountPending.Remove(id);
                    _toolCounts[id] = (n, Environment.TickCount64);
                    if (_page == PageTools) Navigate(PageTools);
                });
            });
        }
    }

    private Control Tools()
    {
        const string handset = "M2 15Q1 9 12 9Q23 9 22 15L17 16L15 13Q12 12 9 13L7 16Z";
        var hang = IconAction(handset, "挂断当前会话", Hangup);
        var hangInk = new SolidColorBrush(Color.Parse("#FF909C"));
        bool hangBusy = _snapshot.State is "recovering" or "stopping";
        hang.Content = hangBusy ? new Spinner(() => !_still && IsVisible, 16, hangInk) : Glyph(handset, 16, hangInk);
        hang.IsEnabled = _snapshot.State is "starting" or "listening" or "thinking" or "speaking";
        var hangZoom = new ScaleTransform(1, 1);
        hang.RenderTransform = hangZoom;
        hang.RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative);
        if (hang.IsEnabled)
            hang.Click += (_, _) => { if (!_still && IsVisible) Pulse(hangZoom, 220, .16); };
        var plugins = _catalog.For("tools").ToArray();
        ProbeToolCounts(plugins);
        var rows = plugins.Select(p => HoverRow(new Border
        {
            MinHeight = 58, Padding = new Thickness(6, 6),
            Child = Columns("*,Auto", PluginSummary(p),
            Toggle("启用 " + p.Id, Prefs.EnabledTools.Contains(p.Id), enabled =>
            {
                if (enabled) Prefs.EnabledTools.Add(p.Id);
                else Prefs.EnabledTools.Remove(p.Id);
                if (ToolRegistry.IsResident(p.Id))
                {
                    // The resident outlives sessions: start/stop it here, every scope borrows it.
                    if (enabled) _tools.Start(p); else _tools.Stop(p.Id);
                }
                _voice.EnableTool(p, enabled);
                if (p.Id == "mcp") { RefreshMcpNavigation(); if (_page == PageMcp && !McpAvailable) Navigate(PageTools); }
            }))
        })).ToArray();
        return Stack(Copy("启用后，助理可以直接调用插件提供的工具。", 12, Muted), Heading("主程序内置"),
            Card(HoverRow(new Border { MinHeight = 58, Padding = new Thickness(6, 6), Child = Columns("*,60,28", StackDescription("挂断当前会话", "结束通话并释放麦克风"), Copy("默认提供"), hang) })),
            Heading($"工具插件 · 已启用 {_catalog.For("tools").Count(p => Prefs.EnabledTools.Contains(p.Id))} / {rows.Length}"), rows.Length == 0 ? Card(Line("暂无插件", Copy("安装兼容工具插件后点击右上角刷新。", 12, Muted))) : Card(rows));
    }

    private Control AnimationPage()
    {
        _previewTalk = false;
        string? selected = Prefs.AnimationId;
        string label = selected switch
        {
            null => "玻璃原子",
            "atom" => "微元 Atom",
            "blink" => "小眸 Blink",
            _ => selected
        };
        var preview = new AnimationPreview(selected, () => _previewTalk,
            () => IsVisible && !_still && WindowState != WindowState.Minimized);
        var caption = Copy("", 13);
        caption.FontWeight = FontWeight.Bold;
        void RenderCaption() => caption.Text = $"{label} · {(_previewTalk ? "说话预览" : "待机")}";
        RenderCaption();
        Control? demo = null;
        if (AnimationPreview.Supports(selected))
        {
            // 与概述的语音按钮同一套动效：麦克风 ↔ 动态均衡器、底色平滑过渡、
            // 切换时轻弹一下并带外扩光环。预览只演示说话状态，不接触麦克风或会话。
            bool AnimateTalk() => !_still && IsVisible && WindowState != WindowState.Minimized;
            var halo = new TalkHalo(() => _previewTalk, AnimateTalk);
            var demoInk = new SolidColorBrush(Color.Parse("#19152B"));
            var demoButton = IconAction(Mic, "播放说话预览");
            var demoZoom = new ScaleTransform(1, 1);
            demoButton.RenderTransform = demoZoom;
            demoButton.RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative);
            demoButton.Transitions = new Transitions
            {
                new BrushTransition { Property = Button.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(240) },
                new BrushTransition { Property = Button.BorderBrushProperty, Duration = TimeSpan.FromMilliseconds(240) }
            };
            bool demoWasIdle = true;
            void RenderDemo()
            {
                bool on = _previewTalk;
                string tip = on ? "停止说话预览" : "播放说话预览";
                demoButton.Background = new SolidColorBrush(Color.Parse(on ? "#FF868D" : "#AC98FF"));
                demoButton.BorderBrush = new SolidColorBrush(Color.Parse(on ? "#FF909C" : "#C7BDFF"));
                demoButton.Content = on ? new Equalizer(AnimateTalk, 16, demoInk) : Glyph(Mic, 16, demoInk);
                AutomationProperties.SetName(demoButton, tip);
                ToolTip.SetTip(demoButton, tip);
                if (on != demoWasIdle)
                {
                    demoWasIdle = on;
                    if (AnimateTalk()) Pulse(demoZoom, 220, .16);
                }
            }
            RenderDemo();
            halo.Notify();
            demoButton.Click += (_, _) =>
            {
                _previewTalk = !_previewTalk;
                RenderCaption();
                RenderDemo();
                halo.Notify();
            };
            var demoSlot = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
            demoSlot.Children.Add(halo);
            demoSlot.Children.Add(demoButton);
            demo = demoSlot;
        }
        var installed = _catalog.For("animation").ToArray();
        var rows = new List<Control>();
        void Add(string? id, string name)
        {
            bool active = Prefs.AnimationId == id;
            var action = IconAction(active ? "M4 12 L10 18 L20 6" : Symbols[SymbolAnimation],
                (active ? "正在使用 " : "切换到 ") + name, () =>
                {
                    if (Prefs.AnimationId == id) return;
                    Prefs.AnimationId = id;
                    SelectAnimation(id);
                    Save();
                    Navigate(PageAnimation);
                });
            if (active) action.Background = Selected;
            rows.Add(HoverRow(new Border { MinHeight = 46, Padding = new Thickness(6, 4), Child = Columns("*,28", Copy(name), action) }));
        }
        Add(null, "内置 · 玻璃原子");
        foreach (var plugin in installed)
            Add(plugin.Id, $"{AnimationName(plugin.Id)} · {plugin.Version}");
        if (Prefs.AnimationId is string missing && !installed.Any(p => p.Id == missing))
            rows.Add(Line("不可用", Copy(missing, 12, Muted)));
        return Stack(Copy("选择一款桌面动画，切换时保持当前会话。", 12, Muted), Heading("效果预览"),
            Card(demo == null
                ? Columns("180,16,*", preview, new Border(), caption)
                : Columns("180,16,*,Auto", preview, new Border(), caption, demo)),
            Heading("已安装"), Card(rows.ToArray()));
    }

    private Control Settings()
    {
        var reduce = new CheckBox { MinHeight = 0, Height = 28, Content = "减少动态效果", IsChecked = Prefs.PauseMotion };
        reduce.Click += (_, _) => { Prefs.PauseMotion = reduce.IsChecked == true; Save(); };
        Control DefaultDevice(string label)
        {
            var device = SelectField(label, [label == "输入设备" ? "系统默认麦克风" : "系统默认扬声器"], 0);
            device.IsEnabled = false;
            return Columns("98,*", Copy(label), device);
        }
        var devices = Stack(DefaultDevice("输入设备"), DefaultDevice("输出设备"));
        devices.Margin = new Thickness(0, 8);
        return Stack(Heading("声音设备"), Card(devices),
            new Expander
            {
                Header = Copy("外观与插件目录", 12, Muted), Background = Brushes.Transparent, BorderThickness = default, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = Stack(reduce, Copy($"插件目录 · {_catalog.Rid} · 工具可在工具箱刷新，其他插件需重启"),
                    Copy(string.Join(Environment.NewLine, _catalog.Roots), 12, Muted),
                    Copy(string.Join(Environment.NewLine, _catalog.Issues), 12, Muted))
            });
    }

    // 语音唤醒：唤醒词与待机开关并入欢迎语卡片，位于欢迎语上方。
    // 测试结果用输入框描边颜色（绿=成功、红=失败）加 Toast 表达，不再占一行状态文字。
    internal Control[] WakeRows()
    {
        var standby = Switch("待机时监听唤醒词", Prefs.Standby, enabled =>
        {
            Prefs.Standby = Prefs.WakeConsent = enabled;
            _testResult = "";
            Listen();
        });
        var original = string.Join("；", Prefs.WakeWords);
        var word = new TextBox { Text = original, PlaceholderText = "小薇；小薇你好" };
        CompactField(word);
        AutomationProperties.SetName(word, "唤醒词，多个用分号分隔");
        void Tint(bool? ok)
        {
            if (ok is null) word.ClearValue(Border.BorderBrushProperty);
            else word.BorderBrush = ok == true ? Success : new SolidColorBrush(Color.Parse("#FF868D"));
        }
        _wakeTestDone = (error, hit) =>
        {
            if (_closing) return;
            bool ok = error == null && hit != null;
            Tint(ok);
            if (ok) Toast($"唤醒词测试成功：匹配到“{hit}”", ToastKind.Success);
            else Toast("唤醒词测试失败：" + (error ?? "超时未匹配"), ToastKind.Error);
        };
        _testButton = IconAction(Mic, "测试唤醒词");
        var apply = IconAction("M4 12 L10 18 L20 6", "保存唤醒词");
        apply.IsVisible = false;
        word.TextChanged += (_, _) => { StopTest(); Tint(null); apply.IsVisible = word.Text != original; };
        void Apply(bool test)
        {
            if (_testing && test) { StopTest(); Tint(null); return; }
            if (test && !Idle) { Tint(false); Toast("请先挂断再测试唤醒词", ToastKind.Error); return; }
            try
            {
                var list = Netor.Saynextor.Core.WakeList.Parse(word.Text ?? "");
                _testResult = "";
                if (test)
                {
                    Tint(null);
                    Listen(list);
                    if (_testing) Toast("正在测试唤醒词，请说出唤醒词", ToastKind.Info);
                    return;
                }
                Netor.Saynextor.Core.WakeList.Compile(OfflineWake.DirectoryPath, list);
                Prefs.WakeWords = list;
                original = word.Text ?? "";
                apply.IsVisible = false;
                Prefs.WakeWord = list[0];
                Save();
                Listen();
                Tint(true);
                Toast("唤醒词已保存", ToastKind.Success);
            }
            catch (InvalidDataException ex) { Tint(false); Toast("唤醒词不可用：" + ex.Message, ToastKind.Error); }
            catch (Exception) { Tint(false); Toast("请检查离线模型和词典", ToastKind.Error); }
        }
        apply.Click += (_, _) => Apply(false);
        _testButton.Click += (_, _) => Apply(true);

        // 测试按钮动效：与概述说话按钮同一套——麦克风 ↔ 均衡器、底色平滑过渡、
        // 切换时轻弹并带外扩光环；减少动态效果时静止。
        _testButton.RenderTransform = _wakeZoom;
        _testButton.RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative);
        _testButton.Transitions = new Transitions
        {
            new BrushTransition { Property = Button.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(240) },
            new BrushTransition { Property = Button.BorderBrushProperty, Duration = TimeSpan.FromMilliseconds(240) }
        };
        _wakeHalo = new TalkHalo(() => _testing, WakeAnimate);
        var testSlot = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        testSlot.Children.Add(_wakeHalo);
        testSlot.Children.Add(_testButton);
        // 行首保留“唤醒词”文本标题，输入框占剩余宽度，之后依次是保存（有改动才出现）、
        // 待机开关与测试麦克风；开关不写文字标签，悬停提示说明用途。
        apply.Margin = new Thickness(8, 0, 0, 0);
        _testButton.Margin = new Thickness(8, 0, 0, 0);
        // 麦克风与开关之间留出呼吸间距（约 8px）。
        standby.Margin = new Thickness(14, -1, 0, 0);
        var wakeRow = Columns("98,*,Auto,Auto,Auto", Copy("唤醒词"), word, apply, testSlot, standby);
        return [wakeRow];
    }
}
