# 服务端事件

来源: https://help.aliyun.com/zh/model-studio/qwen-audio-realtime-server-events
抓取: 2026-12-22

Qwen-Audio-Realtime API 的服务端事件参考。所有服务端事件均包含 event_id （服务端自动生成）和 type （事件类型）公共字段。

用户指南：实时语音对话（Qwen-Audio-Realtime）。如需了解事件交互时序，请参见WebSocket 接入。

说明本页为 Qwen-Audio-Realtime 的事件参考，事件定义以 WebSocket 接入为基础。AOQ、WebRTC 通过各自的数据通道收发模型事件，媒体通过媒体轨道传输。请先阅读WebSocket 接入、WebRTC 接入或AOQ 接入。

WebSocket SDK 用法参见 Android SDK、iOS SDK和 HarmonyOS SDK。型号与协议选择参见概述。

error 

说明：请求错误或服务异常时返回。客户端错误（invalid_request_error）不中断连接；服务端错误（server_error）将终止连接。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 error。

errorobject
错误的详细信息。
属性
typestring
错误类型，如 invalid_request_error（客户端错误）或 server_error（服务端错误）。

codestring
错误码。

messagestring
错误信息。

paramstring
与错误相关的参数。

{
 "event_id": "event_xxx",
 "type": "error",
 "error": {
 "type": "invalid_request_error",
 "code": "invalid_value",
 "message": "Cannot create response while another response is in progress.",
 "param": "response.create"
 }
}

session.created 

说明：连接建立后服务端发送的首个事件，携带会话默认配置。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 session.created。

sessionobject
会话的配置信息。
属性
objectstring
固定为 realtime.session。

modelstring
使用的模型名称。

modalitiesarray
模型输出模态设置。

voicestring
模型生成音频的音色，为系统音色名称或声音复刻音色的 voice_id。

input_audio_transcriptionobject
语音转录的配置。
属性
modelstring
语音转录模型，如 fun-asr。

turn_detectionobject
轮次检测（VAD）的配置。

idstring
会话唯一标识符。

{
 "event_id": "event_KiKZC2zrhNsKFPZ5cTpyA",
 "type": "session.created",
 "session": {
 "object": "realtime.session",
 "model": "qwen-audio-3.1-realtime-plus",
 "modalities": ["text", "audio"],
 "voice": "longanqian_v3.1",
 "input_audio_transcription": {
 "model": "fun-asr"
 },
 "turn_detection": {
 "type": "server_vad",
 "threshold": 0.5,
 "silence_duration_ms": 800
 },
 "id": "sess_A1LbG2D63WELBSawRbpq8"
 }
}

session.updated 

说明：收到 session.update 请求后，若处理成功，则返回此事件，携带更新后的完整会话配置；若出错，则返回 error 事件。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 session.updated。

sessionobject
更新后的完整会话配置信息。结构与 session.created 中的 session 对象一致。

{
 "event_id": "event_FMG6kiHbILCGiqXFPA98e",
 "type": "session.updated",
 "session": {
 "id": "sess_A1LbG2D63WELBSawRbpq8",
 "object": "realtime.session",
 "model": "pre-fun-realtime-audiochat-beta-3",
 "modalities": ["text", "audio"],
 "voice": "longanqian",
 "input_audio_transcription": {
 "model": "fun-asr"
 },
 "turn_detection": {
 "type": "smart_turn",
 "threshold": 0.1,
 "silence_duration_ms": 900
 }
 }
}

input_audio_buffer.speech_started 

说明：VAD 检测到语音开始（server_vad / smart_turn / smart_turn_v2 模式）。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 input_audio_buffer.speech_started。

audio_start_msinteger
语音开始的时间戳（毫秒）。

item_idstring
该段语音最终提交时将创建的 item 的 ID。

{
 "event_id": "event_xxx",
 "type": "input_audio_buffer.speech_started",
 "audio_start_ms": 1200,
 "item_id": "item_xxx"
}

input_audio_buffer.speech_stopped 

说明：VAD 检测到语音结束（server_vad / smart_turn / smart_turn_v2 模式）。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 input_audio_buffer.speech_stopped。

audio_end_msinteger
语音结束的时间戳（毫秒）。

item_idstring
将创建的用户消息项的 ID。

reasonstring
仅 smart_turn / smart_turn_v2 模式返回此字段。取值为 turn_invalid 时表示当前 turn 被判定为无效轮（无语义内容），不会触发推理。有效轮次时不返回此字段。

