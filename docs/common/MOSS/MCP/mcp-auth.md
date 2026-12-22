授权与计费 - MOSS API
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
MCP Server›授权与计费授权与计费
MCP Server 通过 MOSS 账号登录授权，调用从同一账户的积分扣除，与直接调用 API 同价。你不需要自己创建或粘贴 API Key。
登录授权
添加 MCP Server
在客户端里添加 MCP 地址，见连接客户端。
在浏览器中登录
客户端第一次调用需要登录的工具时，会打开浏览器进入 MOSS 登录页。
确认授权
授权页会显示申请授权的客户端、授权返回域名、当前账号和积分余额。确认无误后点击「允许」。
回到客户端
页面显示「已连接」后回到客户端继续对话，AI 就可以调用工具了。
计费规则
规则 | 说明 | 
扣费账户 | 与直接调用 API 使用同一账户和同一积分余额。 | 
单价 | 与直接调用 API 相同，见价格。 | 
计费工具 | generate_image、generate_speech、generate_dialogue、design_voice 及其 _async 版本，以及 transcribe_audio、transcribe_audio_async（按音频时长）按用量扣费，计费方式见能力与工具。 | 
免费工具 | list_voices、get_task、get_usage、create_mcp_key、get_upload_url、complete_upload 和 clone_voice 不扣积分。 | 
图片和视频理解 | understand_image、understand_video 按 moss-vl-1.0 的实际输入和输出 Token 数计费。 | 
重试不重复扣费 | 图片、语音、音色设计超时或断连后重试，不会重复生成和扣费；转写的同步版超时不要直接重试。 | 
设计音色 | 先试听再要求保存，会重新生成并再次计费，声音也可能不同。想保留音色，就在生成时直接保存。 | 
查看用量
直接问 AI「我还剩多少积分」「这个月用了多少」，它会用 get_usage 查询可用积分、冻结积分、今日和本月已用，以及按近 7 天消耗估算的可用天数。
注意事项
事项 | 说明 | 
结果链接 | 生成的图片和音频以链接返回，需要长期保存请及时下载。 | 
异步任务 | _async 工具提交后立即返回任务号，用 get_task 查询；任务成功、失败或取消后就不用再查。 | 
音色 ID | 朗读和多人对话需要音色 ID：可以用 list_voices 查找，或者用 design_voice 设计并保存一个新音色。 | 
可见水印 | 生成的图片默认不带可见水印，需要时可以开启，也可以换成自己的水印图片；AIGC 元数据始终保留。 | 
上传文件 | AI 会自己把本地文件传上来；claude.ai 网页版传不了本地文件，用 Claude Code、Codex 这类客户端。 | 
音色注册 | 只注册你有权使用的音色，注册的音色只有你能用。 | 
管理连接 | 在控制台「配置 › API 与 MCP」的 MCP 页查看、断开授权过的客户端，断开后要重新授权；每个账号最多 200 条连接。 | 
页内目录登录授权计费规则查看用量注意事项复制本页 Markdown