# 瞬声同译 · ShunSheng

<p align="center">
  <img src="docs/logo.png" width="128" height="128" alt="ShunSheng Logo" />
</p>

<p align="center">
  <b>Low-Latency Local Speech Recognition & Real-Time Subtitle Translator for Windows</b><br/>
  <b>极速本地听写 · 真流式同声传译 · 影院级桌面悬浮字幕</b>
</p>

---

## Origin & Attribution / 开源溯源与改良声明

> **Transparency Statement / 声明**：
> **ShunSheng (瞬声同译)** is an **enhanced derivative & deeply refactored fork** originally based on [SakiRinn/LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator) under the **Apache License 2.0**.
>
> We fully respect and credit the original author (`SakiRinn` and contributors) for the initial architecture inspiration and early utility foundation. This project is **not** a re-skinned copy—over 80% of the core pipeline and UI has been rebuilt from the ground up to solve real-world latency, audio capture, multi-speaker, and visual UX pain points. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) for complete attribution.
>
> **中文说明**：**瞬声同译（ShunSheng）** 是在开源项目 [LiveCaptions-Translator](https://github.com/SakiRinn/LiveCaptions-Translator)（Apache License 2.0，原作者 SakiRinn 及贡献者）基础上进行深度重构与架构升级的**开源改良版本**。我们完整保留上游 Apache-2.0 协议与版权归属声明，并在本地推理引擎、声卡捕获、流式翻译与桌面 UI 交互上进行了大规模重写与功能创新。

---

## Key Upgrades Over Upstream / 核心重构与新增特性

1. **Native Local Multi-Model ASR Pipeline (Zero VRAM, No Windows LiveCaptions Black Bar Required)**
   - Integrated `sherpa-onnx` + `Silero VAD` + `GTCRN` neural speech denoiser running directly on CPU (Intel & AMD x64, 20–50ms inference on modern CPUs with SenseVoice-Small INT8).
   - One-click downloadable model library: **SenseVoice-Small** (ZH/EN/JA/KO ultra-fast), **Whisper Distil-Large-v3.5** (English pro), **Whisper Large-v3-Turbo** (99-language flagship), plus Windows LiveCaptions fallback.
2. **External USB DAC & Per-App Audio Isolation**
   - Full `WASAPI` `WaveFormatExtensible` (32-bit Float / 32-bit PCM / 24-bit / 16-bit) support + real-time **Adaptive AGC** so low Windows software volume on external USB DACs (e.g. TOPPING DAC) captures effortlessly.
   - Windows 11 **Process Loopback Capture**: lock audio capture to a single browser/video player, isolating WeChat/Discord/system notification noise.
3. **True Streaming Translation + LocalAgreement + AI Prompt Studio**
   - Native OpenAI / DeepSeek SSE streaming with `LocalAgreement` prefix locking to prevent mid-sentence rewrite flicker.
   - **AI Style Preset Generator**: describe any scenario/genre in one sentence (e.g., FPS esports, stand-up comedy, tech review) and let your connected LLM API auto-generate and save reusable subtitle prompts.
   - Custom **Glossary (`Source=Target`)** auto-injection for consistent character & domain names.
4. **Optional Multi-Speaker Diarization (3D-Speaker CampPlus)**
   - Toggleable `Multi-Speaker` + `Speaker Colors` + `Reset Voices` controls with SNR noise gating against BGM/gunfire false splits.
5. **Ground-Up Modern Bilingual WPF UI (Auto ZH/EN + Dark/Light Themes)**
   - Frameless modern UI with Dark / Light / Follow-System themes, spotlight hover cards, and spring-animated segmented navigation.
   - Auto-detects OS UI language (Chinese on ZH Windows, English on non-ZH Windows) with one-click live `EN / 中文` toggle.
   - Zero-flicker dual-slot desktop overlay (`Previous` + `Current` turns), cinema entrance effects (`Slide Up` / `Soft Fade` / `None`), magnetic horizontal center snap, adjustable width / line spacing / letter spacing / outline / click-through lock.
   - Privacy-first **opt-in history recording** (paused by default with zero disk writes; start/pause recording anytime for simultaneous interpretation archiving and export to **TXT** or **CSV**).

---

## Hardware Compatibility / 硬件兼容性

- **Windows x64 (Intel & AMD CPUs)**: Native out-of-the-box (`win-x64`).
- **Windows on ARM64 (Qualcomm Snapdragon X Elite/Plus)**: Supported by building with `-r win-arm64` (`sherpa-onnx` includes native `win-arm64` binaries).
- **Zero GPU VRAM required**: Runs completely on CPU so it never competes with games or 4K hardware video decoding.

---

## Build from Source / 从源码编译

Prerequisites: **.NET 8.0 SDK (Windows x64)**

```powershell
dotnet publish LiveCaptionsTranslator.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ./publish
```

Place `silero_vad.onnx`, `gtcrn_simple.onnx`, `speaker_embedding.onnx`, and `sense-voice/` weights under `./models/` next to `ShunSheng.exe` (additional Whisper models can be downloaded in-app via **Engine → Local ASR Model Library**).

---

## License / 开源协议

Licensed under the **Apache License 2.0** — see [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
