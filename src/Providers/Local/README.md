# Local 语音供应商

`local.provider` 在同一语音会话中复用一个模型 Worker。推理走 Worker IPC V3，不启动 `madorin-cli`，工具统一由宿主执行。语音识别在本地；转写、系统提示、必要的对话历史及工具信息会交给配置的模型服务，播报文本会交给在线 TTS。不要在测试输出中打印配置或请求帧。

## 安装

- 从仓库根目录执行 `scripts/publish.cmd -Project local -Platform win-x64`。构建脚本默认查找同级 `Netor.Madorin.Ai.Runtime/releases/Madorin-Cli`，也可通过 `SAYNEXTOR_WORKER_ROOT` 指向该层目录。`<rid>/madorin-cli/bin/providers.manifest.json` 必须与 RID 和锁定版本 `0.1.148` 一致。
- `plugins/local/plugin.json` 是宿主清单。`plugins/local/<rid>/` 下放入口程序、SDL2、ONNX Runtime、sherpa-onnx 原生库；`workers/` 下只需 `madorin-provider-deepseek` 和 `madorin-provider-openai`（Windows 带 `.exe`，Unix 需要可执行权限）。原部署的 `madorin-cli/bin/` 仅作为 Worker 路径兼容项。
- `scripts/start.cmd` 和 `scripts/publish.cmd` 从仓库 `models/stt/<模型包>/`、`models/vad/` 读取 `manifest.json`，校验大小与 SHA-256 后，将清单及列出的运行文件复制到 Local 入口程序同级的 `models/`（仅 `start.cmd` 的 Debug 输出）。发布包不包含 STT/VAD 模型，由独立模型包分发。不复制测试录音和脚本。单独执行 `dotnet publish` 不包含此打包步骤。不要把配置密钥或会话数据打入包。
- Worker 打包支持 win-x64、linux-x64、osx-arm64。win-arm64、linux-arm64、osx-x64 不随包提供 Worker；缺少所选 Worker 时会话返回 `unsupported_capability`。OpenAI 地址需支持 `/responses`。
- `doctor --config-stdin --json` 从 stdin 读取一行 UTF-8 配置对象，只做离线检查。`runtime` 阶段检查 Worker 握手，不调用在线模型。退出码：0 通过、2 配置错误、3 依赖错误、5 协议或令牌校验失败、6 超时。

## 验证（仓库根目录，PowerShell）

```powershell
$exe = (Resolve-Path src/Host/Netor.Saynextor.App/bin/Debug/net10.0/plugins/local/win-x64/local.provider.exe).Path
$wav = (Get-Item models/stt/*/test_wavs/2.wav | Select-Object -First 1).FullName
$tests = 'tests/Integration/LocalCore'
dotnet run --project $tests -c Release
python -B "$tests/protocol_check.py" $exe
python -B "$tests/worker_ipc.py" "$(Split-Path $exe)/workers/madorin-provider-deepseek.exe"
python -B "$tests/tool_bridge.py" $exe $wav deepseek
python -B "$tests/tool_bridge.py" $exe $wav openai
python -B "$tests/worker_interrupt.py" $exe $wav
```

工具及打断探针使用本机模拟模型和 SDL disk，不执行真实业务工具。正常通话会在推理期间预先建立 TTS 连接。`voice_latency.py` 以本机模拟模型和真实在线 TTS 测量识别终稿到首块 PCM 入队，不包含 VAD 句尾等待、真实 LLM 网络延迟和声卡缓冲；`voice_e2e.py` 使用指定配置，可能产生模型费用。
