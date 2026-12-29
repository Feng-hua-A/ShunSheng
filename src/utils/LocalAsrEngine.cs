using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SherpaOnnx;

namespace LiveCaptionsTranslator.utils
{
    public sealed class LocalAsrEngine : IDisposable
    {
        private const int TargetSampleRate = 16000;
        private const int VadWindowSize = 512;         // 32ms @ 16kHz
        private const int PreRollWindows = 12;         // 384ms 预录缓冲，绝不吞字头
        private const int PartialMinSamples = 20800;   // 1.3s 首次增量预解
        private const int PartialIntervalMs = 850;     // 850ms 刷新一次同传增量
        private const int PartialMaxSamples = TargetSampleRate * 5;
        private const float RawNoiseFloor = 0.00035f;  // 仅滤除绝对数字静音，完美兼容外置 USB DAC 低系统音量！
        private const float NormalizedMinRms = 0.010f; // AGC 归一化后的有效语音门限
        private static readonly Guid KsDataFormatSubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

        private static readonly Regex SpecialTagRegex = new(@"<\|[^|]+\|>", RegexOptions.Compiled);
        private static readonly Regex MultiSpaceRegex = new(@"\s{2,}", RegexOptions.Compiled);
        private static readonly HashSet<string> FillerWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "嗯", "呃", "啊", "哦", "唔", "哎", "噢", "诶", "uh", "um", "ah", "oh", "hmm", "hm", "mm"
        };

        private readonly object recognizerLock = new();
        private readonly object denoiserLock = new();
        private readonly object captureLock = new();
        private readonly ConcurrentQueue<float[]> audioQueue = new();
        private readonly AutoResetEvent audioSignal = new(false);
        private readonly SpeakerDiarizer speakerDiarizer = new();

        private WasapiLoopbackCapture? globalCapture;
        private ProcessLoopbackCapture? processCapture;
        private VoiceActivityDetector? vad;
        private OfflineRecognizer? recognizer;
        private VulkanWhisperRunner? vulkanRunner;
        private OfflineSpeechDenoiser? denoiser;
        private CancellationTokenSource? workerCts;
        private Task? workerTask;

        private string currentModelId = "SenseVoice";
        private string currentLanguage = "auto";
        private string currentAudioProcess = "";
        private string activeAudioLabel = "全部系统声音";
        private string activeComputeLabel = "CPU";
        private string currentAccelMode = "Auto";
        private string currentSelectedGpu = "Auto";
        private volatile bool isRunning = false;
        private volatile bool isPaused = false;
        private volatile bool enableLivePartial = true;
        private volatile bool enableDenoiser = true;
        private volatile bool enableSpeakerDiarization = false;

        // 实时自适应 AGC 状态 + 跨帧连续 4 阶巴特沃斯抗混叠低通滤波器（消除 48k/96k->16k 高频混叠杂波）
        private float agcSmoothGain = 1.0f;
        private AntiAliasFilter? antiAliasFilter;
        private int antiAliasFilterRate = 0;

        public bool IsRunning => isRunning;
        public bool IsPaused { get => isPaused; set => isPaused = value; }
        public bool EnableLivePartial { get => enableLivePartial; set => enableLivePartial = value; }
        public bool EnableDenoiser { get => enableDenoiser; set => enableDenoiser = value; }
        public bool EnableSpeakerDiarization
        {
            get => enableSpeakerDiarization;
            set
            {
                enableSpeakerDiarization = value;
                if (!value) speakerDiarizer.Reset();
            }
        }
        public long LastInferMs { get; private set; } = 0;
        public string LastError { get; private set; } = string.Empty;
        public string CurrentModelId => currentModelId;
        public string CurrentLanguage => currentLanguage;
        public string CurrentAudioProcess => currentAudioProcess;
        public string ActiveAudioLabel => activeAudioLabel;
        public string ActiveComputeLabel => activeComputeLabel;
        public bool IsDenoiserReady => denoiser != null;
        public bool IsSpeakerDiarizerReady => speakerDiarizer.IsReady;

        /// <summary>
        /// 识别到语音：(干净文本, 语种提示, 推理耗时ms, isFinal, speakerIndex 0..3, hasMultipleSpeakers)
        /// </summary>
        public event Action<string, string, long, bool, int, bool>? SegmentRecognized;
        public event Action<string>? StatusChanged;

        public static string GetModelsRoot()
        {
            string exeDir = GpuAccelerator.GetAppExeDirectory();
            string p0 = Path.Combine(exeDir, "models");
            if (Directory.Exists(p0)) return p0;
            string p1 = Path.Combine(AppContext.BaseDirectory, "models");
            if (Directory.Exists(p1)) return p1;
            return p0;
        }

