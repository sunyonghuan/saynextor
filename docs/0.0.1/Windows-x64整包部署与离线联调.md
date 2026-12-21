# 微元 Windows x64 整包部署与离线联调

## 一键发布（另获授权后）

Windows x64、64 位 PowerShell 5.1、.NET 10 SDK、VS C++ 桌面工具链和 Windows SDK。预置完整 NuGet 全局包缓存（含 win-x64 NativeAOT 工具和运行时包），断网，在仓库根目录执行：

```powershell
powershell -NoProfile -File .\scripts\Publish-WinX64.ps1
```

可追加 `-PackageCache D:\offline\packages`，默认用 NUGET_PACKAGES 或用户目录 `.nuget/packages`。入口清空还原源，从当前工作树依次 Release 发布 Host、Moss、Atom，各自使用本次新建的 `outputs/rpc11-portable-时间戳/build/项目名`，不依赖旧 obj，不运行探针。保持源码不变；同秒重名、缺包、发布或校验失败即停，修复后重新整轮执行，不续用残留目录。只认退出码 0 的本轮输出，记录组包路径及 inventory.csv 的 SHA-256（完整 64 位）。旧 rpc11、bundle-win-x64 及以往 portable 包均不可代替本次产物。

入口自动调用 `scripts/Pack-WinX64.ps1 -ReleaseName 本次发布名`。校验宿主 FileVersion 与 `Netor.Saynextor.App.csproj` 的 Version 一致，并核对发布时记录的 portable-host.sha256；这是防混包检查，不是签名验证。Atom 发布目录缺清单，取 `src/Animations/Atom/plugin.json`；Moss 使用发布清单，与源码同哈希。两份清单按已审查字节锁定，换行或版本变更须重新核对契约和哈希。每次创建新目录，失败时不要部署未完成目录。

只部署新建的 `outputs/bundle-portable-win-x64-时间戳/Saynextor` 到独立可写目录。按 29 文件白名单复制，禁止包含 settings 或 data（含空目录）。不要分发运行过的目录。

- 根目录 Saynextor.exe 旁保留 av_libglesv2、libHarfBuzzSharp、libSkiaSharp、onnxruntime、SDL2、sherpa-onnx-c-api 六个 DLL；`models/kws-model/` 保持三个 ONNX、tokens.txt 和 en.phone。
- `plugins/atom/plugin.json` → `win-x64/atom.animation.exe`，入口旁另放前三个图形 DLL。`plugins/moss/plugin.json` → `win-x64/moss.provider.exe`。入口相对各包目录；清单保留其他 RID 声明，仅交付 win-x64。两个包均为 0.0.1、protocolMajor 1，角色分别为 animation、provider。
- 按 MainWindow.cs、PluginCatalog.cs 和插件生命周期契约，程序与用户 Saynextor 下的 plugins 只扫直接子目录。勿增加角色层、使用链接或把 DLL 移到公共目录；同角色同 ID 跨根重复全部隔离。发现异常先查设置页 RID、扫描根和隔离原因。

## 静态复核（仓库根目录，无需启动）

核对上级 inventory.csv 的 29 项来源、字节及 SHA-256，宿主与本次发布的 portable-host.sha256 一致，包内不得有 settings 或 data。

## 离线联调（正式宿主仅限一次性离线 VM）

正式入口 Program.cs 创建 MainWindow，使用无参 LocalSettings，只读写 `AppContext.BaseDirectory/settings/settings.json`。用户插件根仍需隔离。默认待机关闭；已授权的配置可能启动监听，禁止带入真实设置。手工沿用方式见[配置声明契约](contracts/配置声明契约.md)。

1. 仅在全新一次性 Windows 虚拟机账户中，先断网、禁用录音设备和麦克风透传，不映射真实用户目录。不具备条件不得启动正式宿主。
2. 现有插件探针：`python .\tests\Integration\PluginEvents\Native11.py .\outputs\rpc11-portable-YYYYMMDD-HHMMSS`。它启动原发布目录两个插件，检查握手 1.1、描述或订阅、ping 与关闭；不接收整包布局，不覆盖正式宿主发现。不要用同名 ps1，它会重新发布。
3. 另获宿主运行许可后，在上述隔离环境从另一空工作目录用绝对路径打开 Saynextor.exe，核对设置页识别 provider/moss 和 animation/atom、无冲突；可选择 Atom 查看动画。保持待机关闭，不试唤醒、不填密钥、不刷新音色、不诊断或通话。用托盘明确退出，检查子进程退出后销毁环境。离线结果不能证明云端语音可用。

## 正式 EXE 双启动验收（半自动，另获运行许可后）

只在上述全新离线虚拟机执行。将本次 bundle 目录连同上级清单和验收脚本复制进去，替换以下路径和哈希。开关仅声明隔离条件已满足，不能隔离账户、网络或设备。

```powershell
powershell -NoProfile -File .\scripts\Test-PortableWinX64.ps1 -Bundle 'D:\bundle-portable-win-x64-时间戳\Saynextor' -InventoryHash '本次组包输出的64位SHA256' -DisposableOfflineVM
```

