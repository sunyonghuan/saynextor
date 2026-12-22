回调安全规则 - MOSS API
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
回调安全规则
异步任务可通过 webhook_url 接收终态通知。URL 必须是公网可访问的 HTTPS 地址。
URL 校验
规则 | 说明 | 
协议 | 必须使用 HTTPS。 | 
禁止地址 | localhost、127.0.0.1、私网地址、回环地址、内部域名。 | 
数据格式 | 服务端以 POST JSON 方式发送精简的任务终态通知对象，不包含完整任务结果。 | 
失败处理 | 回调失败重试策略以研发最终实现为准。 | 
回调请求体
任务到达终态后，服务端向 webhook_url 发送以下精简通知。
JSON{
 "TaskID": "<task_id>",
 "TenantID": "<tenant_id>",
 "Status": "SUCCESS",
 "CallbackURL": "https://example.com/webhook"
}
字段 | 类型 | 说明 | 
TaskID | string | 任务 ID，用于调用任务查询接口获取完整结果。 | 
TenantID | string | 租户 ID。 | 
Status | string | 任务终态，可能值为 SUCCESS、FAILED。 | 
CallbackURL | string | 本次回调命中的 webhook_url；它是回调地址，不是结果 URL。 | 
回调请求体使用 PascalCase 命名，与 /v1 API 的 snake_case 字段不同。收到通知后，使用 TaskID 调用 GET /v1/audio/tasks/{task_id} 获取完整任务结果。
页内目录URL 校验回调请求体复制本页 Markdown