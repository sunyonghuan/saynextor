# MOSS Live 语音供应商专项设计 · 0.0.1

[项目与安装](../../src/Providers/Moss/README.md) · [契约](contracts/README.md) · [v1 schema](../../src/Protocol/v1/README.md) · [Host 发现](../../src/Host/Netor.Saynextor.PluginRuntime/PluginCatalog.cs)

## 依据与边界

从[官方场景页归档](../common/MOSS/MOSS-Live/实时语音通信.md)的 WSS 接口链接进入[官方参考](https://platform.moss.cn/docs/reference/moss-live)。2026-12-20 保存[原始 HTML](../common/MOSS/WSS.html)及[正文提取](../common/MOSS/WSS.md)，后者用于检索，表格、代码和折叠字段以原页为准。只用实时对话默认纯语音路径；不混用同传、WebRTC、视频 tagged-v1 或 SDK 协议。

## 进程边界

Program 单读分派、串行写出 UTF-8 JSONL，1 MiB，拒绝重复键、非法编码和半帧。首帧 plugin.hello，5 秒内检查主次版本、能力交集和 instanceId；响应关联 replyTo，事件按主题计 seq。Protocol 用 JSON 节点构造报文，避免依赖反射序列化。固定 provider/moss 0.0.1，RPC 1.1，配置版本 1，声明 doctor 和 voices.list。describe 和 configure 不产生设备或网络副作用。拒绝任意服务地址，防止密钥转发。诊断只到 TLS，不能把 TCP 成功解释成鉴权成功。

## 会话时序

1. 校验宿主 sessionId、voice、默认设备和配置。ClientWebSocket 固定连接 `wss://api.mosi.cn/v1/realtime?model=…`，Authorization 请求头 Bearer。发送 attach_session，等 session_attached 保存上游 session_id；不复用宿主 ID。若配置 voiceId，先发 change_voice（voice_name 为目录 ID），核对 voice_changed.data.name。按需 session.update 设置 instructions，检查 session.updated.data.error。默认媒体无需协商。设备打开成功才回复 listening。随后按 `welcomeText` 发送一次 `response.create`（唯一 `event_id`，`response.speech`，`interrupt: false`），不在接收循环内重发。缺省为“你好，我是小未来，有什么可以帮你？”，空串或纯空白关闭，上限 2,000 个 Unicode 字符。欢迎语与普通回复共用播放、回执和打断逻辑，doctor 不触发。
2. Live 单任务持有设备和写端，保留一个异步接收，重组分片，单条上游消息限制 4 MiB。SDL2 采集每 640 字节发送一次，16 kHz 单声道 PCM S16LE，无头、无前缀；静音和播报时持续采集。音量峰值间隔至少 60 ms。转写按 turn、回答按 run_id 发送全文，revised 覆盖原段。response.created → thinking，音频开始 → speaking，终态与播放收尾后回 listening。
3. Playback 按 response.audio.context 保存 run_id、turn_id、chunk_id，配对下一条二进制，48 kHz 单声道 PCM S16LE。未确认字节减 SDL 剩余量得出已出队字节，依序扣除整块并发 playback.chunk.completed。仅在 response.audio.done 且队列清空后发 playback.completed。response.ended 不能替代播放完成。
4. response.audio.stop 清队列；宿主 interrupt 校验 responseId 后本地停播并对未结束 run 发 response.cancel。先确认完整块，再以队首剩余已消费字节除以 96 得到 played_audio_ms，发 playback.stopped。已退休 run 不恢复播放。input.speech.started 本身不等于打断。
5. stop 可取消启动，重复请求等同一清理任务。先释放设备，再 session.close，活动会话预留 3.2 秒等 session.closed（官方最多 5 秒，宿主 stop 总预算 5 秒），启动失败缩短至 400 ms。session.closing 不重复请求关闭。usage 保留于当前实例内存，缺失为未知；未持久化。主动断线清理后 session.ended，不自动续连或重放。EOF、退出和写管道故障也请求停止。

## 静态审查遗留项

- SDL2 队列统计是后端取数进度，不能确认 DAC 实际出声时刻，驱动缓冲和打断瞬间存在偏差。需要实测或改用设备播放时钟。当前单活动 run，重叠 response.created 会中止会话；未实现多路混音、设备切换、AEC 和断线恢复。
- 不支持文字输入、纯文字会话、工具目录和反向调用（含 host.hangup）。session.tools 明确拒绝，要求工具快照成功的宿主会阻塞启动。现有 Host 发现不等于已接通 RPC；本次不改界面。
- RPC 采用单一 144 条有界出站队列，满即断开；尚缺控制队列隔离、字节预算、音量合并、全部命令截止时间与取消竞态覆盖。异常关闭及原生设备释放耗时可能超宿主预算。鉴权错误仅按可获得的 HTTP 401/403 区分。
- 后续经授权再验证各 RID NativeAOT 发布与库加载、Host 握手、权限拒绝、静音持续采集、播放回执时序、打断及并发停止、网络断开和最终用量。当前无编译、测试或实机结果。

## 单次欢迎语验证边界

命令目录 `src/Providers/Moss`，构建、SDL2 部署和显式付费开关见 [README](../../src/Providers/Moss/README.md)。仅 CLI，独立于 doctor 与普通 stdio 命令。先开启 SDL2 默认输出，再复用 Live 初始化与一次默认 response.create；不进入 Run/Pump，不开采集设备，发送层拒绝二进制。只接受密钥，固定官方 WSS 与默认模型。15 秒工作预算，随后已挂接连接最多等待约 3.2 秒关闭；异常释放本地资源，不自动重试。超时、无声或断连仍可能计费。

firstMs 从发送欢迎语前到首个完整 PCM 消息，-1 表示无首帧。Playback.Handle 入队后采样 peakQueued（字节），Progress 按队列消耗发回执；队列排空不能证明人耳听到。chunksSent、completedSent、closeSent 仅表示本地发送完成；remoteClosed 表示收到 session.closed，不代表逐条回执获确认。usageReceived 为假时费用未知。仅输出固定阶段、状态和统计，不输出原始异常、标识或用量正文。

试听增量：当前实现只支持官方页面明确配对的公开样音，见 [Provider 交付边界](../../src/Providers/Moss/README.md)。

## RPC 1.1 反馈事件

PlaybackMeter 保留与 SDL 队列对应的 PCM 引用，仅扫描队列减少的 PCM16LE 单声道前缀。每 50 ms 合并峰值 / 32768；清队列丢弃未播尾部，排空、打断和退出归零。测量消费进度，不保证扬声器物理响度。

[反馈事件决策](contracts/反馈事件决策.md) · [插件开发与订阅示例](插件开发与订阅示例.md)
