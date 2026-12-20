# Windows Sandbox 离线双启动（正式宿主 0.0.1.1）

在可信 Windows x64 电脑上保留仓库相对布局：scripts 下的 Start-PortableSandbox.ps1、Test-PortableWinX64.ps1 和 outputs/bundle-portable-win-x64-20261220-110440-970 下的 inventory.csv、Seenextor 原包。不要带旧配置。使用 64 位 Windows PowerShell，在仓库根目录执行：

```powershell
# 仅预检、复制核验、生成并解析脚本和 XML 后清理；不启动任何桌面程序
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Start-PortableSandbox.ps1 -CheckOnly
# 已启用并可运行 Windows Sandbox、支持所列隔离选项时才执行
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Start-PortableSandbox.ps1
```

启动器不安装或启用功能。每次创建独立 outputs/sandbox-随机值 目录，固定核对本次清单与验收脚本 SHA-256，拒绝多余文件、settings、链接及版本不符。换包或脚本变更（含换行转换）需按《Windows-x64整包部署与离线联调》重新审查和固定摘要，不能直接取现场哈希放行。运行期间勿改动暂存目录。

生成的 Offline.wsb 禁用网络、音视频输入、剪贴板和打印机，仅把 input（19 文件全新副本、清单、验收和引导脚本）只读映射至 C:\Acceptance。程序只从来宾临时可写副本启动。不要单独执行 Guest.ps1 或在真机传 -DisposableOfflineVM。

1. 保留宿主控制台。来宾检查账户、路径、网卡和录音端点；遇错误、策略不支持或隔离不确定立即关闭 Sandbox。确认全新会话、无网络、无录音设备及麦克风透传、无剪贴板共享后，在来宾控制台键入 OFFLINE。全程禁止开启待机、唤醒测试、填写密钥、刷新音色、诊断或通话。
2. 首轮确认概述没有选中供应商和外部动画、待机关闭、暂停声环动画未勾选、隔离 0 项。确认发现 moss 和微元 Atom 且无冲突，选择两者、勾选暂停声环动画，检查保存成功和微元独立窗口可见。窗口保持打开，在来宾控制台输入大写 OK，60 秒内从托盘明确退出。
3. 第二轮从另一空工作目录自动启动同一副本。不改选项，确认 moss、Atom、暂停偏好、待机关闭、微元窗口自动恢复。重复 OK 和托盘退出。任一不符输入非 OK 中止。原脚本检查进程、退出、工作目录和 EXE 旁 settings/settings.json（含空 voice、standby 和 wakeConsent 均为 false）。
4. 仅来宾出现 Two-pass portable acceptance completed. 且人工项符合才报告双启动通过。关闭前手记结果或错误，关闭 Sandbox 销毁来宾，再回宿主控制台按回车清理。中断也要销毁来宾。宿主预检或脚本返回不证明桌面通过。旧路径零访问需另在预置离线 Process Monitor 的合规 VM 按部署文档跟踪；本流程不验证此项及云端语音。
