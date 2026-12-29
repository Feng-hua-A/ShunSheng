# 瞬声同译 · ShunSheng

<p align="center">
  <img src="docs/logo.png" width="128" height="128" alt="瞬声同译 Logo" />
</p>

<p align="center">
  <b>极速本地听写 · 真流式同声传译 · 影院级无闪烁桌面悬浮字幕</b><br/>
  <sub><a href="#english-overview">English Version ↓</a></sub>
</p>

---

## 开源溯源与改良声明

> **瞬声同译（ShunSheng）** 是在开源项目 [SakiRinn/LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator)（Apache License 2.0，原作者 SakiRinn 及贡献者）基础上进行深度重构与架构升级的**开源改良版本**。
>
> 本项目并非简单换皮或套壳——为了解决原版高度依赖 Windows 微软黑条、高延迟、外置声卡抓不到音、闪烁跳字、无多人区分及界面老旧等核心痛点，80% 以上的音频管线、本地推理与界面交互已从底层重写。完整版权归属与第三方开源组件许可详见 [LICENSE](LICENSE) 与 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。

---

## 核心重构与新增特性

1. **本地多模型听写管线（0 显存占用，彻底摆脱微软字幕黑条）**
   - 内置 `sherpa-onnx` + `Silero VAD` + `GTCRN` 神经网络人声降噪，纯 CPU 极速推理（主流 Intel / AMD 处理器运行 SenseVoice-Small INT8 仅需 20–50ms），不与游戏或视频硬解抢显存。
   - 内置一键下载模型库：**SenseVoice-Small**（中英日韩极速全能，开箱内置）、**Whisper Distil-Large-v3.5**（英语精准进阶）、**Whisper Large-v3-Turbo**（99 语种旗舰），同时保留 Windows 系统字幕作为备用兜底。
2. **外置 USB DAC 完美兼容 + 单应用声源净化**
   - 完整支持 Windows `WASAPI` `WaveFormatExtensible`（32-bit Float / 32-bit PCM / 24-bit / 16-bit）与实时 **自适应 AGC 自动增益**，彻底解决外置 USB DAC（如 TOPPING 等）在低系统音量下捕获不到音频的问题。
   - 支持 Windows 11 **指定进程独占抓音**（Process Loopback）：可只抓取单个浏览器或视频播放器的声音，完全隔离微信、QQ、游戏提示音与后台杂音。
3. **真流式同声传译 + AI 提示词工坊**
   - 原生 OpenAI / DeepSeek SSE 流式输出，结合 `LocalAgreement` 稳定前缀锁定，消除边翻边改跳字；中文同语种自动零延迟直出不消耗 API 额度。
   - **AI 一键生成新译风预设**：无需手写长篇 Prompt，输入一句场景或口吻（如“FPS 电竞黑话”、“日综吐槽”、“硬核数码评测”），由接入的大模型 API 自动生成符合协议的专属提示词并保存为预设按钮。
   - 支持 **自定义人名/术语表（`原文=译文`）** 自动注入，固定专有名词永不翻歪。
4. **可选多人声纹区分（3D-Speaker CampPlus）**
   - 控制台提供独立的 `多人区分`、`分人上色` 与 `重置声纹` 开关（默认关闭，单人解说零干扰且绝不篡改字幕配色），并加入信噪比门控防止游戏枪声与 BGM 误拆说话人。
5. **全新现代双主题 UI + 零闪烁影院级悬浮字幕**
   - 原生无边框 WPF 重构，支持深色 / 浅色 / 跟随系统动态切换、鼠标跟随微光卡片与弹簧滑动导航。
   - 自动检测系统语言（中文系统默认中文界面，非中文系统自动切换英文），顶部支持 `EN / 中` 实时无重启切换。
   - **双槽位零闪烁悬浮窗**：历史句与当前句彻底分离，支持 `歌词上推` / `柔雾淡入` / `无动画` 入画特效、屏幕中线磁吸居中、自由调节字幕栏宽度 / 行间距 / 字间距 / 描边与鼠标穿透锁定。
   - **隐私优先的历史记录**：默认暂停写入硬盘（零写盘），会议或正式同声传译需归档时可一键「开始记录」，支持导出 **TXT 逐字稿** 与 **CSV 表格**。
   - **系统托盘后台驻留**：默认关闭主窗口时自动收起至右下角系统托盘，悬浮字幕与实时听写后台持续运行（托盘右键支持一键控悬浮窗、穿透锁、暂停与彻底退出），也可在「引擎设置」随时切换为「直接退出程序」。