1. 脚本拒绝带 settings 或 data/plugins 的包、运行中的相关进程，且不访问 LocalApplicationData。按清单核验 29 个文件的临时副本及宿主版本；从两个不同的空临时工作目录先后启动同一副本。子进程仅继承必要系统变量。不要放入旧配置、凭据或用户插件。
2. 首次先确认概述未选供应商及外部动画、待机关闭、暂停声环动画未勾选、隔离 0 项。语音供应商选择 moss，动画表现选择微元 Atom，设置勾选“暂停声环动画”。确认保存成功、微元独立窗口可见。禁止开启监听、测试唤醒、输入密钥、刷新、诊断或通话。
3. 保持窗口打开，在控制台输入 `OK` 后 60 秒内从托盘退出。脚本检查副本 Atom 进程、退出结果、工作目录为空及 EXE 旁 `settings/settings.json` 的 providerId、animationId、pauseMotion、空 voice 和两个关闭的授权/待机标志。第二次不修改任何选项，人工确认两项插件选择、暂停偏好、待机关闭和微元窗口自动恢复，再按同样顺序确认、退出。异常不要确认通过，输入非 OK 中止。结束清理临时副本，失败或中断也要销毁虚拟机。
4. 路径范围须另用预置离线 Process Monitor 人工复核：从首次启动前到第二次完全退出，过滤 Saynextor.exe 与任何 `LocalApplicationData` 路径，包含失败事件，预期无打开、查询或读取尝试；对照 EXE 旁 `settings/settings.json` 与 `data/diagnostics/` 应见保存和重启读取。没有访问跟踪时此项记为未验证。

## 2026-12-20 实测记录

默认缓存缺 Avalonia.Desktop 12.2.0，在预检停止。用 `-PackageCache` 指向本机已有完整离线缓存，重新执行 `scripts/Publish-WinX64.ps1`，Host、Moss、Atom 全新 NativeAOT 发布及组包退出码 0。无需修改源码或脚本。

- 发布目录：`outputs/rpc11-portable-20261220-110327`；交付目录：`outputs/bundle-portable-win-x64-20261220-110440-970/Saynextor`。原包未启动。
- 上级 `inventory.csv` SHA-256：`53B09C81CC0C82D828D49DC2EB044036088E3D51B13AA1E8C77D48CAAFB18480`。19 项共 129184474 字节，独立复核来源、大小及哈希通过，无 settings。宿主 0.0.1.1，SHA-256：`8F81D471B1B31DAF389A9BC2D7266CA8195DC6EC1292530BB40AD03935A45D39`。
- 临时 .NET 10 入口引用当前 Core 和 `tests/Integration/VoiceDirectory/LocalSettingsTests.cs`，仅执行 `LocalSettingsTests.Run()`，退出码 0。仅用临时目录和随机标记，覆盖目录阻塞、保存失败、目录隔离、旧格式、保存重载及清空；未运行整个集成套件。
- `Native11.py` 在新发布目录通过；另对校验后的整包副本，仅在内存中将探针的 EXE 定位改为读取各清单 win-x64 入口，复测通过。两轮均完成 RPC 1.1 握手、Moss 描述、Atom 七主题订阅及合成事件发送、ping 和 shutdown，两个插件均退出 0。未开麦或调用云服务。
- 无已确认的一次性离线 VM，未运行正式宿主及双启动脚本。宿主发现、界面及动画恢复、托盘退出与进程回收、跨工作目录持久化和旧路径零访问跟踪均待按上文验证。

## 本机日常双启动（2026-12-20）

日常桌面使用 `outputs/bundle-portable-win-x64-20261220-110440-970/Saynextor/Saynextor.exe`（文件版本 0.0.1.1）。Windows Sandbox 可选，用于发行隔离验收；本机结果不生成沙箱通过标记。

在 Windows 交互桌面、仓库根目录执行 `python -X utf8 scripts/Test-DailyDesktop.py`（本次 Python 3.12、pywin32、psutil、comtypes）。用户插件目录存在时脚本停止，不移动用户文件。脚本核对固定清单及原件与临时副本的 19 项 SHA-256，仅从清单复制，不带真实设置。两个初始为空的工作目录共用一份临时 EXE。首轮通过本实例 UI 选择微元；若未生成设置才预置临时偏好，输出 seed 并返回 2，不计 UI 保存通过。

实测最终运行输出 `preference source: UI`。首轮主程序/微元 PID 67336/38596，第二轮 33068/63532。下拉项未直接暴露给 UIA，改向同一主窗已聚焦的动画选择控件发送方向键和确认键。EXE 旁 `settings/settings.json` 的 animationId 为 atom，voice 为空，providerId 为空，standby、wakeConsent 均为 false。第二轮不改设置，自动显示“微元 · Atom”。两个工作目录均出现 `NVIDIA Corporation`，未出现 settings。

两轮向本实例发送 WM_CLOSE 后 2 秒，主窗隐藏、主进程存活、微元窗口仍可见。脚本强制结束本次主进程（退出码 1），微元在 6 秒等待期内自行退出。未操作系统托盘；托盘恢复、完全退出及正常退出码仍需单独验收。未启动通话或唤醒，不涵盖麦克风和网络流量审计。