        public static bool AreModelsAvailable(string modelId, out string detail)
        {
            string root = GetModelsRoot();
            string vadPath = Path.Combine(root, "silero_vad.onnx");
            if (!File.Exists(vadPath))
            {
                detail = $"缺少 VAD 模型：{vadPath}";
                return false;
            }
            if (!AsrModelCatalog.IsModelDownloaded(modelId))
            {
                detail = $"模型「{AsrModelCatalog.GetById(modelId).DisplayName}」尚未下载";
                return false;
            }
            detail = "就绪";
            return true;
        }

        public static bool AreModelsAvailable(out string detail) =>
            AreModelsAvailable("SenseVoice", out detail);

        public void ResetSpeakers() => speakerDiarizer.Reset();

        public bool Start(string modelId = "SenseVoice", string language = "auto", string audioProcess = "", bool denoiserOn = true,
            string acceleratorMode = "Auto", string selectedGpuName = "Auto")
        {
            Stop();
            currentModelId = string.IsNullOrWhiteSpace(modelId) ? "SenseVoice" : modelId;
            currentLanguage = NormalizeLangCode(language);
            currentAudioProcess = audioProcess ?? "";
            currentAccelMode = string.IsNullOrWhiteSpace(acceleratorMode) ? "Auto" : acceleratorMode;
            currentSelectedGpu = string.IsNullOrWhiteSpace(selectedGpuName) ? "Auto" : selectedGpuName;
            enableDenoiser = denoiserOn;
            agcSmoothGain = 1.0f;
            antiAliasFilter = null;
            antiAliasFilterRate = 0;
            LastError = string.Empty;

            if (!AreModelsAvailable(currentModelId, out string msg) &&
                !(string.Equals(currentModelId, "WhisperTurbo", StringComparison.OrdinalIgnoreCase) && VulkanWhisperRunner.IsGgmlModelDownloaded() && GpuAccelerator.IsVulkanRuntimeInstalled()))
            {
                LastError = msg;
                StatusChanged?.Invoke(msg);
                return false;
            }

            try
            {
                InitModels(currentModelId, currentLanguage);
                StartAudioCapture(currentAudioProcess);

                workerCts = new CancellationTokenSource();
                isRunning = true;
                workerTask = Task.Run(() => ProcessLoop(workerCts.Token));
                StatusChanged?.Invoke($"本地引擎已就绪：{AsrModelCatalog.GetById(currentModelId).DisplayName}");
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                StatusChanged?.Invoke($"本地引擎启动失败：{ex.Message}");
                Stop();
                return false;
            }
        }

