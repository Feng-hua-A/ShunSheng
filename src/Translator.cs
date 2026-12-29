using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Automation;

using LiveCaptionsTranslator.apis;
using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    public static class Translator
    {
        private static AutomationElement? window = null;
        private static Caption? caption = null;
        private static Setting? setting = null;

        private static readonly ConcurrentQueue<string> pendingTextQueue = new();
        private static readonly TranslationTaskQueue translationTaskQueue = new();
        private static readonly LocalAsrEngine localAsr = new();
        private static readonly object liveTranslateLock = new();
        private static CancellationTokenSource? liveTranslateCts = null;
        private static long liveTranslateSeq = 0;
        private static string lastLiveSourceText = string.Empty;
        private static long lastLivePartialReqTick = 0;
        // LocalAgreement 局部同意前缀锁定状态（连续 2 帧一致的译文前缀自动锁定防回跳）
        private static string prevPartialTranslation = string.Empty;
        private static string lockedAgreementPrefix = string.Empty;

        public static AutomationElement? Window
        {
            get => window;
            set => window = value;
        }
        public static Caption? Caption => caption;
        public static Setting? Setting => setting;
        public static LocalAsrEngine LocalAsr => localAsr;

        public static bool IsUsingLocalAsr =>
            !string.Equals(Setting?.MainWindow?.AsrEngine, "LiveCaptions", StringComparison.OrdinalIgnoreCase);

        private static volatile bool logOnlyFlag = false;
        public static bool LogOnlyFlag
        {
            get => logOnlyFlag;
            set
            {
                logOnlyFlag = value;
                localAsr.IsPaused = value;
            }
        }
        public static bool FirstUseFlag { get; set; } = false;

        public static event Action? TranslationLogged;
        public static event Action? AsrStateChanged;

        static Translator()
        {
            if (!File.Exists(Path.Combine(Directory.GetCurrentDirectory(), models.Setting.FILENAME)))
                FirstUseFlag = true;

            caption = Caption.GetInstance();
            setting = Setting.Load();

            // 必须在任何 SherpaOnnx 原生调用前注册 GPU DLL 解析（支持 NVIDIA CUDA 加速）
            GpuAccelerator.PrepareNativeLibrariesAtStartup(
                setting.MainWindow.AcceleratorMode,
                setting.MainWindow.SelectedGpuName);

            localAsr.SegmentRecognized += OnLocalAsrSegmentRecognized;
            localAsr.StatusChanged += _ => AsrStateChanged?.Invoke();

            InitializeActiveAsrEngine();
        }

        private static void InitializeActiveAsrEngine()
        {
            var mw = Setting?.MainWindow;
            localAsr.EnableLivePartial = mw?.SimultaneousMode ?? true;
            string modelId = mw?.AsrEngine ?? "SenseVoice";

            if (IsUsingLocalAsr && (LocalAsrEngine.AreModelsAvailable(modelId, out _) ||
                (string.Equals(modelId, "WhisperTurbo", StringComparison.OrdinalIgnoreCase) && VulkanWhisperRunner.IsGgmlModelDownloaded() && GpuAccelerator.IsVulkanRuntimeInstalled())))
            {
                localAsr.EnableSpeakerDiarization = mw!.EnableSpeakerDiarization;
                bool ok = localAsr.Start(modelId, mw.AsrLanguage, mw.AudioSourceProcess, mw.EnableDenoiser, mw.AcceleratorMode, mw.SelectedGpuName);
                if (ok)
                {
                    AsrStateChanged?.Invoke();
                    return;
                }
            }

            // 若选中的模型尚未下载但 SenseVoice 已就绪，自动切回 SenseVoice 而不是退回微软黑条
            if (IsUsingLocalAsr && modelId != "SenseVoice" && LocalAsrEngine.AreModelsAvailable("SenseVoice", out _))
            {
                Setting!.MainWindow.AsrEngine = "SenseVoice";
                localAsr.EnableSpeakerDiarization = mw!.EnableSpeakerDiarization;
                if (localAsr.Start("SenseVoice", mw.AsrLanguage, mw.AudioSourceProcess, mw.EnableDenoiser, mw.AcceleratorMode, mw.SelectedGpuName))
                {
                    AsrStateChanged?.Invoke();
                    return;
                }
            }

            if (Setting != null && IsUsingLocalAsr)
                Setting.MainWindow.AsrEngine = "LiveCaptions";

            StartLiveCaptionsEngine();
            AsrStateChanged?.Invoke();
        }

        private static void StartLiveCaptionsEngine()
        {
            try
            {
                window = LiveCaptionsHandler.LaunchLiveCaptions();
                LiveCaptionsHandler.FixLiveCaptions(window);
                LiveCaptionsHandler.HideLiveCaptions(window);
            }
            catch
            {
                window = null;
            }
        }

        public static bool SwitchAsrEngine(string engineName, out string message)
        {
            string target = AsrModelCatalog.GetById(engineName).Id;

            if (target != "LiveCaptions")
            {
                if (!LocalAsrEngine.AreModelsAvailable(target, out string detail))
                {
                    message = detail;
                    return false;
                }

                var mw = Setting!.MainWindow;
                mw.AsrEngine = target;
                if (window != null)
                {
                    try { LiveCaptionsHandler.KillLiveCaptions(window); } catch { }
                    window = null;
                }
                ClearContexts();

                localAsr.EnableSpeakerDiarization = mw.EnableSpeakerDiarization;
                bool started = localAsr.Start(target, mw.AsrLanguage, mw.AudioSourceProcess, mw.EnableDenoiser, mw.AcceleratorMode, mw.SelectedGpuName);
                AsrStateChanged?.Invoke();
                var info = AsrModelCatalog.GetById(target);
                message = started
                    ? $"已切换为「{info.DisplayName}」({localAsr.ActiveComputeLabel})"
                    : $"启动失败：{localAsr.LastError}";
                return started;
            }
            else
            {
                localAsr.Stop();
                Setting!.MainWindow.AsrEngine = "LiveCaptions";
                ClearContexts();
                StartLiveCaptionsEngine();
                AsrStateChanged?.Invoke();
                message = "已切换为「微软系统实时字幕」备用引擎";
                return true;
            }
        }

        private static string LongestCommonPrefix(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return string.Empty;
            int len = Math.Min(a.Length, b.Length);
            int i = 0;
            while (i < len && a[i] == b[i]) i++;
            return a[..i];
        }

        private static void UpdateLocalAgreement(string newTranslation)
        {
            string clean = RegexPatterns.NoticePrefix().Replace(newTranslation ?? "", "").Trim();
            if (string.IsNullOrEmpty(clean)) return;

            lock (liveTranslateLock)
            {
                if (!string.IsNullOrEmpty(prevPartialTranslation))
                {
                    string lcp = LongestCommonPrefix(prevPartialTranslation, clean);
                    // 连续两帧增量译文有 >= 4 个字一致时，锁定该前缀不再回跳改动
                    if (lcp.Length >= 4 && lcp.Length > lockedAgreementPrefix.Length)
                    {
                        lockedAgreementPrefix = lcp;
                    }
                }
                prevPartialTranslation = clean;
            }
        }

        private static void ResetLocalAgreement()
        {
            lock (liveTranslateLock)
            {
                prevPartialTranslation = string.Empty;
                lockedAgreementPrefix = string.Empty;
            }
        }

        public static void SetLocalAsrLanguage(string langCode)
        {
            string norm = LocalAsrEngine.NormalizeLangCode(langCode);
            if (Setting != null)
                Setting.MainWindow.AsrLanguage = norm;
            localAsr.SetLanguage(norm);
            ClearContexts();
            AsrStateChanged?.Invoke();
        }

        public static void ReloadHardwareAcceleration()
        {
            if (!IsUsingLocalAsr || Setting == null) return;
            var mw = Setting.MainWindow;
            localAsr.EnableSpeakerDiarization = mw.EnableSpeakerDiarization;
            localAsr.Start(mw.AsrEngine, mw.AsrLanguage, mw.AudioSourceProcess, mw.EnableDenoiser, mw.AcceleratorMode, mw.SelectedGpuName);
            AsrStateChanged?.Invoke();
        }

        public static void Shutdown()
        {
            try { localAsr.Dispose(); } catch { }
            if (window != null)
            {
                try
                {
                    LiveCaptionsHandler.RestoreLiveCaptions(window);
                    LiveCaptionsHandler.KillLiveCaptions(window);
                }
                catch { }
                window = null;
            }
        }

        private static bool ShouldPassthroughChinese(string text, string langHint)
        {
            string dst = (Setting?.TargetLanguage ?? "zh-CN").Trim().ToLowerInvariant();
            if (!dst.StartsWith("zh")) return false;

            // 如果用户明确锁定了外语（如日语里偶尔出现全汉字短句），仍送 DeepSeek 翻译
            string hint = (langHint ?? "auto").ToLowerInvariant();
            if (hint == "en" || hint == "ja" || hint == "ko") return false;
            if (hint == "zh" || hint == "yue") return true;

            int hanCount = 0;
            int otherLetters = 0;
            foreach (char c in text)
            {
                // 日文平/片假名或韩文谚文 -> 必为外语，绝不直出
                if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\uAC00' && c <= '\uD7AF'))
                    return false;
                if (c >= '\u4E00' && c <= '\u9FFF')
                    hanCount++;
                else if (char.IsLetter(c))
                    otherLetters++;
            }

            int total = hanCount + otherLetters;
            return total > 0 && (double)hanCount / total >= 0.65;
        }

        // 精确话轮状态机：同一句话的 partial 与 final 共享同一个 TurnId（只播一次入画特效，彻底杜绝闪烁与漏存历史！）
        private static long currentTurnId = 0;
        private static bool currentTurnFinished = true;
        private static string currentLiveChineseText = string.Empty;
        private static readonly object turnLock = new();

        private static long AcquireActiveTurnId()
        {
            lock (turnLock)
            {
                if (currentTurnFinished)
                {
                    currentTurnId++;
                    currentTurnFinished = false;
                }
                return currentTurnId;
            }
        }

        private static void MarkTurnFinished(long turnId)
        {
            lock (turnLock)
            {
                if (turnId == currentTurnId)
                    currentTurnFinished = true;
            }
        }

        private static string FormatSpeakerTaggedLine(string text, int speakerIdx, bool hasMulti)
        {
            string formatted = TextUtil.FormatDialogueLines(text);
            if (!hasMulti || string.IsNullOrWhiteSpace(formatted))
                return formatted;
            string tag = SpeakerDiarizer.GetSpeakerLabel(speakerIdx);
            return $"{tag}: {formatted}";
        }

        private static void PublishCaptionToScreen(long turnId, string translatedText, int speakerIdx = 0, bool hasMulti = false)
        {
            if (Caption == null || string.IsNullOrWhiteSpace(translatedText)) return;

            bool diarEnabled = Setting?.MainWindow?.EnableSpeakerDiarization == true;
            bool effectiveMulti = diarEnabled && hasMulti;
            int effectiveSpk = diarEnabled ? speakerIdx : 0;

            Caption.HasMultipleSpeakers = effectiveMulti;
            Caption.CurrentSpeakerIndex = effectiveSpk;
            Caption.CurrentSentenceId = turnId;

            bool isError = translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]") ||
                           translatedText.Contains("[错误]") || translatedText.Contains("[警告]");

            if (isError)
            {
                Caption.TranslatedCaption = translatedText;
                Caption.DisplayTranslatedCaption = TextUtil.ShortenDisplaySentence(translatedText, TextUtil.VERYLONG_THRESHOLD);
                Caption.OverlayNoticePrefix = string.Empty;
                Caption.OverlayCurrentTranslation = translatedText;
            }
            else
            {
                var match = RegexPatterns.NoticePrefixAndTranslation().Match(translatedText);
                string prefix = match.Groups[1].Value.Trim();
                string body = match.Groups[2].Value.Trim();
                string formattedBody = FormatSpeakerTaggedLine(body, effectiveSpk, effectiveMulti);

                Caption.TranslatedCaption = translatedText;
                Caption.DisplayTranslatedCaption = string.IsNullOrEmpty(prefix) ? formattedBody : $"{prefix} {formattedBody}";
                Caption.OverlayNoticePrefix = string.IsNullOrEmpty(prefix) ? string.Empty : prefix + " ";
                Caption.OverlayCurrentTranslation = formattedBody;
            }
            Caption.RefreshPreviousDisplayLines();
        }

        private static void OnLocalAsrSegmentRecognized(string text, string langHint, long inferMs, bool isFinal, int speakerIdx, bool hasMulti)
        {
            if (string.IsNullOrWhiteSpace(text) || Caption == null)
                return;

            // 先执行本地固定词表毫秒级纠偏（把游戏/影片高频谐音误识别直接修成正确专词，纯中文直出同样生效）
            text = TranslateAPI.ApplyLocalGlossaryCorrection(text);

            Caption.OverlayOriginalCaption = text;
            Caption.DisplayOriginalCaption = TextUtil.ShortenDisplaySentence(text, TextUtil.VERYLONG_THRESHOLD);
            Caption.OriginalCaption = text;

            AsrStateChanged?.Invoke();

            if (LogOnlyFlag)
            {
                if (isFinal)
                {
                    _ = Task.Run(async () =>
                    {
                        bool isOverwrite = await IsOverwrite(text);
                        await LogOnly(text, isOverwrite);
                    });
                }
                return;
            }

            // 1) 自动识别出纯中文且目标语言为中文 -> 自动断句分行 + 多人声纹标色直出！
            if (ShouldPassthroughChinese(text, langHint))
            {
                lock (liveTranslateLock)
                {
                    liveTranslateSeq++;
                    try { liveTranslateCts?.Cancel(); } catch { }
                    lastLiveSourceText = string.Empty;
                }

                // 中文增量防回跳闪烁：未定稿时若识别字数短暂缩水，不把已出前缀闪回变短
                if (!isFinal && !string.IsNullOrEmpty(currentLiveChineseText) &&
                    text.Length < currentLiveChineseText.Length &&
                    currentLiveChineseText.StartsWith(text[..Math.Min(3, text.Length)], StringComparison.Ordinal))
                {
                    return;
                }

                long turnId = AcquireActiveTurnId();
                currentLiveChineseText = isFinal ? string.Empty : text;

                string display = Setting?.MainWindow.LatencyShow == true
                    ? $"[ASR {inferMs}ms] {text}"
                    : text;
                PublishCaptionToScreen(turnId, display, speakerIdx, hasMulti);

                if (isFinal)
                {
                    Caption.RecordCompletedTurn(turnId, text, speakerIdx);
                    MarkTurnFinished(turnId);
                    AddContextMemory(text, text);
                    _ = Task.Run(async () =>
                    {
                        await Log(text, text, false);
                    });
                }
                return;
            }

            // 2) 外语（英/日/韩）：支持边说边流式同传 + 说话人区分 + 句末定稿
            bool simMode = Setting?.MainWindow?.SimultaneousMode ?? true;
            if (!isFinal)
            {
                if (!simMode) return;
                int curBytes = Encoding.UTF8.GetByteCount(text);
                int prevBytes = Encoding.UTF8.GetByteCount(lastLiveSourceText);
                long now = Environment.TickCount64;
                if (curBytes < 12) return;
                if (curBytes - prevBytes < 8 && string.Equals(text, lastLiveSourceText, StringComparison.Ordinal)) return;
                if (now - lastLivePartialReqTick < 650) return;

                long turnId = AcquireActiveTurnId();
                lastLivePartialReqTick = now;
                lastLiveSourceText = text;
                DispatchLiveStreamingTranslate(turnId, text, isFinal: false, speakerIdx, hasMulti);
            }
            else
            {
                long turnId = AcquireActiveTurnId();
                lastLiveSourceText = string.Empty;
                lastLivePartialReqTick = 0;
                DispatchLiveStreamingTranslate(turnId, text, isFinal: true, speakerIdx, hasMulti);
            }
        }

        private static void DispatchLiveStreamingTranslate(long turnId, string sourceText, bool isFinal, int speakerIdx, bool hasMulti)
        {
            long mySeq;
            CancellationToken token;
            string currentLockedPrefix;
            lock (liveTranslateLock)
            {
                mySeq = ++liveTranslateSeq;
                try { liveTranslateCts?.Cancel(); } catch { }
                try { liveTranslateCts?.Dispose(); } catch { }
                liveTranslateCts = new CancellationTokenSource();
                token = liveTranslateCts.Token;
                currentLockedPrefix = lockedAgreementPrefix;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var sw = Setting!.MainWindow.LatencyShow ? Stopwatch.StartNew() : null;
                    bool useOpenAiStream = string.Equals(Setting.ApiName, "OpenAI", StringComparison.OrdinalIgnoreCase);

                    string finalTranslated;
                    if (useOpenAiStream)
                    {
                        finalTranslated = await TranslateAPI.OpenAIStream(
                            sourceText,
                            partial =>
                            {
                                if (token.IsCancellationRequested || Volatile.Read(ref liveTranslateSeq) != mySeq)
                                    return;
                                PublishCaptionToScreen(turnId, partial, speakerIdx, hasMulti);
                            },
                            token,
                            lockedPrefix: currentLockedPrefix);
                    }
                    else
                    {
                        var (res, _) = await Translate(sourceText, token);
                        finalTranslated = res;
                    }

                    if (token.IsCancellationRequested || Volatile.Read(ref liveTranslateSeq) != mySeq)
                        return;

                    string cleanFinal = finalTranslated;
                    if (sw != null)
                    {
                        sw.Stop();
                        if (!finalTranslated.StartsWith("["))
                            finalTranslated = $"[{sw.ElapsedMilliseconds,4} ms] " + finalTranslated;
                    }

                    PublishCaptionToScreen(turnId, finalTranslated, speakerIdx, hasMulti);

                    if (!isFinal)
                    {
                        UpdateLocalAgreement(cleanFinal);
                    }
                    else
                    {
                        ResetLocalAgreement();
                        string cleanBody = RegexPatterns.NoticePrefix().Replace(cleanFinal, "").Trim();
                        Caption?.RecordCompletedTurn(turnId, cleanBody, speakerIdx);
                        MarkTurnFinished(turnId);

                        AddContextMemory(sourceText, finalTranslated);
                        bool isOverwrite = await IsOverwrite(sourceText, token);
                        await Log(sourceText, finalTranslated, isOverwrite, token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (isFinal && Volatile.Read(ref liveTranslateSeq) == mySeq)
                    {
                        ResetLocalAgreement();
                        MarkTurnFinished(turnId);
                        PublishCaptionToScreen(turnId, $"[错误] 翻译失败：{ex.Message}", speakerIdx, hasMulti);
                    }
                }
            }, token);
        }

        private static string NormalizeForDedup(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool IsSameLanguagePassthrough()
        {
            string src = (LiveCaptionsHandler.GetCaptionLanguage() ?? "").Trim().ToLowerInvariant();
            string dst = (Setting?.TargetLanguage ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(dst))
                return false;
            if (src == dst) return true;
            if (src.StartsWith("zh") && dst.StartsWith("zh")) return true;
            if (src.StartsWith("en") && dst.StartsWith("en")) return true;
            if (src.StartsWith("ja") && dst.StartsWith("ja")) return true;
            if (src.StartsWith("ko") && dst.StartsWith("ko")) return true;
            return false;
        }

        private static string ExtractLiveTailClause(string sentence, int maxBytes = 90)
        {
            if (string.IsNullOrWhiteSpace(sentence)) return string.Empty;
            string s = sentence.Trim();
            if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;

            int end = s.Length - 1;
            if (Array.IndexOf(TextUtil.PUNC_COMMA, s[end]) != -1 || Array.IndexOf(TextUtil.PUNC_EOS, s[end]) != -1)
                end--;
            if (end <= 0) return s;

            int cut = s.LastIndexOfAny(TextUtil.PUNC_COMMA, end);
            if (cut > 0)
            {
                string tail = s.Substring(cut + 1).Trim();
                if (Encoding.UTF8.GetByteCount(tail) < 18 && cut > 1)
                {
                    int prevCut = s.LastIndexOfAny(TextUtil.PUNC_COMMA, cut - 1);
                    if (prevCut >= 0)
                        tail = s.Substring(prevCut + 1).Trim();
                }
                if (!string.IsNullOrEmpty(tail))
                    return tail;
            }
            return TextUtil.ShortenDisplaySentence(s, maxBytes);
        }

        public static void SyncLoop()
        {
            int idleCount = 0;
            int syncCount = 0;
            bool eosPending = false;
            int eosWaitCount = 0;
            string lastEnqueued = string.Empty;
            string lastEnqueuedNorm = string.Empty;
            string lastPassthroughShown = string.Empty;

            while (true)
            {
                try
                {
                    // 本地 SenseVoice 模式由事件驱动，无需轮询微软黑条
                    if (IsUsingLocalAsr || Window == null || LiveCaptionsHandler.IsSwitchingLanguage)
                    {
                        Thread.Sleep(200);
                        continue;
                    }

                    string fullText = string.Empty;
                    try
                    {
                        var info = Window.Current;
                        var name = info.Name;
                        fullText = LiveCaptionsHandler.GetCaptions(Window);
                    }
                    catch (ElementNotAvailableException)
                    {
                        if (!LiveCaptionsHandler.IsSwitchingLanguage && !IsUsingLocalAsr)
                            Window = null;
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(fullText))
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    fullText = RegexPatterns.Acronym().Replace(fullText, "$1$2");
                    fullText = RegexPatterns.AcronymWithWords().Replace(fullText, "$1 $2");
                    fullText = RegexPatterns.PunctuationSpace().Replace(fullText, "$1 ");
                    fullText = RegexPatterns.CJPunctuationSpace().Replace(fullText, "$1");
                    fullText = TextUtil.ReplaceNewlines(fullText, TextUtil.MEDIUM_THRESHOLD).Trim();
                    if (string.IsNullOrEmpty(fullText))
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    if (fullText.IndexOfAny(TextUtil.PUNC_EOS) == -1 && Caption!.Contexts.Count > 0)
                        ClearContexts();

                    int lastEOSIndex;
                    if (Array.IndexOf(TextUtil.PUNC_EOS, fullText[^1]) != -1)
                        lastEOSIndex = fullText[0..^1].LastIndexOfAny(TextUtil.PUNC_EOS);
                    else
                        lastEOSIndex = fullText.LastIndexOfAny(TextUtil.PUNC_EOS);
                    string latestCaption = fullText.Substring(lastEOSIndex + 1).Trim();

                    if (lastEOSIndex > 0 && Encoding.UTF8.GetByteCount(latestCaption) < TextUtil.SHORT_THRESHOLD)
                    {
                        lastEOSIndex = fullText[0..lastEOSIndex].LastIndexOfAny(TextUtil.PUNC_EOS);
                        latestCaption = fullText.Substring(lastEOSIndex + 1).Trim();
                    }

                    string focusedClause = ExtractLiveTailClause(latestCaption, 90);
                    if (string.IsNullOrWhiteSpace(focusedClause))
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    Caption!.OverlayOriginalCaption = focusedClause;
                    if (string.CompareOrdinal(Caption.DisplayOriginalCaption, focusedClause) != 0)
                        Caption.DisplayOriginalCaption = TextUtil.ShortenDisplaySentence(focusedClause, TextUtil.VERYLONG_THRESHOLD);

                    if (IsSameLanguagePassthrough())
                    {
                        if (!LogOnlyFlag && string.CompareOrdinal(lastPassthroughShown, focusedClause) != 0)
                        {
                            lastPassthroughShown = focusedClause;
                            Caption.TranslatedCaption = focusedClause;
                            Caption.DisplayTranslatedCaption = focusedClause;
                            Caption.OverlayNoticePrefix = string.Empty;
                            Caption.OverlayCurrentTranslation = focusedClause;
                        }
                        Thread.Sleep(25);
                        continue;
                    }

                    string toTranslate = focusedClause;
                    int lastEOS = toTranslate.LastIndexOfAny(TextUtil.PUNC_EOS);
                    if (lastEOS != -1)
                        toTranslate = toTranslate.Substring(0, lastEOS + 1).Trim();
                    if (string.IsNullOrEmpty(toTranslate))
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    if (string.CompareOrdinal(Caption.OriginalCaption, toTranslate) != 0)
                    {
                        Caption.OriginalCaption = toTranslate;
                        idleCount = 0;
                        bool hasEos = Array.IndexOf(TextUtil.PUNC_EOS, Caption.OriginalCaption[^1]) != -1;

                        if (Setting!.SentenceStableMode)
                        {
                            if (hasEos)
                            {
                                eosPending = true;
                                eosWaitCount = 0;
                                syncCount = 0;
                            }
                            else
                            {
                                eosPending = false;
                                if (Encoding.UTF8.GetByteCount(Caption.OriginalCaption) >= 48)
                                    syncCount++;
                            }
                        }
                        else
                        {
                            if (hasEos)
                            {
                                syncCount = 0;
                                if (string.CompareOrdinal(lastEnqueued, Caption.OriginalCaption) != 0)
                                {
                                    lastEnqueued = Caption.OriginalCaption;
                                    pendingTextQueue.Enqueue(Caption.OriginalCaption);
                                }
                            }
                            else if (Encoding.UTF8.GetByteCount(Caption.OriginalCaption) >= TextUtil.SHORT_THRESHOLD)
                                syncCount++;
                        }
                    }
                    else
                    {
                        idleCount++;
                        if (eosPending)
                            eosWaitCount++;
                    }

                    if (Setting!.SentenceStableMode)
                    {
                        bool readyByEos = eosPending && eosWaitCount >= 6;
                        bool readyByPause = !eosPending && idleCount == Setting.MaxIdleInterval &&
                                            Encoding.UTF8.GetByteCount(Caption.OriginalCaption) >= 4;
                        bool readyByLong = syncCount > Math.Max(4, Setting.MaxSyncInterval + 1);

                        if ((readyByEos || readyByPause || readyByLong) &&
                            !string.IsNullOrWhiteSpace(Caption.OriginalCaption))
                        {
                            string curNorm = NormalizeForDedup(Caption.OriginalCaption);
                            if (!string.IsNullOrEmpty(curNorm) && curNorm != lastEnqueuedNorm &&
                                string.CompareOrdinal(lastEnqueued, Caption.OriginalCaption) != 0)
                            {
                                eosPending = false;
                                eosWaitCount = 0;
                                syncCount = 0;
                                lastEnqueued = Caption.OriginalCaption;
                                lastEnqueuedNorm = curNorm;
                                pendingTextQueue.Enqueue(Caption.OriginalCaption);
                            }
                            else
                            {
                                eosPending = false;
                                eosWaitCount = 0;
                                syncCount = 0;
                            }
                        }
                    }
                    else if (syncCount > Setting.MaxSyncInterval ||
                             idleCount == Setting.MaxIdleInterval)
                    {
                        syncCount = 0;
                        if (!string.IsNullOrWhiteSpace(Caption.OriginalCaption) &&
                            string.CompareOrdinal(lastEnqueued, Caption.OriginalCaption) != 0)
                        {
                            lastEnqueued = Caption.OriginalCaption;
                            pendingTextQueue.Enqueue(Caption.OriginalCaption);
                        }
                    }
                }
                catch { }

                Thread.Sleep(25);
            }
        }

        public static async Task TranslateLoop()
        {
            while (true)
            {
                try
                {
                    if (!IsUsingLocalAsr && Window == null && !LiveCaptionsHandler.IsSwitchingLanguage)
                    {
                        Caption!.DisplayTranslatedCaption = "[警告] 系统实时字幕意外关闭，正在重启...";
                        StartLiveCaptionsEngine();
                        Caption.DisplayTranslatedCaption = "";
                    }

                    if (pendingTextQueue.TryDequeue(out string? originalSnapshot) && !string.IsNullOrWhiteSpace(originalSnapshot))
                    {
                        if (LogOnlyFlag)
                        {
                            bool isOverwrite = await IsOverwrite(originalSnapshot);
                            await LogOnly(originalSnapshot, isOverwrite);
                        }
                        else
                        {
                            translationTaskQueue.Enqueue(token => Task.Run(
                                () => Translate(originalSnapshot, token), token), originalSnapshot);
                        }
                    }
                }
                catch { }

                Thread.Sleep(20);
            }
        }

        public static async Task DisplayLoop()
        {
            long lastConsumedVersion = 0;
            bool lastPausedState = false;

            while (true)
            {
                try
                {
                    if (LogOnlyFlag)
                    {
                        if (!lastPausedState)
                        {
                            lastPausedState = true;
                            Caption!.TranslatedCaption = string.Empty;
                            Caption.DisplayTranslatedCaption = "[已暂停]";
                            Caption.OverlayNoticePrefix = "[已暂停]";
                            Caption.OverlayCurrentTranslation = string.Empty;
                        }
                    }
                    else
                    {
                        lastPausedState = false;
                        // 仅消费真正新产出的 DeepSeek 译文，绝不反复覆写中文直出结果或已静音清空的屏幕！
                        if (translationTaskQueue.TryConsumeOutput(ref lastConsumedVersion, out var item))
                        {
                            var (translatedText, isChoke) = item;
                            if (!string.IsNullOrEmpty(RegexPatterns.NoticePrefix().Replace(
                                    translatedText, string.Empty).Trim()))
                            {
                                Caption!.TranslatedCaption = translatedText;
                                Caption.DisplayTranslatedCaption =
                                    TextUtil.ShortenDisplaySentence(Caption.TranslatedCaption, TextUtil.VERYLONG_THRESHOLD);

                                if (Caption.TranslatedCaption.Contains("[ERROR]") || Caption.TranslatedCaption.Contains("[WARNING]") ||
                                    Caption.TranslatedCaption.Contains("[错误]") || Caption.TranslatedCaption.Contains("[警告]"))
                                    Caption.OverlayCurrentTranslation = Caption.TranslatedCaption;
                                else
                                {
                                    var match = RegexPatterns.NoticePrefixAndTranslation().Match(Caption.TranslatedCaption);
                                    Caption.OverlayNoticePrefix = match.Groups[1].Value.Trim();
                                    Caption.OverlayCurrentTranslation = match.Groups[2].Value.Trim();
                                }
                            }

                            if (isChoke)
                                Thread.Sleep(40);
                        }
                    }
                }
                catch { }
                Thread.Sleep(20);
            }
        }

        public static async Task<(string, bool)> Translate(string text, CancellationToken token = default)
        {
            string translatedText;
            bool isChoke = text.Length > 0 && Array.IndexOf(TextUtil.PUNC_EOS, text[^1]) != -1;

            try
            {
                var sw = Setting!.MainWindow.LatencyShow ? Stopwatch.StartNew() : null;

                if (Setting.ContextAware && !TranslateAPI.IsLLMBased)
                {
                    translatedText = await TranslateAPI.TranslateFunction($"{Caption!.AwareContextsCaption} 🔤 {text} 🔤", token);
                    translatedText = RegexPatterns.TargetSentence().Match(translatedText).Groups[1].Value;
                }
                else
                {
                    translatedText = await TranslateAPI.TranslateFunction(text, token);
                    translatedText = translatedText.Replace("🔤", "");
                }

                if (sw != null)
                {
                    sw.Stop();
                    translatedText = $"[{sw.ElapsedMilliseconds,4} ms] " + translatedText;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ($"[错误] 翻译失败：{ex.Message}", isChoke);
            }

            return (translatedText, isChoke);
        }

        public static async Task Log(string originalText, string translatedText,
            bool isOverwrite = false, CancellationToken token = default)
        {
            // 默认暂停历史落盘：仅当用户在「历史记录」页点击「开始记录」时才写入本地数据库
            if (Setting?.MainWindow?.EnableHistoryRecording != true)
                return;

            string targetLanguage = Setting?.TargetLanguage ?? "N/A";
            string apiName = Setting?.ApiName ?? "N/A";

            try
            {
                if (isOverwrite)
                    await SQLiteHistoryLogger.DeleteLastTranslation(token);
                await SQLiteHistoryLogger.LogTranslation(originalText, translatedText, targetLanguage, apiName);
                TranslationLogged?.Invoke();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SnackbarHost.Show("[错误] 历史记录写入失败", ex.Message, SnackbarType.Error, timeout: 2, closeButton: true);
            }
        }

        public static async Task LogOnly(string originalText,
            bool isOverwrite = false, CancellationToken token = default)
        {
            if (Setting?.MainWindow?.EnableHistoryRecording != true)
                return;

            try
            {
                if (isOverwrite)
                    await SQLiteHistoryLogger.DeleteLastTranslation(token);
                await SQLiteHistoryLogger.LogTranslation(originalText, "N/A", "N/A", "LogOnly");
                TranslationLogged?.Invoke();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SnackbarHost.Show("[错误] 历史记录写入失败", ex.Message, SnackbarType.Error, timeout: 2, closeButton: true);
            }
        }

        public static void AddContextMemory(string sourceText, string translatedText)
        {
            if (Caption == null || string.IsNullOrWhiteSpace(translatedText))
                return;
            string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var entry = new TranslationHistoryEntry
            {
                Timestamp = ts,
                TimestampFull = ts,
                SourceText = sourceText ?? string.Empty,
                TranslatedText = translatedText,
                TargetLanguage = Setting?.TargetLanguage ?? "zh-CN",
                ApiUsed = Setting?.ApiName ?? "OpenAI"
            };
            lock (Caption.ContextsLock)
            {
                if (Caption.Contexts.Count >= Caption.MAX_CONTEXTS)
                    Caption.Contexts.Dequeue();
                Caption.Contexts.Enqueue(entry);
            }
            Caption.OnPropertyChanged("DisplayLogCards");
        }

        public static async Task AddContexts(CancellationToken token = default)
        {
            var lastLog = await SQLiteHistoryLogger.LoadLastTranslation(token);
            if (lastLog == null || Caption == null)
                return;

            lock (Caption.ContextsLock)
            {
                if (Caption.Contexts.Count >= Caption.MAX_CONTEXTS)
                    Caption.Contexts.Dequeue();
                Caption.Contexts.Enqueue(lastLog);
            }

            Caption.OnPropertyChanged("DisplayLogCards");
            Caption.OnPropertyChanged("OverlayPreviousTranslation");
        }

        public static void ClearContexts()
        {
            lock (turnLock)
            {
                currentTurnFinished = true;
            }
            currentLiveChineseText = string.Empty;
            if (Caption == null) return;
            lock (Caption.ContextsLock)
            {
                Caption.Contexts.Clear();
            }
            Caption.ClearRecentCompletedLines();
            Caption.HasMultipleSpeakers = false;
            Caption.OnPropertyChanged("DisplayLogCards");
            Caption.OnPropertyChanged("OverlayPreviousTranslation");
        }

        public static async Task<bool> IsOverwrite(string originalText, CancellationToken token = default)
        {
            string lastOriginalText = await SQLiteHistoryLogger.LoadLastSourceText(token);
            if (lastOriginalText == null)
                return false;

            int minLen = Math.Min(originalText.Length, lastOriginalText.Length);
            originalText = originalText.Substring(0, minLen);
            lastOriginalText = lastOriginalText.Substring(0, minLen);

            double similarity = TextUtil.Similarity(originalText, lastOriginalText);
            return similarity > TextUtil.SIM_THRESHOLD;
        }
    }
}
