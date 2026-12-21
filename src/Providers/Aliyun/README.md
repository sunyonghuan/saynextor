# 阿里云百炼实时语音（aliyun.provider）

role=provider。连接阿里云百炼 **Qwen-Omni-Realtime** WebSocket 实时语音服务，负责音频采集、播放、
上游鉴权与工具调用。契约见 `docs/0.0.1/contracts/语音供应商契约.md` 与
`docs/skills/saynextor-plugin-dev/references/provider.md`；上游 API 文档存盘于 `docs/0.0.1/AliyunVoice/`。

## 上游协议要点（与 MOSS 的差异）

- 端点：`wss://dashscope.aliyuncs.com/api-ws/v1/realtime?model=<model>`（北京）；
  新加坡 `dashscope-intl.aliyuncs.com`。qwen3.5/3.8 需业务空间专属域名
  `{WorkspaceId}.{region}.maas.aliyuncs.com`，qwen3.8 必填 workspaceId。
- 鉴权：握手请求头 `Authorization: Bearer <API_KEY>`。
- 全部帧为 JSON 文本（OpenAI realtime 风格 `type` 字段）；音频以 Base64 内嵌
  `input_audio_buffer.append` / `response.audio.delta`，无二进制帧。
- 输入 pcm16 16 kHz 单声道（100 ms/帧）；输出 pcm16 24 kHz，SDL 播放采样率 24000。
- 会话流程：`session.created` → `session.update`（voice/instructions/tools/server_vad/
  input_audio_transcription）→ `session.updated` 确认 → 打开设备 → listening。
- 无播放回执：本地按 SDL 队列排空判定回答结束（`response.done` + `audio.done` + 队列空 → retire）。
- 打断：`response.cancel`；服务端对已结束响应回 error(response_cancel_not_active)，视为良性。
- 欢迎语/试听：上游无固定朗读指令，经 `conversation.item.create`(input_text) + `response.create`
  让模型按指令朗读；试听文本要求一字不差复述。
- 工具：`session.update.tools`（{type:function,function:{name,description,parameters}}），
  别名映射与 MOSS 相同（`owner_dtool`）；`response.function_call_arguments.done` → tool.request →
  `conversation.item.create`(function_call_output) → `response.create` 续答。
- MCP 工具（type=mcp）由服务端执行，本插件不配置、不透传。
- 实测（2026-12-22，真实密钥）：legacy 模型的 session.updated **不回显 tools**（已接受但省略），
  Confirmed 以"无 error 的 session.updated"为确认；含 tools 回显时仍按名单匹配。

## 模型清单（静态镜像 + 实测，2026-12-22）

上游无模型列表 API。清单为官方计费页镜像并逐一实测连通与工具接受，共 8 个：
qwen-audio-3.1/3.0-realtime-flash/plus（**默认 audio-3.1-flash，最便宜**：音·入￥6/M 出￥12/M）、
qwen3-omni-flash-realtime-2025-09-15、qwen3.5-omni-flash/plus-realtime、qwen3.8-omni-flash-realtime（需业务空间）。
audio 系列与 omni 系列共用 /api-ws/v1/realtime 事件协议；差异：audio 的 input_audio_transcription
不带 model 字段（已按 IsAudio 分支处理），音色为 longan*/xunanchuan 系列（官方 TTS 音色表含性别列）。
qwen-audio-3.1-live（￥0.00333/秒）是另一套 /api-ws/v1/live 协议，未接入。
模型下架/上新时需更新 Protocol.Models 表并重新实测；官方文档存盘于 docs/0.0.1/AliyunVoice/。

## 配置（configVersion=1）

apiKey（必填，secret）、voiceId、model（默认 qwen3-omni-flash-realtime-2025-09-15）、
workspaceId、region（cn-beijing/ap-southeast-1）、welcomeText、instructions。
未知键拒绝；qwen3.8 无 workspaceId 回 invalid_argument(workspaceId)。

## 模型价格与音色性别（展示层拼接，不改契约）

- 模型字段为自由字符串（无 enum），title/description 携带价格注释（北京，2026-12-22 官方计费页）。
  格式：单字+点号+英文括号，如 `(工具)(文·入￥2.2/M 出￥8.3/M,音·入￥3.9/M 出￥75.1/M)`。
  文=文本，音=音频，全部按官方计费单位 元/百万Token（M），不做时间换算
  （音频 Token 与秒的换算随模型不同且输入含上下文累积，按秒标价会误导）。
  配置值可带注释后缀，如 `qwen3.5-omni-flash-realtime（输入音频27 输出音频107）`；
  `ModelId()` 在首个括号/空白处截断，仅把纯模型 ID 发往上游。价格数据存盘 `docs/0.0.1/AliyunVoice/model-pricing.md`。
- 工具能力标注 `（工具）`：上游无能力查询 API，2026-12-22 用真实密钥对四个模型逐一
  session.update 带 tools 实测，均回 session.updated 接受（legacy/3.5-flash/3.5-plus 实测，
  3.8 依官方文档 Function Calling+MCP 支持）。默认值即 `qwen3-omni-flash-realtime-2025-09-15（工具）`。
- 音色 name 拼接性别括号，如 `晴儿（女）`。上游无结构化性别字段，性别由官方音色描述文字判定；
  描述无性别线索的（予安/阿尔达/不吃鱼/墨讲师）标 `未知`，不猜测。id 不变，回填不受影响。

## 音色目录

上游无音色查询 API。目录为官方文档《音色列表》静态镜像（source=static，2026-12-22 抓取），
按模型系列过滤：qwen3.8 / qwen3.5 / qwen3 legacy。filter 匹配 id/name/style/locale。

## CLI

- `doctor --config-stdin --json`：config→dns→tcp→tls 分级检查，auth 标 not_testable（不提交密钥）。
- `preview-once --allow-billing --config-stdin --json`：仅 {apiKey,voiceId}，走真实会话路径试听。
- 无参数：stdio RPC。

## 离线验证钩子（仅测试）

环境变量 `SAYNEXTOR_MOCK_UPSTREAM=1` 跳过上游 TLS 证书校验，
`SAYNEXTOR_MOCK_UPSTREAM_HOST=host:port` 重定向连接目标。宿主正常启动不设置这两个变量。
集成测试 `tests/Integration/VoiceDirectory/aliyun-mock-check.py` 用本地假上游
（websockets + 自签证书）验证完整会话：start→工具调用→续答→字幕→电平→stop 释放。