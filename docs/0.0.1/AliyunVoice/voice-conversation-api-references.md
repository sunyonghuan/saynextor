# 概述

来源: https://help.aliyun.com/zh/model-studio/voice-conversation-api-references
抓取: 2026-12-22

Qwen-Audio-Realtime 用于实时语音对话。模型支持文本和流式音频输入，可返回文本和音频。

qwen-audio-3.1-realtime-plus、qwen-audio-3.1-realtime-flash、qwen-audio-3.0-realtime-plus、qwen-audio-3.0-realtime-flash 均支持 WebSocket、WebRTC 和 AOQ。

协议选型

选择协议时，可先查看 Realtime API 接入方式选择。各型号支持的输入、输出和事件字段见对应的接入与事件参考。

WebSocket 通过事件收发音频和文本。

浏览器原生支持 WebSocket。接入模型时仍需满足鉴权要求，长期 API Key 应保存在服务端。

WebRTC 通过音频轨道收发语音，通过 DataChannel 收发文本和模型事件。

AOQ（AI over QUIC） 使用 Client SDK 传输音频，通过独立的 Data 轨收发文本和模型事件。

Client SDK 支持 Android、iOS、HarmonyOS、Windows、macOS、Electron 和 Linux。接入文档提供各平台的下载入口和 API 参考。

三种协议均可用于 Token Plan。可用模型和地域以 Token Plan 个人版及团队版的说明为准。

事件及其他参考

客户端事件

服务端事件

音色

音色复刻 API

音色配置