{
 "event_id": "event_xxx",
 "type": "input_audio_buffer.speech_stopped",
 "audio_end_ms": 3400,
 "item_id": "item_xxx",
 "reason": "turn_invalid"
}

input_audio_buffer.committed 

说明：音频缓冲已提交为用户消息（push-to-talk 的 commit 或 VAD 自动提交）。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 input_audio_buffer.committed。

previous_item_idstring
前一条对话项的 ID。

item_idstring
创建的用户消息项的 ID。

{
 "event_id": "event_xxx",
 "type": "input_audio_buffer.committed",
 "previous_item_id": "item_xxx",
 "item_id": "item_xxx"
}

input_audio_buffer.cleared 

说明：音频缓冲已清空（仅 push-to-talk 模式）。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 input_audio_buffer.cleared。

{
 "event_id": "event_xxx",
 "type": "input_audio_buffer.cleared"
}

conversation.item.created 

说明：新的对话项创建成功。用户音频提交、客户端手动创建或助手响应开始时触发。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.created。

previous_item_idstring
前一条对话项的 ID。

itemobject
创建的对话项。
属性
idstring
对话项的唯一标识符。

objectstring
固定为 realtime.item。

typestring
对话项类型：message（普通消息）或 function_call（函数调用）。

statusstring
对话项状态，如 in_progress、completed。

rolestring
消息角色，如 user、assistant。仅 message 类型包含。

contentarray
消息内容列表。仅 message 类型包含。

{
 "event_id": "event_xxx",
 "type": "conversation.item.created",
 "previous_item_id": "item_xxx",
 "item": {
 "id": "item_xxx",
 "object": "realtime.item",
 "type": "message",
 "status": "in_progress",
 "role": "assistant",
 "content": []
 }
}

conversation.item.deleted 

说明：对话项已删除。客户端发送 conversation.item.delete 后返回此确认事件。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.deleted。

item_idstring
已删除的对话项 ID。

{
 "event_id": "event_xxx",
 "type": "conversation.item.deleted",
 "item_id": "item_xxx"
}

conversation.item.retrieved 

说明：查询对话项成功返回。客户端发送 conversation.item.retrieve 后返回此事件。音频类型 content 仅包含转写文本，不返回原始音频数据。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.retrieved。

itemobject
查询到的对话项完整信息。
属性
idstring
对话项的唯一标识符。

objectstring
固定为 realtime.item。

typestring
对话项类型：message（普通消息）或 function_call（函数调用）。

rolestring
消息角色，如 user、assistant。仅 message 类型包含。

contentarray
消息内容列表。音频类型 content 仅包含转写文本，不返回原始音频数据。

{
 "event_id": "event_xxx",
 "type": "conversation.item.retrieved",
 "item": {
 "id": "item_xxx",
 "object": "realtime.item",
 "type": "message",
 "role": "user",
 "content": [
 {
 "type": "input_audio",
 "transcript": "你好"
 }
 ]
 }
}

conversation.item.input_audio_transcription.delta 

说明：ASR 转写增量结果，在语音识别过程中流式返回。该事件不返回情绪（emotion）字段。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.input_audio_transcription.delta。

item_idstring
关联的对话项 ID。

content_indexinteger
内容部分的索引。

textstring
已确定的转写文本。

stashstring
尚未确定的暂存文本。

{
 "event_id": "event_xxx",
 "type": "conversation.item.input_audio_transcription.delta",
 "item_id": "item_xxx",
 "content_index": 0,
 "text": "你好",
 "stash": "世界"
}

conversation.item.input_audio_transcription.completed 

说明：ASR 转写最终结果。转写文本会写入对应 item 的 transcript 字段。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.input_audio_transcription.completed。

item_idstring
关联的对话项 ID。

content_indexinteger
内容部分的索引。

transcriptstring
完整的转写文本。

{
 "event_id": "event_xxx",
 "type": "conversation.item.input_audio_transcription.completed",
 "item_id": "item_xxx",
 "content_index": 0,
 "transcript": "你好世界"
}

conversation.item.input_audio_transcription.failed 

说明：ASR 转写失败。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.input_audio_transcription.failed。

item_idstring
关联的对话项 ID。

content_indexinteger
内容部分的索引。

errorobject
错误的详细信息。
属性
typestring
错误类型，如 transcription_error。

