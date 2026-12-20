# MOSS Live 语音供应商

`Netor.Seenextor.Providers.Moss` 是 .NET 10 NativeAOT 独立进程，程序集名 `moss.provider`。只在宿主发起语音会话时打开系统默认输入和输出，不负责唤醒。当前交付源代码，未产出或验证二进制包。

## 安装布局

按目标 RID 分别发布，打包时把发布目录中的 `plugin.json` 放到包根，把该平台程序与运行库放到 RID 子目录。发布目录本身不能直接当插件目录。程序目录或用户 Seenextor 目录的 `plugins` 下仅保留一份 `moss` 包，例如：

```text
plugins/moss/plugin.json
plugins/moss/win-x64/moss.provider.exe
plugins/moss/win-x64/SDL2.dll
plugins/moss/linux-x64/moss.provider
plugins/moss/osx-arm64/moss.provider
```

清单列出 Windows、Linux、macOS 的 x64 和 arm64 目标；只需安装当前 RID。Unix 入口必须可执行，不使用链接目录或链接入口。Host 按 role + id 隔离重复包；发现成功不等于进程已经启动。macOS 若改用应用包，应调整清单到 Contents/MacOS 并处理签名及麦克风权限。

音频依赖同架构 SDL2 ≥ 2.0.5，动态库需由可信系统路径或随包提供（Windows SDL2.dll、Linux libSDL2.so、macOS libSDL2.dylib；只有带版本号的 soname 时需配置加载名）。本仓库不附库。需要可用音频后端、录音权限、有效系统证书和外网。建议耳机，未做回声消除。

## 入口与配置

无参数走 v1 stdio。`apiKey` 必填，由宿主定向注入；`model` 默认 `moss-live-1.1`，可选 `instructions`。会话使用 `mode=voice`，两个设备 ID 均为 `default`。配置校验不联网、不持久化。真实启动会向 MOSS 上传麦克风数据并可能计费。

`welcomeText` 为可选字符串，最多 2,000 个 Unicode 字符。缺省时播报“你好，我是小未来，有什么可以帮你？”，设置 `"welcomeText": ""` 或仅含空白可关闭。每个新会话准备成功后只发送一次 `response.create`（`response.speech` 原样朗读，`interrupt: false`），返回的音频沿用普通回复的播放、回执与打断流程。配置校验和 doctor 均不会触发播报。

可选 `doctor --config-stdin --json` 从 stdin 读取单行配置对象至 EOF，检查配置、DNS、TCP、TLS；不打开设备、不提交密钥，退出码 2 配置错误、3 网络失败、6 超时、7 鉴权不可验证。不要把密钥写入命令行。

[专项设计与缺口](../../../docs/0.0.1/MOSS-Live语音供应商设计.md) · [WSS 参考](../../../docs/common/MOSS/WSS.md)

## 单次欢迎语诊断（可能计费）

Windows x64，在 `src/Providers/Moss` 执行 `dotnet build -c Release -p:PublishAot=false`。将 [SDL 官方 Windows x64 包](https://www.libsdl.org/release/SDL2-2.32.10-win32-x64.zip) 的 SDL2.dll 放到 `bin/Release/net10.0`，清理输出后需重新部署。由本地受信进程启动：

```powershell
.\bin\Release\net10.0\moss.provider.exe welcome-once --allow-billing --config-stdin --json
```

5 秒内通过匿名管道 stdin 写入仅含 apiKey 的单行 UTF-8 JSON 并关闭管道。不要在终端输入密钥、传参或记录管道内容。每次执行均可能计费并外放默认欢迎语；仅在明确授权后运行一次。无需 Host，不录音、不上传音频。退出码 0 表示收到音频、完成本地回执发送并收到远端关闭，2 为参数或输入错误，5 为未验证成功。doctor 仍不计费。

### 账号音色

`plugin.hello` 和 `provider.describe` 声明 `voices.list`。`provider.voices.list` 使用传入配置的密钥，按[官方目录](https://platform.moss.cn/docs/reference/voices-list)请求 `GET https://api.mosi.cn/v1/audio/voices?limit=150`，Bearer 鉴权，不跟随重定向，不创建会话。`cursor` 映射到 `after`，`has_more` 为真时以 `next_cursor` 返回下一页游标。可选 `filter` 在每页按名称或 ID 筛选。空名称显示 ID；官方未提供语言和风格，契约中分别用 `und` 和 `unknown` 表示未知。没有内置列表或失败后的预设回退。

按[官方 WSS](https://platform.moss.cn/docs/reference/moss-live)，可选 `voiceId` 使用目录 `data[].id`。收到 `session_attached` 后先发送 `change_voice`，顶层 `voice_name` 取该 ID，确认 `voice_changed.data.name` 一致才继续配置。未选时省略 `voiceId`，沿用上游默认。目录可见不保证具体会话接受该音色。

### 试听交付边界

[官方音色列表文档](https://platform.moss.cn/docs/reference/voices-list)的 API 返回示例没有样音字段。页面播放器公开配对的曼波有口音版 `c6c0a40a-ea82-4468-9a21-333d3c4a76f6` 与 [WAV](https://studio-static.mosi.cn/platform/audio/01_voice_mambo_accent.wav) 是当前唯一映射。`Voices.cs` 仅在目录实际命中该 ID 时附加内部标记 `preview: provider.voices.preview`，不推测其他地址。

`Preview.cs` 仅按显式请求取固定资源，不接收 URL、配置或凭据，不跟随跳转。只解析 24 kHz 单声道 PCM16 WAV（最多 10 秒），SDL2 仅开输出。链接、格式或设备异常直接报错，不回退到合成、麦克风或 Live 会话。本轮仅静态核对，未验证真实账户目录、设备播放和跨进程取消时序。

## RPC 1.1 反馈事件

PlaybackMeter 从 SDL 实际消费前缀统计输出；打断丢弃未播尾部。

[反馈事件决策](../../../docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](../../../docs/0.0.1/插件开发与订阅示例.md)
