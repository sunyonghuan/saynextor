# Saynextor 发布规范

本目录存放本机发布产物（`releases/<版本>/<RID>/`），由 `scripts/publish.cmd` 生成。本文件是发布与分发的统一约定，所有对外发布（GitHub Release / 内部分发）以此为准。

## 1. 版本与目录

- 版本号 `x.y.z`，每个 `x.y.z` 建一个目录：`releases/<版本>/`。
- 目录下按平台分：`win-x64/`、`win-arm64/`、`linux-x64/`、`linux-arm64/`、`osx-x64/`、`osx-arm64/`；只发布已准备的平台。
- 模型包放在版本目录根：`releases/<版本>/Saynextor-models-<版本>.zip`。

## 2. 产物与发布包

### 2.1 主发布包（每个平台一份）

- 由 `scripts/publish.cmd` 生成，输出到 `releases/<版本>/<RID>/`。
- 内容：`Saynextor.exe`（或 `Saynextor`）、`plugins/`（各插件）、`skills/`（技能树与 `skills/manifest.json`）、`models/kws-model/`（唤醒词模型）。
- **发布包不打入 STT / VAD 模型**（`scripts/publish.ps1` 与 `scripts/build-common.ps1` 的 Release 路径已移除 `Install-VoiceModels`；只有 `start.cmd` 的 Debug 输出包含模型）。
- 打包为 `Saynextor.zip`（Windows）或对应平台压缩包，随 GitHub Release 上传。

### 2.2 模型包（可选平台独立分发）

- 文件名：`Saynextor-models-<版本>.zip`，放在 `releases/<版本>/`。
- 内容：
  - `models/stt/<模型名>/`：只含该模型 `manifest.json` 白名单内文件及 `manifest.json`；不复制 `test_wavs/`、测试脚本、包内 README 等非运行文件。
  - `models/vad/silero_vad.onnx` 与 `models/vad/manifest.json`。
  - `models/kws-model/`：唤醒词模型（发布包已自带，可不必重复覆盖）。
  - `models-pack.json`：每个文件的相对路径、字节数、SHA-256，用于完整性校验。
  - `README.md`：放置说明。
- 打包前必须按 `manifest.json` 校验每个文件的大小与 SHA-256，任何不符即中止。
- STT 模型来源：https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models

## 3. GitHub 发布规范

### 3.1 Tag

- 版本 tag 统一格式 `v<版本>`，例如 `v0.0.15`，使用附注标签（annotated tag）。
- tag 指向 GitHub 镜像分支 `main` 的提交（镜像分支不含 `models/`，见「4. 仓库约定」）。

### 3.2 Release 说明必须包含模型下载

**每次发布新版本到 GitHub，Release 说明里必须写明模型包下载**，内容至少包括：

1. 模型包附件名与大小：`Saynextor-models-<版本>.zip`（约 xxx MB）。
2. 下载地址：直接给出 `https://github.com/<owner>/<repo>/releases/download/v<版本>/Saynextor-models-<版本>.zip`。
3. 完整性校验：模型包的 SHA-256（与 GitHub 附件 digest 一致）。
4. 放置说明：
   - `models/stt/<模型名>/`、`models/vad/` → 复制到 `<发布目录>/plugins/local/<rid>/models/`（Windows x64 为 `plugins/local/win-x64/models/`）。
   - `models/kws-model/` → 复制到 `<发布目录>/models/kws-model/`（发布包已自带，可不覆盖）。
   - `models-pack.json` 列出每个文件的相对路径、大小、SHA-256。
5. 模型来源声明：Sherpa-ONNX asr-models 发布页。
6. 说明「源码仓库不含 `models/` 大模型文件，模型以 Release 附件分发」。

Release 说明中必须同时列出全部附件的名称和大小（主发布包与模型包）。

### 3.3 发布检查项

- [ ] tag 已创建并推送（`v<版本>`）
- [ ] Release 非 draft、非 prerelease（按需要选择）
- [ ] 主发布包已上传且 `state=uploaded`
- [ ] 模型包已上传且 `state=uploaded`
- [ ] Release 说明包含模型下载地址、大小、SHA-256、放置说明
- [ ] 附件 SHA-256 与本地文件一致（`gh release view --json assets` 的 digest）
- [ ] 说明本地未执行的验证（如未构建/未测试），不伪造

## 4. 仓库约定

- `models/` 大模型（尤其 `encoder.int8.onnx` 约 148 MB）超过 GitHub 单文件 100 MB 限制，**不入 GitHub 仓库**。
- GitHub 仓库为镜像：独立目录克隆后用 `git filter-repo --path models --invert-paths` 剔除 `models/` 再推送；本地仓库与 TFS `origin` 保留完整历史与模型，不做历史重写。
- 本地仓库的 `github` 远程 `main` 与本地历史不同源（镜像剔除路径导致 SHA 不同），不要把本地 `main` 直接推到 `github`；同步走镜像副本流程。
- 每次发布后版本号记录在 `src/Host/Netor.Saynextor.App/Netor.Saynextor.App.csproj` 的 `<Version>` / `<FileVersion>`。

## 5. 本目录说明

- `.gitignore` 使用 `/releases/*` 忽略全部产物，并以 `!/releases/README.md` 放行本文件；发布产物不入库，规范文档入库。
- 发布前可先执行 `scripts/publish.cmd -PlanOnly` 预览计划。