        public void SetLanguage(string language)
        {
            string norm = NormalizeLangCode(language);
            if (string.Equals(currentLanguage, norm, StringComparison.OrdinalIgnoreCase))
                return;
            currentLanguage = norm;
            if (!isRunning) return;

            Task.Run(() =>
            {
                try
                {
                    lock (recognizerLock)
                    {
                        var (backend, targetGpu, _) = GpuAccelerator.ResolveEffectiveBackend(currentAccelMode, currentSelectedGpu, currentModelId);
                        if (backend == "vulkan" && string.Equals(currentModelId, "WhisperTurbo", StringComparison.OrdinalIgnoreCase) &&
                            VulkanWhisperRunner.IsGgmlModelDownloaded())
                        {
                            var oldV = vulkanRunner;
                            var vr = new VulkanWhisperRunner();
                            if (vr.Initialize(currentLanguage, targetGpu?.DxgiIndex ?? 0))
                            {
                                vulkanRunner = vr;
                                oldV?.Dispose();
                                activeComputeLabel = "Vulkan";
                            }
                            else
                            {
                                vr.Dispose();
                            }
                        }
                        else
                        {
                            var old = recognizer;
                            string prov = backend == "cuda" ? "cuda" : "cpu";
                            try
                            {
                                recognizer = CreateRecognizer(currentModelId, currentLanguage, prov);
                                activeComputeLabel = prov == "cuda" ? "CUDA" : "CPU";
                            }
                            catch
                            {
                                recognizer = CreateRecognizer(currentModelId, currentLanguage, "cpu");
                                activeComputeLabel = "CPU";
                            }
                            old?.Dispose();
                        }
                    }
                    StatusChanged?.Invoke($"本地听写语种已切换：{currentLanguage}");
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
            });
        }

        public void SetAudioSource(string processName)
        {
            currentAudioProcess = processName ?? "";
            agcSmoothGain = 1.0f;
            speakerDiarizer.Reset();
            if (!isRunning) return;

            Task.Run(() =>
            {
                try
                {
                    StartAudioCapture(currentAudioProcess);
                    StatusChanged?.Invoke($"声源已切换：{activeAudioLabel}");
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    StatusChanged?.Invoke($"切换声源失败：{ex.Message}");
                }
            });
        }

        private void InitModels(string modelId, string language)
        {
            string root = GetModelsRoot();
            string vadPath = Path.Combine(root, "silero_vad.onnx");

            // 精准平衡断句参数：0.36s 停顿防把完整长句拦腰斩断丢上下文，最长 5.2s 完整保留语境
            var vadCfg = new VadModelConfig();
            vadCfg.SileroVad.Model = vadPath;
            vadCfg.SileroVad.Threshold = 0.40f;
            vadCfg.SileroVad.MinSilenceDuration = 0.36f;
            vadCfg.SileroVad.MinSpeechDuration = 0.20f;
            vadCfg.SileroVad.MaxSpeechDuration = 5.2f;
            vadCfg.SileroVad.WindowSize = VadWindowSize;
            vadCfg.SampleRate = TargetSampleRate;
            vadCfg.NumThreads = 1;
            vadCfg.Provider = "cpu";
            vadCfg.Debug = 0;

            vad = new VoiceActivityDetector(vadCfg, 30.0f);

            // 初始化 3D-Speaker 实时声纹区分模型
            speakerDiarizer.Initialize(root);

            // 初始化 GTCRN 神经语音降噪器
            lock (denoiserLock)
            {
                denoiser?.Dispose();
                denoiser = null;
                string gtPath = Path.Combine(root, "gtcrn_simple.onnx");
                if (File.Exists(gtPath))
                {
                    try
                    {
                        var dCfg = new OfflineSpeechDenoiserConfig();
                        dCfg.Model.Gtcrn.Model = gtPath;
                        dCfg.Model.NumThreads = 2;
                        dCfg.Model.Provider = "cpu";
                        dCfg.Model.Debug = 0;
                        denoiser = new OfflineSpeechDenoiser(dCfg);
                    }
                    catch { denoiser = null; }
                }
            }

            lock (recognizerLock)
            {
                recognizer?.Dispose();
                recognizer = null;
                vulkanRunner?.Dispose();
                vulkanRunner = null;

                var (backend, targetGpu, _) = GpuAccelerator.ResolveEffectiveBackend(currentAccelMode, currentSelectedGpu, modelId);

                // 1) 若命中全品牌 Vulkan GPU 后端（AMD / Intel / NVIDIA）且 GGML Turbo 权重就绪
                if (backend == "vulkan" && string.Equals(modelId, "WhisperTurbo", StringComparison.OrdinalIgnoreCase) &&
                    VulkanWhisperRunner.IsGgmlModelDownloaded())
                {
                    var vr = new VulkanWhisperRunner();
                    if (vr.Initialize(language, targetGpu?.DxgiIndex ?? 0))
                    {
                        vulkanRunner = vr;
                        activeComputeLabel = "Vulkan";
                        return;
                    }
                    vr.Dispose();
                }

                // 2) NVIDIA CUDA 后端（覆盖 SenseVoice / Paraformer / FireRedASR2 / Whisper 全系）
                if (backend == "cuda")
                {
                    try
                    {
                        recognizer = CreateRecognizer(modelId, language, provider: "cuda");
                        activeComputeLabel = "CUDA";
                        return;
                    }
                    catch (Exception ex)
                    {
                        LastError = $"CUDA 启动回退 CPU: {ex.Message}";
                    }
                }

                // 3) CPU 极速稳定后端（AVX2 / AVX-512）
                recognizer = CreateRecognizer(modelId, language, provider: "cpu");
                activeComputeLabel = "CPU";
            }
        }

        private static OfflineRecognizer CreateRecognizer(string modelId, string language, string provider = "cpu")
        {
            string modelDir = AsrModelCatalog.GetModelDir(modelId);
            int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);

            var cfg = new OfflineRecognizerConfig();
            cfg.FeatConfig.SampleRate = TargetSampleRate;
            cfg.FeatConfig.FeatureDim = 80;
            cfg.ModelConfig.NumThreads = provider == "cuda" ? 2 : threads;
            cfg.ModelConfig.Provider = provider;
            cfg.ModelConfig.Debug = 0;
            cfg.DecodingMethod = "greedy_search";

            if (string.Equals(modelId, "ParaformerZh", StringComparison.OrdinalIgnoreCase))
            {
                string int8 = Path.Combine(modelDir, "model.int8.onnx");
                string fp32 = Path.Combine(modelDir, "model.onnx");
                cfg.ModelConfig.Paraformer.Model = File.Exists(int8) ? int8 : fp32;
                cfg.ModelConfig.Tokens = Path.Combine(modelDir, "tokens.txt");
            }
            else if (string.Equals(modelId, "FireRedAsr2Ctc", StringComparison.OrdinalIgnoreCase))
            {
                string onnx = Directory.EnumerateFiles(modelDir, "*.onnx", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => new FileInfo(f).Length)
                    .FirstOrDefault() ?? Path.Combine(modelDir, "model.int8.onnx");
                cfg.ModelConfig.FireRedAsrCtc.Model = onnx;
                cfg.ModelConfig.Tokens = Path.Combine(modelDir, "tokens.txt");
            }
            else if (string.Equals(modelId, "WhisperDistilEn", StringComparison.OrdinalIgnoreCase))
            {
                cfg.ModelConfig.Whisper.Encoder = Path.Combine(modelDir, "distil-large-v3.5-encoder.int8.onnx");
                cfg.ModelConfig.Whisper.Decoder = Path.Combine(modelDir, "distil-large-v3.5-decoder.int8.onnx");
                cfg.ModelConfig.Whisper.Language = "en";
                cfg.ModelConfig.Whisper.Task = "transcribe";
                cfg.ModelConfig.Tokens = Path.Combine(modelDir, "distil-large-v3.5-tokens.txt");
            }
            else if (string.Equals(modelId, "WhisperTurbo", StringComparison.OrdinalIgnoreCase))
            {
                cfg.ModelConfig.Whisper.Encoder = Path.Combine(modelDir, "turbo-encoder.int8.onnx");
                cfg.ModelConfig.Whisper.Decoder = Path.Combine(modelDir, "turbo-decoder.int8.onnx");
                cfg.ModelConfig.Whisper.Language = language == "auto" ? "" : language;
                cfg.ModelConfig.Whisper.Task = "transcribe";
                cfg.ModelConfig.Tokens = Path.Combine(modelDir, "turbo-tokens.txt");
            }
            else
            {
                string int8 = Path.Combine(modelDir, "model.int8.onnx");
                string fp32 = Path.Combine(modelDir, "model.onnx");
                cfg.ModelConfig.SenseVoice.Model = File.Exists(int8) ? int8 : fp32;
                cfg.ModelConfig.SenseVoice.Language = language == "auto" ? "" : language;
                cfg.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
                cfg.ModelConfig.Tokens = Path.Combine(modelDir, "tokens.txt");
            }

            return new OfflineRecognizer(cfg);
        }

