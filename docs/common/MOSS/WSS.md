[官方 WSS 接口](https://platform.moss.cn/docs/reference/moss-live) · 2026-12-20 · 正文提取，格式以[原页](WSS.html)为准。

接口参考›实时交互›创建实时对话（WebSocket）
创建实时对话（WebSocket）WSS /v1/realtime
通过 WebSocket 建立持续的双向实时会话，连续输入语音、摄像头或屏幕画面，并流式接收文本与语音响应。支持自然打断，并将复杂推理和长程任务交由平台沙箱或客户后台异步执行，在任务执行期间持续与用户交流。
桌面网页语音对话也可通过 WebRTC 接口 接入。接入方式对比
连接与鉴权
使用 HTTP GET 升级为 WebSocket。连接地址为 wss://api.mosi.cn/v1/realtime，必须通过 model 查询参数指定模型；API Key 只能放在 Authorization 请求头中。展开全部字段类型要求说明model: query string必填
在连接地址的 model 查询参数中指定模型 ID。使用 moss-live-1.1，或使用兼容 ID moss-live-1.0；也支持快照 ID。显示 3 个可选值"moss-live-1.1"
稳定 Model ID，用于实时交互。"moss-live-1.1-2026-12-03"
快照 Model ID，用于复现固定版本结果。"moss-live-1.0"
兼容模型 ID，调用时自动映射至 moss-live-1.1。user: query string可选
调用方自己的稳定终端用户 ID，需 URL 编码；使用 memory_scope=user 时必填，重连时使用相同 user。示例：wss://api.mosi.cn/v1/realtime?model=moss-live-1.1&user=customer_001。Authorization: HTTP header必填
Bearer <API Key>；放在 WebSocket 握手的 Authorization 请求头中。
浏览器连接限制
浏览器原生 WebSocket 无法设置 Authorization 请求头；请通过服务端代理或接入适配建立连接。
连接时长限制
单次连接最长 60 分钟（3,600 秒），从服务端 session_attached 成功开始计时；音视频切换、持续交互及待机均计入连接时长。网络异常可能导致连接中断。
待机时 WebSocket 保持连接。API 未配置 idle_timeout_s 时，默认关闭空闲自动待机。
待机与用量回执
通过 session.update 配置待机与唤醒方式，监听 session.paused / session.resumed 更新状态；会话结束后，从 session.closed.data.usage 读取用量。
会话流程
阶段|客户端|服务端与判断|
建立连接|完成 WebSocket 握手，发送 attach_session|连接打开后加入会话|
配置|在 attach_session 中选择委派模式。按需配置音色（change_voice）、会话设置（session.update）和媒体（media.configure）；视频接入启用 tagged-v1，沙箱文件通过 session.files.attach 关联。|等待 session_attached，再按顺序确认配置回执。session.updated 和 media.configured 的 data.error 应为空。发送摄像头或屏幕视频前，确认 data.video.stream.codec 有值。|
发送音频及视频|开启麦克风并持续上传音频；视频按需启用|接收语音及画面输入|
回答|展示文本、播放语音并发送播放回执|接收 input.transcript.done、output.transcript.done 和 response.ended；语音回复完成或中断后可继续对话|
继续或结束|继续输入，或发送 session.close 并保持连接等待回执|收到 session.close 后停表，发送 session.closed 回传最终 Usage，再关闭连接|
同一 session_id 重连
先断开当前连接，再使用已保存的 session_id、相同 user 和创建选项重新连接；会话不可恢复时新建会话。
项目|重连后的规则|
时长与计费|重新校验准入，独立计算 60 分钟上限；限免期间不预占、不扣费，断开间隔不计入用量。|
视频状态|camera、screen 均默认关闭；重新配置媒体并显式开启所需视频源。仅发送 media.configure 不会开启视频。|
重连后先完成视频协商，再按返回参数初始化编码器并开启画面；首帧须为关键帧。
屏幕共享使用 source:"screen"，两路独立开关。
视频开启与计费
视频编码协商成功后，发送对应 source 的 video.state（enabled:true）。服务端接受开启指令后，按视频状态统计用量；限免期间费用为 ¥0。
协商未完成或失败时，提前发送的开启指令不生效，仍按语音状态统计。协商成功后需重新开启视频；开启后即使暂未上传画面，也按视频状态统计用量。限免期间费用为 ¥0。
客户端事件展开全部字段类型说明session.close: event
请求结束当前连接；发送后保持 WebSocket，等待 session.closed。
查看正常结束流程attach_session: event
创建新会话，或恢复已有会话。连接后的第一条消息发送此事件。
重连须先断开旧连接，使用原 session_id、相同 user 和创建选项；不可恢复时新建会话。应用自行保留任务及工具执行记录。
支持 none、client、server 三种委派模式，通过 delegation.type 选择；省略 delegation 时默认 none。此处的客户端事件表示应用向服务端发送的事件，不等同于 client 委派模式。字段类型要求说明action: string
固定为 attach_session。session_id: string | null可选
新会话可省略或传 null；恢复会话传原 ID。memory_scope: string可选
默认 session，每个新会话独立记忆；user 在同一租户、同一 user 下共享长期记忆，须在 URL 提供稳定 user。仅在 attach_session 中设置。delegation: object可选
使用平台托管沙箱时传 {"type":"server"}；需要调用自己的后台模型或 Agent 时传 {"type":"client"}；不启用时省略。delegation.type: string条件必填
none 不启用后台任务委派；server 由平台托管沙箱执行任务；client 由客户自己的后台执行任务。省略 delegation 时默认 none。
memory_scope、delegation 仅支持在 attach_session 消息中设置，不支持 URL 查询参数。session.update: event
设置助手人设、回答规则、可调用的工具、使用场景、回复语言和待机方式。首次配置建议在开启麦克风前完成。只需发送要修改的字段，未发送的字段保留原值。任一字段不合法，本次修改全部不生效。字段类型要求说明action: string
固定为 session.update。session: object必填
将需要修改的设置放在此对象内，例如 {"reply_language":"zh","idle_timeout_s":10}。下方 session.* 字段均填写在这里。session.persona: object | null可选
设置助手的名字、别名和身份描述，分别填写 name、aliases、prompt。传 null 恢复默认人设。session.persona.name: string可选
助手名称。session.persona.aliases: array<string>可选
助手别名。session.persona.prompt: string可选
自定义人设，最多 8000 个 Unicode 字符。仅传名称、不传 prompt 时，使用默认人设。session.instructions: string可选
最多 16,000 个 Unicode 字符；可设置业务规则、回答风格、自然语言视觉提醒、巡检清单和实时解说规则。传空字符串清空，不接受 null；未知字段会使整条更新被拒绝。session.tools: array可选
自定义前台工具，最多 128 个。格式见自定义工具调用。更新时替换列表，传空数组清空。列表尽量保持稳定，详见保持工具列表稳定。session.scenario: null | string | object可选
设置模型何时接话。可传 null、场景描述字符串，或包含 preset 和 description 的对象。两项均可省略。preset 支持 eager（积极接话，适合展厅）、normal（默认，适合日常对话）和 cautious（谨慎接话，适合车内或会议）。未填 preset 时使用 normal。description 最多 4,000 个 Unicode 字符，与预设冲突时以描述为准。session.idle_timeout_s: null | number可选
无有效交互后进入待机的秒数，可填 5–60；填 0 或 null 关闭待机。创建会话后未配置此项时，默认关闭；后续更新省略此项则保留原值。session.wake_policy: null | object可选
通过 type 选择唤醒策略，默认 speech：speech 暂停视觉分析，由语音唤醒；speech_and_vision 持续低频检查画面，视觉规则命中时也可唤醒；none 不等待首次开口。vad_threshold 可选，范围为 0–1。首次交互前设置 speech 或 speech_and_vision 时，会话以待机状态启动。session.reply_language: null | string可选
指定回复语言，支持 zh/en/ja/ko/de/fr/es/ru/it/pt/tr/el/id/ms。中文请填 zh。传 null、空字符串或 auto 可恢复自动跟随用户语言。传入 zh-CN 等不支持的值会使本次更新失败。设置回复语言与视频待机
{
"action": "session.update",
"session": {
"reply_language": "zh",
"scenario": {
"preset": "cautious",
"description": "巡检现场，有背景噪声。"
},
"instructions": "看到设备指示灯异常时，用一句话提醒。",
"idle_timeout_s": 10,
"wake_policy": {
"type": "speech_and_vision"
}
}
}change_voice: event
切换当前会话的音色。收到 session_attached 后，在同一 WebSocket 中发送。字段类型要求说明action: string
固定为 change_voice。voice_name: string必填
音色 ID，即查询音色列表返回的 data[].id。例如：
暖暖（女声）
6c3152b1-1d4f-4e49-ade3-09f447712fec
沐沐（男声）
6cc93520-3207-4f7a-bca9-2d560b9c306b
通话中也可以发送：新音色从下一轮回答开始生效，正在播放的回答不变。mic_state: event
开启或关闭麦克风输入。字段类型要求说明action: string
固定为 mic_state。enabled: boolean必填
true 开启；false 关闭。media.mode: event
发送视频前启用带类型前缀的媒体格式。字段类型要求说明action: string
固定为 media.mode。binary_protocol: string必填
固定为 tagged-v1。media.configure: event
协商音频、视频编码参数及播放回执方式。重连后需重新配置。展开全部字段类型要求说明action: string
固定为 media.configure。profile: string可选
选择预设；其他字段可覆盖其中的设置。视频参数在编码协商成功后生效，以 media.configured 的返回值为准。显示 2 个可选值"standard"
默认。上行 PCM16 16 kHz，下行 PCM16 48 kHz；视频流为 30 fps、1200 kbit/s、长边 960。"low"
低码率。下行 Opus，上行建议 Opus；视频流为 30 fps、450 kbit/s、长边 640。output_audio.format: string可选
下行语音格式。不是 48 kHz PCM 时，response.audio.context 带 duration_ms（这块语音的毫秒数）。显示 3 个可选值"pcm16"
默认。单声道 PCM S16LE。"opus"
48 kHz 单声道。每条二进制消息是一个 Opus 包表："MLD1" | 包数（uint16 小端）| 各包长（uint16 大端）| 包数据依次拼接；每个 run_id 新建一个解码器，长度为 0 的消息照常回执。"mp3"
恒定码率单声道 MP3 帧，同一 run_id 的二进制按顺序拼接即可播放；每句最后几帧单独作为一条二进制消息，紧挨在 response.audio.done 之前发出，前面没有 response.audio.context。output_audio.sample_rate: integer可选
pcm16：48000（默认）、24000、16000；opus：固定 48000；mp3：16000（默认）、22050、24000、32000、44100、48000。output_audio.bitrate: integer可选
单位 bit/s，pcm16 不填。opus：6000–128000，默认 32000；mp3：标准 MP3 码率，采样率 24000 及以下为 8000–160000，32000 及以上为 32000–320000，默认 32000。input_audio.format: string可选
上行格式声明；服务端按每条二进制消息的实际内容解码。显示 2 个可选值"pcm16"
默认。16 kHz 单声道 PCM S16LE。"opus"
每条二进制消息是一个 Opus 包表（格式同下行 opus），启用 tagged-v1 时前面加 0x00；建议单声道、每条 5 个 20 ms 包。input_audio.sample_rate: integer可选
仅 opus，客户端编码采样率建议值：8000、12000、16000（默认）、24000、48000。input_audio.bitrate: integer可选
仅 opus，客户端编码码率建议值，6000–128000，默认 24000。video.stream.codecs: array<string>视频必填
客户端支持的编码，按优先顺序填写，可选 vp9、vp8、h264。服务端选择第一个双方都支持的编码。video.stream.fps: integer可选
帧率，1–30，默认 30。实际发送可低于返回值。video.stream.bitrate_kbps: integer可选
视频码率，单位 kbit/s，16–4000；standard 默认 1200，low 默认 450。video.stream.keyframe_interval_ms: integer可选
关键帧间隔，1000–60000 ms，默认 60000。每次开始发送时先发关键帧。video.stream.max_long_side: integer可选
上传视频的长边像素，128–1920；standard 默认 960，low 默认 640。
帧率、码率和长边不超过所选预设的上限；按返回参数配置编码器。video.max_long_side: integer可选
服务端从视频中抽取画面时的长边像素，128–1920，默认 512；不控制上传视频的分辨率。video.jpeg_quality: number可选
服务端抽取画面的 JPEG 质量，0.1–1，默认 0.75。video.interval_ms: integer可选
服务端抽帧间隔，取值范围为 200–5,000 ms，默认 1,000 ms。超出范围会报错。跟踪手势或高频事件时，可设为 250–500 ms。playback: string可选
播放回执方式。显示 2 个可选值"client"
默认。客户端按实际播放进度发送播放回执。"server"
服务端按实时速度代为确认播放，客户端的回执被忽略；用于转写、录制、转发等不在本地实时播放的场景。video.screen_stream: object可选
当前部署未启用独立屏幕编码，此字段可省略。摄像头和屏幕共用 video.stream 协商的视频编码参数。client_context.update: event
上报设备所在的时区，以及可选的设备位置。助手按这个时区回答当地的时间和日期，计算“下午三点”这类时刻；未上报时按北京时间。建议连接建立后发送一次，时区或位置变化时再发送；context 传 null 清除。字段类型要求说明action: string
固定为 client_context.update。context.time_zone: string必填
IANA 时区名，如 Asia/Shanghai、America/New_York。context.location: object可选
设备位置，用于回答与所在地相关的问题。context.location.latitude: number必填
纬度，-90 到 90。提供 location 时必填。context.location.longitude: number必填
经度，-180 到 180。提供 location 时必填。media.output.configure: event
调整输出语音的音量、语速，以及服务端可提前发送的音频时长。volume_db、speed、delivery_lead_ms 至少填写一项。重连后需要重新设置。字段类型要求说明action: string
固定为 media.output.configure。volume_db: number可选
相对默认音量的增益，单位 dB，-20 到 16，0 为默认。+6 dB 约为默认的 2 倍振幅，+16 dB 约 6.3 倍；调得很大时声音的峰值会被压住，不会破音。超出范围时返回 error（invalid_public_request），连接和当前设置不受影响。speed: number可选
语速，0.5 到 1.5，1 为正常。超出范围时返回 error（invalid_public_request）；当前部署不支持调语速时返回 error（unsupported_control），这条请求整体不生效。delivery_lead_ms: number可选
服务端最多可比客户端已确认的播放进度提前发送多少毫秒音频。可填 300–10,000，填 0 恢复服务端默认值。调大可缓解网络抖动造成的卡顿，调小可减少打断时尚未播放的音频。video.state: event
控制摄像头或屏幕画面；关闭画面不结束会话。开启前必须完成视频编码协商；提前发送的开启指令不生效，协商成功后需重新发送。查看开启与计费规则展开全部字段类型要求说明action: string
固定为 video.state。source: string
camera 为摄像头，screen 为屏幕。显示 2 个可选值"camera"
摄像头视频使用 0x05 前缀。"screen"
屏幕视频使用 0x06 前缀。enabled: boolean
true 启用；false 关闭，同时停止发送该路视频。audio: boolean可选
仅 source="screen" 可传；camera 传入会返回 invalid_public_request。true 时需用 tagged-v1 上传 0x07：1 字节 Tag + 8 字节 uint64 小端 16 kHz 采样计数 + 16 kHz 单声道 PCM S16LE（建议每 20 ms 640 字节）或 Opus MLD1 包表。video.stream_focus: event
选择主要关注的画面来源。字段类型要求说明action: string
固定为 video.stream_focus。source: string必填
camera、screen 或 auto；auto 在两种来源都有输入时优先摄像头。playback.chunk.completed: event
音频片段实际完整播放后发送。字段类型要求说明action: string
固定为 playback.chunk.completed。run_id: string必填
回复标识，原样保存或回传。turn_id: string必填
回复所属的话轮标识，原样保存或回传。chunk_id: string必填
音频片段标识。playback.completed: event
已收到 response.audio.done，并且该回复的音频已经全部实际播完。字段类型要求说明action: string
固定为 playback.completed。run_id: string必填
回复标识，原样保存或回传。turn_id: string必填
回复所属的话轮标识，原样保存或回传。playback.stopped: event
完成停止播放后回报实际进度。先确认已完整播完的片段，再回报当前未完成片段的部分时长。字段类型要求说明action: string
固定为 playback.stopped。run_id: string必填
回复标识，原样保存或回传。turn_id: string必填
回复所属的话轮标识，原样保存或回传。played_audio_ms: number建议始终提供
当前未完成队首片段已播放的毫秒数；未开始为 0，不含已确认片段和未播放队列。reason: string可选
停止播放的原因，由应用填写。conversation.item.create: event
把工具执行结果或文本、图片消息加入当前会话。写入消息后不会自动回复，需要回答时另发 response.create。更新已有消息时，使用该消息的 item.id。字段类型要求说明action: string
固定为 conversation.item.create。item: object必填
填写要加入会话的内容。回传工具结果时，填写 type="function_call_output"、call_id 和 output。写入消息时，填写 type="message"、role 和 content。item.type: string必填
要写入的内容类型。function_call_output 表示工具执行结果，message 表示文本或图片消息。item.call_id: string条件必填
工具调用的 ID，取自服务端工具调用事件中的 call_id。type="function_call_output" 时必填，用于把执行结果交给对应的工具调用。item.output: string 或 JSON 值条件必填
工具的执行结果，可填写文本或 JSON 值。type="function_call_output" 时必填，执行失败时也应填写原因。item.id: string可选
消息 ID。自定义 ID 为 1–64 位字母、数字、连字符或下划线；新建时不能使用 item_ 前缀。省略则由服务端生成。更新已有消息时传原 ID，消息位置和角色保持不变。item.role: string条件必填
消息由谁发出。user 表示用户，assistant 表示助手。type="message" 时必填。item.content: string | array条件必填
消息内容，type="message" 时必填。可传 1–8,000 字符的文本，或 input_text、input_image 片段组成的数组。图片仅支持用户消息，使用 JPEG、PNG 或 GIF 的 base64 data URL，最多 4 张，每张解码后不超过 8 MiB。response.create: event
让模型发起一次回复。用 call_ids 根据工具结果继续回答，用 speech 朗读指定文本，或用 instructions 按指令生成回答。三者每次只能填写一个。speech 和 instructions 可通过 interrupt 控制是否立即打断当前播报。字段类型要求说明action: string
固定为 response.create。response: object必填
填写本次回复需要的内容。call_ids、speech、instructions 三选一。使用 speech 或 instructions 时，可同时填写 interrupt。参数校验失败时返回 invalid_response_request。response.call_ids: array<string>条件必填
工具续答时必填。填写已回传结果并收到 conversation.item.created 确认的 call_id，数组不能为空；不能与 speech、instructions 或 interrupt 同用。event_id: string可选
由应用为本次请求指定的 ID。服务端在 response.created.data.client_event_id 中返回相同值。可将此 ID 传给 response.cancel，取消对应请求。response.speech: string条件可选
需要模型原样朗读的文本，长度为 1–2,000 字符。填写后不能同时填写 call_ids 或 instructions。response.instructions: string条件可选
告诉模型这一次要回答什么，例如“用一句话提醒用户休息”。长度为 1–4,000 字符。填写后不能同时填写 call_ids 或 speech。response.interrupt: boolean可选
填写 speech 或 instructions 时可用。false 为默认值，等待当前播报结束后再回复，最多排队 8 条。true 会立即打断当前播报，开始本次回复。应用主动播报
{
"action": "response.create",
"event_id": "welcome-1",
"response": {
"speech": "欢迎使用，请问有什么可以帮您？",
"interrupt": false
}
}session.thinking.append: event
发送事实或进度。字段类型要求说明action: string
固定为 session.thinking.append。content: string必填
非空，单次最多 2000 个 Unicode 字符。delegation_id: string | null可选
关联委派 ID；会话级上下文可省略。未启用 client 时仅支持会话级上下文。event_id: string可选
请求标识，最多 256 字节。重试使用相同 ID 和载荷。status: string可选
可省略，若提供仅接受 completed、in_progress、failed；此事件不会因 status 而完成任务，最终结果仍需 commentary.append。session.commentary.append: event
发送可向用户表达的进度或结果。字段类型要求说明action: string
固定为 session.commentary.append。content: string必填
非空，单次最多 2000 个 Unicode 字符。delegation_id: string | null可选
关联委派 ID；会话级上下文可省略。未启用 client 时仅支持会话级上下文。event_id: string可选
请求标识，最多 256 字节。重试使用相同 ID 和载荷。status: string可选
completed（默认）、in_progress 或 failed。进度必须显式传 in_progress；最终成功或失败结果用 completed 或 failed。session.instructions.append: event
追加会话级指令。字段类型要求说明action: string
固定为 session.instructions.append。content: string必填
非空，单次最多 2000 个 Unicode 字符。delegation_id: string | null可选
关联委派 ID；会话级上下文可省略。未启用 client 时仅支持会话级上下文。event_id: string可选
请求标识，最多 256 字节。重试使用相同 ID 和载荷。status: string可选
可省略，若提供仅接受 completed、in_progress、failed；此事件不会因 status 而完成任务，最终结果仍需 commentary.append。session.files.attach: event
仅适用于 server：将已上传文件关联到当前会话。任务运行期间不能添加文件。字段类型要求说明action: string
固定为 session.files.attach。event_id: string
请求关联标识，沙箱请求最多 128 字节。file_ids: string[]
待关联文件的 ID；上传成功不等于关联成功。session.delegation.submit: event
仅适用于 server：程序直接提交任务；也可在对话中通过语音提出任务。字段类型要求说明action: string
固定为 session.delegation.submit。event_id: string
请求关联标识，沙箱请求最多 128 字节。objective: string
任务要求，最多 16,000 字节。session.delegation.list: event
仅适用于 server：查询当前会话的任务，不提供跨会话历史恢复。字段类型要求说明action: string
固定为 session.delegation.list。session.delegation.cancel: event
适用于 client、server；none 未启用委派，无可取消的委派任务。
请求取消指定委派。client 模式下，应用同时负责停止自己的执行器或设备操作；server 模式下，等待对应任务的 session.delegation.updated 返回 status=cancelled，确认任务取消。字段类型要求说明action: string
固定为 session.delegation.cancel。delegation_id: string必填
本会话已下发的委派 ID。ping: event
可选的连接保活事件，可按应用的保活周期发送。字段类型要求说明action: string
固定为 ping。timestamp: number可选
客户端时间值，按原值回显。response.cancel: event
取消正在回复或仍在排队的请求。run_id 与 event_id 二选一；都不填时取消当前回复。取消回复不会取消后台异步工具任务，后者使用 session.tool_task.cancel。字段类型要求说明action: string必填
固定为 response.cancel。run_id: string条件可选
要取消的回复 ID，取自 response.created.data.run_id。不能与 event_id 同时填写。event_id: string条件可选
填写对应 response.create 请求的 event_id。回复尚未开始时撤回排队请求，已经开始时中止回复。不能与 run_id 同时填写。conversation.item.retrieve: event
读取当前会话中的一条历史消息或工具记录。item_id 填写该记录的 ID。字段类型要求说明action: string必填
固定为 conversation.item.retrieve。item_id: string必填
要读取的历史消息或工具记录的 ID。conversation.item.delete: event
删除当前会话中的一条历史消息或工具记录。删除用户消息不会同时删除助手的回复。字段类型要求说明action: string必填
固定为 conversation.item.delete。item_id: string必填
要删除的历史消息或工具记录的 ID。
服务端事件展开全部字段类型说明session.closed: event
客户端主动挂断和服务端主动正常结束的最终用量回执，返回 data.session_id 和 data.usage；服务端发送后再关闭 WebSocket。
查看回执结构session_attached: event
会话就绪。保存会话 ID，并以返回的实际配置继续接入。
适用于 none、client、server 三种委派模式；data.delegation 返回实际生效的模式，应用应以返回值为准。字段类型要求说明action: string
固定为 session_attached。data.session_id: string
会话 ID。data.memory_scope: string
实际记忆范围：session 或 user。data.delegation: string
none 表示未启用委派；server 表示由平台托管沙箱执行任务；client 表示由应用处理委派。session.updated: event
会话配置处理结果。先检查 data.error，再决定是否开始输入。字段类型要求说明action: string
固定为 session.updated。data.error: string
空字符串表示配置成功；非空表示本次配置未生效，请修正后重试。data.tools: array<string>
当前自定义工具名称列表。data.reply_language: string条件返回
设置了回复语言时回显当前生效语言；语言校验失败时 data.error 返回 invalid reply_language 错误。voice_changed: event
音色设置成功通知；data.name 为当前会话设置成功的音色 ID。字段类型要求说明action: string
固定为 voice_changed。data.name: string
设置成功的音色 ID；应与 change_voice 请求中的 voice_name 一致。media.configured: event
media.configure 的应答，内容为本连接当前生效的设置；之后的下行语音按其中的 output_audio 解码。字段类型要求说明action: string
固定为 media.configured。data.profile: string
预设名；逐项指定过字段时为 custom。data.output_audio: object
下行格式：format、sample_rate、channels、bitrate（opus、mp3）、frame_ms（opus）、framing（s16le、mld1 或 mpeg-frames）。data.input_audio: object
上行格式，结构同 output_audio。data.video: object
视频设置。stream 返回选定的 codec，以及 fps、bitrate_kbps、keyframe_interval_ms、max_long_side。外层 max_long_side、jpeg_quality、interval_ms 用于服务端抽图。未返回 stream 时，本次未协商出视频编码，不发送视频，语音可继续。data.playback: string
client 或 server。data.available: object
服务端支持的 output_audio、input_audio 格式、video_codecs 编码列表和 profiles 预设列表。data.error: string
空字符串表示成功；非空时说明哪个字段不合法，本次请求整体未生效，其余字段仍为原设置。data.video.screen_stream: object条件返回
当前部署未启用独立屏幕编码，回执不会返回此字段。摄像头和屏幕均按 data.video.stream 编码。client_context.updated: event
client_context.update 的应答。字段类型要求说明action: string
固定为 client_context.updated。data.accepted: boolean
是否已采用。data.error: string
未采用时的原因。media.output.configured: event
media.output.configure 的应答；用户在对话里要求说慢一点、快一点时，服务端也发这条事件告诉应用新的语速。字段类型要求说明action: string
固定为 media.output.configured。data.volume_db: number
当前生效的音量增益，单位 dB。data.speed: number
当前生效的语速，1 为正常。data.delivery_lead_ms: number返回
当前生效的音频下发缓冲上限。input.speech.started: event
用户语音活动开始通知。应用可据此更新用户正在说话的状态；播放停止与回执仍按打断事件处理。input.speech.stopped: event
用户语音活动停止通知，用于更新用户说话状态。模型回复和连接状态分别按对应事件处理。session.closing: event
服务端可选的关闭预告，可携带关闭原因和是否允许重连。收到后继续监听即可，无需补发 session.close；最终用量由 session.closed 返回。字段类型要求说明action: string
固定为 session.closing。data.code: string | number
关闭代码。data.reason: string
关闭原因。data.reconnect: boolean
为 true 时可使用原 session_id 重连。input.transcript.updated: event
当前用户语音文本更新。字段类型要求说明action: string
固定为 input.transcript.updated。data.text: string
当前完整文本。data.stable_text: string返回
当前转写文本中已经确认、后续不会再修改的开头部分。data.turn: string返回
这段用户发言的编号。同一段发言的转写完成、文字修订和是否回复通知均使用此编号。input.transcript.done: event
当前用户语音文本确认。字段类型要求说明action: string
固定为 input.transcript.done。data.text: string
最终完整文本。data.turn: string可选
此条用户语音文本的标识；保存以处理后续修订。input.transcript.revised: event
修订已确认的用户语音文本。按 turn 更新历史条目，不新增一条对话。字段类型要求说明action: string
固定为 input.transcript.revised。data.text: string
修订后的完整文本。data.previous: string
修订前的文本。data.turn: string
需要修订的原文本条目标识。output.transcript.updated: event
模型语音文本更新。字段类型要求说明action: string
固定为 output.transcript.updated。data.text: string
当前完整文本。data.run_id / data.turn_id: string成对出现
用于将文本关联到对应模型回复；若提供则一并保存。output.transcript.done: event
正常完成路径中的最终模型语音文本。字段类型要求说明action: string
固定为 output.transcript.done。data.text: string
本次回复的完整文本。data.run_id / data.turn_id: string成对出现
对应模型回复标识。response.audio.started: event
对应回复开始输出音频。字段类型要求说明action: string
固定为 response.audio.started。data.run_id: string必填
回复标识，原样保存或回传。data.turn_id: string必填
回复所属的话轮标识，原样保存或回传。data.kind: string返回
回复类型。speech 表示正常语音回复，backchannel 表示简短的附和回应。response.audio.context: event
下一条二进制音频片段的关联信息。保存后与随后的 PCM 帧配对。字段类型要求说明action: string
固定为 response.audio.context。data.run_id: string必填
回复标识，原样保存或回传。data.turn_id: string必填
回复所属的话轮标识，原样保存或回传。data.chunk_id: string必填
音频片段标识。data.duration_ms: number同传返回
当前音频块时长，所有输出编码格式均返回。response.audio.done: event
对应回复的音频已发送完毕。仍需等待本地播放器播完。字段类型要求说明action: string
固定为 response.audio.done。data.run_id: string必填
回复标识，原样保存或回传。data.turn_id: string必填
回复所属的话轮标识，原样保存或回传。response.audio.stop: event
立即停止指定回复的播放，清空其待播音频。继续接收新的回复。字段类型要求说明action: string
固定为 response.audio.stop。data.run_id: string必填
回复标识，原样保存或回传。data.turn_id: string必填
回复所属的话轮标识，原样保存或回传。data.reason: string
停止原因，供记录或界面使用；客户端不依赖固定枚举才能执行停止。response.ended: event
本次回复结束，连接仍可继续使用。正常完成、尚未发声的中止或失败可通过此事件通知。字段类型要求说明action: string
固定为 response.ended。data.run_id: string必填
回复标识，原样保存或回传。data.turn_id: string必填
回复所属的话轮标识，原样保存或回传。data.status: string
completed、failed 或 aborted。aborted 表示回复在发声前撤回或合并。data.item_id: string可选
已发声回复写入历史后的条目 ID；出声前撤回/合并时，status 为 aborted。response.interrupted: event
已发声回复被中断，或发生播放失败。该事件作为对应回复的终态，应用据此结束该回复。字段类型要求说明action: string
固定为 response.interrupted。data.run_id: string可选
回复标识，原样保存或回传。data.turn_id: string可选
回复所属的话轮标识，原样保存或回传。data.text: string
本次被打断回复中，用户实际已听到的文本，可精确到最后一个已播放的字。data.reason: string
中断原因；可能包括播放超时或播放失败。data.item_id: string可选
中断回复对应的历史条目 ID；客户端确认实际播放 0 ms 时不生成条目。response.function_call_arguments.done: event
完整工具调用参数已就绪。按 name 选择工具，解析 arguments 并执行。字段类型要求说明action: string
固定为 response.function_call_arguments.done。data.type: string
同事件名。data.response_id: string
工具调用所属回复标识。data.item_id: string
调用项标识。data.call_id: string
本次调用标识，用于结果回传和应用侧去重。data.name: string
已注册的工具名称。data.output_index: integer
调用项在 output 中的位置。data.arguments: string
完整 JSON 参数字符串。data.execution_mode: string
仅异步工具：async_query 或 async_effect。data.task_id: string
仅异步工具：任务标识。修改或取消任务时使用。data.revision: integer
仅异步工具：任务的当前版本，从 1 开始；每次改参后加 1，并以新的 call_id 再次下发。data.arguments_sha256: string
仅异步工具：本版本参数的 SHA-256，可用于幂等校验。response.done: event
工具调用输出汇总。可能与参数完成事件包含同一调用，按 call_id 去重；它不表示工具执行或语音播放完成。字段类型要求说明action: string
固定为 response.done。data.type: string
同事件名。data.response.id: string
工具回复标识。data.response.status: string
此调用输出的状态；当前调用通知为 completed。data.response.output: array
工具调用项列表。data.response.output[].type: string
function_call。data.response.output[].call_id / item_id / name / arguments / output_index: 同调用事件
与对应完整参数事件相同。data.response.output[].status: string
调用项输出状态；当前为 completed。conversation.item.created: event
确认消息或工具结果已写入会话；更新已有消息时，data.replaced 为 true。字段类型要求说明action: string
固定为 conversation.item.created。data.type: string
同事件名。data.item.id: string
结果项标识。data.item.type: string
写入消息时为 message；回传工具执行结果时为 function_call_output。data.item.call_id: string
工具结果对应的调用 ID，仅 function_call_output 形态返回。data.replaced: boolean可选
本次写入更新了已有历史记录时为 true。data.item.role: string条件返回
消息角色，user 或 assistant；message 形态返回。session.files.attached: event
仅适用于 server：确认文件关联完成。字段类型要求说明data.client_event_id: string
对应请求的 event_id。data.files: array
已关联文件列表。session.delegation.submitted: event
仅适用于 server：程序提交任务的受理回执，不代表任务已经执行成功。字段类型要求说明data.client_event_id: string
对应请求的 event_id。data.delegation_id: string
关联任务 ID，与任务更新中的 task_id 对应。data.admission: string
ADMIT：受理；REJECT：未受理；DUPLICATE、SUPPLEMENT、CANCEL：关联已有任务，按返回 ID 查询。session.delegation.updated: event
仅适用于 server：平台沙箱任务更新；与语音和转写事件分别处理。展开全部字段类型要求说明data.owner_turn_id: string可选
语音触发任务对应的话轮 ID，按服务端返回值保存。data.event_type: string可选
最近一次有计数的活动类型：research、file、data 或 output。不改变任务 status。data.metrics: object可选
本任务截至当前的累计计数快照。主任务和子任务的成功工具调用均纳入统计；直接通过脚本读写的操作不估算计数。data.metrics.sites_searched: number可选
搜索结果或已打开网页中的网站数，按主机名去重；不表示全文均已读完。data.metrics.files_opened: number可选
成功打开的不同文件数。data.metrics.pages_read: number可选
实际返回文字的 PDF 页数，同一文件同一页只计一次；扫描页无可提取文字时不计入。data.metrics.tables_created: number可选
成功写入的 CSV 表格数。data.metrics.rows_written: number可选
上述表格的数据行数，不含表头；覆盖同一表格时更新行数，不重复累加。data.metrics.files_generated: number可选
已保存到平台的产出文件数。任务是否完成以终态为准，下载使用成功事件中的 files。data.heartbeat: boolean可选
为 true 时表示保活，复用上一条 sequence 和计数，不代表新增进展。data.task_id: string
任务 ID。data.status: string
accepted：已受理；running：执行中；succeeded / failed / cancelled：成功、失败、取消终态。data.sequence: number
同一任务的更新序号，用于判断更新先后；心跳复用上一条序号。data.message: string
任务进度说明。data.progress: number
可为空，不保证提供精确百分比。data.result: string
任务完成后的摘要。data.files: array
产物列表；包含 file_id、name、bytes。session.delegation.listed: event
仅适用于 server：返回当前会话任务列表。字段类型要求说明data.tasks: array
当前会话的任务记录。任务对象结构同 session.delegation.updated.data，包含最近的 event_type、metrics 和 sequence；计数为完整快照。session.delegation.created: event
仅适用于 client：由应用接收委派并调用自己的后台执行；server 模式通过 session.delegation.updated 接收平台沙箱任务状态，none 不启用任务委派。
有一项任务需要应用执行。保存 delegation.id，按 objective 和 context 准备调用；任务异步执行时继续处理实时音频。字段类型要求说明action: string
固定为 session.delegation.created。data.type: string
同事件名。data.event_id: string
本次通知的事件标识。data.offset_ms: integer
自会话委派计时起点起的时间偏移，毫秒；不是任务截止时间。data.delegation: object
委派信息。data.delegation.id: string
回传进度、结果和取消时使用的标识。data.delegation.type: string
delegation。data.delegation.target: string
client。data.objective: string
任务目标。data.context: array
近期对话摘录，元素包含 role 和 content。最多 6 条，每条最多 600 个 Unicode 字符。data.context[].role / data.context[].content: string
对话角色与文本内容。data.owner_turn_id: string
触发委派的回复话轮关联标识；按不透明值保存，不据此推断用户身份。data.purpose: string
task 为后台任务；reasoning 表示当前回复会先等待结果。两者可复用同一执行和回传流程。data.timeout_ms: integer可选
当前回复等待结果的时长，单位为毫秒；等待结束后，后台任务继续执行。session.thinking.appended: event
确认服务端已接受这次更新。音频播放状态由播放器和播放回执记录。字段类型要求说明action: string
固定为 session.thinking.appended。data.type: string
同事件名。data.client_event_id: string
回显请求的 event_id；未提供时为空。data.delegation_id: string | null
关联委派 ID，或 null。session.commentary.appended: event
确认服务端已接受这次更新。音频播放状态由播放器和播放回执记录。字段类型要求说明action: string
固定为 session.commentary.appended。data.type: string
同事件名。data.client_event_id: string
回显请求的 event_id；未提供时为空。data.delegation_id: string | null
关联委派 ID，或 null。session.instructions.appended: event
确认服务端已接受这次更新。音频播放状态由播放器和播放回执记录。字段类型要求说明action: string
固定为 session.instructions.appended。data.type: string
同事件名。data.client_event_id: string
回显请求的 event_id；未提供时为空。data.delegation_id: string | null
关联委派 ID，或 null。session.delegation.cancelled: event
委派已标记取消。应用应停止实际执行，丢弃尚未回传的旧结果。字段类型要求说明action: string
固定为 session.delegation.cancelled。data.type: string
同事件名。data.event_id: string
取消通知标识。data.delegation_id: string
对应委派 ID。data.reason: string
取消原因。pong: event
公开保活响应使用 {action, data}，时间字段均位于 data 中。字段类型要求说明action: string
固定为 pong。data.client_timestamp: number
回显 ping 的 timestamp。data.server_recv_timestamp: integer
服务端接收时间，Unix 毫秒。error: event
请求或会话错误。按错误码处理对应请求，并根据连接状态继续会话或重新连接。字段类型要求说明action: string
固定为 error。data.type: string
error。data.error.code: string
协议错误码。含回复控制、历史消息和媒体控制等错误，处理方式见下方“错误码”表。data.error.message: string
错误说明。data.error.client_event_id: string可选
append 请求对应的 event_id；可用于定位失败请求。input.completed: event
告诉应用模型是否会回答这段用户发言。每条 input.transcript.done 都对应一条本事件，可据此结束界面的等待状态。字段类型要求说明action: string必填
固定为 input.completed。data.turn: string可选
这段用户发言的编号，与 input.transcript.done.data.turn 相同。没有有效转写文字时省略。data.outcome: string必填
模型是否回答这段发言。response 表示会回复，no_response 表示这段发言不单独触发回复。data.run_id: string可选
outcome 为 response 时返回本次回答的 run_id，与 response.created.data.run_id 相同。data.item_id: string可选
写入对话历史后的条目 ID。response.created: event
服务端开始处理一次回复时发送，早于音频和工具调用。应用可根据 run_id 创建助手消息。该回复最终会收到一条 response.ended 或 response.interrupted。字段类型要求说明action: string必填
固定为 response.created。data.run_id: string必填
本次回复的唯一 ID。用于识别这次回复的文字、音频和结束通知。data.turn_id: string必填
回复轮次 ID。data.kind: string必填
回复类型。speech 表示正常语音回复，backchannel 表示简短的附和回应。data.client_event_id: string可选
应用发送 response.create 时填写的 event_id。用于找到对应的原始请求。response.cancelled: event
使用 response.cancel 的 event_id 撤回一条尚未开始的回复后发送。通过 client_event_id 判断哪条请求已取消。字段类型要求说明action: string必填
固定为 response.cancelled。data.client_event_id: string可选
对应已撤回的 response.create.event_id。conversation.item.retrieved: event
返回所查询的历史消息或工具记录，内容保存在 data.item 中。字段类型要求说明action: string必填
固定为 conversation.item.retrieved。data.item: object必填
查询到的历史记录。id 为记录 ID，type 为记录类型，role 为说话方，content 为内容，status 为完成状态。被打断的助手回复，其 status 为 incomplete。conversation.item.deleted: event
确认历史记录已删除，并返回对应的 item_id。字段类型要求说明action: string必填
固定为 conversation.item.deleted。data.item_id: string必填
已删除的历史消息或工具记录的 ID。session.paused: event
会话进入待机时发送。无有效交互达到 idle_timeout_s 时进入待机。首次交互前设置 speech 或 speech_and_vision，也会直接进入待机。WebSocket 保持连接。speech 模式下可暂停上传视频，收到 session.resumed 后恢复。字段类型要求说明action: string必填
固定为 session.paused。data.reason: string必填
进入待机的原因。idle_timeout 表示达到空闲时长阈值，wait_for_speech 表示会话正在等待首次语音交互。data.idle_timeout_s: number必填
本次生效的待机触发阈值，单位为秒。data.wake_policy: object必填
本次待机使用的唤醒设置，type 为 speech 或 speech_and_vision。session.resumed: event
待机结束并恢复活跃状态，包含唤醒原因与本次待机时长。字段类型要求说明action: string必填
固定为 session.resumed。data.reason: string必填
唤醒原因：speech（语音）、client（应用操作）、reply（回复触发）、output（输出触发）或 disabled（关闭待机）。data.paused_ms: integer必填
本次待机持续时间，单位毫秒。
最终用量回执 session.closed
用量字段
字段|单位|含义|
audio_duration_ms|毫秒|语音时长。|
video_duration_ms|毫秒|视频时长。|
web_search_count|次|成功搜索次数，含空结果。|最终用量回执
{
"action": "session.closed",
"data": {
"session_id": "session_abc",
"usage": {
"audio_duration_ms": 33838,
"video_duration_ms": 0,
"web_search_count": 0
}
}
}
实时对话 /v1/realtime 和同传 /v1/realtime/interpret 正常结束时，服务端先发送 session.closed，再关闭 WebSocket。
搜索次数统计
挂断时取消未完成搜索，不等待结果；未在本连接收尾前送达的用量上报不补计。
断网或强退时可能无法收到 session.closed；未收到回执时，不应将用量记为 0。
正常结束与最终用量
客户端主动挂断时立即结束通话界面、停止采集并释放麦克风和摄像头。成功发送 session.close 后保留连接及消息监听，在后台最多等待 5 秒（5000 毫秒）。
服务端收到有效挂断请求即停止音视频计时。服务端按上述搜索收口规则生成最终用量，发送 session.closed 后关闭 WebSocket；停表后的等待和清理时间不计费。
收到 session.closed 即保存 data.usage；发送失败、连接提前断开或满 5 秒仍无回执时结束等待。上述情况均取消超时计时器并清理资源，主动关闭仍打开的 WebSocket。
session.closing 是可选关闭预告，可携带关闭原因及是否允许重连。收到后继续监听，不需要补发 session.close，也不重置主动挂断的 5 秒等待期限；最终用量读取 session.closed。
重复请求不重复停表或结算，重复回执只处理一次。
达到时长上限
连接达到 60 分钟时，服务端自动结束连接，无需发送 session.close。费用按本连接实际用量结算，资源清理时间不计费。需要继续对话时，请重新连接。
自定义工具调用
在 session.update.session.tools 定义工具，由应用执行。自定义工具在 client 和 none 模式下均可使用。
工具执行应与 WebSocket 收发及音频处理分开。同步工具会阻塞本轮回复；预计超过约 2 秒的操作使用异步工具，让用户在等待期间继续对话。
工具定义展开全部字段类型要求说明type: string必填
填写 function。name: string必填
英文字母或下划线开头，仅含英文字母、数字和下划线，最长 64 个字符；列表内不可重名。若名称不可用，配置确认返回错误。description: string必填
非空；说明用途和适用条件。parameters: object可选
参数的 JSON Schema；省略时使用无属性的 object。执行前由应用校验参数。execution_mode: string可选
执行方式，默认 sync。见「异步工具」。显示 3 个可选值"sync"
默认。模型这一轮回复等待结果。适合很快返回的操作，如打开页面、切换视图。"async_query"
异步只读查询，如查订单、查库存、查审批状态。"async_effect"
异步、有副作用的操作，如下单、退款、发送消息。read_only: boolean可选
是否只读。async_query 必须为 true，async_effect 必须为 false，否则整个 session.update 被拒绝。
sync 工具也可填写：true 表示只读查询，用户说了新的一句或中间有写操作后会重新查询，同一轮内参数相同的查询复用上次结果。
session.updated 确认配置成功 → 收到 response.function_call_arguments.done → 应用执行 → conversation.item.create 回传结果 → 收到 conversation.item.created → response.create 继续回复。
response.done 也可能包含同一调用，按 call_id 去重，每个调用执行一次。工具列表更新时整体替换，传入 tools: [] 清空。
保持工具列表稳定
同一应用的所有会话使用同一份工具定义，名称、顺序、描述和参数逐字不变。
用户、时间、订单号等动态信息不要写进工具描述，放在会话指令或工具结果中。
在启用音频前，通过 session.update 一次配置完成；会话中途尽量不更换工具列表。
工具结果回传与继续回答
执行工具后，使用相同的 call_id 提交结果。output 为文本或 JSON 字符串。工具结果回传与续答
// 1. 应用回传工具执行结果
{"action":"conversation.item.create","item":{"type":"function_call_output","call_id":"<收到的 call_id>","output":"{\"status\":\"已发货\"}"}}
// 2. 服务端确认写入
{"action":"conversation.item.created","data":{"type":"conversation.item.created","item":{"id":"<item_id>","type":"function_call_output","call_id":"<收到的 call_id>"}}}
// 3. 应用请求继续回答
{"action":"response.create","response":{"call_ids":["<已确认的 call_id>"]}}
response.done 汇总函数调用输出。同一个 call_id 执行一次；自定义工具在 client 和 none 模式下均可使用。
异步工具
同步工具会让模型这一轮回复一直等到结果回来，期间用户只能等待。执行可能超过约 2 秒的工具，请在工具定义中加 execution_mode：只读查询填 async_query，有副作用的操作填 async_effect。声明异步工具
{
"action": "session.update",
"session": {
"tools": [
{
"type": "function",
"name": "lookup_inventory",
"description": "查询当前库存",
"parameters": {"type": "object", "properties": {"sku": {"type": "string"}}, "required": ["sku"]},
"execution_mode": "async_query",
"read_only": true
}
]
}
}
模型调用异步工具时，服务端照常发送 response.function_call_arguments.done，并附带 execution_mode、task_id、revision、arguments_sha256。助手先简短告诉用户正在处理，这一轮随即结束，用户可以继续说话。
应用在 WebSocket 收发和音频循环之外执行调用。
得到结果后，用相同的 call_id 发送 conversation.item.create，收到 conversation.item.created 后发送 response.create（call_ids 填该调用），服务端开始一次新的回复，把结果告诉用户。
每个版本的 call_id 都不同，按 call_id 去重执行。模型或应用都可以修改、取消尚未完成的任务：展开全部字段类型说明session.tool_task.revise: event
修改一个尚未完成的异步任务的参数。服务端以新的 call_id 和 revision 重新下发调用。字段类型要求说明action: string
固定为 session.tool_task.revise。task_id: string必填
任务标识。expected_revision: integer必填
你看到的当前版本；与服务端不一致时返回 tool_task_conflict。arguments: object必填
完整的新参数，须符合该工具的 parameters。session.tool_task.cancel: event
取消一个尚未完成的异步任务。已经执行出去的有副作用操作不能靠取消撤回。字段类型要求说明action: string
固定为 session.tool_task.cancel。task_id: string必填
任务标识。expected_revision: integer必填
你看到的当前版本。session.tool_task.updated: event
修改或取消成功后的应答。字段类型要求说明action: string
固定为 session.tool_task.updated。data.task_id: string
任务标识。data.revision: integer
当前版本。data.state: string
任务状态。data.arguments_sha256: string
当前参数的 SHA-256。response.function_call.cancel_requested: event
服务端要求停止一次调用：任务被模型修改、取消，或等待超时。请停止执行并丢弃之后迟到的结果。该事件不代表你的执行器或设备已经停下。字段类型要求说明action: string
固定为 response.function_call.cancel_requested。data.call_id: string
要停止的调用。data.task_id: string
任务标识。data.revision: integer
该调用对应的版本。data.reason: string
原因：被取消、被新版本替代或超时。
expected_revision 与服务端不一致、或参数不符合 schema 时返回错误 tool_task_conflict；任务不存在返回 unknown_tool_task。
每个会话最多 128 个异步任务（含已结束的），每个任务最多 32 个版本，同时最多 4 个在执行；单次执行从下发到收到结果最长 120 秒。容量用尽时拒绝新任务，不会挤掉进行中的任务。
平台托管沙箱任务
设置 delegation.type="server"，等待 session_attached 并确认 data.delegation="server" 后继续。输入文件先通过 POST /v1/files 上传（purpose=user_data），再通过 session.files.attach 关联；收到 session.files.attached 后提出任务。
语音触发以首次 session.delegation.updated 确认任务建立并保存 task_id，不返回 session.delegation.submitted，也无需再发送 session.delegation.submit。按钮触发或接口调试使用程序提交事件；回执中的 delegation_id 与后续更新的 task_id 对应。
成功后读取 result 和 files，通过 GET /v1/files/<FILE_ID>/content 下载。发生 302 跳转时，对 Location 发起普通 GET，不携带平台 API Key。保存 file_id；短期下载地址过期后重新调用接口获取。
任务进度处理
按 task_id 保存最近的 sequence；收到较新序号时，以 metrics 覆盖已有计数快照，不将多次回包的数字相加。查询返回的快照按同一规则处理。
heartbeat=true 表示保活，复用上一条序号和计数，不作为新增进展。
计数字段缺失表示尚未取得统计，不等于 0；返回 0 才表示已统计且结果为零。
event_type 描述活动类型，不改变任务状态；缺失时按普通执行中处理，无需解析 message 判断活动类型。
完成、失败和取消事件保留最后一次计数。任务是否结束以 succeeded、failed 或 cancelled 为准；语音回复结束不代表任务完成。执行中：任务进度与计数快照
{
"action": "session.delegation.updated",
"data": {
"task_id": "<TASK_ID>",
"status": "running",
"sequence": 6,
"event_type": "data",
"metrics": {
"files_opened": 1,
"tables_created": 1,
"rows_written": 3
}
}
}
当前支持范围
项目|说明|
已验证场景|CSV 分析、会议文本整理、简单网络搜索|
输入文件|每个沙箱最多 8 个，单文件不超过 16 MiB|
输出文件|每次任务最多 8 个，单文件不超过 16 MiB；支持 .md、.csv、.json、.txt|
请求参数|沙箱请求 event_id 最多 128 字节；objective 最多 16,000 字节|
文件关联|任务运行期间不能添加文件；取消释放沙箱，后续文件任务需重新关联输入文件|
生命周期|任务绑定当前 WebSocket 会话；断线取消未完成任务，服务重启后不恢复|
查询与结果|仅查询当前会话任务；已生成并保存的文件可在会话结束后继续下载，不承诺永久保存|
后台 Client 委派
后台模型、Agent 和工具运行在你的环境中。创建会话时启用 client；省略则为 none，不影响前台自定义工具。
确认 session_attached.data.delegation=client → 接收 session.delegation.created → 异步执行 → 回传进度或结果 → 处理对应 appended 回执。任务期间继续收发音频。
事件|用途|
session.thinking.append|静默回传事实或进度，供后续回答使用。|
session.commentary.append|in_progress 回传可播报进度；completed / failed 回传最终结果，包括 reasoning 任务。|
session.instructions.append|追加后续对话的业务指令。|
以 delegation.id 关联任务，回传时填写 delegation_id。timeout_ms 指定当前回复等待结果的时长；等待结束后后台任务继续执行，执行超时由应用控制。
收到 session.delegation.cancelled 后，标记任务取消、停止执行器，并丢弃该任务后续的进度和结果。已发生业务操作的撤销由应用处理。
回传重试复用原任务结果、event_id 和载荷。服务端在当前会话最近 256 个成功 event_id 范围内去重；窗口外或服务重启后的重试由应用核对处理状态。单次内容最多 2000 个 Unicode 字符，长结果先摘要。
JavaScript SDK 与执行器
使用 @mossai/mosslive 在现有实时连接上接入 Pi，或接入自定义执行框架。两者使用同一套执行器契约。
安装 SDK：npm install @mossai/mosslive@0.1.0。
接入 Pi
先创建启用 delegation: { type: "client" } 的会话，再在同一条连接上附加执行器。以下示例中的 ws 和 sessionId 来自已有连接。接入 Pi
import { attachDelegation } from '@mossai/mosslive';
import { createPiRunner } from '@mossai/mosslive/pi';
// ws 和 sessionId 来自已有语音连接；创建该会话时需设置
// delegation: { type: 'client' }。
const run = createPiRunner({
provider: 'custom',
model: 'YOUR-BACKEND-MODEL',
baseUrl: 'https://YOUR-PROVIDER/v1',
api: 'openai-completions',
keyEnv: 'CUSTOMER_BACKEND_KEY',
workspaceRoot: './workspace',
stateDir: './private-pi-state',
tools: ['read', 'grep', 'find', 'ls'],
});
const bridge = attachDelegation({ socket: ws, sessionId, run });
// 应用结束时 await bridge.close()，随后关闭应用拥有的 ws。
使用 connectLive 创建连接时，url 填 wss://api.mosi.cn/v1/realtime，不带查询参数；模型通过 model: "moss-live-1.1" 单独传入。
统一执行器契约执行器契约
type TaskRunner = (
task: {
sessionId: string;
delegationId: string;
objective: string;
purpose: 'task' | 'reasoning';
context: readonly { role: string; content: string }[];
},
context: {
signal: AbortSignal;
reportProgress: (text: string, options?: { spoken?: boolean }) => boolean;
limits?: { maxProgressBytes: number; maxResultChars: number };
}
) => Promise<string>;
执行器接收任务并返回最终文本。通过 reportProgress 上报新进展；收到 signal 的取消信号后停止实际工作并释放资源，再结束 Promise。
进度默认每条最多 600 UTF-8 字节，可通过 maxProgressBytes 调整。最终结果最多 2000 个 Unicode 字符，超长结果可通过 summarizeResult 摘要。append 协议的单次内容上限为 2000 个 Unicode 字符。
reportProgress(text) 回传任务进展；使用 { spoken: true } 时提交可供模型表达的进展。SDK 回传执行器返回的最终文本；执行失败时抛出错误。
接入其他执行框架
运行 npx @mossai/mosslive@0.1.0 init-adapter --directory my-adapter 生成项目，在项目目录内安装依赖并执行测试。
生成项目包含执行器模板、AGENTS.md 和契约测试。按指南实现 TaskRunner，再传入 attachDelegation({ socket, sessionId, run })。
自行管理事件分发时，可使用 createDelegationBridge。应用退出时关闭 Bridge，并关闭由应用持有的连接。
当前协议值与说明
项目|要求|
音频|默认上行 16 kHz、下行 48 kHz，单声道 PCM S16LE，无 WAV 头，可用 media.configure 更换。持续按实时速度上传，说话结束后继续传静音；播放时保持采集以支持打断。|
媒体封装|纯语音可直接传 PCM。启用 tagged-v1 后，音频使用 0x00 + PCM（或 Opus 包表），摄像头、屏幕分别使用 0x05、0x06 视频包；关闭视频后音频仍带前缀。下行二进制不带前缀。|
视频|摄像头和屏幕均按 media.configured.data.video.stream 编码。VP8/VP9 发送编码帧。H.264 使用 Annex B，关键帧含 SPS/PPS，禁用 B 帧。无需 Base64 或 MP4/WebM 封装。|
文本更新|text 为完整快照，覆盖显示；用户 turn 和模型 turn_id 分别关联对应记录。播放回执按播放器的实际播放进度发送。|
人设与指令|persona.prompt 最多 8000 个 Unicode 字符；会话指令累计最多 16000 个。|
工具|最多 128 个；名称最长 64 个字符。|
上下文回传|每次 append 最多 2000 个 Unicode 字符。委派 context 最多近期 6 条、每条 600 个字符。instructions 最多 16000 个 Unicode 字符。|
委派记录|每会话最多 32 条，已结束任务可被回收；旧 ID 回传可能返回 unknown_delegation_id。|
视频包格式
每条二进制消息由 10 字节头部和编码数据组成：
字段|长度|说明|
类型|1 字节|0x05 摄像头；0x06 屏幕。|
采集时间|8 字节|无符号整数，小端。采集画面时的 16 kHz 麦克风采样计数；1 秒为 16000，不是毫秒。|
标志|1 字节|bit 0：关键帧；bit 1：后面还有分片；bit 2：接续上一分片。其余位为 0。|
视频数据|剩余字节|一个编码帧，或该帧的一段数据。|
整帧发送时，关键帧标志为 1，其余帧为 0。分片时，同一帧使用相同采集时间，按顺序发送；中间可穿插音频。
错误码
建连阶段的认证、权限、限流和通用 HTTP 错误，请参见 错误码。以下仅列出 MOSS-Live-1.1 接口专属的协议错误。
错误码|处理方式|
memory_scope_requires_user|提供稳定 user，或创建 session 范围的会话。|
memory_scope_immutable / invalid_memory_scope|使用合法记忆范围；恢复会话时保持原设置。|
session_option_mismatch / invalid_session_option|检查创建选项；重连时沿用原设置。|
invalid_content / content_too_long|需提供非空内容，且单次内容不得超过 2000 个 Unicode 字符；超出时返回 content_too_long。|
invalid_delegation_id / unknown_delegation_id|检查委派 ID 和所属会话；会话级上下文使用 null。|
invalid_status|commentary.status 使用 completed、in_progress 或 failed。|
instructions_full|会话指令累计已达上限，继续调用将返回此错误。请整理指令后重新配置，或按业务需要新建会话。|
unknown_call_id|核对 call_id 对应的调用状态，复用已完成调用的结果。|
invalid_public_request|事件名、字段、类型及 action/type 不一致时返回此错误，请检查后重试。此外，通过 session.update 一次性提交超过 16000 个 Unicode 字符的指令时，也会返回此错误，且本次配置不生效。沙箱请求还需检查对应事件的必需字段、字段位置和参数类型，例如 file_ids、objective、delegation_id。|
invalid_event_id|event_id 须为字符串：常规请求最多 256 字节，平台沙箱请求最多 128 字节。超过上限时修正参数后重试。|
event_id_conflict|同一 event_id 对应不同请求；检查 ID 和载荷。|
delegation_terminal|委派已结束，停止发送新的进度和结果。|
delegation_cancel_failed|检查任务 ID 和状态，并确认执行器是否实际停止。沙箱模式下，取消请求失败不代表任务已停止。查询任务状态，以 session.delegation.updated 返回 status=cancelled 确认取消；客户后台模式仍需检查执行器是否实际停止。|
presentation_capacity|待播报结果过多，保留已完成的任务结果，稍后重试回传。|
delegation_unavailable|当前会话无法使用任务委派能力。检查是否已设置 delegation.type=server，以及当前环境是否开放平台沙箱能力。|
files_unavailable|当前会话无法使用沙箱文件关联能力。检查是否已启用平台沙箱；文件已上传不代表已关联到会话。|
files_attach_failed|文件关联失败。检查文件是否属于当前租户、文件数量和大小是否符合限制，以及当前是否有正在执行的任务；修正后重新关联。|
delegation_submit_failed|任务提交失败。结合错误信息检查请求；如果不能确定任务是否已创建，先查询当前会话任务，避免直接重复提交。|
unknown_response|目标回复不存在、已结束或已取消；核对 run_id 或 event_id。|
response_queue_full|等待回复的请求已达 8 条；稍后重试或取消旧请求。|
invalid_response_request|回复参数不合法；检查互斥形态及文本长度。|
invalid_item|历史消息格式、角色、长度或图片参数不合法。|
unknown_item|目标历史条目不存在；核对 item_id。|
item_limit|手动创建的历史条目已达 2,000 条上限。|
unsupported_control|当前部署不支持所请求的媒体输出控制；整条请求不生效。|
沙箱任务失败处理
请求错误与任务失败需分别处理。收到 error 事件时，按错误码处理对应请求，不应直接将后台任务标记为失败。收到 session.delegation.updated 且 data.status=failed 时，才将对应任务标记为执行失败。failed 是任务状态，不是新增错误码。
使用 data.task_id 关联任务；程序提交回执中的 data.delegation_id 与该任务 ID 对应。排查时记录 session_id、任务 ID、请求 event_id（如有）、错误码及服务端实际返回的错误信息。
如果失败事件没有提供原因，展示“任务执行失败”，保留相关标识供排查，不自行推断失败原因。提交或取消结果不明确时，先查询当前会话任务状态，再决定后续操作。
断开处理
会话参数错误先返回 error，再以 WebSocket 1008 / Invalid session option 关闭。配置错误检查 session.updated.data.error。根据错误码修正参数或重试对应请求。
同声传译
把一路实时语音翻译成另一种语言，流式返回原文文字、译文文字和译文语音；只翻译，不对内容作答。与实时对话是同一服务，连接方式和鉴权相同，路径为 /v1/realtime/interpret。示例：wss://api.mosi.cn/v1/realtime/interpret?model=moss-live-1.1&source=en&target=zh。
同传时间戳以 16 kHz 上行音频时钟计时，单位为毫秒。将返回的时间偏移加到首帧采集时间，即可对齐字幕与译文音频。展开全部字段类型要求说明model: query string必填
模型 ID，与实时对话相同。target: query string必填
译文语言代码：zh 中文、en 英语、ja 日语、ko 韩语、de 德语、fr 法语、es 西班牙语、ru 俄语、it 意大利语、pt 葡萄牙语、tr 土耳其语、el 希腊语、id 印尼语、ms 马来语。source: query string可选
原文语言代码，取值同 target；省略时自动判断，bidirectional=1 时必填。bidirectional: query string可选
双向互译开关。显示 2 个可选值"1"
说 source 语言时译成 target，说 target 语言时译成 source。"0"
默认，只把原文译成 target。voice: query string可选
译文语音的音色 ID，即查询音色列表返回的 data[].id；省略时使用默认音色。
连接后第一条消息发送 attach_session，再发送 media.mode（tagged-v1），需要时发送 media.configure。之后按实时速度持续推送音频（0x00 + 16 kHz PCM16，或 0x00 + Opus 包表），没人说话时也继续推静音；需要收完最后一句译文时先等待 response.audio.done，结束通话时发送 session.close 并等待最终回执；一条连接只接一个说话人，多人请每人一条连接。
同传结束与用量
/v1/realtime/interpret 按连接时长统计用量，限免期间费用为 ¥0。主动挂断后最多等待 5 秒；客户端或服务端正常结束时，先返回 session.closed，再关闭连接。
回执字段与实时对话一致，video_duration_ms 固定为 0，audio_duration_ms 为本连接计费时长。超时、异常清理及关闭预告处理见统一收尾流程，字段和 JSON 见最终用量回执。
客户端事件
只接受以下事件，其他事件返回 error（invalid_request），连接保持。展开全部字段类型说明session.close: event
请求结束当前同传连接；成功发送后保持连接，最多等待 5 秒获取 session.closed。
查看同传收尾约定attach_session: event
创建会话，连接后的第一条消息；其他字段会被忽略。每条连接都是新会话，不支持恢复。字段类型要求说明action: string
固定为 attach_session。media.mode: event
声明上行二进制消息带一个类型字节，音频为 0x00。字段类型要求说明action: string
固定为 media.mode。binary_protocol: string必填
固定为 tagged-v1。media.configure: event
选择音频格式和播放回执方式，取值同上文 media.configure；不使用 video。字段类型要求说明action: string
固定为 media.configure。profile: string可选
standard 或 low。output_audio: object可选
下行格式：format、sample_rate、bitrate。input_audio: object可选
上行格式声明：format、sample_rate、bitrate。playback: string可选
client（默认）或 server。playback.chunk.completed: event
一块译文语音实际播完后发送。playback 为 client（默认）时必须发送，否则下一句会一直等待；为 server 时不需要。字段类型要求说明action: string
固定为 playback.chunk.completed。run_id: string必填
对应译文回复的 ID，按收到的值回传。chunk_id: string必填
对应音频块的 ID，按收到的值回传。playback.completed: event
一句译文的 response.audio.done 已到、各块都已播完后发送。字段类型要求说明action: string
固定为 playback.completed。run_id: string必填
对应译文回复的 ID，按收到的值回传。playback.stopped: event
客户端主动停止播放某句时发送。字段类型要求说明action: string
固定为 playback.stopped。run_id: string必填
对应译文回复的 ID，按收到的值回传。played_audio_ms: integer必填
这句已实际播放的毫秒数。reason: string可选
停止原因，由应用填写。mic_state: event
开启或关闭麦克风输入。字段类型要求说明action: string
固定为 mic_state。enabled: boolean必填
true 开启；false 关闭。ping: event
可选的连接保活事件。字段类型要求说明action: string
固定为 ping。
服务端事件展开全部字段类型说明session.closed: event
本次同传连接的最终用量回执；结构与实时对话一致，video_duration_ms 固定为 0。
查看同传收尾约定session_attached: event
会话建立。字段类型要求说明action: string
固定为 session_attached。data.session_id: string
会话 ID，反馈问题时提供。media.configured: event
media.configure 的应答，字段同上文 media.configured（不含 video）。字段类型要求说明action: string
固定为 media.configured。input.speech.started: event
原文语音开始。字段类型要求说明action: string
固定为 input.speech.started。input.speech.stopped: event
原文语音停顿。字段类型要求说明action: string
固定为 input.speech.stopped。input.transcript.updated: event
一段原文的实时快照，每次都是这一段的完整文字，覆盖显示。字段类型要求说明action: string
固定为 input.transcript.updated。data.text: string
当前完整文字。data.stable_text: string
已确认、后续不再修改的原文文本前缀。data.turn: string
原文段编号，从 "1" 开始递增，在本连接内唯一。data.audio_start_ms: integer返回
原文语音段在上行音频时钟上的起始毫秒。input.transcript.done: event
一段原文的最终文字。字段类型要求说明action: string
固定为 input.transcript.done。data.text: string
最终文字。data.turn: string
原文段编号。data.audio_start_ms: integer返回
原文语音段的起始毫秒。data.audio_end_ms: integer返回
原文语音段的结束毫秒。response.audio.started: event
一句译文语音开始。一段原文可能译成几句；译文语音可能在原文 input.transcript.done 之前开始。字段类型要求说明action: string
固定为 response.audio.started。data.run_id: string
这句译文的标识；这句的文字、语音和结束事件都带同一个 run_id。data.source_start_ms: integer返回
本句译文对应原文语音区间的起始毫秒。data.source_end_ms: integer返回
本句译文对应原文语音区间的结束毫秒。response.audio.context: event
紧随的那条二进制消息是这句的一块语音。字段类型要求说明action: string
固定为 response.audio.context。data.run_id: string
所属译文。data.chunk_id: string
块编号，每句从 "1" 开始。data.duration_ms: number
本音频块时长，单位毫秒；所有输出编码格式均返回。data.pts_ms: integer返回
本音频块在上行音频时钟上的播放时间点。首块为 source_start_ms，后续逐块增加 duration_ms。output.transcript.updated: event
这句译文文字的逐步快照。字段类型要求说明action: string
固定为 output.transcript.updated。data.text: string
当前完整译文。data.run_id: string
所属译文。data.source_turn: string
对应原文段的 turn。data.source_start_ms: integer返回
当前译文对应原文语音区间的起始毫秒。data.source_end_ms: integer返回
当前译文对应原文语音区间的结束毫秒。output.transcript.done: event
这句译文的最终文字。字段类型要求说明action: string
固定为 output.transcript.done。data.text: string
最终译文。data.run_id: string
所属译文。data.source_turn: string
对应原文段的 turn。data.source_start_ms: integer返回
最终译文对应原文语音区间的起始毫秒。data.source_end_ms: integer返回
最终译文对应原文语音区间的结束毫秒。response.audio.done: event
这句的语音已全部发出。字段类型要求说明action: string
固定为 response.audio.done。data.run_id: string
所属译文。response.audio.stop: event
这句语音中途停止，丢弃尚未播放的部分。字段类型要求说明action: string
固定为 response.audio.stop。data.run_id: string
所属译文。response.ended: event
这句结束。字段类型要求说明action: string
固定为 response.ended。data.run_id: string
所属译文。data.status: string
completed 为正常结束；其他状态表示这句作废，丢弃这句已收到的内容。session.closing: event
服务端可选关闭预告。收到后继续监听 session.closed，无需补发 session.close，也不重置主动挂断的 5 秒等待期限。字段类型要求说明action: string
固定为 session.closing。data.code: integer
WebSocket 关闭码。data.reason: string
关闭原因。data.reconnect: boolean
是否可以重新连接。error: event
请求有误或服务端出错。字段类型要求说明action: string
固定为 error。data.type: string
固定为 error。data.error.code: string
invalid_request：事件或字段不受支持；server_error：服务端内部错误。data.error.message: string
错误说明。
错误
查询参数不合法：握手返回 HTTP 400，不建立连接。
第一条消息不是 attach_session：返回 error（invalid_request），随后以关闭码 1008 关闭。
并发已满或服务维护中：以关闭码 1013 关闭（说明为 Session limit 或 Server draining），稍后重连，重试间隔逐次加长。
下一步模型
查看 MOSS-Live-1.1 模型详情
查看模型 ID、模态支持与实时交互能力。模型概览
查看模型列表
对比模型能力，选择适合当前场景的模型。
请求示例
以下示例演示协商和发送，使用 VP8。采集端按服务端返回的参数初始化编码器，再将编码帧交给 send_video 或 sendVideo。PythonTypeScript请求示例请求示例
import asyncio, json, os, struct
import websockets
URL = "wss://api.mosi.cn/v1/realtime?model=moss-live-1.1"
HEADERS = {
"Authorization": "Bearer " + os.environ["MOSS_API_KEY"],
}
# 填写采集端编码器实际支持的编码。
VIDEO_CODECS = ["vp8"]
async def send_video(ws, source, capture_samples, encoded_frame, key_frame):
tag = 0x05 if source == "camera" else 0x06
header = struct.pack("<BQB", tag, capture_samples, 1 if key_frame else 0)
await ws.send(header + encoded_frame)
async def main():
video_config = None
media_initialized = False
async with websockets.connect(URL, additional_headers=HEADERS) as ws:
await ws.send(json.dumps({"action": "attach_session"}))
async for packet in ws:
if isinstance(packet, bytes):
# 配对 response.audio.context，按 48 kHz PCM S16LE 播放并回执。
continue
msg = json.loads(packet)
data = msg.get("data") or {}
action = msg.get("action")
if action == "session_attached":
# 先切换音色，收到 voice_changed 后再配置人设与业务规则。
await ws.send(json.dumps({"action": "change_voice",
"voice_name": "6c3152b1-1d4f-4e49-ade3-09f447712fec"}))
elif action == "voice_changed":
await ws.send(json.dumps({"action": "session.update", "session": {
"persona": {"name": "小安", "prompt": "你是友好的助手小安。"},
"instructions": "请用一句简短的中文回答。",
"reply_language": "zh",
"scenario": {"preset": "cautious", "description": "巡检现场，有背景噪声。"},
"idle_timeout_s": 10,
"wake_policy": {"type": "speech_and_vision"}}}))
elif action == "session.updated":
if data.get("error"):
raise RuntimeError(str(msg))
if media_initialized:
continue
media_initialized = True
await ws.send(json.dumps({"action": "media.mode",
"binary_protocol": "tagged-v1"}))
await ws.send(json.dumps({"action": "mic_state", "enabled": True}))
await ws.send(json.dumps({"action": "media.configure",
"video": {"stream": {"codecs": VIDEO_CODECS}}}))
elif action == "media.configured":
video_config = data.get("video", {}).get("stream")
if data.get("error") or not video_config or not video_config.get("codec"):
video_config = None
print("视频不可用，继续语音")
continue
print("按这些参数初始化视频编码器：", video_config)
await ws.send(json.dumps({"action": "video.state",
"source": "camera", "enabled": True}))
# 采集任务持续上传音频：await ws.send(b"\x00" + pcm_bytes)
# 视频编码器按 video_config 配置，首帧为关键帧。
# capture_samples 在采集画面时读取；1 秒为 16000。
# await send_video(ws, "camera", capture_samples, encoded_frame, key_frame)
elif action == "response.created":
print("开始回复", data["run_id"], data.get("client_event_id"))
elif action == "input.completed":
print("是否回答本次发言", data["outcome"])
elif action in ("session.paused", "session.resumed"):
print("待机状态变化", action, data)
elif action == "session.closed":
print("最终用量", data["usage"])
break
elif action == "error":
raise RuntimeError(str(msg))
else:
print(action, data)
# 应用停止采集后发送 {"action":"session.close"}，继续接收 session.closed 再结束连接。
# 接入实时采集与视频编码后调用 send_video；播放和回执按原流程处理。
asyncio.run(main())
import WebSocket from 'ws';
const ws = new WebSocket('wss://api.mosi.cn/v1/realtime?model=moss-live-1.1', {
headers: { Authorization: `Bearer ${process.env.MOSS_API_KEY}` }
});
const send = (value: object) => ws.send(JSON.stringify(value));
// 填写采集端编码器实际支持的编码。
const videoCodecs = ['vp8'];
let mediaInitialized = false;
let videoConfig: { codec: string; fps: number; bitrate_kbps: number;
keyframe_interval_ms: number; max_long_side: number } | undefined;
ws.on('open', () => send({ action: 'attach_session' }));
ws.on('message', (packet, isBinary) => {
if (isBinary) {
// 按 response.audio.context 配对，播放 48 kHz PCM 并发送回执。
return;
}
const msg = JSON.parse(packet.toString());
const data = msg.data || {};
if (msg.action === 'session_attached') {
// 先切换音色，收到 voice_changed 后再配置人设与业务规则。
send({ action: 'change_voice', voice_name: '6c3152b1-1d4f-4e49-ade3-09f447712fec' });
} else if (msg.action === 'voice_changed') {
send({ action: 'session.update', session: {
persona: { name: '小安', prompt: '你是友好的助手小安。' },
instructions: '请用一句简短的中文回答。',
reply_language: 'zh',
scenario: { preset: 'cautious', description: '巡检现场，有背景噪声。' },
idle_timeout_s: 10,
wake_policy: { type: 'speech_and_vision' } } });
} else if (msg.action === 'session.updated') {
if (data.error) { console.error(msg); ws.close(); return; }
if (mediaInitialized) return;
mediaInitialized = true;
send({ action: 'media.mode', binary_protocol: 'tagged-v1' });
send({ action: 'mic_state', enabled: true });
send({ action: 'media.configure', video: { stream: { codecs: videoCodecs } } });
} else if (msg.action === 'media.configured') {
videoConfig = data.error ? undefined : data.video?.stream;
if (!videoConfig?.codec) { console.warn('视频不可用，继续语音'); return; }
console.log('按这些参数初始化视频编码器：', videoConfig);
send({ action: 'video.state', source: 'camera', enabled: true });
} else if (msg.action === 'response.created') {
console.log('开始回复', data.run_id, data.client_event_id);
} else if (msg.action === 'input.completed') {
console.log('是否回答本次发言', data.outcome);
} else if (['session.paused', 'session.resumed'].includes(msg.action)) {
console.log('待机状态变化', msg.action, data);
} else if (msg.action === 'session.closed') {
console.log('最终用量', data.usage);
ws.close();
} else if (msg.action === 'error') { console.error(msg); ws.close(); }
});
// 会话就绪后持续发送音频；说话结束后继续发送全 0 PCM。
function sendAudio(pcmBytes: Buffer) {
ws.send(Buffer.concat([Buffer.from([0x00]), pcmBytes]));
}
// 摄像头和屏幕均按 videoConfig 初始化编码器。首帧为关键帧。
// captureSamples 在采集画面时读取，1 秒为 16000。
function sendVideo(source: 'camera' | 'screen', encodedFrame: Buffer,
captureSamples: bigint, keyFrame: boolean) {
if (!videoConfig?.codec) return;
const header = Buffer.alloc(10);
header[0] = source === 'camera' ? 0x05 : 0x06;
header.writeBigUInt64LE(captureSamples, 1);
header[9] = keyFrame ? 1 : 0;
ws.send(Buffer.concat([header, encodedFrame]));
}
// 使用屏幕时先发送 video.state（source: 'screen', enabled: true）。
// 另接采集、编码、播放和回执。用户挂断时先停止采集，然后调用 endSession。
function endSession() {
send({ action: 'session.close' });
// 收到 session.closed 后清除定时器。超时仍未收到回执时，关闭连接并释放资源。
const timeout = setTimeout(() => ws.close(), 5000);
ws.once('close', () => clearTimeout(timeout));
}
响应示例
连接最终用量回执见 session.closed 示例。
音频播放与回执
下方分别展示各事件的字段；接收和播放按上述流程处理。完整语音示例见场景指南「客户后台服务配置」。播放回执流程
response.audio.context + 二进制 PCM → 配对并排队
片段实际播完 → playback.chunk.completed
收到 response.audio.done，且该回复音频全部实际播完 → playback.completed
response.audio.stop → 停止对应回复并清空待播音频 → playback.stopped
字幕与回复终态按各自事件更新，播放回执由实际播放进度触发。WebSocket 事件流
// 以下为一次语音回答中的事件片段，省略了部分字幕更新和音频块。
{"action":"session_attached","data":{"session_id":"<session_id>","memory_scope":"session","delegation":"none"}}
{"action":"session.updated","data":{"error":"","reply_language":"zh","tools":[]}}
// 收到 input.completed 后，根据 outcome 判断本句是否触发回答。
{"action":"input.transcript.done","data":{"text":"画面里有什么？","turn":"1"}}
{"action":"input.completed","data":{"turn":"1","outcome":"response","run_id":"<run_id>","item_id":"<user_item_id>"}}
// 通过 run_id 关联本次回答的字幕、音频和结束事件。
{"action":"response.created","data":{"run_id":"<run_id>","turn_id":"<turn_id>","kind":"speech"}}
{"action":"response.audio.started","data":{"run_id":"<run_id>","turn_id":"<turn_id>","kind":"speech"}}
{"action":"output.transcript.done","data":{"text":"画面中有一张桌子。","run_id":"<run_id>","turn_id":"<turn_id>"}}
{"action":"response.audio.context","data":{"chunk_id":"<chunk_id>","run_id":"<run_id>","turn_id":"<turn_id>"}}
// 下一条为 48 kHz 单声道 PCM S16LE 二进制音频，播放后按实际进度发送 playback.* 回执。
{"action":"response.audio.done","data":{"run_id":"<run_id>","turn_id":"<turn_id>"}}
{"action":"response.ended","data":{"status":"completed","run_id":"<run_id>","turn_id":"<turn_id>","item_id":"<assistant_item_id>"}}