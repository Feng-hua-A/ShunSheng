using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.models
{
    public class Caption : INotifyPropertyChanged
    {
        public const int MAX_CONTEXTS = 10;

        private static Caption? instance = null;
        public event PropertyChangedEventHandler? PropertyChanged;

        private string displayOriginalCaption = string.Empty;
        private string displayTranslatedCaption = string.Empty;
        private string displayPreviousTranslation = string.Empty;
        private string overlayOriginalCaption = " ";
        private string overlayCurrentTranslation = " ";
        private string overlayNoticePrefix = " ";
        private int currentSpeakerIndex = 0;
        private int previousSpeakerIndex = 0;
        private bool hasMultipleSpeakers = false;
        private long currentSentenceId = 0;

        public string OriginalCaption { get; set; } = string.Empty;
        public string TranslatedCaption { get; set; } = string.Empty;

        public record CompletedCaptionLine(long TurnId, string RawText, int SpeakerIndex);

        public Queue<TranslationHistoryEntry> Contexts { get; } = new(MAX_CONTEXTS);
        public object ContextsLock { get; } = new();
        private readonly List<CompletedCaptionLine> recentCompletedLines = new();

        public IEnumerable<TranslationHistoryEntry> AwareContexts => GetPreviousContexts(Translator.Setting.NumContexts);
        public string AwareContextsCaption => GetPreviousText(Translator.Setting.NumContexts, TextType.Caption);

        public IEnumerable<TranslationHistoryEntry> DisplayLogCards => 
            GetPreviousContexts(Translator.Setting.DisplaySentences).Reverse();

        public string DisplayOriginalCaption
        {
            get => displayOriginalCaption;
            set
            {
                displayOriginalCaption = value;
                OnPropertyChanged("DisplayOriginalCaption");
            }
        }
        public string DisplayTranslatedCaption
        {
            get => displayTranslatedCaption;
            set
            {
                displayTranslatedCaption = value;
                OnPropertyChanged("DisplayTranslatedCaption");
            }
        }
        public string DisplayPreviousTranslation
        {
            get => displayPreviousTranslation;
            set
            {
                displayPreviousTranslation = value;
                OnPropertyChanged("DisplayPreviousTranslation");
            }
        }
        public int CurrentSpeakerIndex
        {
            get => currentSpeakerIndex;
            set
            {
                currentSpeakerIndex = value;
                OnPropertyChanged("CurrentSpeakerIndex");
            }
        }
        public int PreviousSpeakerIndex
        {
            get => previousSpeakerIndex;
            set
            {
                previousSpeakerIndex = value;
                OnPropertyChanged("PreviousSpeakerIndex");
            }
        }
        public bool HasMultipleSpeakers
        {
            get => hasMultipleSpeakers;
            set
            {
                hasMultipleSpeakers = value;
                OnPropertyChanged("HasMultipleSpeakers");
            }
        }
        public long CurrentSentenceId
        {
            get => currentSentenceId;
            set
            {
                if (currentSentenceId == value) return;
                currentSentenceId = value;
                OnPropertyChanged("CurrentSentenceId");
            }
        }

        public string OverlayOriginalCaption
        {
            get => overlayOriginalCaption;
            set
            {
                overlayOriginalCaption = value;
                OnPropertyChanged("OverlayOriginalCaption");
            }
        }
        public string OverlayNoticePrefix
        {
            get => overlayNoticePrefix;
            set
            {
                overlayNoticePrefix = value;
                OnPropertyChanged("OverlayNoticePrefix");
            }
        }
        public string OverlayCurrentTranslation
        {
            get => overlayCurrentTranslation;
            set
            {
                overlayCurrentTranslation = value;
                OnPropertyChanged("OverlayCurrentTranslation");
            }
        }

        public void RecordCompletedTurn(long turnId, string rawText, int speakerIndex)
        {
            string clean = RegexPatterns.NoticePrefix().Replace(rawText ?? string.Empty, "").Trim();
            if (string.IsNullOrWhiteSpace(clean)) return;
            if (clean.Contains("[ERROR]") || clean.Contains("[WARNING]") ||
                clean.Contains("[错误]") || clean.Contains("[警告]"))
                return;

            lock (ContextsLock)
            {
                int idx = recentCompletedLines.FindIndex(x => x.TurnId == turnId);
                if (idx >= 0)
                {
                    recentCompletedLines[idx] = new CompletedCaptionLine(turnId, clean, speakerIndex);
                }
                else
                {
                    recentCompletedLines.Add(new CompletedCaptionLine(turnId, clean, speakerIndex));
                    while (recentCompletedLines.Count > 8)
                        recentCompletedLines.RemoveAt(0);
                }
            }

            RefreshPreviousDisplayLines();
        }

        public void ClearRecentCompletedLines()
        {
            lock (ContextsLock)
            {
                recentCompletedLines.Clear();
            }
            DisplayPreviousTranslation = string.Empty;
            OnPropertyChanged(nameof(OverlayPreviousTranslation));
        }

        public void RefreshPreviousDisplayLines()
        {
            int count = Translator.Setting?.DisplaySentences ?? 0;
            List<CompletedCaptionLine> snapshot;
            lock (ContextsLock)
            {
                snapshot = recentCompletedLines
                    .Where(x => x.TurnId != currentSentenceId)
                    .ToList();
            }

            if (snapshot.Count > 0)
            {
                var latestPrev = snapshot[^1];
                PreviousSpeakerIndex = latestPrev.SpeakerIndex;
                int consoleCount = Math.Max(1, count);
                var consoleSlice = snapshot.Count > consoleCount
                    ? snapshot.Skip(snapshot.Count - consoleCount)
                    : snapshot;
                string formattedConsole = string.Join("\n", consoleSlice.Select(x => FormatLineForDisplay(x.RawText, x.SpeakerIndex)));
                if (!string.Equals(displayPreviousTranslation, formattedConsole, StringComparison.Ordinal))
                    DisplayPreviousTranslation = formattedConsole;
            }
            else if (!string.IsNullOrEmpty(displayPreviousTranslation))
            {
                DisplayPreviousTranslation = string.Empty;
            }

            OnPropertyChanged(nameof(OverlayPreviousTranslation));
        }

        private string FormatLineForDisplay(string rawText, int speakerIndex)
        {
            string formatted = TextUtil.FormatDialogueLines(rawText);
            if (!hasMultipleSpeakers || string.IsNullOrWhiteSpace(formatted))
                return formatted;
            return $"{SpeakerDiarizer.GetSpeakerLabel(speakerIndex)}: {formatted}";
        }

        public string OverlayPreviousTranslation
        {
            get
            {
                int count = Translator.Setting?.DisplaySentences ?? 0;
                if (count <= 0)
                    return string.Empty;

                List<CompletedCaptionLine> recent;
                lock (ContextsLock)
                {
                    recent = recentCompletedLines
                        .Where(x => x.TurnId != currentSentenceId)
                        .ToList();
                }

                if (recent.Count > 0)
                {
                    if (recent.Count > count)
                        recent = recent.Skip(recent.Count - count).ToList();
                    return string.Join("\n", recent.Select(x => FormatLineForDisplay(x.RawText, x.SpeakerIndex)));
                }

                // 兜底：兼容微软字幕路径
                List<TranslationHistoryEntry> snapshot;
                lock (ContextsLock)
                {
                    if (Contexts.Count == 0)
                        return string.Empty;
                    snapshot = Contexts.ToList();
                }

                string curClean = RegexPatterns.NoticePrefix().Replace(overlayCurrentTranslation ?? string.Empty, "").Trim();
                var lines = snapshot
                    .AsEnumerable().Reverse().Take(count + 1).Reverse()
                    .Select(entry => entry == null || string.CompareOrdinal(entry.TranslatedText, "N/A") == 0 ||
                                     entry.TranslatedText.Contains("[ERROR]") || entry.TranslatedText.Contains("[WARNING]") ||
                                     entry.TranslatedText.Contains("[错误]") || entry.TranslatedText.Contains("[警告]")
                        ? string.Empty
                        : RegexPatterns.NoticePrefix().Replace(entry.TranslatedText, "").Trim())
                    .Where(s => !string.IsNullOrEmpty(s))
                    .ToList();

                if (lines.Count > 0 && !string.IsNullOrEmpty(curClean) &&
                    string.Equals(lines[^1], curClean, StringComparison.Ordinal))
                {
                    lines.RemoveAt(lines.Count - 1);
                }

                if (lines.Count > count)
                    lines = lines.Skip(lines.Count - count).ToList();

                return lines.Count == 0 ? string.Empty : string.Join("\n", lines);
            }
        }

        private Caption()
        {
        }

        public static Caption GetInstance()
        {
            if (instance != null)
                return instance;
            instance = new Caption();
            return instance;
        }

        public string GetPreviousText(int count, TextType textType)
        {
            if (count <= 0 || Contexts.Count == 0)
                return string.Empty;

            var prev = Contexts
                .Reverse().Take(count).Reverse()
                .Select(entry => entry == null || string.CompareOrdinal(entry.TranslatedText, "N/A") == 0 ||
                                 entry.TranslatedText.Contains("[ERROR]") || entry.TranslatedText.Contains("[WARNING]") ?
                    "" : (textType == TextType.Caption ? entry.SourceText : entry.TranslatedText))
                .Aggregate((accu, cur) =>
                {
                    if (!string.IsNullOrEmpty(accu))
                    {
                        if (Array.IndexOf(TextUtil.PUNC_EOS, accu[^1]) == -1)
                            accu += TextUtil.isCJChar(accu[^1]) ? "。" : ". ";
                        else
                            accu += TextUtil.isCJChar(accu[^1]) ? "" : " ";
                    }
                    cur = RegexPatterns.NoticePrefix().Replace(cur, "");
                    return accu + cur;
                });

            if (textType == TextType.Translation)
                prev = RegexPatterns.NoticePrefix().Replace(prev, "");
            if (!string.IsNullOrEmpty(prev) && Array.IndexOf(TextUtil.PUNC_EOS, prev[^1]) == -1)
                prev += TextUtil.isCJChar(prev[^1]) ? "。" : ".";
            if (!string.IsNullOrEmpty(prev) && Encoding.UTF8.GetByteCount(prev[^1].ToString()) < 2)
                prev += " ";
            return prev;
        }

        public IEnumerable<TranslationHistoryEntry> GetPreviousContexts(int count)
        {
            if (count <= 0)
                return [];

            List<TranslationHistoryEntry> snapshot;
            lock (ContextsLock)
            {
                if (Contexts.Count == 0)
                    return [];
                snapshot = Contexts.ToList();
            }

            return snapshot
                .AsEnumerable().Reverse().Take(count).Reverse()
                .Where(entry => entry != null && string.CompareOrdinal(entry.TranslatedText, "N/A") != 0 &&
                                !entry.TranslatedText.Contains("[ERROR]") &&
                                !entry.TranslatedText.Contains("[WARNING]") &&
                                !entry.TranslatedText.Contains("[错误]") &&
                                !entry.TranslatedText.Contains("[警告]"))
                .ToList();
        }

        public void OnPropertyChanged([CallerMemberName] string propName = "")
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }
    }

    public enum TextType
    {
        Caption,
        Translation
    }
}