        private void StopCaptureOnly()
        {
            lock (captureLock)
            {
                try { processCapture?.StopRecording(); } catch { }
                try { processCapture?.Dispose(); } catch { }
                processCapture = null;

                try { globalCapture?.StopRecording(); } catch { }
                try { globalCapture?.Dispose(); } catch { }
                globalCapture = null;
            }
        }

        private void StartAudioCapture(string targetProcessName)
        {
            StopCaptureOnly();

            lock (captureLock)
            {
                if (!string.IsNullOrWhiteSpace(targetProcessName))
                {
                    int pid = ProcessLoopbackCapture.ResolveTargetPid(targetProcessName);
                    if (pid > 0)
                    {
                        try
                        {
                            var pc = new ProcessLoopbackCapture(pid);
                            pc.SamplesAvailable += samples =>
                            {
                                if (!isRunning || isPaused || samples == null || samples.Length == 0) return;
                                audioQueue.Enqueue(samples);
                                audioSignal.Set();
                            };
                            pc.RecordingStopped += ex =>
                            {
                                if (ex != null) LastError = ex.Message;
                                if (isRunning)
                                {
                                    Task.Run(async () =>
                                    {
                                        await Task.Delay(1000);
                                        if (isRunning) StartAudioCapture(currentAudioProcess);
                                    });
                                }
                            };
                            pc.StartRecording();
                            processCapture = pc;
                            activeAudioLabel = $"独占：{targetProcessName}";
                            return;
                        }
                        catch (Exception ex)
                        {
                            LastError = $"进程独占抓音失败({ex.Message})，已回退全局声卡";
                        }
                    }
                    else
                    {
                        LastError = $"未检测到「{targetProcessName}」正在运行，暂时抓取全部系统声音";
                    }
                }

                // 全局声卡环回捕获（优先取 Multimedia 默认播放设备，兼容 TOPPING USB DAC 等 WaveFormatExtensible 32-bit Float / 24-bit / 32-bit PCM + 低系统音量！）
                WasapiLoopbackCapture gc;
                try
                {
                    using var enumerator = new MMDeviceEnumerator();
                    var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    gc = new WasapiLoopbackCapture(device);
                }
                catch
                {
                    gc = new WasapiLoopbackCapture();
                }

                var fmt = gc.WaveFormat;
                int srcRate = fmt.SampleRate;
                int channels = fmt.Channels;
                bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                               (fmt is WaveFormatExtensible wfe && wfe.SubFormat == KsDataFormatSubtypeIeeeFloat);
                int bytesPerSample = fmt.BitsPerSample / 8;

                gc.DataAvailable += (s, e) =>
                {
                    if (!isRunning || isPaused || e.BytesRecorded <= 0) return;

                    int frameBytes = channels * bytesPerSample;
                    int frameCount = e.BytesRecorded / frameBytes;
                    if (frameCount <= 0) return;

                    float[] mono = new float[frameCount];
                    if (isFloat && bytesPerSample == 4)
                    {
                        for (int i = 0; i < frameCount; i++)
                        {
                            float sum = 0f;
                            int baseOff = i * frameBytes;
                            for (int ch = 0; ch < channels; ch++)
                                sum += BitConverter.ToSingle(e.Buffer, baseOff + ch * 4);
                            mono[i] = sum / channels;
                        }
                    }
                    else if (bytesPerSample == 4)
                    {
                        for (int i = 0; i < frameCount; i++)
                        {
                            float sum = 0f;
                            int baseOff = i * frameBytes;
                            for (int ch = 0; ch < channels; ch++)
                                sum += BitConverter.ToInt32(e.Buffer, baseOff + ch * 4) / 2147483648f;
                            mono[i] = sum / channels;
                        }
                    }
                    else if (bytesPerSample == 3)
                    {
                        for (int i = 0; i < frameCount; i++)
                        {
                            float sum = 0f;
                            int baseOff = i * frameBytes;
                            for (int ch = 0; ch < channels; ch++)
                            {
                                int o = baseOff + ch * 3;
                                int val = (e.Buffer[o] << 8) | (e.Buffer[o + 1] << 16) | (e.Buffer[o + 2] << 24);
                                sum += val / 2147483648f;
                            }
                            mono[i] = sum / channels;
                        }
                    }
                    else if (bytesPerSample == 2)
                    {
                        for (int i = 0; i < frameCount; i++)
                        {
                            float sum = 0f;
                            int baseOff = i * frameBytes;
                            for (int ch = 0; ch < channels; ch++)
                                sum += BitConverter.ToInt16(e.Buffer, baseOff + ch * 2) / 32768f;
                            mono[i] = sum / channels;
                        }
                    }
                    else
                    {
                        return;
                    }

                    float[] resampled = srcRate == TargetSampleRate
                        ? mono
                        : DownsampleWithAntiAlias(mono, srcRate, TargetSampleRate);

                    if (resampled.Length > 0)
                    {
                        audioQueue.Enqueue(resampled);
                        audioSignal.Set();
                    }
                };

                gc.RecordingStopped += (s, e) =>
                {
                    if (e.Exception != null)
                        LastError = e.Exception.Message;
                    if (isRunning)
                    {
                        Task.Run(async () =>
                        {
                            await Task.Delay(800);
                            if (!isRunning) return;
                            try
                            {
                                StartAudioCapture(currentAudioProcess);
                                StatusChanged?.Invoke("音频设备已自动重连");
                            }
                            catch (Exception ex)
                            {
                                LastError = ex.Message;
                            }
                        });
                    }
                };

                gc.StartRecording();
                globalCapture = gc;
                activeAudioLabel = "全部系统声音";
            }
        }

