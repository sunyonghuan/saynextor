# Netor.Saynextor.App

主程序入口与设置、托盘。Windows 发布名 Saynextor.exe，其他平台为 Saynextor。主界面选用 TKCode.Arc，三平台兼容性待验证。

## 原生界面评审入口

根 `Netor.Saynextor.sln` → `Netor.Saynextor.App.csproj`。`Program.cs` 使用 TKCode.Arc 1.3.1 的 `UseArc` / `UseArcControls` 注册控件与主题；Avalonia.Desktop、Avalonia.Themes.Fluent 均为 12.2.0。目标 net10.0，继承 `src/Directory.Build.props` 的 PublishAot。包元数据匹配，尚未验证还原、编译、发布与三平台窗口行为。

- `MainWindow.cs`：窗口装饰、固定导航、滚动区与状态栏。`Ui.cs`：共享画刷、圆角、图标和提示。
- `Pages.cs`：概述按会话事件显示状态；麦克风开始语音，会话中同一按钮变为动态均衡器（附外扩光环）并作为挂机按钮，支持打断和挂断。四行状态可跳到相应设置页。
- `SoundRing.cs`：程序绘制的潮汐声环；设置页可暂停。系统减少动效联动仍待接入。
- `AnimationPreview.cs`：动画表现页的效果预览。内置项复用 `SoundRing`；选择 atom 或 blink 时在宿主内实例化其绘制层（`ParticleLayer` / `EyeLayer` 以源码 `Compile Include` 链接，不引用插件程序集、不启动插件进程），缩放嵌入 180×112 卡片。预览随当前选择变化；未识别 ID 只显示占位说明。卡片右侧麦克风按钮切换待机/说话预览，说话时以合成电平驱动，再次点击停止。

## 本地偏好与插件发现

App 引用同级 Core 和 PluginRuntime（net10.0，继承 PublishAot）。Core/LocalSettings.cs 以 System.Text.Json 源生成上下文读写 `AppContext.BaseDirectory/settings/settings.json`，每次偏好变化写同目录临时文件后替换。首次默认关闭待机监听，不选供应商或外部动画，不启用工具插件。保存模型、音色 ID、欢迎语、回答规则及版本、待机开关、唤醒词、暂停动画、供应商和动画 ID、启用的工具插件 ID；固定端点 MOSS 密钥按下文规则保存。设置无法读取时保留原文件，本次使用默认值；写入失败见状态栏。

PluginRuntime/PluginCatalog.cs 在窗口初始化时扫描程序目录和启动目录 `data/plugins` 下的 `plugins/<包目录>/plugin.json`，不递归搜索。设置页列出实际根目录、RID 和隔离原因。参照 `docs/0.0.1/contracts/插件生命周期契约.md` 和 `src/Protocol/v1/插件清单.schema.json` 手工校验字段。限制 1 MiB，拒绝重复键、越界路径和链接；仅接受当前 RID 的现存入口，Windows 检查 .exe，Unix 检查执行位。跨目录的有效候选按 `(role,id)` 判重，冲突全部排除。偏好按角色和 ID 恢复，缺失项保留但不计入可用插件。发现不验证二进制内容、签名或实际执行权限，不代表可运行或可信。

普通启动只发现插件。语音接入与未完成项见[主程序接入 MOSS](../../../docs/0.0.1/主程序接入MOSS.md)。

## 后续手工验收（本轮未执行）

1. 使用独立可写的程序副本及隔离的用户插件环境。空目录启动时核对默认值、内置声环和挂断按钮；未配置时点击麦克风应进入供应商页。检查置顶、最小化、最大化/还原、关闭与标题栏拖动，缩至 620×420 检查滚动与紧凑布局。
2. 在设置页所示根目录分别创建三个包，复制 `src/Protocol/v1/样例/插件清单.json`，分别设置 role 为 provider、animation、tools 和合法 ID。为所示 RID 创建对应空占位入口（Windows 为 .exe，Unix 加执行位）。重启检查三页各自列出正确插件，均未自动启用；核对无插件子进程。
3. 修改监听偏好、唤醒词、暂停动画，选择供应商和动画，启用工具插件。检查 JSON 只有偏好字段；重启后逐页核对选择和概述，确认未连接、无虚构工具数量。再关闭插件并清除选择，重启确认恢复。暂停与恢复声环均应生效。
4. 分别加入无效 JSON、host、错误主版本、其他 RID、缺文件、../ 路径、链接及同角色同 ID 副本。重启后检查设置页诊断，重复双方均不可选，其他正常包不受影响；不同角色同 ID 应共存。移走已选包应显示不可用，恢复后重启应还原选择。
5. 备份后破坏设置 JSON，重启确认提示且更改不覆盖坏文件；恢复备份后在不可写目录检查保存失败提示。以上需在允许启动后分别在目标平台验证。

供应商页点“读取配置”生成表单。密钥使用 Arc.Input，默认遮盖，独立眼睛按钮切换显示；标签在上，编辑区与按钮分列。声明 `voices.list` 且字段带 `x-source: provider.voices.list` 时生成 Arc.Select。联网刷新读取当前未保存表单，不保存密钥；可取消，离页取消，空目录、失败和未返回原 ID 时均保留选择。跨页结果按 ID 去重，整批成功才替换；总预算 30 秒，最多 101 页、10,000 个不同 ID。仅在供应商声明 voices.preview 且刷新目录命中对应试听标记时允许点击。主程序仅传 voiceId 与 requestId，Provider 负责样音和输出。停止、切换、离页通过原 RPC 取消。设备只展示系统默认。


### MOSS 本地配置修订

Windows、Linux、macOS 统一将固定端点 MOSS 的密钥以明文保存在主程序启动目录 `settings/settings.json` 的 `voice.moss.apiKey`。此规则取代旧的仅内存或 Windows 保护说明。原保护文件不再读取或迁移；旧用户首次需重新填写并校验保存。再次读取同版本配置时回填，默认掩码，可主动显示。不写日志、诊断或普通事件。

## 托盘与退出（待运行验收）

Windows/macOS 成功创建托盘后，常规关闭隐藏窗口，保留当前会话。通过图标或菜单恢复主窗口，菜单另有设置、打断、挂断、完全退出。退出时复用会话停止与子进程回收流程。Linux 桌面未确认托盘可达前仍保留关闭即退出，避免窗口不可恢复。隐藏窗口不会主动开始通话。后台唤醒目前只有监听资格判断，尚未接入识别引擎。

## 外部桌面动画

[微元 Atom 安装布局](../../Animations/Atom/README.md)。AnimationLifetime 串行切换，启动失败尝试恢复原动画；选择微元只启动动画进程；设置页预览与所选效果一致（内置声环、Atom、Blink），不额外启动预览进程。清除选择或退出时注销订阅并关闭子进程。占位入口仅用于目录检查，不用于启动验收。

## 主程序设置位置

以 `AppContext.BaseDirectory/settings/settings.json` 为唯一设置文件，与工作目录无关。首次默认关闭待机；显式开启同时设置 `standby` 和 `wakeConsent`。已授权且词组有效时，启动空闲即监听；会话前释放采集，确认设备释放并回到 idle 才恢复。目录或文件不可用时明确提示，变更仅本次有效，不回退、不自动迁移。

沿用旧设置时，先从托盘明确退出新旧程序。在仅本人可写、可读的启动目录创建 `settings`，仅当目标 `settings.json` 不存在时，手工复制旧设置到该目录（程序不再读取任何 LocalApplicationData 路径）；已有目标立即停止，不覆盖。文件可能含明文密钥和待机授权，复制前确认是否允许恢复监听。不要随包分发。
