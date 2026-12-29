using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace LiveCaptionsTranslator.utils
{
    public record AsrModelInfo(
        string Id,
        string DisplayName,
        string TagBadge,
        string SubDir,
        string SizeDesc,
        string Pros,
        string Cons,
        string BestFor,
        (string FileName, string Url)[] Files,
        string? TarBz2ArchiveUrl = null
    );

    public static class AsrModelCatalog
    {
        private static readonly HttpClient DownloadClient = new() { Timeout = TimeSpan.FromMinutes(20) };

        public static readonly AsrModelInfo[] AllModels =
        [
            new AsrModelInfo(
                Id: "SenseVoice",
                DisplayName: "SenseVoice-Small (极速全能)",
                TagBadge: "极速 · 自动识语种",
                SubDir: "sense-voice",
                SizeDesc: "228 MB",
                Pros: "CPU 20~45ms / CUDA 8~15ms 极速出字、自动混识中/英/日/韩",
                Cons: "234M 轻量参数，复杂专业词、极快英语连读略逊于大模型",
                BestFor: "日常综合看片、双语混剪、动漫/日剧/韩剧（默认开箱推荐）",
                Files:
                [
                    ("tokens.txt", "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/tokens.txt"),
                    ("model.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/model.int8.onnx")
                ]
            ),
            new AsrModelInfo(
                Id: "ParaformerZh",
                DisplayName: "Paraformer-ZH (中文旗舰)",
                TagBadge: "中文高精 · 低延迟",
                SubDir: "paraformer-zh",
                SizeDesc: "约 228 MB",
                Pros: "阿里达摩院中文精度标杆，错字率远低于 SenseVoice；CPU 35~70ms / CUDA 10~18ms",
                Cons: "专精中文与中英常见词，纯日/韩语请切换 SenseVoice 或 Whisper",
                BestFor: "国内游戏直播、中文访谈、播客、会议纪要与国产剧（中文首选）",
                Files:
                [
                    ("tokens.txt", "https://hf-mirror.com/csukuangfj/sherpa-onnx-paraformer-zh-2024-03-09/resolve/main/tokens.txt"),
                    ("model.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-paraformer-zh-2024-03-09/resolve/main/model.int8.onnx")
                ]
            ),
            new AsrModelInfo(
                Id: "FireRedAsr2Ctc",
                DisplayName: "FireRedASR2-CTC (2026 中英 SOTA)",
                TagBadge: "2026 SOTA · 中英混说天花板",
                SubDir: "firered-asr2-ctc",
                SizeDesc: "约 496 MB",
                Pros: "2026 最新开源中文/中英大模型，抗快语速、电竞黑话与中英夹杂极强；CPU 70~130ms / CUDA 15~30ms",
                Cons: "体积较大（~500MB），仅专注中文与中英混合场景",
                BestFor: "追求中文及中英夹杂最高识别准确率的游戏主播、科技评测、专业讲座",
                Files:
                [
                    ("tokens.txt", ""),
                    ("model.int8.onnx", "")
                ],
                TarBz2ArchiveUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-fire-red-asr2-ctc-zh_en-int8-2026-02-25.tar.bz2"
            ),
            new AsrModelInfo(
                Id: "WhisperDistilEn",
                DisplayName: "Whisper Distil-Large-v3.5 (英语旗舰)",
                TagBadge: "英语高精 · 抗连读",
                SubDir: "whisper-distil-en",
                SizeDesc: "约 760 MB",
                Pros: "Large-v3.5 蒸馏旗舰，英文快语速连读、俚语与欧美口音拉满；CPU 120~260ms / CUDA 20~45ms",
                Cons: "仅支持英语识别；内存占用约 1GB",
                BestFor: "纯英文 3D 动画、美剧、好莱坞电影、英文访谈与播客",
                Files:
                [
                    ("distil-large-v3.5-tokens.txt", "https://hf-mirror.com/csukuangfj/sherpa-onnx-whisper-distil-large-v3.5/resolve/main/distil-large-v3.5-tokens.txt"),
                    ("distil-large-v3.5-encoder.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-whisper-distil-large-v3.5/resolve/main/distil-large-v3.5-encoder.int8.onnx"),
                    ("distil-large-v3.5-decoder.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-whisper-distil-large-v3.5/resolve/main/distil-large-v3.5-decoder.int8.onnx")
                ]
            ),
            new AsrModelInfo(
                Id: "WhisperTurbo",
                DisplayName: "Whisper Large-v3-Turbo (多语旗舰 · 支持全卡 GPU)",
                TagBadge: "99语种 · CUDA/Vulkan",
                SubDir: "whisper-turbo",
                SizeDesc: "约 830 MB",
                Pros: "809M 旗舰大参数，英/日/韩/欧语全语种高精；CPU 180~420ms / CUDA 或 AMD·Intel Vulkan 仅 25~60ms",
                Cons: "体积较大，未开 GPU 时 CPU 耗时偏高",
                BestFor: "复杂日配剧情、多语种外片、AMD/Intel/NVIDIA 全品牌显卡加速体验",
                Files:
                [
                    ("turbo-tokens.txt", "https://hf-mirror.com/csukuangfj/sherpa-onnx-whisper-turbo/resolve/main/turbo-tokens.txt"),
                    ("turbo-encoder.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-whisper-turbo/resolve/main/turbo-encoder.int8.onnx"),
                    ("turbo-decoder.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-whisper-turbo/resolve/main/turbo-decoder.int8.onnx")
                ]
            ),
            new AsrModelInfo(
                Id: "LiveCaptions",
                DisplayName: "微软系统字幕 (极低占用备用)",
                TagBadge: "0 MB · 零本地计算",
                SubDir: "",
                SizeDesc: "系统内置",
                Pros: "几乎不占本地 CPU 与内存，开箱即用",
                Cons: "需手动切语种、断句慢且抗 BGM 能力弱，受限于微软离线包",
                BestFor: "极度省电或本地模型临时不可用时兜底",
                Files: []
            )
        ];

        public static AsrModelInfo GetById(string? id) =>
            AllModels.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? AllModels[0];

        public static string GetModelDir(string id)
        {
            var info = GetById(id);
            return Path.Combine(LocalAsrEngine.GetModelsRoot(), info.SubDir);
        }

        public static bool IsModelDownloaded(string id)
        {
            var info = GetById(id);
            if (info.Id == "LiveCaptions") return true;
            string dir = GetModelDir(id);
            if (!Directory.Exists(dir)) return false;

            if (!string.IsNullOrEmpty(info.TarBz2ArchiveUrl))
            {
                bool hasTokens = File.Exists(Path.Combine(dir, "tokens.txt"));
                bool hasOnnx = Directory.EnumerateFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly).Any(f => new FileInfo(f).Length > 1024 * 1024);
                return hasTokens && hasOnnx;
            }

            foreach (var f in info.Files)
            {
                string p = Path.Combine(dir, f.FileName);
                if (!File.Exists(p) || new FileInfo(p).Length < 1024)
                    return false;
            }
            return true;
        }

        public static async Task DownloadVulkanGgmlTurboAsync(Action<string, double> onProgress, CancellationToken token = default)
        {
            string dest = VulkanWhisperRunner.GetGgmlTurboModelPath();
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (VulkanWhisperRunner.IsGgmlModelDownloaded())
            {
                onProgress("Vulkan 模型已就绪", 100);
                return;
            }
            const string url = "https://hf-mirror.com/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin";
            await DownloadSingleFileAsync(url, dest, "ggml-large-v3-turbo-q5_0.bin",
                p => onProgress($"下载 Vulkan Whisper Turbo 权重 ({p:0}%)", p), token);
            onProgress("Vulkan 模型下载完成", 100);
        }

        public static async Task DownloadModelAsync(string id, Action<string, double> onProgress, CancellationToken token = default)
        {
            var info = GetById(id);
            if (info.Files.Length == 0 && string.IsNullOrEmpty(info.TarBz2ArchiveUrl)) return;

            string dir = GetModelDir(id);
            Directory.CreateDirectory(dir);

            string vadPath = Path.Combine(LocalAsrEngine.GetModelsRoot(), "silero_vad.onnx");
            if (!File.Exists(vadPath))
            {
                await DownloadSingleFileAsync(
                    "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
                    vadPath, "silero_vad.onnx", p => onProgress($"下载 VAD ({p:0}%)", p * 0.05), token);
            }

            // 支持 tar.bz2 归档包自动下载解压（用于 FireRedASR2-CTC 等模型）
            if (!string.IsNullOrEmpty(info.TarBz2ArchiveUrl))
            {
                string tmpDir = Path.Combine(dir, "_extract_tmp");
                string archivePath = Path.Combine(tmpDir, "model.tar.bz2");
                Directory.CreateDirectory(tmpDir);
                try
                {
                    await DownloadSingleFileAsync(info.TarBz2ArchiveUrl, archivePath, info.Id,
                        p => onProgress($"下载 {info.Id} ({p:0}%)", p * 0.85), token);

                    onProgress($"正在解压 {info.Id}...", 88);
                    var psi = new ProcessStartInfo("tar.exe", $"-xjf \"{archivePath}\" -C \"{tmpDir}\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true
                    };
                    using (var proc = Process.Start(psi)!)
                    {
                        await proc.WaitForExitAsync(token);
                        if (proc.ExitCode != 0)
                            throw new Exception($"tar 解压失败: {await proc.StandardError.ReadToEndAsync(token)}");
                    }

                    foreach (string f in Directory.EnumerateFiles(tmpDir, "*.*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext == ".onnx" || ext == ".txt")
                            File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
                    }
                    onProgress("下载并解压完成，已就绪", 100);
                }
                finally
                {
                    try { Directory.Delete(tmpDir, recursive: true); } catch { }
                }
                return;
            }

            int totalFiles = info.Files.Length;
            for (int i = 0; i < totalFiles; i++)
            {
                var (fname, url) = info.Files[i];
                string dest = Path.Combine(dir, fname);
                if (File.Exists(dest) && new FileInfo(dest).Length > 1024)
                    continue;

                int idx = i;
                await DownloadSingleFileAsync(url, dest, fname, p =>
                {
                    double overall = ((idx + p / 100.0) / totalFiles) * 100.0;
                    onProgress($"下载 {fname} ({p:0}%)", overall);
                }, token);
            }
            onProgress("下载完成，已就绪", 100);
        }

        private static async Task DownloadSingleFileAsync(string url, string destPath, string label, Action<double> onPct, CancellationToken token)
        {
            string tmpPath = destPath + ".part";
            using var resp = await DownloadClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;

            await using var netStream = await resp.Content.ReadAsStreamAsync(token);
            await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buf = new byte[81920];
                long downloaded = 0;
                int read;
                long lastReport = 0;
                while ((read = await netStream.ReadAsync(buf, token)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read), token);
                    downloaded += read;
                    long now = Environment.TickCount64;
                    if (total > 0 && now - lastReport >= 150)
                    {
                        lastReport = now;
                        onPct(downloaded * 100.0 / total);
                    }
                }
            }

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tmpPath, destPath);
            onPct(100);
        }
    }
}
