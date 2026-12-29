using System.Diagnostics;
using System.IO;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// 全品牌显卡（AMD 独显/核显、Intel Arc/核显、NVIDIA）Vulkan GPU 推理引擎：
    /// 依托 Whisper.net + ggml-vulkan-whisper.dll，按 DXGI 序号精准锁定用户选定的独立显卡，避开核显误跑。
    /// </summary>
    public sealed class VulkanWhisperRunner : IDisposable
    {
        private readonly object syncLock = new();
        private readonly StringBuilder decodeBuffer = new();
        private WhisperFactory? factory;
        private WhisperProcessor? processor;
        private string loadedModelPath = string.Empty;
        private string loadedLanguage = "auto";
        private int loadedGpuDevice = -1;
        private static bool libraryConfigured = false;

        public bool IsReady => processor != null;
        public string LastError { get; private set; } = string.Empty;

        public static string GetGgmlTurboModelPath() =>
            Path.Combine(LocalAsrEngine.GetModelsRoot(), "whisper-turbo-vulkan", "ggml-large-v3-turbo-q5_0.bin");

        public static bool IsGgmlModelDownloaded()
        {
            string p = GetGgmlTurboModelPath();
            return File.Exists(p) && new FileInfo(p).Length > 10 * 1024 * 1024;
        }

        public bool Initialize(string language, int dxgiDeviceIndex)
        {
            lock (syncLock)
            {
                DisposeUnsafe();
                LastError = string.Empty;

                if (!GpuAccelerator.IsVulkanRuntimeInstalled())
                {
                    LastError = "未安装 Vulkan GPU 运行时";
                    return false;
                }

                string modelPath = GetGgmlTurboModelPath();
                if (!IsGgmlModelDownloaded())
                {
                    LastError = "未下载 Vulkan 版 Whisper Turbo 权重";
                    return false;
                }

                try
                {
                    if (!libraryConfigured)
                    {
                        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
                        RuntimeOptions.LibraryPath = GpuAccelerator.GetVulkanRuntimeDir();
                        libraryConfigured = true;
                    }

                    int gpuIdx = Math.Max(0, dxgiDeviceIndex);
                    var factoryOpts = new WhisperFactoryOptions
                    {
                        UseGpu = true,
                        GpuDevice = gpuIdx
                    };

                    factory = WhisperFactory.FromPath(modelPath, factoryOpts);
                    string lang = NormalizeWhisperLang(language);
                    var builder = factory.CreateBuilder()
                        .WithLanguage(lang)
                        .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 6))
                        .WithNoContext()
                        .WithSingleSegment()
                        .WithSegmentEventHandler(seg =>
                        {
                            if (!string.IsNullOrWhiteSpace(seg.Text))
                                decodeBuffer.Append(seg.Text);
                        });

                    processor = builder.Build();
                    loadedModelPath = modelPath;
                    loadedLanguage = lang;
                    loadedGpuDevice = gpuIdx;
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    DisposeUnsafe();
                    return false;
                }
            }
        }

        public string Decode(float[] pcm16k, out long elapsedMs)
        {
            elapsedMs = 0;
            lock (syncLock)
            {
                if (processor == null || pcm16k == null || pcm16k.Length == 0)
                    return string.Empty;

                try
                {
                    var sw = Stopwatch.StartNew();
                    decodeBuffer.Clear();
                    processor.Process(pcm16k);
                    sw.Stop();
                    elapsedMs = sw.ElapsedMilliseconds;
                    return decodeBuffer.ToString().Trim();
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    return string.Empty;
                }
            }
        }

        private static string NormalizeWhisperLang(string? lang)
        {
            string l = (lang ?? "auto").Trim().ToLowerInvariant();
            if (l.StartsWith("zh")) return "zh";
            if (l.StartsWith("en")) return "en";
            if (l.StartsWith("ja")) return "ja";
            if (l.StartsWith("ko")) return "ko";
            return "auto";
        }

        private void DisposeUnsafe()
        {
            try { processor?.Dispose(); } catch { }
            processor = null;
            try { factory?.Dispose(); } catch { }
            factory = null;
        }

        public void Dispose()
        {
            lock (syncLock) DisposeUnsafe();
        }
    }
}