codestring
错误码，如 transcription_failed。

messagestring
错误信息。

{
 "event_id": "event_xxx",
 "type": "conversation.item.input_audio_transcription.failed",
 "item_id": "item_xxx",
 "content_index": 0,
 "error": {
 "type": "transcription_error",
 "code": "transcription_failed",
 "message": "ASR transcription failed"
 }
}

conversation.item.ambient_audio_transcription.delta 

说明：仅 smart_turn / smart_turn_v2 模式。环境音频转写增量结果。当 VAD 检测到语音活动但语义判定为非有效轮次（如噪声、“嗯”、“啊”等无语义内容）时，将 ASR 识别结果以 ambient 事件透传给客户端。该事件不会关联到对话上下文中的任何 item，item_id 为独立生成的临时 ID。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.ambient_audio_transcription.delta。

item_idstring
独立生成的临时 ID，不关联到对话上下文中的任何 item。

content_indexinteger
内容部分的索引。

textstring
已确定的转写文本。

stashstring
尚未确定的暂存文本。

{
 "event_id": "event_xxx",
 "type": "conversation.item.ambient_audio_transcription.delta",
 "item_id": "item_xxx",
 "content_index": 0,
 "text": "嗯",
 "stash": ""
}

conversation.item.ambient_audio_transcription.completed 

说明：仅 smart_turn / smart_turn_v2 模式。环境音频转写最终结果。与 delta 事件配对，表示一段环境音频的转写结束。该转写结果不会写入对话上下文。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 conversation.item.ambient_audio_transcription.completed。

item_idstring
独立生成的临时 ID，不关联到对话上下文。

content_indexinteger
内容部分的索引。

transcriptstring
完整的转写文本。

{
 "event_id": "event_xxx",
 "type": "conversation.item.ambient_audio_transcription.completed",
 "item_id": "item_xxx",
 "content_index": 0,
 "transcript": "嗯",
}

response.created 

说明：一轮模型推理开始。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.created。

responseobject
响应对象。
属性
idstring
响应的唯一标识符。

objectstring
固定为 realtime.response。

statusstring
响应状态，如 in_progress。

modalitiesarray
模型输出模态设置。

voicestring
模型生成音频的音色，为系统音色名称或声音复刻音色的 voice_id。

outputarray
响应的输出项列表，初始为空数组。

{
 "event_id": "event_xxx",
 "type": "response.created",
 "response": {
 "id": "resp_xxx",
 "object": "realtime.response",
 "status": "in_progress",
 "modalities": ["text", "audio"],
 "voice": "longanqian",
 "output": []
 }
}

response.output_item.added 

说明：响应中新增一个输出项。普通回复的输出项类型为 message；Function Calling 的输出项类型为 function_call。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.output_item.added。

response_idstring
关联的响应 ID。

output_indexinteger
输出项在响应中的索引。

itemobject
新增的输出项。
属性
idstring
输出项的唯一标识符。

objectstring
固定为 realtime.item。

typestring
输出项类型：message（普通消息）或 function_call（函数调用）。

statusstring
输出项状态，如 in_progress。

rolestring
消息角色，固定为 assistant。仅 message 类型包含。

contentarray
消息内容列表。仅 message 类型包含。

普通消息事件
{
 "event_id": "event_xxx",
 "type": "response.output_item.added",
 "response_id": "resp_xxx",
 "output_index": 0,
 "item": {
 "id": "item_xxx",
 "object": "realtime.item",
 "type": "message",
 "status": "in_progress",
 "role": "assistant",
 "content": []
 }
}

Function Call item 片段
Function Call 输出项示例：
当输出项为函数调用时，response.output_item.added / conversation.item.created / response.output_item.done 中的 item 结构如下：
{
 "id": "item_xxx",
 "object": "realtime.item",
 "type": "function_call",
 "status": "completed",
 "call_id": "call_xxx",
 "name": "get_weather",
 "arguments": "{\"city\":\"杭州\"}"
}

说明一轮响应可包含多个 function_call，也可能同时包含普通 message 输出和 function_call 输出。Function Call 部分不会送入 TTS 播报。

response.content_part.added 

说明：输出项中新增一个内容部分。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.content_part.added。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

partobject
新增的内容部分。
属性
typestring
内容类型，如 audio、text。

textstring
文本内容，初始为空字符串。