---

## 下载与使用

直接前往 [Releases 页面](https://github.com/Feng-hua-A/ShunSheng/releases) 下载：
- **标准安装版（推荐）**：`ShunSheng-v2.0.0-win-x64-Setup.exe` — 自包含零依赖（无需另装 .NET 8），内置全套基础语音模型，中文系统自动在桌面创建「**瞬声同译**」图标，安装即用。
- **绿色便携版**：`ShunSheng-v2.0.0-win-x64-Portable.zip` — 解压即用，不写注册表。

> 提示：本软件不内置任何 API Key。纯中文语音听写可完全离线免费使用；翻译外语时，请在「引擎设置 → 翻译接口与密钥」填入你自己的 DeepSeek 或 OpenAI 兼容 API Key。

---

## 硬件兼容性

- **Windows x64（Intel & AMD 处理器）**：原生开箱即用。
- **高通骁龙 PC（Windows on ARM64）**：`sherpa-onnx` 已自带 `win-arm64` 原生库，可直接使用 `-r win-arm64` 编译原生 ARM64 版本。

---

## 从源码编译

环境要求：**.NET 8.0 SDK (Windows x64)**

```powershell
dotnet publish LiveCaptionsTranslator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ./publish
```

将 `silero_vad.onnx`、`gtcrn_simple.onnx`、`speaker_embedding.onnx` 以及 `sense-voice/` 权重放入输出目录的 `models/` 文件夹即可运行（进阶 Whisper 模型可在软件内「引擎设置 → 听写模型库」一键下载）。安装包脚本位于 [installer/ShunSheng.iss](installer/ShunSheng.iss)。

---

## 开源协议

本项目遵循 **Apache License 2.0** 协议开源，详见 [LICENSE](LICENSE) 与 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)。

---

<a id="english-overview"></a>

## English Overview

**ShunSheng (瞬声同译)** is a low-latency local speech recognition and real-time streaming subtitle translator for Windows x64 (Intel & AMD), deeply refactored and enhanced from [SakiRinn/LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator) under the **Apache License 2.0**.

- **Local Multi-Model ASR (0 VRAM)**: Built-in `SenseVoice-Small` (20–50ms CPU inference via `sherpa-onnx`), `Silero VAD`, `GTCRN` neural speech denoiser, plus one-click downloadable `Whisper Distil-Large-v3.5` and `Whisper Large-v3-Turbo`.
- **Audio Isolation & USB DAC Ready**: Full `WASAPI` `WaveFormatExtensible` + Adaptive AGC for low-volume USB DACs, plus Windows 11 per-app Process Loopback isolation.
- **True Streaming Translation & AI Prompt Studio**: OpenAI/DeepSeek SSE streaming with `LocalAgreement` prefix locking, custom glossary (`Source=Target`), and one-click AI style preset generation.
- **Zero-Flicker Cinema Overlay & Auto EN/ZH UI**: Automatically switches to English on non-Chinese Windows (with live `EN / 中` toggle), dual-slot `Slide Up` / `Soft Fade` overlay, magnetic center snap, adjustable width/line/letter spacing, optional 3D-Speaker diarization, and opt-in history recording with TXT/CSV export.
- **Download**: Grab `ShunSheng-v2.0.0-win-x64-Setup.exe` (self-contained bilingual installer, creates a `ShunSheng` shortcut on English Windows) or `ShunSheng-v2.0.0-win-x64-Portable.zip` from [Releases](https://github.com/Feng-hua-A/ShunSheng/releases).
