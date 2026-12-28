using System.IO;
using SherpaOnnx;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// 高精度实时说话人声纹分离器（3D-Speaker CampPlus）：
    /// 1. 只吃降噪前的原始人声并自动裁去首尾静音，保留完整共振峰声纹特征；
    /// 2. 每个说话人维护多样本原型池 + 质心融合打分，抗情绪/笑声/语调波动；
    /// 3. 同传增量(partial)与短促词(<1s)只匹配不新建，绝不污染原型；
    /// 4. 双门限 + 候补确认机制 + 相似质心自动防分裂合并，杜绝把同一个人拆成多人。
    /// </summary>
    public sealed class SpeakerDiarizer : IDisposable
    {
        private const int MaxSpeakers = 4;
        private const int MaxPrototypesPerSpeaker = 8;

        private const float MatchStrongThreshold = 0.34f;     // 高置信同人匹配（同时允许更新原型，兼容语调波动）
        private const float MatchShortThreshold = 0.24f;      // 短句(<1.0s)归属放宽门限（不建新）
        private const float InstantNewThreshold = 0.18f;      // 音色反差极大（如男女声明显换人）才立刻建新
        private const float CandidateNewThreshold = 0.28f;    // 灰色地带先进入候补，二次命中才升格新人
        private const float CandidateConfirmThreshold = 0.44f;// 候补再次命中确认门槛
        private const float AutoMergeThreshold = 0.48f;       // 两个人物质心收敛到 >=0.48 时自动防分裂合并
        private const long ResetAfterSilenceMs = 60_000;
        private const long CandidateExpireMs = 25_000;

        private sealed class SpeakerProfile
        {
            public int Index;
            public float[] Centroid = [];
            public List<float[]> Prototypes = new();
            public int Count;
            public long LastSeenTick;
        }

        private sealed class PendingCandidate
        {
            public float[] Embedding = [];
            public long CreatedTick;
        }

        private readonly object syncLock = new();
        private readonly List<SpeakerProfile> speakers = new();
        private PendingCandidate? pendingCandidate = null;
        private SpeakerEmbeddingExtractor? extractor;
        private long lastActivityTick = 0;
        private int lastSpeakerIndex = 0;

        public bool IsReady => extractor != null;
        public bool HasMultipleSpeakers
        {
            get { lock (syncLock) return speakers.Count >= 2; }
        }

        public static string GetSpeakerLabel(int idx) => idx switch
        {
            0 => "A",
            1 => "B",
            2 => "C",
            3 => "D",
            _ => "A"
        };

        public void Initialize(string modelsRoot)
        {
            lock (syncLock)
            {
                DisposeExtractorUnsafe();
                string modelPath = Path.Combine(modelsRoot, "speaker_embedding.onnx");
                if (!File.Exists(modelPath)) return;

                try
                {
                    var cfg = new SpeakerEmbeddingExtractorConfig
                    {
                        Model = modelPath,
                        NumThreads = 2,
                        Provider = "cpu",
                        Debug = 0
                    };
                    extractor = new SpeakerEmbeddingExtractor(cfg);
                }
                catch
                {
                    extractor = null;
                }
            }
        }

        public void Reset()
        {
            lock (syncLock)
            {
                speakers.Clear();
                pendingCandidate = null;
                lastActivityTick = 0;
                lastSpeakerIndex = 0;
            }
        }

        /// <summary>
        /// 识别这段原始人声属于哪位说话人 (0=A, 1=B, 2=C, 3=D)。
        /// allowCreateAndUpdate=false（用于 partial 增量预解）时只做匹配，绝不新建人物或修改质心。
        /// </summary>
        public int IdentifySpeaker(float[] rawPcm16k, int sampleRate = 16000, bool allowCreateAndUpdate = true)
        {
            if (rawPcm16k == null || rawPcm16k.Length == 0)
            {
                lock (syncLock) return lastSpeakerIndex;
            }

            // 裁剪首尾静音/低能量过渡，只把饱满人声核心送进 CampPlus
            float[] voiced = TrimSilence(rawPcm16k, sampleRate);
            float durationSec = (float)voiced.Length / Math.Max(1, sampleRate);

            // 有效语音不足 0.45 秒：声纹极不稳定，直接沿用上一位说话人
            if (durationSec < 0.45f)
            {
                lock (syncLock) return lastSpeakerIndex;
            }

            lock (syncLock)
            {
                if (extractor == null)
                    return 0;

                long now = Environment.TickCount64;
                if (lastActivityTick > 0 && now - lastActivityTick > ResetAfterSilenceMs)
                {
                    speakers.Clear();
                    pendingCandidate = null;
                    lastSpeakerIndex = 0;
                }
                lastActivityTick = now;

                if (pendingCandidate != null && now - pendingCandidate.CreatedTick > CandidateExpireMs)
                    pendingCandidate = null;

                float[]? emb = ComputeEmbeddingUnsafe(voiced, sampleRate);
                if (emb == null)
                    return lastSpeakerIndex;

                // 首位说话人：必须足够清晰完整（>= 0.70s 且为正式句）才初始化原型，避免开头杂音定歪基准
                if (speakers.Count == 0)
                {
                    if (allowCreateAndUpdate && durationSec >= 0.70f)
                    {
                        var sp0 = CreateProfile(0, emb, now);
                        speakers.Add(sp0);
                        lastSpeakerIndex = 0;
                    }
                    return 0;
                }

                // 在所有已有说话人中计算融合相似度（60% 质心 + 40% 最接近原型）
                SpeakerProfile? best = null;
                float bestScore = -1f;
                foreach (var sp in speakers)
                {
                    float score = ScoreAgainstProfile(sp, emb);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = sp;
                    }
                }

                // 1) 同传增量(partial) 或 有效语音不足 1.0 秒的短句：只读匹配，绝不新建说话人！
                if (!allowCreateAndUpdate || durationSec < 1.0f)
                {
                    if (best != null && bestScore >= MatchShortThreshold)
                    {
                        best.LastSeenTick = now;
                        lastSpeakerIndex = best.Index;
                        return best.Index;
                    }
                    return lastSpeakerIndex;
                }

                // 2) 高置信命中已有说话人：更新原型库 & 自动检查是否需要合并分裂人物
                if (best != null && bestScore >= MatchStrongThreshold)
                {
                    UpdateProfile(best, emb, durationSec, now);
                    TryMergeSplitSpeakersUnsafe();
                    lastSpeakerIndex = best.Index;
                    return best.Index;
                }

                // 3) 中等偏高相似度（0.34 ~ 0.40）：仍归给最像的已有说话人，但不轻易污染其质心
                if (best != null && bestScore >= CandidateNewThreshold)
                {
                    best.LastSeenTick = now;
                    lastSpeakerIndex = best.Index;
                    return best.Index;
                }

                // 4) 明显不像已有说话人（bestScore < 0.34 且 duration >= 1.0s）
                //    4a) 音色反差极大（< 0.18 且 >= 1.25s，如明显男女声切换）：立刻新建说话人
                bool instantPromote = bestScore < InstantNewThreshold && durationSec >= 1.25f;

                //    4b) 灰色地带（0.24 ~ 0.34）：进入候补观察；若与上一次候补高度相似(>=0.44)，确认升格！
                float[]? confirmFirstEmb = null;
                if (!instantPromote)
                {
                    if (pendingCandidate != null && CosineSimilarity(pendingCandidate.Embedding, emb) >= CandidateConfirmThreshold)
                    {
                        confirmFirstEmb = pendingCandidate.Embedding;
                        pendingCandidate = null;
                    }
                    else
                    {
                        pendingCandidate = new PendingCandidate
                        {
                            Embedding = emb,
                            CreatedTick = now
                        };
                        // 首次落在灰色地带时暂归最接近者（若完全不像则沿用上一位），避免单次大笑/叹气误切
                        int fallback = (best != null && bestScore >= 0.24f) ? best.Index : lastSpeakerIndex;
                        lastSpeakerIndex = fallback;
                        return fallback;
                    }
                }
                else
                {
                    pendingCandidate = null;
                }

                // 执行新建或复用最久槽位
                if (speakers.Count < MaxSpeakers)
                {
                    int newIdx = FindSmallestFreeIndexUnsafe();
                    var newSp = CreateProfile(newIdx, emb, now);
                    if (confirmFirstEmb != null)
                        UpdateProfile(newSp, confirmFirstEmb, durationSec, now);
                    speakers.Add(newSp);
                    lastSpeakerIndex = newIdx;
                    return newIdx;
                }

                // 已有 4 位说话人：仅在明显不匹配(<0.26)时复用最久未说话的槽位
                if (best != null && bestScore >= 0.26f)
                {
                    best.LastSeenTick = now;
                    lastSpeakerIndex = best.Index;
                    return best.Index;
                }

                var oldest = speakers.OrderBy(s => s.LastSeenTick).First();
                oldest.Prototypes.Clear();
                oldest.Prototypes.Add((float[])emb.Clone());
                oldest.Centroid = (float[])emb.Clone();
                oldest.Count = 1;
                oldest.LastSeenTick = now;
                lastSpeakerIndex = oldest.Index;
                return oldest.Index;
            }
        }

        private float[]? ComputeEmbeddingUnsafe(float[] pcm, int sampleRate)
        {
            if (extractor == null) return null;
            try
            {
                using var stream = extractor.CreateStream();
                stream.AcceptWaveform(sampleRate, pcm);
                stream.InputFinished();
                if (!extractor.IsReady(stream))
                    return null;
                float[] emb = extractor.Compute(stream);
                if (emb == null || emb.Length == 0)
                    return null;
                NormalizeL2(emb);
                return emb;
            }
            catch
            {
                return null;
            }
        }

        private static SpeakerProfile CreateProfile(int idx, float[] emb, long now)
        {
            var copy = (float[])emb.Clone();
            return new SpeakerProfile
            {
                Index = idx,
                Centroid = (float[])emb.Clone(),
                Prototypes = new List<float[]> { copy },
                Count = 1,
                LastSeenTick = now
            };
        }

        private static float ScoreAgainstProfile(SpeakerProfile sp, float[] emb)
        {
            float centroidSim = CosineSimilarity(sp.Centroid, emb);
            float maxProtoSim = centroidSim;
            for (int i = 0; i < sp.Prototypes.Count; i++)
            {
                float s = CosineSimilarity(sp.Prototypes[i], emb);
                if (s > maxProtoSim) maxProtoSim = s;
            }
            return centroidSim * 0.60f + maxProtoSim * 0.40f;
        }

        private static void UpdateProfile(SpeakerProfile sp, float[] emb, float durationSec, long now)
        {
            sp.LastSeenTick = now;
            sp.Count++;

            // 仅把较纯净的长段 (>=1.15s) 收入原型池，保持音色多样性又防噪声污染
            if (durationSec >= 1.15f)
            {
                if (sp.Prototypes.Count < MaxPrototypesPerSpeaker)
                {
                    sp.Prototypes.Add((float[])emb.Clone());
                }
                else
                {
                    // 替换掉最旧的一个非首样本（保留首样本稳定锚点）
                    sp.Prototypes.RemoveAt(1);
                    sp.Prototypes.Add((float[])emb.Clone());
                }
            }

            // 根据所有原型重新计算稳健质心
            int dim = sp.Centroid.Length;
            float[] avg = new float[dim];
            for (int p = 0; p < sp.Prototypes.Count; p++)
            {
                var proto = sp.Prototypes[p];
                for (int i = 0; i < dim; i++)
                    avg[i] += proto[i];
            }
            // 同时给当前高置信样本一点平滑权重
            for (int i = 0; i < dim; i++)
                avg[i] += emb[i] * 0.35f;

            NormalizeL2(avg);
            sp.Centroid = avg;
        }

        private void TryMergeSplitSpeakersUnsafe()
        {
            if (speakers.Count < 2) return;
            for (int i = 0; i < speakers.Count; i++)
            {
                for (int j = i + 1; j < speakers.Count; j++)
                {
                    float sim = CosineSimilarity(speakers[i].Centroid, speakers[j].Centroid);
                    if (sim >= AutoMergeThreshold)
                    {
                        var keep = speakers[i].Index < speakers[j].Index ? speakers[i] : speakers[j];
                        var drop = keep == speakers[i] ? speakers[j] : speakers[i];
                        foreach (var proto in drop.Prototypes)
                        {
                            if (keep.Prototypes.Count < MaxPrototypesPerSpeaker)
                                keep.Prototypes.Add(proto);
                        }
                        keep.Count += drop.Count;
                        keep.LastSeenTick = Math.Max(keep.LastSeenTick, drop.LastSeenTick);
                        if (lastSpeakerIndex == drop.Index)
                            lastSpeakerIndex = keep.Index;
                        speakers.Remove(drop);
                        return;
                    }
                }
            }
        }

        private int FindSmallestFreeIndexUnsafe()
        {
            for (int i = 0; i < MaxSpeakers; i++)
            {
                if (!speakers.Any(s => s.Index == i))
                    return i;
            }
            return 0;
        }

        /// <summary>
        /// 按 20ms 能量帧剔除首尾静音，确保只对有效人声提声纹
        /// </summary>
        private static float[] TrimSilence(float[] pcm, int sampleRate)
        {
            int frameLen = Math.Max(160, sampleRate / 50); // 20ms
            int numFrames = pcm.Length / frameLen;
            if (numFrames <= 4) return pcm;

            float[] energies = new float[numFrames];
            float maxE = 0f;
            for (int f = 0; f < numFrames; f++)
            {
                double sq = 0;
                int off = f * frameLen;
                for (int i = 0; i < frameLen; i++)
                    sq += pcm[off + i] * pcm[off + i];
                float rms = (float)Math.Sqrt(sq / frameLen);
                energies[f] = rms;
                if (rms > maxE) maxE = rms;
            }

            if (maxE < 1e-4f) return pcm;
            float thresh = Math.Max(0.008f, maxE * 0.08f);

            int first = 0;
            while (first < numFrames - 1 && energies[first] < thresh) first++;
            int last = numFrames - 1;
            while (last > first && energies[last] < thresh) last--;

            first = Math.Max(0, first - 1);
            last = Math.Min(numFrames - 1, last + 1);

            int startSample = first * frameLen;
            int endSample = Math.Min(pcm.Length, (last + 1) * frameLen);
            int len = endSample - startSample;
            if (len <= 0 || len >= pcm.Length - frameLen) return pcm;

            float[] sliced = new float[len];
            Array.Copy(pcm, startSample, sliced, 0, len);
            return sliced;
        }

        private static void NormalizeL2(float[] v)
        {
            double sum = 0;
            for (int i = 0; i < v.Length; i++) sum += v[i] * v[i];
            float norm = (float)Math.Sqrt(sum);
            if (norm > 1e-6f)
            {
                for (int i = 0; i < v.Length; i++) v[i] /= norm;
            }
        }

        private static float CosineSimilarity(float[] a, float[] b)
        {
            int len = Math.Min(a.Length, b.Length);
            double dot = 0;
            for (int i = 0; i < len; i++) dot += a[i] * b[i];
            return (float)dot;
        }

        private void DisposeExtractorUnsafe()
        {
            try { extractor?.Dispose(); } catch { }
            extractor = null;
        }

        public void Dispose()
        {
            lock (syncLock)
            {
                DisposeExtractorUnsafe();
                speakers.Clear();
                pendingCandidate = null;
            }
        }
    }
}
