MCP Server - MOSS API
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
MCP Server
让 Claude Code、Codex、Cursor 等 AI 工具直接调用 MOSS 平台的模型能力。连接一次后，用自然语言描述需求，AI 会自己选择工具、填写参数并返回结果：生成图片、合成单人或多人语音、设计音色、转写录音、注册音色、看懂图片和视频。
MCP 地址：https://moss-mcp.moss.cn/mcp（Streamable HTTP）
鉴权：OAuth。客户端会打开浏览器窗口，你用 MOSS 账号登录并授权即可，不需要自己创建或粘贴 API Key。
计费：从账户积分扣除，与直接调用 API 同价。各工具的计费方式见能力与工具，单价见价格。
不想手动配置？点击「复制本页 Markdown」粘贴给你的 AI，它会按里面的步骤帮你装好。
连接客户端
选择你使用的客户端，按步骤添加 MCP Server。首次调用需要登录的工具时，会提示你登录。
Claude Code
Codex CLI
Cursor
VS Code
Claude 网页版
其他客户端
在终端运行以下命令添加 MCP Server：
终端claude mcp add --transport http moss https://moss-mcp.moss.cn/mcp
在 Claude Code 中运行 /mcp，选择 moss，按提示在浏览器中登录。显示已连接后，试着说「用 MOSS 画一只坐在窗边的橘猫」。
终端codex mcp add moss --url https://moss-mcp.moss.cn/mcp
添加时 Codex 会打开浏览器登录；没有打开时运行 codex mcp login moss。运行 codex mcp list 确认已添加。
打开命令面板（Cmd/Ctrl + Shift + P）→「Open MCP settings」→「Add custom MCP」，加入以下配置：
~/.cursor/mcp.json{
 "mcpServers": {
 "moss": {
 "url": "https://moss-mcp.moss.cn/mcp"
 }
 }
}
首次使用时 Cursor 会提示登录。
在项目里创建 .vscode/mcp.json：
.vscode/mcp.json{
 "servers": {
 "moss": {
 "type": "http",
 "url": "https://moss-mcp.moss.cn/mcp"
 }
 }
}
保存后点击配置上方的「Start」，按提示在浏览器中登录。
进入「设置 → 连接器 → 添加自定义连接器」，填入 MCP 地址，按提示登录 MOSS 账号。
MCP 地址https://moss-mcp.moss.cn/mcp
支持 Streamable HTTP 和 OAuth 授权的 MCP 客户端都可以接入：
接入信息地址 https://moss-mcp.moss.cn/mcp
传输 Streamable HTTP
鉴权 OAuth（首次调用时在浏览器登录）
试一试
连接后直接用中文或英文描述需求，AI 会选择合适的工具。点击卡片右上角的按钮复制提示词，复制的内容带有 MCP 地址，还没连接时 AI 也能先帮你装好。
图像生成做一张活动海报
做一张竖版海报，标题写「模思智能 · 开发者日」，副标题「2026 年 11 月 · 上海」，深色背景配霓虹蓝紫光。
语音合成朗读一份稿子
找一个沉稳的中文男声，把 intro.md 读出来。
多人对话做一期双人播客
把 interview.md 做成双人对话播客，主持人用女声，嘉宾用男声。
音色设计设计一个新声音
设计一个温柔的年轻女声并保存，用它读一句睡前故事的开头。
语音转写整理会议录音
把这段会议录音转成文字，标出谁在说话。
音色注册注册自己的音色
用这段 20 秒的录音注册我的音色，再用它读一句欢迎词。
图片理解看懂报错截图
这张截图里的报错是什么意思？
音色挑几个音色
找三个适合做旁白的英文女声，把试听链接发给我。
账户查余额和用量
我的 MOSS 积分还剩多少？今天和这个月各用了多少？
在 Claude Code、Codex 这类能执行命令的工具里，AI 还可以读取本机文稿交给工具、用 curl 下载生成的图片和音频，或批量处理整个目录。
能力与工具
能力 | 工具 | 可选模型 | 计费方式 | 
图像生成 | generate_image | moss-image-base-1.0
moss-image-sft-1.0 | 按张，按总像素分档；提示词增强另计 | 
语音合成 | generate_speech
generate_speech_async | moss-tts-1.5-flash
moss-tts-1.0-pro | 按输入字符 | 
多人对话语音 | generate_dialogue
generate_dialogue_async | moss-ttsd-1.0 | 按输入字符 | 
音色设计 | design_voice
design_voice_async | moss-voice-design-2.0 | 按输入字符 | 
文件上传 | get_upload_url
complete_upload | - | 免费 | 
语音转写 | transcribe_audio
transcribe_audio_async | moss-transcribe-diarize-pro | 按音频时长 | 
音色注册 | clone_voice | - | 免费 | 
图片和视频理解 | understand_image
understand_video | moss-vl-1.0 | 按输入和输出 Token 数 | 
音色、任务与账户 | list_voices 等 4 个 | - | 免费 | 
图片、语音、音色设计超时或断连后重试，不会重复生成和扣费；转写的同步版超时不要直接重试。较长的录音、语音和音色任务用 _async 版本，先拿任务号，再用 get_task 查结果。
更新后怎么用上新功能
我们加了新工具后，客户端要重新拉一次工具列表才看得到，不用重新授权。
Claude Code：开新会话，或在 /mcp 里重连。
Codex：重启 Codex。
Cursor：完全退出再打开。
VS Code：重启 MCP 服务器，或运行「MCP: Reset Cached Tools」。
claude.ai 和 Claude Desktop：约 1 小时后新对话才更新；不行就删掉连接器重加。
ChatGPT：在连接设置里点 Refresh，再开新对话。
下一步
MCP Server查看全部工具
每个工具的作用和计费方式。
MCP Server了解授权与计费
登录授权、计费规则和注意事项。
价格查看单价
MCP 调用与 API 同价。
模型查看模型列表
确认 model ID、能力与版本。
页内目录连接客户端试一试能力与工具更新后怎么用上新功能下一步复制本页 Markdown