工具列表 - MOSS API
MOSS-VL 系列模型于 12 月 21 日 15:00 恢复计费。MOSS-TTS-2.0-Pro-Preview 在 Artificial Analysis 榜单🏆 并列 #1查看 API 文档 →MOSS-MOVA-1.1 于 12 月 22 日 15:00 上线，支持文生与首尾帧音视频同步生成，限时免费。MOSS-Live 1.1 已上线，支持主动视觉、待机唤醒与应用侧主动播报。查看计费标准 →×
搜索文档、endpoint、字段…⌘K体验中心价格控制台语言
模型开发者指南接口参考MCP Server模型
开始使用快速开始
基础概念
工具联网搜索
场景指南LLM语言模型文本生成与对话
TTS语音生成单人语音生成
多人语音生成
音色管理音色设计
音色注册
ASR语音识别音频转写
多说话人转写
VL多模态理解图片与视频理解
实时视频理解
实时交互实时音视频对话
Image图像生成文生图
接口参考API 概览
对话与响应创建对话补全POST
创建响应POST
创建消息POST
估算输入 TokenPOST
模型查询模型列表GET
文件上传文件POST
查询文件列表GET
查询文件详情GET
删除文件DELETE
TTS语音生成单人语音生成POST
多人语音生成POST
ASR语音识别音频转写POST
音色管理查询音色列表GET
音色注册POST
音色设计POST
VL多模态理解创建响应（VL）POST
实时视频理解WSS
实时交互实时音视频对话WebSocketWSS
实时语音对话WebRTCPOST
查询会话用量GET
任务查询任务GET
Image图像生成文生图POST
布局生图POST
MCP ServerMCP Server
工具列表
授权与计费
资源错误码
请求限制
回调安全规则
复制本页 Markdown
MCP Server›工具列表工具列表
MCP Server 提供的工具，按能力分组。在提示词里点名某个工具，可以更精确地控制某一步，例如「用 list_voices 找三个英文女声」。
客户端连接时会从服务端获取每个工具的参数，AI 会根据你的描述填写，你不需要记参数。计费规则见授权与计费。
文件
上传由 AI 自己完成，你只要告诉它文件在哪。
工具 | 作用 | 计费 | 
get_upload_url | 拿临时上传地址，15 分钟内有效。 | 免费 | 
complete_upload | 传完后确认，拿到能交给转写、音色注册、理解的 file_id。 | 免费 | 
图像生成
工具 | 作用 | 计费 | 
generate_image | 根据文字描述生成一张图片，返回图片链接和实际宽高。可以选择模型（moss-image-base-1.0 或 moss-image-sft-1.0）和尺寸（默认 1024×1024，每边 256–2048 像素且为 16 的倍数，总像素不超过 2,097,152），也可以加负面提示词、开启提示词增强，或者开启可见水印（默认不带，可以用自己的水印图片）。AIGC 元数据始终保留。 | 计费 | 
语音生成
工具 | 作用 | 计费 | 
generate_speech | 用指定音色朗读文本，返回 wav 音频链接。音色 ID 用 list_voices 查找。可以选择模型（moss-tts-1.5-flash 或 moss-tts-1.0-pro）和语速（0.25–4，默认 1）；使用 moss-tts-1.5-flash 时还可以指定语言。 | 计费 | 
generate_speech_async | 参数同 generate_speech，提交后立即返回任务号，用 get_task 取结果。适合较长的文本。 | 计费 | 
generate_dialogue | 按脚本生成一段多人对话音频，每个说话人使用各自的音色，返回 wav 音频链接。模型固定为 moss-ttsd-1.0，适合播客和有声剧。 | 计费 | 
generate_dialogue_async | 参数同 generate_dialogue，提交后立即返回任务号，用 get_task 取结果。适合较长的对话。 | 计费 | 
语音转写
工具 | 作用 | 计费 | 
transcribe_audio | 把录音转成文字。支持 WAV、MP3、M4A、FLAC，32 MiB 以内；不选模型只返回全文，选 moss-transcribe-diarize-pro 多返回说话人和时间戳。 | 计费 | 
transcribe_audio_async | 参数同 transcribe_audio，返回任务号，用 get_task 取结果，长录音优先用它。 | 计费 | 
音色
工具 | 作用 | 计费 | 
list_voices | 查找音色：公共音色，或者你自己的音色（包括你已公开的）。可以按名称和标签搜索，返回音色名、voice_id、语言、性别、年龄段和试听链接；结果较多时分页返回。 | 免费 | 
design_voice | 使用 moss-voice-design-2.0 根据自然语言 instruction 和试听文本 text 设计音色，返回 wav 试听。save_voice=true 时保存本次生成的音色并返回 voice_id，可用于后续朗读和多人对话；不传或 false 仅试听。先试听再要求保存会重新生成并再次计费，声音也可能不同。无需传 model。 | 计费 | 
design_voice_async | 使用 moss-voice-design-2.0 根据 instruction 和 text 提交异步试听任务，立即返回 task_id，再用 get_task(task_id) 取试听结果。只生成试听，不支持 save_voice，不能保存音色。无需传 model。 | 计费 | 
clone_voice | 用一段 30 秒以内的录音注册音色，格式和大小同转写；要填录音里说的原文（可先用 transcribe_audio 转出来）；你确认有权使用这个声音才执行；注册的音色只有你能用，返回的 voice_id 可直接用于 generate_speech。 | 免费 | 
音色设计调用约定
两个工具均使用 MOSS-Voice-Design-2.0，模型由工具内部选择。instruction 继续传自然语言，text 是试听文本，最多 300 个 Unicode 字符。MCP 使用 text；HTTP API 使用 input，不要混用字段名。
仅 design_voice 接受可选的 save_voice，默认 false。需要保留音色时，在本次同步调用中设置 true，保存的即是本次试听对应的音色。design_voice_async 仅试听，结果通过 get_task 查询。
两种工具均沿用必填的 idempotency_key。同一次付费操作重试时，保持相同的 key、工具和参数；不要通过改 key 或在同步/异步工具间切换来重试。
图片和视频理解
模型都是 moss-vl-1.0；回答超长会被截断并说明。达到输出上限时仍按实际用量计费。
工具 | 作用 | 计费 | 
understand_image | 针对一张图片回答问题，图片 30 MiB 以内。 | 按输入和输出 Token 数 | 
understand_video | 针对一段视频回答问题，视频 200 MiB 以内。 | 按输入和输出 Token 数 | 
异步任务
_async 工具提交后立即返回任务号，再用 get_task 查询结果。
工具 | 作用 | 计费 | 
get_task | 查询异步任务的状态：处理中、成功、失败或已取消。成功时返回结果链接，转写任务直接返回文字；未结束时可能返回建议的查询间隔。失败或取消时不返回具体原因。 | 免费 | 
账户
账户工具不扣积分。
工具 | 作用 | 计费 | 
get_usage | 查看可用积分（已扣除冻结）、冻结积分、今日和本月已用（按北京时间），以及近 7 天日均消耗和按此估算的可用天数。 | 免费 | 
create_mcp_key | 为你的账户准备 MCP 使用的默认 API Key（名为 moss-mcp）：已有可用的就复用，没有才创建，不返回 Key 内容。 | 免费 | 
页内目录文件图像生成语音生成语音转写音色音色设计调用约定图片和视频理解异步任务账户复制本页 Markdown