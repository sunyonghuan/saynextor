# Jaunt 最小化验证记录（2026-12-19）

> 历史实验，不是当前产品方案。现行架构见[开发策划](desktop-voice-assistant-proposal.md)。

## 结论

Jaunt 1.0.5 在本机 `net10.0` 可运行、可 NativeAOT 发布；验证了 C# 字节数组经 Jaunt bytes module 进入 JS `Uint8Array`，JS 读取后返回并逐字节核对；也验证了异步宿主函数以及 AOT 可执行文件在发布后读取并执行新 JS 文件。

**重要：官方 XML 明确说明 `JsCompiler.CreateBytesModule(ReadOnlySpan<byte>)` 会把输入复制到不可变 `ArrayBuffer`。因此已确认该入口至少一次复制，不是零拷贝。** 当前验证没有证明有可写 `byte[]` ↔ typed-array 的直接映射，也没有实现连续音频双向流、网络、实时设备和低延迟性能测试。性能是否可接受仍未结论。

## 环境及依赖

- Windows x64；SDK 10.0.404，运行时 .NET 10.0.15。
- 项目：`experiments/JauntAudioSpike/JauntAudioSpike.csproj`，目标 `net10.0`，NuGet `Jaunt 1.0.5` 固定版本。
- 从 NuGet API 实查到版本列表包含 1.0.5；项目 README HEAD 当时仍标 1.0.1，版本信息存在滞后，以安装包 API/XML 为验证依据。

## 已通过的验证

1. `dotnet run --project experiments/JauntAudioSpike/JauntAudioSpike.csproj -c Release`：使用 `CreateBytesModule` 输入 `{00,01,7F,80,FE,FF}`，JS 通过 `import ... with { type: 'bytes' }` 读成 `Uint8Array`，C# 得到 `00017F80FEFF`，逐字节一致。
2. `SetAsyncFunction` 配合 `EvaluateAsync` 成功 await C# 异步宿主函数；同步执行调用异步函数会明确抛 `JsAsyncRequiredException`，宿主必须走异步执行入口。
3. NativeAOT 发布命令：

```powershell
# 工作目录：仓库根目录
 dotnet publish experiments/JauntAudioSpike/JauntAudioSpike.csproj -c Release -r win-x64 -p:PublishAot=true -p:SelfContained=true -o outputs/jaunt-aot-spike
```

命令成功；之后修改 `provider.mjs`，无需重新发布，运行 `outputs/jaunt-aot-spike/JauntAudioSpike.exe` 成功加载并执行。运行打印：`PASS AOT loaded post-publish script provider.mjs: 00,01,7f,80,fe,ff`。

## 未验证 / 不能得出的结论

- C# 原生 `byte[]` 直接映射 JS 可变 `Uint8Array`，以及从 JS 回传可写音频字节的高效 API。
- 是否存在比 bytes module 更适合流式调用且可明确管理所有权/复制次数的 Jaunt API。
- 零拷贝、每帧边界成本、GC/分配压力、持续吞吐、p95/p99 延迟、声音欠载、会话并发。
- 网络语音供应商、编解码器、真实声卡及端到端实时表现。

bytes module 导入用途验证通过，但其语义为不可变 buffer 且复制输入，不应直接当作实时上行数据通道。可写缓冲区与实时传输仍未验证，本实验不再作为生产架构的前置任务。

## 验证项目位置

- 最小程序：`experiments/JauntAudioSpike/Program.cs`
- AOT 可执行文件：`outputs/jaunt-aot-spike/JauntAudioSpike.exe`（本机验证产物，不是正式发布配置）
- 当前产品采用独立进程和 RPC；此处仅保留 Jaunt 实验记录。