        /// <summary>
        /// 4 阶级联巴特沃斯低通滤波器（7200Hz 截止）：
        /// 48kHz/96kHz/192kHz 高采样声卡降采样到 16kHz 前必须滤除奈奎斯特以上高频，彻底消除频谱混叠杂波！
        /// </summary>
        private sealed class AntiAliasFilter
        {
            private readonly double b0, b1, b2, a1, a2;
            private double z1a, z2a, z1b, z2b;

            public AntiAliasFilter(int sampleRate, double cutoffHz = 7200.0)
            {
                double fc = Math.Clamp(cutoffHz, 1000.0, sampleRate * 0.44);
                double k = Math.Tan(Math.PI * fc / sampleRate);
                double q = 0.7071067811865476;
                double norm = 1.0 / (1.0 + k / q + k * k);
                b0 = k * k * norm;
                b1 = 2.0 * b0;
                b2 = b0;
                a1 = 2.0 * (k * k - 1.0) * norm;
                a2 = (1.0 - k / q + k * k) * norm;
            }

            public void ProcessInPlace(float[] data)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    double x = data[i];
                    // Stage 1
                    double y1 = b0 * x + z1a;
                    z1a = b1 * x - a1 * y1 + z2a;
                    z2a = b2 * x - a2 * y1;
                    // Stage 2 (4th-order steep roll-off)
                    double y2 = b0 * y1 + z1b;
                    z1b = b1 * y1 - a1 * y2 + z2b;
                    z2b = b2 * y1 - a2 * y2;
                    data[i] = (float)y2;
                }
            }
        }

        private float[] DownsampleWithAntiAlias(float[] input, int srcRate, int dstRate)
        {
            if (srcRate > dstRate)
            {
                if (antiAliasFilter == null || antiAliasFilterRate != srcRate)
                {
                    antiAliasFilter = new AntiAliasFilter(srcRate, dstRate * 0.45);
                    antiAliasFilterRate = srcRate;
                }
                antiAliasFilter.ProcessInPlace(input);
            }
            return LinearResample(input, srcRate, dstRate);
        }

        /// <summary>
        /// 喂给 ASR 编码器前的黄金预处理：整段统一能量归一化 + 前后各补 160ms 纯静音留白，显著降低句首吞字和句尾截断。
        /// </summary>
        private static float[] PreparePcmForAsr(float[] samples, int sampleRate)
        {
            if (samples.Length == 0) return samples;
            int pad = Math.Max(1600, sampleRate * 16 / 100); // 160ms 静音边距

            float peak = 0f;
            double sqSum = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                float a = MathF.Abs(samples[i]);
                if (a > peak) peak = a;
                sqSum += samples[i] * samples[i];
            }
            float rms = (float)Math.Sqrt(sqSum / samples.Length);

            float gain = 1.0f;
            if (rms > 0.002f)
            {
                gain = Math.Clamp(0.11f / rms, 0.6f, 6.0f);
                if (peak * gain > 0.90f)
                    gain = 0.90f / peak;
            }

            float[] padded = new float[samples.Length + pad * 2];
            for (int i = 0; i < samples.Length; i++)
                padded[pad + i] = Math.Clamp(samples[i] * gain, -0.95f, 0.95f);
            return padded;
        }

        private static float[] LinearResample(float[] input, int srcRate, int dstRate)
        {
            double ratio = (double)dstRate / srcRate;
            int outLen = Math.Max(1, (int)Math.Round(input.Length * ratio));
            float[] output = new float[outLen];
            double step = (double)srcRate / dstRate;

            for (int i = 0; i < outLen; i++)
            {
                double srcIdx = i * step;
                int idx0 = (int)srcIdx;
                int idx1 = Math.Min(idx0 + 1, input.Length - 1);
                float frac = (float)(srcIdx - idx0);
                output[i] = input[idx0] * (1f - frac) + input[idx1] * frac;
            }
            return output;
        }

        private static float ComputeRms(float[] samples)
        {
            if (samples.Length == 0) return 0f;
            double sum = 0;
            for (int i = 0; i < samples.Length; i++)
                sum += samples[i] * samples[i];
            return (float)Math.Sqrt(sum / samples.Length);
        }

        /// <summary>
        /// 实时自适应自动增益 (AGC)：
        /// 针对外置 USB DAC（如 TOPPING）Windows 系统音量调得很低（如 5%~15%，Peak 仅 0.02~0.04）的场景，
        /// 平滑把正常人声抬升到 Silero VAD / GTCRN / SenseVoice 的标准黄金电平（Target RMS ~0.09），绝不放大小底噪！
        /// </summary>
        private void ApplyAdaptiveAgcInPlace(float[] frame)
        {
            float peak = 0f;
            double sqSum = 0;
            for (int i = 0; i < frame.Length; i++)
            {
                float a = MathF.Abs(frame[i]);
                if (a > peak) peak = a;
                sqSum += frame[i] * frame[i];
            }
            float rms = (float)Math.Sqrt(sqSum / Math.Max(1, frame.Length));

            // 纯数字静音或极微弱本底噪声不放大
            if (rms < RawNoiseFloor)
                return;

            float desiredGain = Math.Clamp(0.09f / Math.Max(rms, 0.0015f), 1.0f, 22.0f);
            // 防止单帧峰值超载削波
            if (peak * desiredGain > 0.88f)
                desiredGain = Math.Max(1.0f, 0.88f / peak);

            // 快速拉升起音 + 平滑防爆音，保证外置 DAC 低音量第一字就不吞字头
            float coeff = desiredGain < agcSmoothGain ? 0.45f : 0.38f;
            agcSmoothGain = agcSmoothGain * (1f - coeff) + desiredGain * coeff;

            if (agcSmoothGain > 1.05f)
            {
                for (int i = 0; i < frame.Length; i++)
                    frame[i] = Math.Clamp(frame[i] * agcSmoothGain, -0.95f, 0.95f);
            }
        }

        private void ProcessLoop(CancellationToken token)
        {
            var pendingPcm = new List<float>(4096);
            var preRollQueue = new Queue<float[]>(PreRollWindows + 2);
            var liveSpeechBuf = new List<float>(TargetSampleRate * 5);
            float[] windowBuf = new float[VadWindowSize];
            float[] silenceBuf = new float[VadWindowSize];

            long lastAudioTick = Environment.TickCount64;
            long lastPartialTick = 0;
            string lastPartialText = string.Empty;
            bool wasSpeaking = false;
            bool flushedCurrentSilence = true;

            while (!token.IsCancellationRequested)
            {
                audioSignal.WaitOne(35);
                if (token.IsCancellationRequested) break;

                bool gotAudio = false;
                while (audioQueue.TryDequeue(out float[]? chunk))
                {
                    if (chunk != null && chunk.Length > 0)
                    {
                        pendingPcm.AddRange(chunk);
                        gotAudio = true;
                    }
                }

                if (gotAudio)
                {
                    lastAudioTick = Environment.TickCount64;
                    flushedCurrentSilence = false;
                }

                if (vad == null)
                    continue;

                int offset = 0;
                while (offset + VadWindowSize <= pendingPcm.Count)
                {
                    pendingPcm.CopyTo(offset, windowBuf, 0, VadWindowSize);
                    offset += VadWindowSize;

                    // 先过自适应 AGC，让外置 DAC 低系统音量也能 100% 被 Silero VAD 精准捕获！
                    ApplyAdaptiveAgcInPlace(windowBuf);
                    vad.AcceptWaveform(windowBuf);

                    bool speaking = vad.IsSpeechDetected();
                    if (speaking)
                    {
                        if (!wasSpeaking)
                        {
                            liveSpeechBuf.Clear();
                            foreach (var preWin in preRollQueue)
                                liveSpeechBuf.AddRange(preWin);
                            preRollQueue.Clear();
                        }

                        liveSpeechBuf.AddRange(windowBuf);
                        if (liveSpeechBuf.Count > PartialMaxSamples)
                            liveSpeechBuf.RemoveRange(0, liveSpeechBuf.Count - PartialMaxSamples);
                    }
                    else
                    {
                        var copy = new float[VadWindowSize];
                        Array.Copy(windowBuf, copy, VadWindowSize);
                        preRollQueue.Enqueue(copy);
                        while (preRollQueue.Count > PreRollWindows)
                            preRollQueue.Dequeue();
                    }
                    wasSpeaking = speaking;

                    if (DrainVadSegments())
                    {
                        liveSpeechBuf.Clear();
                        lastPartialText = string.Empty;
                        lastPartialTick = Environment.TickCount64;
                        wasSpeaking = false;
                    }
                    else if (enableLivePartial && speaking && liveSpeechBuf.Count >= PartialMinSamples)
                    {
                        long now = Environment.TickCount64;
                        int minGap = currentModelId.StartsWith("Whisper", StringComparison.OrdinalIgnoreCase)
                            ? 1400
                            : PartialIntervalMs;
                        if (now - lastPartialTick >= minGap)
                        {
                            lastPartialTick = now;
                            float[] snap = liveSpeechBuf.ToArray();
                            if (ComputeRms(snap) >= NormalizedMinRms)
                            {
                                string partial = DecodeSamples(snap, isFinal: false, out long ms, out int spkIdx);
                                if (!string.IsNullOrWhiteSpace(partial) &&
                                    !string.Equals(partial, lastPartialText, StringComparison.Ordinal))
                                {
                                    lastPartialText = partial;
                                    SegmentRecognized?.Invoke(partial, currentLanguage, ms, false, spkIdx, speakerDiarizer.HasMultipleSpeakers);
                                }
                            }
                        }
                    }
                }

                if (offset > 0)
                {
                    if (offset == pendingPcm.Count) pendingPcm.Clear();
                    else pendingPcm.RemoveRange(0, offset);
                }

                if (!flushedCurrentSilence && Environment.TickCount64 - lastAudioTick >= 280)
                {
                    if (pendingPcm.Count > 0)
                    {
                        Array.Clear(windowBuf, 0, VadWindowSize);
                        pendingPcm.CopyTo(0, windowBuf, 0, Math.Min(pendingPcm.Count, VadWindowSize));
                        pendingPcm.Clear();
                        ApplyAdaptiveAgcInPlace(windowBuf);
                        vad.AcceptWaveform(windowBuf);
                    }
                    for (int i = 0; i < 12; i++)
                        vad.AcceptWaveform(silenceBuf);
                    vad.Flush();
                    if (DrainVadSegments())
                    {
                        liveSpeechBuf.Clear();
                        lastPartialText = string.Empty;
                    }
                    wasSpeaking = false;
                    flushedCurrentSilence = true;
                }
            }
        }

        private bool DrainVadSegments()
        {
            if (vad == null) return false;
            bool emittedAny = false;
            while (!vad.IsEmpty())
            {
                var seg = vad.Front();
                float[] samples = seg.Samples;
                vad.Pop();

                if (samples != null && samples.Length >= TargetSampleRate / 5 && ComputeRms(samples) >= NormalizedMinRms)
                {
                    string cleaned = DecodeSamples(samples, isFinal: true, out long elapsed, out int spkIdx);
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        SegmentRecognized?.Invoke(cleaned, currentLanguage, elapsed, true, spkIdx, speakerDiarizer.HasMultipleSpeakers);
                        emittedAny = true;
                    }
                }
            }
            return emittedAny;
        }

        private string DecodeSamples(float[] samples, bool isFinal, out long elapsed, out int speakerIndex)
        {
            elapsed = 0;
            speakerIndex = 0;
            try
            {
                float[] inputPcm = samples;
                int inputRate = TargetSampleRate;

                if (enableDenoiser)
                {
                    lock (denoiserLock)
                    {
                        if (denoiser != null)
                        {
                            var denoised = denoiser.Run(samples, TargetSampleRate);
                            try
                            {
                                if (denoised?.Samples != null && denoised.Samples.Length > 0)
                                {
                                    inputPcm = denoised.Samples;
                                    inputRate = denoised.SampleRate > 0 ? denoised.SampleRate : TargetSampleRate;
                                }
                            }
                            finally
                            {
                                denoised?.Dispose();
                            }
                        }
                    }
                }

                // 实时声纹说话人区分（仅在用户开启「多人区分」时运行）：
                // 若背景枪声/BGM 导致降噪前后能量比过大，判定为高噪片段，只读匹配绝不新建假人！
                if (enableSpeakerDiarization)
                {
                    bool allowMutate = isFinal;
                    if (allowMutate && inputPcm != samples)
                    {
                        float rawRms = ComputeRms(samples);
                        float cleanRms = ComputeRms(inputPcm);
                        // 若超过 45% 能量是背景噪声/枪声，不建新说话人防误拆
                        if (rawRms > 0.001f && (cleanRms / rawRms) < 0.55f)
                            allowMutate = false;
                    }
                    speakerIndex = speakerDiarizer.IdentifySpeaker(samples, TargetSampleRate, allowCreateAndUpdate: allowMutate);
                }
                else
                {
                    speakerIndex = 0;
                }

                // 整段统一能量归一化 + 前后 160ms 静音 Padding（彻底防吞字头与截字尾）
                float[] preparedPcm = PreparePcmForAsr(inputPcm, inputRate);

                string rawText;
                lock (recognizerLock)
                {
                    if (vulkanRunner != null && vulkanRunner.IsReady && inputRate == TargetSampleRate)
                    {
                        rawText = vulkanRunner.Decode(preparedPcm, out elapsed);
                    }
                    else
                    {
                        if (recognizer == null) return string.Empty;
                        var sw = Stopwatch.StartNew();
                        using var stream = recognizer.CreateStream();
                        stream.AcceptWaveform(inputRate, preparedPcm);
                        recognizer.Decode(stream);
                        rawText = stream.Result.Text ?? string.Empty;
                        sw.Stop();
                        elapsed = sw.ElapsedMilliseconds;
                    }
                }

                LastInferMs = elapsed;
                return CleanSenseVoiceText(rawText);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return string.Empty;
            }
        }

        public static string CleanSenseVoiceText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = SpecialTagRegex.Replace(raw, " ");
            s = MultiSpaceRegex.Replace(s, " ").Trim();
            string bare = s.Trim('。', '，', ',', '.', '!', '?', '！', '？', '、', ' ');
            if (string.IsNullOrEmpty(bare) || FillerWords.Contains(bare))
                return string.Empty;
            foreach (char c in bare)
            {
                if (char.IsLetterOrDigit(c))
                    return s;
            }
            return string.Empty;
        }

        public static string NormalizeLangCode(string? lang)
        {
            if (string.IsNullOrWhiteSpace(lang)) return "auto";
            string lower = lang.Trim().ToLowerInvariant();
            if (lower.StartsWith("en")) return "en";
            if (lower.StartsWith("ja")) return "ja";
            if (lower.StartsWith("ko")) return "ko";
            if (lower.StartsWith("zh")) return "zh";
            if (lower.StartsWith("yue")) return "yue";
            return "auto";
        }

        public void Stop()
        {
            isRunning = false;
            try { workerCts?.Cancel(); } catch { }
            try { audioSignal.Set(); } catch { }
            StopCaptureOnly();

            try { workerTask?.Wait(500); } catch { }
            workerTask = null;
            workerCts?.Dispose();
            workerCts = null;

            while (audioQueue.TryDequeue(out _)) { }

            try { vad?.Dispose(); } catch { }
            vad = null;

            lock (denoiserLock)
            {
                try { denoiser?.Dispose(); } catch { }
                denoiser = null;
            }

            lock (recognizerLock)
            {
                try { recognizer?.Dispose(); } catch { }
                recognizer = null;
                try { vulkanRunner?.Dispose(); } catch { }
                vulkanRunner = null;
            }
        }

        public void Dispose()
        {
            Stop();
            speakerDiarizer.Dispose();
            audioSignal.Dispose();
        }
    }
}