{
 "event_id": "event_xxx",
 "type": "response.content_part.added",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "part": {
 "type": "audio",
 "text": ""
 }
}

response.text.delta 

说明：纯文本模式下的文本增量事件，流式返回文本片段。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.text.delta。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

deltastring
文本增量片段。

{
 "event_id": "event_xxx",
 "type": "response.text.delta",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "delta": "你好"
}

response.text.done 

说明：纯文本模式下的文本输出完成事件。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.text.done。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

textstring
完整的文本输出。

{
 "event_id": "event_xxx",
 "type": "response.text.done",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "text": "你好，有什么可以帮助你的吗？"
}

response.audio_transcript.delta 

说明：音频模式下的文字字幕增量事件，流式返回字幕片段。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.audio_transcript.delta。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

deltastring
字幕增量片段。

{
 "event_id": "event_xxx",
 "type": "response.audio_transcript.delta",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "delta": "你好"
}

response.audio_transcript.done 

说明：音频模式下的字幕输出完成事件。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.audio_transcript.done。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

transcriptstring
完整的字幕文本。

{
 "event_id": "event_xxx",
 "type": "response.audio_transcript.done",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "transcript": "你好，有什么可以帮助你的吗？"
}

response.audio.delta 

说明：WebSocket 接入时，音频模式下的音频数据增量事件。delta 字段为 Base64 编码的 PCM 音频数据。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.audio.delta。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

deltastring
Base64 编码的 PCM 音频数据片段。

{
 "event_id": "event_xxx",
 "type": "response.audio.delta",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "delta": "<base64 编码的音频数据>"
}

response.audio.done 

说明：音频模式下的音频输出完成事件，不包含音频数据。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.audio.done。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

{
 "event_id": "event_xxx",
 "type": "response.audio.done",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0
}

response.content_part.done 

说明：输出项中的内容部分输出完成。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.content_part.done。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

content_indexinteger
内容部分在输出项中的索引。

partobject
完成的内容部分。
属性
typestring
内容类型，如 audio、text。

textstring
文本内容或音频字幕文本。

{
 "event_id": "event_xxx",
 "type": "response.content_part.done",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "content_index": 0,
 "part": {
 "type": "audio",
 "text": "你好，有什么可以帮助你的吗？"
 }
}

response.output_item.done 

说明：响应中的输出项输出完成。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.output_item.done。

response_idstring
关联的响应 ID。

output_indexinteger
输出项在响应中的索引。

itemobject
完成的输出项完整信息。
属性
idstring
输出项的唯一标识符。

objectstring
固定为 realtime.item。

typestring
输出项类型：message（普通消息）或 function_call（函数调用）。

statusstring
输出项状态，如 completed。

rolestring
消息角色，固定为 assistant。仅 message 类型包含。

contentarray
消息内容列表。仅 message 类型包含。

{
 "event_id": "event_xxx",
 "type": "response.output_item.done",
 "response_id": "resp_xxx",
 "output_index": 0,
 "item": {
 "id": "item_xxx",
 "object": "realtime.item",
 "type": "message",
 "status": "completed",
 "role": "assistant",
 "content": [
 {
 "type": "text",
 "text": "你好，有什么可以帮助你的吗？"
 }
 ]
 }
}

response.function_call_arguments.delta 

说明：Function Calling 参数增量。模型决定调用工具时，服务端会先发送 response.output_item.added（item.type=function_call）和对应的 conversation.item.created，随后通过本事件流式输出参数片段。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.function_call_arguments.delta。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

call_idstring
函数调用的唯一标识符。

deltastring
函数调用参数的增量片段（JSON 字符串片段）。

{
 "event_id": "event_xxx",
 "type": "response.function_call_arguments.delta",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "call_id": "call_xxx",
 "delta": "{\"city"
}

response.function_call_arguments.done 

说明：Function Calling 参数输出完成。收到该事件后，客户端应执行对应工具，并通过 conversation.item.create 写入 function_call_output，随后发送 response.create 触发二轮推理。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.function_call_arguments.done。

response_idstring
关联的响应 ID。

item_idstring
关联的输出项 ID。

output_indexinteger
输出项在响应中的索引。

call_idstring
函数调用的唯一标识符。

namestring
调用的函数名称。

argumentsstring
完整的函数调用参数（JSON 字符串）。

