using System.Text;

namespace LiveCaptionsTranslator.utils
{
    public static class TextUtil
    {
        public static readonly char[] PUNC_EOS = ".?!。？！".ToCharArray();
        public static readonly char[] PUNC_COMMA = ",，、—\n".ToCharArray();

        public const int SHORT_THRESHOLD = 10;
        public const int MEDIUM_THRESHOLD = 40;
        public const int LONG_THRESHOLD = 160;
        public const int VERYLONG_THRESHOLD = 220;

        public const double SIM_THRESHOLD = 0.6;

        public static string ShortenDisplaySentence(string text, int maxByteLength)
        {
            while (Encoding.UTF8.GetByteCount(text) >= maxByteLength)
            {
                int puncIndex = text.IndexOfAny(PUNC_EOS.Concat(PUNC_COMMA).ToArray());
                if (puncIndex < 0 || puncIndex + 1 >= text.Length)
                    break;
                text = text.Substring(puncIndex + 1);
            }
            return text;
        }

        public static string ReplaceNewlines(string text, int byteThreshold)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string[] splits = text.Replace("\r\n", "\n").Replace('\r', '\n')
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (splits.Length == 0)
                return string.Empty;

            var cleaned = new List<string>(splits.Length);
            foreach (var raw in splits)
            {
                string t = raw.Trim();
                if (!string.IsNullOrEmpty(t))
                    cleaned.Add(t);
            }
            if (cleaned.Count == 0)
                return string.Empty;

            for (int i = 0; i < cleaned.Count - 1; i++)
            {
                char lastChar = cleaned[i][^1];
                if (Array.IndexOf(PUNC_EOS, lastChar) != -1 || Array.IndexOf(PUNC_COMMA, lastChar) != -1)
                    continue;
                if (Encoding.UTF8.GetByteCount(cleaned[i]) >= byteThreshold)
                    cleaned[i] += isCJChar(lastChar) ? "。" : ". ";
                else
                    cleaned[i] += isCJChar(lastChar) ? "，" : ", ";
            }
            return string.Join("", cleaned);
        }

        public static bool isCJChar(char ch)
        {
            return
                (ch >= '\u4E00' && ch <= '\u9FFF') ||   // CJ Unified Ideographs
                (ch >= '\u3400' && ch <= '\u4DBF') ||   // CJ Unified Ideographs Extension A
                (ch >= '\u3000' && ch <= '\u303F') ||   // CJ Symbols and Punctuation
                (ch >= '\u3040' && ch <= '\u309F') ||   // Hiragana
                (ch >= '\u30A0' && ch <= '\u30FF') ||   // Katakana
                (ch >= '\u31F0' && ch <= '\u31FF') ||   // Katakana Phonetic Extensions
                (ch >= '\u3200' && ch <= '\u32FF') ||   // Enclosed CJ Letters and Months
                (ch >= '\u3300' && ch <= '\u33FF');     // CJ Unit Symbols
        }

        public static double Similarity(string text1, string text2)
        {
            if (text1.StartsWith(text2) || text2.StartsWith(text1))
                return 1.0;
            int distance = LevenshteinDistance(text1, text2);
            int maxLen = Math.Max(text1.Length, text2.Length);
            return (maxLen == 0) ? 1.0 : (1.0 - (double)distance / maxLen);
        }

        public static int LevenshteinDistance(string text1, string text2)
        {
            if (string.IsNullOrEmpty(text1))
                return string.IsNullOrEmpty(text2) ? 0 : text2.Length;
            if (string.IsNullOrEmpty(text2))
                return text1.Length;

            if (text1.Length > text2.Length)
                (text2, text1) = (text1, text2);

            int len1 = text1.Length;
            int len2 = text2.Length;

            int[] previous = new int[len1 + 1];
            int[] current = new int[len1 + 1];

            for (int i = 0; i <= len1; i++)
                previous[i] = i;
            for (int j = 1; j <= len2; j++)
            {
                current[0] = j;
                for (int i = 1; i <= len1; i++)
                {
                    int cost = (text1[i - 1] == text2[j - 1]) ? 0 : 1;
                    current[i] = Math.Min(
                        Math.Min(current[i - 1] + 1, previous[i] + 1),
                        previous[i - 1] + cost);
                }
                (current, previous) = (previous, current);
            }

            return previous[len1];
        }

        public static string NormalizeUrl(string url)
        {
            var protocolMatch = RegexPatterns.HttpPrefix().Match(url);
            string protocol = protocolMatch.Success ? protocolMatch.Value : "";

            string rest = url.Substring(protocol.Length);
            rest = RegexPatterns.MultipleSlashes().Replace(rest, "/");
            rest = rest.TrimEnd('/');

            return protocol + rest;
        }

        /// <summary>
        /// 连说自动断句与分行：遇到句末标点（。！？?!）且后面还有内容，或长句超过 24 字在合适逗号处自然折成 2 行，绝不糊成一坨
        /// </summary>
        public static string FormatDialogueLines(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string s = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            if (s.Contains('\n')) return s; // 已有换行则尊重

            // 1) 若句子内部出现句末标点（且后方还有 >= 3 个字符），直接在句末标点处换行
            var sb = new StringBuilder(s.Length + 8);
            int lineChars = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                sb.Append(ch);
                lineChars++;

                bool isEos = ch == '。' || ch == '！' || ch == '？' || ch == '!' || ch == '?';
                if (isEos && i < s.Length - 2)
                {
                    // 跳过紧跟的引号或重复叹号
                    char next = s[i + 1];
                    if (next != '”' && next != '"' && next != '!' && next != '？' && next != '！' && next != '?')
                    {
                        sb.Append('\n');
                        lineChars = 0;
                    }
                }
            }

            string result = sb.ToString().Trim();
            if (result.Contains('\n'))
                return result;

            // 2) 若整句没有句末断句但超过 22 个字符，找最接近中点的逗号/分号自然断成两行
            if (result.Length >= 22)
            {
                int mid = result.Length / 2;
                int bestCut = -1;
                int bestDist = int.MaxValue;
                for (int i = 6; i < result.Length - 5; i++)
                {
                    char c = result[i];
                    if (c == '，' || c == ',' || c == '；' || c == ';' || c == '、')
                    {
                        int dist = Math.Abs(i - mid);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestCut = i;
                        }
                    }
                }
                if (bestCut > 0)
                {
                    return result[..(bestCut + 1)].Trim() + "\n" + result[(bestCut + 1)..].Trim();
                }
            }

            return result;
        }
    }
}
