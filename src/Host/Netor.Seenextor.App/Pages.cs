using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Arc = TKCode.Arc;


using Avalonia.Layout;
using Avalonia.Media;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    private static readonly string[] Poses = ["待机", "正在聆听", "思考中", "正在说话"];
    private SoundRing Ring() => new(_pose, () => _snapshot.Level, () => IsVisible && !_still && WindowState != WindowState.Minimized);
    private Control Overview()
    {
        bool idle = Idle;
        var brand = Copy("Seenextor", 32);
        brand.FontWeight = FontWeight.Bold;
        var talk = IconAction(idle ? Mic : Stop, idle ? "开启语音（可能计费）" : "挂断", () =>
        {
            if (!idle) Hangup(); else BeginVoice();
        });
        talk.IsEnabled = _snapshot.State is not ("recovering" or "stopping");
        var interrupt = IconAction("M8 5 V19 M16 5 V19", "打断当前回答", () => _ = _voice.InterruptAsync());
        interrupt.IsEnabled = _snapshot.State is "thinking" or "speaking";
        _meter = Copy("", 12, Muted);
        UpdateLevel();
        var identity = Stack(brand, Copy("看见未来的人", 13, Muted),
            Across(talk, Copy(StateLabel, 13, Mint), interrupt), _meter,
            Copy(idle ? "开启语音可能产生费用" : "默认输入和输出设备", 12, Muted),
            Copy(_snapshot.Note, 12, Muted));
        identity.VerticalAlignment = VerticalAlignment.Center;
        var hero = Columns("190,*", identity, Ring());
        identity.Margin = new Thickness(8, 0, 0, 0);
        void ResizeHero() => hero.Height = Math.Clamp(_body.Bounds.Height - 204, 150, 300);
        ResizeHero();
        hero.AttachedToVisualTree += (_, _) => _body.SizeChanged += Resize;
        hero.DetachedFromVisualTree += (_, _) => _body.SizeChanged -= Resize;
        void Resize(object? sender, SizeChangedEventArgs e) => ResizeHero();

        Border Metric(string label, string detail, string state, int page)
        {
            var icon = Glyph(Symbols[page]);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var row = Columns("24,80,*,Auto,36", icon, Copy(label), Copy(detail, 12, Muted),
                Copy(state, 12, Muted), IconAction(Next, "进入" + Titles[page], () => Navigate(page)));
            row.Children[^1].HorizontalAlignment = HorizontalAlignment.Right;
            return new Border { MinHeight = 38, Padding = new Thickness(0, 5), Child = row };
        }
        var tools = _catalog.For("tools").ToArray();
        var enabled = tools.Count(p => Prefs.EnabledTools.Contains(p.Id));
        return Stack(hero, Copy("系统状态"), Card(
            Metric("语音供应商", Selection("provider", Prefs.ProviderId), ConnectionLabel, 1),
            Metric("动画界面", Selection("animation", Prefs.AnimationId), "管理桌面动画", 3),
            Metric("麦克风", "系统默认", idle ? (Prefs.Standby ? "待机已启用" : "已释放") : StateLabel, 4),
            Metric("工具插件", $"启用偏好 {enabled}/{tools.Length}", "通话时加载", 2)));
    }

    private string Selection(string role, string? id)
    {
        if (id is null) return role == "animation" ? "内置 · 潮汐声环" : "未配置";
        return _catalog.For(role).Any(p => p.Id == id) ? $"已配置 · {id}" : $"{id} · 不可用";
    }

    private Arc.Select Choice(string label, string[] options, int index, Action<int> change)
    {
        var box = SelectField(label, options, index);
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != nameof(box.SelectedIndex) || box.SelectedIndex < 0) return;
            change(box.SelectedIndex);
            Save();
        };
        return box;
    }

    private Control PluginChoice(string role, string label, string? current, Action<string?> change)
    {
        var plugins = _catalog.For(role).ToArray();
        List<string> labels = [Selection(role, null)];
        labels.AddRange(plugins.Select(p => role == "animation" && p.Id == "atom"
            ? $"微元 Atom · {p.Version}" : $"{p.Id} · {p.Version}"));
        int index = Array.FindIndex(plugins, p => p.Id == current) + 1;
        if (current != null && index == 0)
        {
            index = labels.Count;
            labels.Add(Selection(role, current));
        }
        return Choice(label, labels.ToArray(), index, i =>
            change(i == 0 ? null : i <= plugins.Length ? plugins[i - 1].Id : current));
    }

    private Arc.Switch Toggle(string label, bool value, Action<bool> change)
    {
        var toggle = new Arc.Switch { MinHeight = 0, Height = 28, IsChecked = value, HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(toggle, label);
        toggle.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != nameof(toggle.IsChecked)) return;
            change(toggle.IsChecked == true);
            Save();
        };
        return toggle;
    }

    private Control Tools()
    {
        var hang = IconAction(Stop, "挂断当前会话", Hangup);
        hang.IsEnabled = _snapshot.State is "starting" or "listening" or "thinking" or "speaking";
        var rows = _catalog.For("tools").Select(p => Line(p.Id, Copy("版本 " + p.Version, 12, Muted),
            Toggle("启用 " + p.Id, Prefs.EnabledTools.Contains(p.Id), enabled =>
            {
                if (enabled) Prefs.EnabledTools.Add(p.Id);
                else Prefs.EnabledTools.Remove(p.Id);
                _voice.EnableTool(p, enabled);
            }))).ToArray();
        return Stack(Copy("通话时运行已启用的工具插件，调用无需逐次确认。关闭立即停用。", 12, Muted), Copy("主程序内置"),
            Card(Line("挂断当前会话", Copy("本地按钮或供应商工具调用", 12, Muted), hang)),
            Copy("工具插件"), rows.Length == 0 ? Copy("未发现兼容插件", 12, Muted) : Card(rows));
    }

    private Control AnimationPage()
    {
        var preview = Ring();
        preview.Height = 112;
        var caption = Stack(Copy("潮汐声环"), Copy(Poses[(int)_pose], 12, Mint));
        caption.VerticalAlignment = VerticalAlignment.Center;
        return Stack(Copy("效果预览"), Card(Columns("180,*", preview, caption)),
            Copy("此处仅预览内置声环。选择外部动画后会单独打开桌面窗口，清除选择即可关闭。", 12, Muted),
            Card(Line("动画选择", PluginChoice("animation", "动画选择", Prefs.AnimationId, id => { Prefs.AnimationId = id; SelectAnimation(id); }))));
    }

    private Control Settings()
    {
        var standby = Toggle("待机监听", Prefs.Standby, enabled =>
        {
            Prefs.Standby = Prefs.WakeConsent = enabled;
            _testResult = "";
            Listen();
        });
        var reduce = new Arc.Checkbox { MinHeight = 0, Height = 28, Content = "暂停声环动画", IsChecked = _still };
        reduce.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find("PART_Box") is Control box)
                box.Height = box.MinHeight = box.MaxHeight = 28;
            if (e.NameScope.Find("PART_Copy") is Control label)
            {
                label.Margin = default;
                label.VerticalAlignment = VerticalAlignment.Center;
            }
        };
        reduce.Click += (_, _) => { Prefs.PauseMotion = reduce.IsChecked == true; Save(); };
        var word = new Arc.Input { Text = string.Join("；", Prefs.WakeWords), Placeholder = "你好，未来；小未来" };
        AutomationProperties.SetName(word, "唤醒词，多个用分号分隔");
        _wakeLabel = Copy(_testResult + _wakeState, 12, Muted);
        _testButton = new Arc.Button { Content = "测试唤醒词" };
        var apply = new Arc.Button { Content = "保存" };
        word.TextChanged += (_, _) => StopTest();
        void Apply(bool test)
        {
            if (_testing && test) { StopTest(); return; }
            if (test && !Idle) { _wakeLabel.Text = "请先挂断再测试"; return; }
            try
            {
                var list = Netor.Seenextor.Core.WakeList.Parse(word.Text ?? "");
                _testResult = "";
                if (test) { Listen(list); return; }
                Netor.Seenextor.Core.WakeList.Compile(OfflineWake.DirectoryPath, list);
                Prefs.WakeWords = list;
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
            var device = SelectField(label, ["系统默认"], 0);
            device.IsEnabled = false;
            return Line(label, device);
        }
        return Stack(Copy("音频设备 · 当前仅支持系统默认"),
            Card(DefaultDevice("输入设备"), DefaultDevice("输出设备")),
            Copy("语音唤醒 · 开启后后台持续使用麦克风，唤醒连接可能计费"),
            Card(Line("待机监听", standby), Line("唤醒词（分号分隔）", word, apply), Line("仅本地测试", _wakeLabel, _testButton), Line("动态效果", reduce)),
            Copy($"插件目录 · {_catalog.Rid} · 重启刷新"),
            Copy(string.Join(Environment.NewLine, _catalog.Roots), 12, Muted),
            Copy(string.Join(Environment.NewLine, _catalog.Issues), 12, Muted));
    }
}