{
 "event_id": "event_xxx",
 "type": "response.function_call_arguments.done",
 "response_id": "resp_xxx",
 "item_id": "item_xxx",
 "output_index": 0,
 "call_id": "call_xxx",
 "name": "get_weather",
 "arguments": "{\"city\":\"杭州\"}"
}

response.done 

说明：一轮推理完成。status 表示结束原因。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 response.done。

responseobject
完整的响应对象。
属性
idstring
响应的唯一标识符。

objectstring
固定为 realtime.response。

statusstring
响应的结束状态。可选值：

completed：正常完成。

cancelled：被打断取消。status_details.reason 为 turn_detected（VAD 打断）或 client_cancelled（客户端取消）。

failed：LLM 或 TTS 错误。

status_detailsobject
状态详情，仅在 cancelled 或 failed 时存在。
属性
typestring
状态类型，如 cancelled。

reasonstring
取消原因：turn_detected（VAD 打断）或 client_cancelled（客户端取消）。

modalitiesarray
模型输出模态设置。

voicestring
模型生成音频的音色，为系统音色名称或声音复刻音色的 voice_id。

outputarray
响应的输出项列表，包含完整的 item 对象。

usageobject
本次响应的 Token 消耗信息。仅在 status 为 completed 时返回。
属性
total_tokensinteger
本次响应消耗的总 Token 数。

input_tokensinteger
输入 Token 数。

output_tokensinteger
输出 Token 数。

input_tokens_detailsobject
输入 Token 的分项详情，包含 text_tokens（文本 Token 数）和 audio_tokens（音频 Token 数，仅在使用音频模态时存在）。

output_tokens_detailsobject
输出 Token 的分项详情，包含 text_tokens（文本 Token 数）和 audio_tokens（音频 Token 数，仅在使用音频模态时存在）。

pluginsobject（可选）
插件使用计量信息。启用联网搜索（enable_search）时返回。
属性
searchobject
联网搜索计量信息。
属性
countinteger
搜索次数。

strategystring
搜索策略。

正常完成
{
 "event_id": "event_xxx",
 "type": "response.done",
 "response": {
 "id": "resp_xxx",
 "object": "realtime.response",
 "status": "completed",
 "modalities": ["text", "audio"],
 "voice": "longanqian",
 "output": [
 {
 "id": "item_xxx",
 "object": "realtime.item",
 "type": "message",
 "status": "completed",
 "role": "assistant",
 "content": [
 {
 "type": "audio",
 "transcript": "你好，有什么可以帮助你的吗？"
 }
 ]
 }
 ],
 "usage": {
 "total_tokens": 377,
 "input_tokens": 336,
 "output_tokens": 41,
 "input_tokens_details": {
 "text_tokens": 228,
 "audio_tokens": 108
 },
 "output_tokens_details": {
 "text_tokens": 9,
 "audio_tokens": 32
 }
 }
 }
}

被打断取消
{
 "event_id": "event_xxx",
 "type": "response.done",
 "response": {
 "id": "resp_xxx",
 "status": "cancelled",
 "status_details": {
 "type": "cancelled",
 "reason": "turn_detected"
 }
 }
}

voiceprint_audio_list.in_progress 

说明：声纹注册流程异步进行中。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 voiceprint_audio_list.in_progress。

item_idstring
声纹注册任务的唯一标识符。

{
 "event_id": "event_PaEcN7CCrlhE8q4MM2yND",
 "type": "voiceprint_audio_list.in_progress",
 "item_id": "vp_Y12cA986j1KZ9O9YmAXOA"
}

voiceprint_audio_list.completed 

说明：声纹注册流程已完成。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 voiceprint_audio_list.completed。

item_idstring
声纹注册任务的唯一标识符。

{
 "event_id": "event_PaEcN7CCrlhE8q4MM2yND",
 "type": "voiceprint_audio_list.completed",
 "item_id": "vp_Y12cA986j1KZ9O9YmAXOA"
}

voiceprint_audio_list.failed 

说明：声纹注册失败，不阻塞正常对话调用。

event_idstring
本次事件唯一标识符。

typestring
事件类型，固定为 voiceprint_audio_list.failed。

item_idstring
声纹注册任务的唯一标识符。

reasonstring
失败原因描述。

{
 "event_id": "event_PaEcN7CCrlhE8q4MM2yND",
 "type": "voiceprint_audio_list.failed",
 "item_id": "vp_Y12cA986j1KZ9O9YmAXOA",
 "reason": ""
}