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
        (string FileName, string Url)[] Files
    );

    public static class AsrModelCatalog
    {
        private static readonly HttpClient DownloadClient = new() { Timeout = TimeSpan.FromMinutes(15) };

        public static readonly AsrModelInfo[] AllModels =
        [
            new AsrModelInfo(
                Id: "SenseVoice",
                DisplayName: "SenseVoice-Small (极速全能)",
                TagBadge: "极速 · 自动识语种",
                SubDir: "sense-voice",
                SizeDesc: "228 MB",
                Pros: "20~50ms 极速出字、0 显存占用、自动混识中/英/日/韩、中文零延迟直出",
                Cons: "234M 轻量参数，极快英语连读或重口音略逊于 Whisper 旗舰",
                BestFor: "日常综合看片、双语混剪、动漫/日剧/韩剧/国内视频（默认推荐）",
                Files:
                [
                    ("tokens.txt", "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/tokens.txt"),
                    ("model.int8.onnx", "https://hf-mirror.com/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/main/model.int8.onnx")
                ]
            ),
            new AsrModelInfo(
                Id: "WhisperDistilEn",
                DisplayName: "Whisper Distil-Large-v3.5 (英语旗舰)",
                TagBadge: "英语高精 · 抗连读",
                SubDir: "whisper-distil-en",
                SizeDesc: "约 760 MB",
                Pros: "Large-v3.5 蒸馏旗舰，英文快语速连读、俚语与欧美口音准确率拉满",
                Cons: "仅支持英语识别；单次推理约 120~260ms，内存占用约 1GB",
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
                DisplayName: "Whisper Large-v3-Turbo (多语旗舰)",
                TagBadge: "99语种 · 精度天花板",
                SubDir: "whisper-turbo",
                SizeDesc: "约 830 MB",
                Pros: "809M 旗舰大参数，英/日/韩/欧语全语种高精抗口音与专业词",
                Cons: "单次推理约 180~420ms，内存占用约 1.2GB",
                BestFor: "复杂日配剧情、多语种外片、追求极限听写准确率的场景",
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
            foreach (var f in info.Files)
            {
                string p = Path.Combine(dir, f.FileName);
                if (!File.Exists(p) || new FileInfo(p).Length < 1024)
                    return false;
            }
            return true;
        }

        public static async Task DownloadModelAsync(string id, Action<string, double> onProgress, CancellationToken token = default)
        {
            var info = GetById(id);
            if (info.Files.Length == 0) return;

            string dir = GetModelDir(id);
            Directory.CreateDirectory(dir);

            // 确保 Silero VAD 也在
            string vadPath = Path.Combine(LocalAsrEngine.GetModelsRoot(), "silero_vad.onnx");
            if (!File.Exists(vadPath))
            {
                await DownloadSingleFileAsync(
                    "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
                    vadPath, "silero_vad.onnx", p => onProgress($"下载 VAD ({p:0}%)", p * 0.05), token);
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
