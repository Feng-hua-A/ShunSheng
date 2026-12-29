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

1. **本地多模型听写管线 + 抗混叠音频前处理（彻底摆脱微软字幕黑条）**
   - 内置 `sherpa-onnx` + `Silero VAD` + `GTCRN` 神经网络人声降噪 + **4 阶巴特沃斯抗混叠低通滤波与静音护边**，彻底消除 48k/96k 降采样到 16k 导致的频谱混叠与吞字问题。
   - 内置一键下载 5 档本地听写模型：**SenseVoice-Small**（中英日韩极速全能，开箱内置）、**Paraformer-ZH**（阿里达摩院中文旗舰，低延迟高精度）、**FireRedASR2-CTC**（2026 中英混说 SOTA）、**Whisper Distil-Large-v3.5**（英语精准进阶）、**Whisper Large-v3-Turbo**（99 语种旗舰，支持全品牌 GPU），同时保留 Windows 系统字幕作为备用兜底。
2. **全品牌 GPU 硬件加速（自动区分核显 / 独显）**
   - 通过 Win32 DXGI 1.1 + PCI 显示设备注册表精准枚举物理显卡，自动剔除 Virtual Desktop / Meta Virtual / GameViewer 等虚拟显示器，并在**核显与独显并存**的机器上自动识别并锁定独立显卡。
   - **NVIDIA 显卡**：支持在「引擎设置」按需一键安装 CUDA 13.x / 12.x 加速包，覆盖 SenseVoice / Paraformer / FireRedASR2 / Whisper 全系模型，推理延迟降至 **8–35ms**。
   - **AMD / Intel / NVIDIA 全品牌显卡**：支持按需一键安装全卡 Vulkan GPU 加速引擎（`Whisper.net` Vulkan 后端），按物理显卡序号精准调度。
3. **外置 USB DAC 完美兼容 + 单应用声源净化**
   - 完整支持 Windows `WASAPI` `WaveFormatExtensible`（32-bit Float / 32-bit PCM / 24-bit / 16-bit）与实时 **自适应 AGC 自动增益**，彻底解决外置 USB DAC（如 TOPPING 等）在低系统音量下捕获不到音频的问题。
   - 支持 Windows 11 **指定进程独占抓音**（Process Loopback）：可只抓取单个浏览器或视频播放器的声音，完全隔离微信、QQ、游戏提示音与后台杂音。
4. **真流式同声传译 + AI 提示词工坊 + API 消耗统计**
   - 原生 OpenAI / DeepSeek SSE 流式输出，结合 `LocalAgreement` 稳定前缀锁定与语境同音字自动纠错；中文同语种自动零延迟直出不消耗 API 额度。
   - **类 CC Switch API 消耗统计与金额预警**：精确读取服务端 `usage`（含缓存命中折扣），在控制台顶部与引擎设置页实时展示「本次会话 / 今日消耗 / 历史累计」Token 数与等效人民币/美元金额，支持自定义每日预算预警（默认 ¥5.00）与一键重置。
   - **AI 一键生成新译风预设**：无需手写长篇 Prompt，输入一句场景或口吻（如“FPS 电竞黑话”、“日综吐槽”、“硬核数码评测”），由接入的大模型 API 自动生成符合协议的专属提示词并保存为预设按钮。
   - 支持 **自定义人名/术语表（`原文=译文`）** 自动注入，固定专有名词永不翻歪。
5. **可选多人声纹区分（3D-Speaker CampPlus）**
   - 控制台提供独立的 `多人区分`、`分人上色` 与 `重置声纹` 开关（默认关闭，单人解说零干扰且绝不篡改字幕配色），并加入信噪比门控防止游戏枪声与 BGM 误拆说话人。
6. **全新现代双主题 UI + 零闪烁影院级悬浮字幕**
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

- **Local Multi-Model ASR & Anti-Aliasing Pipeline**: Built-in `SenseVoice-Small`, plus one-click downloadable `Paraformer-ZH`, `FireRedASR2-CTC`, `Whisper Distil-Large-v3.5`, and `Whisper Large-v3-Turbo`, paired with 4th-order Butterworth anti-aliasing downsampling, `Silero VAD`, and `GTCRN` neural speech denoiser.
- **Multi-Brand GPU Acceleration (Auto dGPU / iGPU Detection)**: Detects real physical GPUs via Win32 DXGI + PCI display registry (filtering out virtual display adapters) and prioritizes discrete GPUs over integrated graphics. Supports on-demand **NVIDIA CUDA 13.x/12.x** packs and cross-vendor **AMD/Intel/NVIDIA Vulkan GPU** acceleration.
- **Audio Isolation & USB DAC Ready**: Full `WASAPI` `WaveFormatExtensible` + Adaptive AGC for low-volume USB DACs, plus Windows 11 per-app Process Loopback isolation.
- **True Streaming Translation, AI Prompt Studio & API Cost Tracker**: OpenAI/DeepSeek SSE streaming with `LocalAgreement` prefix locking, real-time token & equivalent cost tracking (Session / Today / Total + daily budget alerts), custom glossary (`Source=Target`), and one-click AI style preset generation.
- **Zero-Flicker Cinema Overlay & Auto EN/ZH UI**: Automatically switches to English on non-Chinese Windows (with live `EN / 中` toggle), dual-slot `Slide Up` / `Soft Fade` overlay, magnetic center snap, adjustable width/line/letter spacing, optional 3D-Speaker diarization, and opt-in history recording with TXT/CSV export.
- **Download**: Grab `ShunSheng-v2.0.0-win-x64-Setup.exe` (self-contained bilingual installer, creates a `ShunSheng` shortcut on English Windows) or `ShunSheng-v2.0.0-win-x64-Portable.zip` from [Releases](https://github.com/Feng-hua-A/ShunSheng/releases).
