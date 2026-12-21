using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Animation;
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
        var slogan = Copy("与未来对话的人", 12, Muted);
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
            hero.Height = Math.Clamp(Math.Min(ClientSize.Height - 312, ClientSize.Width * .44), 200, 510);
            identity.Margin = new Thickness(Math.Max(0, ClientSize.Width - 184) * .04,0,0,0);
            brand.FontSize = Math.Clamp((ClientSize.Width - 2) * .043,24,38);
            brand.LineHeight = brand.FontSize * 1.45;
        }
        hero.Loaded += (_, _) => ResizeHero();
        ResizeHero();
        hero.AttachedToVisualTree += (_, _) => SizeChanged += Resize;
        hero.DetachedFromVisualTree += (_, _) => SizeChanged -= Resize;
        void Resize(object? sender, SizeChangedEventArgs e) => ResizeHero();

        Control ToolCounts(int plugins)
        {
            const string plug = "M9 7 V3 M15 7 V3 M7 7 H17 V11 A5 5 0 0 1 7 11 Z M12 16 V21";
            var count = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto") };
            var items = new Control[] { Glyph(plug, 16, Lavender), Copy(plugins.ToString(), 13),
                Glyph(Symbols[2], 16, Lavender), Copy("1", 13) };
            for (int i = 0; i < items.Length; i++)
            {
                items[i].VerticalAlignment = VerticalAlignment.Center;
                items[i].Margin = new Thickness(i % 2 == 0 ? (i == 0 ? 0 : 14) : 4, 0, 0, 0);
                Grid.SetColumn(items[i], i);
                count.Children.Add(items[i]);
            }
            return count;
        }

        Border Metric(string label, string detail, string state, int page)
        {
            var text = Copy(detail, 12, Muted);
            text.TextWrapping = TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Margin = new Thickness(0, 0, 8, 0);
            ToolTip.SetTip(text, detail);
            return MetricControl(label, text, detail, state, page);
        }

        Border MetricControl(string label, Control detail, string accessible, string state, int page)
        {
            var icon = Glyph(page == 5 ? "M2 12h6l3-9 4 18 2-9h5" : Symbols[page], 16, Lavender);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            var name = Copy(label);
            name.FontWeight = FontWeight.Bold;
            var value = detail;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Margin = new Thickness(0, 0, 8, 0);
            ToolTip.SetTip(value, accessible);
            AutomationProperties.SetName(value, accessible);
            var row = Columns("28,92,*,Auto,36", icon, name, value,
                Copy(state, 13, Mint), IconAction(Next, "进入" + Titles[page], () => Navigate(page)));
            row.Children[^1].HorizontalAlignment = HorizontalAlignment.Right;
            return new Border { MinHeight = 44, Padding = new Thickness(4, 8), Child = row };
        }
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
        return Stack(hero, section, Card(
            Metric("语音供应商", Selection("provider", Prefs.ProviderId) + (Prefs.ProviderId is string id && Prefs.Voice.TryGetValue(id, out var voice) ? " · " + voice.DisplayVoice : ""), ConnectionLabel, 1),
            Metric("动画界面", Selection("animation", Prefs.AnimationId), Prefs.AnimationId == null ? "内置" : "已选择", 3),
            Metric("麦克风", "系统默认", idle ? (Prefs.Standby ? "待机已启用" : "已释放") : StateLabel, 5),
            MetricControl("工具总数", ToolCounts(enabled), $"已启用插件 {enabled} 个，内置工具 1 个", enabled == 0 ? "1 个工具" : "通话时加载", 2)));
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

    private static StackPanel StackDescription(string title, string hint)
    {
        var result = Stack(Copy(title), Copy(hint, 12, Muted));
        result.Spacing = 0;
        result.VerticalAlignment = VerticalAlignment.Center;
        return result;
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
        var rows = _catalog.For("tools").Select(p => new Border
        {
            MinHeight = 44,
            Child = Columns("*,Auto", StackDescription(p.Id, "版本 " + p.Version),
            Toggle("启用 " + p.Id, Prefs.EnabledTools.Contains(p.Id), enabled =>
            {
                if (enabled) Prefs.EnabledTools.Add(p.Id);
                else Prefs.EnabledTools.Remove(p.Id);
                _voice.EnableTool(p, enabled);
            }))
        }).ToArray();
        return Stack(Copy("启用后，助理可以直接调用插件提供的工具。", 12, Muted), Heading("主程序内置"),
            Card(new Border { Height = 44, Child = Columns("*,60,28", StackDescription("挂断当前会话", "结束通话并释放麦克风"), Copy("默认提供"), hang) }),
            Heading($"工具插件 · 已启用 {_catalog.For("tools").Count(p => Prefs.EnabledTools.Contains(p.Id))} / {rows.Length}"), rows.Length == 0 ? Card(Line("暂无插件", Copy("安装兼容工具插件后重启刷新。", 12, Muted))) : Card(rows));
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
        Button? demo = null;
        if (AnimationPreview.Supports(selected))
        {
            demo = IconAction(Mic, "播放说话预览", () =>
            {
                _previewTalk = !_previewTalk;
                RenderCaption();
                string tip = _previewTalk ? "停止说话预览" : "播放说话预览";
                demo!.Content = Glyph(_previewTalk ? "M7 7 H17 V17 H7 Z" : Mic, 16, Ink);
                demo.Background = _previewTalk ? Selected : Well;
                AutomationProperties.SetName(demo, tip);
                ToolTip.SetTip(demo, tip);
            });
        }
        var installed = _catalog.For("animation").ToArray();
        var rows = new List<Control>();
        void Add(string? id, string name)
        {
            bool active = Prefs.AnimationId == id;
            var action = IconAction(active ? "M4 12 L10 18 L20 6" : Symbols[3],
                (active ? "正在使用 " : "切换到 ") + name, () =>
                {
                    if (Prefs.AnimationId == id) return;
                    Prefs.AnimationId = id;
                    SelectAnimation(id);
                    Save();
                    Navigate(3);
                });
            if (active) action.Background = Selected;
            rows.Add(new Border { MinHeight = 38, Child = Columns("*,28", Copy(name), action) });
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
        var standby = Toggle("待机监听", Prefs.Standby, enabled =>
        {
            Prefs.Standby = Prefs.WakeConsent = enabled;
            _testResult = "";
            Listen();
        });
        var reduce = new CheckBox { MinHeight = 0, Height = 28, Content = "减少动态效果", IsChecked = Prefs.PauseMotion };
        reduce.Click += (_, _) => { Prefs.PauseMotion = reduce.IsChecked == true; Save(); };
        var original = string.Join("；", Prefs.WakeWords);
        var word = new TextBox { Text = original, PlaceholderText = "小薇；小薇你好" };
        CompactField(word);
        AutomationProperties.SetName(word, "唤醒词，多个用分号分隔");
        _wakeLabel = Copy(WakeText, 13, Muted);
        _testButton = IconAction(Mic, "测试唤醒词");
        var apply = IconAction("M4 12 L10 18 L20 6", "保存唤醒词");
        apply.IsVisible = false;
        word.TextChanged += (_, _) => { StopTest(); apply.IsVisible = word.Text != original; };
        void Apply(bool test)
        {
            if (_testing && test) { StopTest(); return; }
            if (test && !Idle) { _wakeLabel.Text = "请先挂断再测试"; return; }
            try
            {
                var list = Netor.Saynextor.Core.WakeList.Parse(word.Text ?? "");
                _testResult = "";
                if (test) { Listen(list); return; }
                Netor.Saynextor.Core.WakeList.Compile(OfflineWake.DirectoryPath, list);
                Prefs.WakeWords = list;
                original = word.Text ?? "";
                apply.IsVisible = false;
                Prefs.WakeWord = list[0];
                Save();
                Listen();
            }
            catch (InvalidDataException ex) { _wakeLabel.Text = ex.Message; }
            catch (Exception) { _wakeLabel.Text = "请检查离线模型和词典"; }
        }
        apply.Click += (_, _) => Apply(false);
        _testButton.Click += (_, _) => Apply(true);

        Control DefaultDevice(string label)
        {
            var device = SelectField(label, [label == "输入设备" ? "系统默认麦克风" : "系统默认扬声器"], 0);
            device.IsEnabled = false;
            return Columns("98,*", Copy(label), device);
        }
        var wave = Across(Enumerable.Range(0, 11).Select(_ => new Border
        {
            Width = 3, Height = 4, Background = Secondary, CornerRadius = new CornerRadius(1)
        }).ToArray());
        wave.Spacing = 2;
        wave.Height = 22;
        _wakeLabel.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBlock.TextProperty || _wakeLabel == null) return;
            var color = _testing ? Lavender : _testResult.StartsWith("✓") ? Success :
                _testResult.Length > 0 ? new SolidColorBrush(Color.Parse("#FFBF92")) : Secondary;
            _wakeLabel.Foreground = color;
            int i = 0;
            foreach (Border bar in wave.Children)
            {
                bar.Background = color;
                bar.Height = _testing ? 5 + (++i * 7 + _wakeState.Length) % 16 : 4;
            }
        };
        var progress = Columns("61,*", wave, _wakeLabel);
        progress.MinHeight = 24;
        var testPanel = new Border
        {
            Margin = new Thickness(98, 0, 0, 0), Padding = new Thickness(9, 7), MinHeight = 60,
            BorderBrush = Rule, BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.Parse("#99151925")), CornerRadius = Compact,
            Child = Stack(progress, Copy("开启待机将持续使用麦克风，唤醒连接可能计费", 12, Muted))
        };
        ((StackPanel)testPanel.Child).Spacing = 3;
        apply.Margin = new Thickness(8, 0, 0, 0);
        _testButton.Margin = new Thickness(8, 0, 0, 0);
        var wake = Stack(new Border { Height = 38, Child = Columns("*,Auto", Copy("待机时监听唤醒词"), standby) },
            Columns("98,*,Auto,Auto", Copy("唤醒词"), word, apply, _testButton), testPanel);
        wake.Margin = new Thickness(0, 0, 0, 10);
        var devices = Stack(DefaultDevice("输入设备"), DefaultDevice("输出设备"));
        devices.Margin = new Thickness(0, 8);
        var wakeTitle = Heading("语音唤醒");
        wakeTitle.Margin = new Thickness(0, 2, 0, -3);
        return Stack(wakeTitle, Card(wake),
            Heading("声音设备"), Card(devices),
            new Expander
            {
                Header = Copy("外观与插件目录", 12, Muted), Background = Brushes.Transparent, BorderThickness = default, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = Stack(reduce, Copy($"插件目录 · {_catalog.Rid} · 重启刷新"),
                    Copy(string.Join(Environment.NewLine, _catalog.Roots), 12, Muted),
                    Copy(string.Join(Environment.NewLine, _catalog.Issues), 12, Muted))
            });
    }
}
