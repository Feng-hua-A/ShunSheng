using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.apis
{
    public static class TranslateAPI
    {
        /*
         * The key of this field is used as the content for `translateAPIBox` in the `SettingPage`.
         * If you'd like to add a new API, please insert the key-value pair here.
         */
        public static readonly Dictionary<string, Func<string, CancellationToken, Task<string>>>
            TRANSLATE_FUNCTIONS = new()
        {
            { "Google", Google },
            { "Google2", Google2 },
            { "Ollama", Ollama },
            { "OpenAI", OpenAI },
            { "DeepL", DeepL },
            { "OpenRouter", OpenRouter },
            { "Youdao", Youdao },
            { "MTranServer", MTranServer },
            { "Baidu", Baidu },
            { "LibreTranslate", LibreTranslate },
        };
        public static readonly List<string> LLM_BASED_APIS = new()
        {
            "Ollama", "OpenAI", "OpenRouter"
        };
        public static readonly List<string> NO_CONFIG_APIS = new()
        {
            "Google", "Google2"
        };

        public static Func<string, CancellationToken, Task<string>> TranslateFunction =>
            TRANSLATE_FUNCTIONS[Translator.Setting.ApiName];
        public static bool IsLLMBased => LLM_BASED_APIS.Contains(Translator.Setting.ApiName);
        public static string Prompt => Translator.Setting.Prompt;

        private static readonly HttpClient client = new HttpClient()
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        private static int openai_fallback_index = 0;

        private static string cachedGlossarySource = string.Empty;
        private static List<(string Wrong, string Correct, bool IsAsciiWord)> cachedGlossaryRules = new();
        private static readonly object glossaryCacheLock = new();

        /// <summary>
        /// 本地毫秒级 ASR 高频易误识别词 & 固定术语即时纠偏：
        /// 无论是纯中文直播直出（0 API 费用）还是外语翻译前处理，都会自动把「谐音错字/常见误识别」替换成正确固定词。
        /// </summary>
        public static string ApplyLocalGlossaryCorrection(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return text;
            string rawGlossary = Translator.Setting?.MainWindow?.Glossary ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rawGlossary)) return text;

            List<(string Wrong, string Correct, bool IsAsciiWord)> rules;
            lock (glossaryCacheLock)
            {
                if (!string.Equals(cachedGlossarySource, rawGlossary, StringComparison.Ordinal))
                {
                    var parsed = new List<(string Wrong, string Correct, bool IsAsciiWord)>();
                    foreach (string rawLine in rawGlossary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = rawLine.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                        int sep = line.IndexOf('=');
                        if (sep <= 0) sep = line.IndexOf('→');
                        if (sep <= 0) sep = line.IndexOf('：');
                        if (sep <= 0) sep = line.IndexOf(':');
                        if (sep > 0 && sep < line.Length - 1)
                        {
                            string k = line[..sep].Trim();
                            string v = line[(sep + 1)..].Trim();
                            if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v)) continue;
                            if (string.Equals(k, v, StringComparison.OrdinalIgnoreCase)) continue;
                            bool asciiWord = k.All(ch => ch < 128 && (char.IsLetterOrDigit(ch) || ch == '-' || ch == ' '));
                            parsed.Add((k, v, asciiWord));
                        }
                    }
                    // 长词优先匹配，避免短词把长词截断破坏
                    parsed.Sort((a, b) => b.Wrong.Length.CompareTo(a.Wrong.Length));
                    cachedGlossaryRules = parsed;
                    cachedGlossarySource = rawGlossary;
                }
                rules = cachedGlossaryRules;
            }

            if (rules.Count == 0) return text;

            string result = text;
            foreach (var (wrong, correct, isAsciiWord) in rules)
            {
                if (isAsciiWord)
                {
                    // 纯英文词仅在词边界替换，避免误伤单词内部子串
                    if (result.Contains(wrong, StringComparison.OrdinalIgnoreCase))
                    {
                        result = System.Text.RegularExpressions.Regex.Replace(
                            result,
                            $@"(?<![A-Za-z0-9]){System.Text.RegularExpressions.Regex.Escape(wrong)}(?![A-Za-z0-9])",
                            correct,
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    }
                }
                else
                {
                    if (result.Contains(wrong, StringComparison.Ordinal))
                        result = result.Replace(wrong, correct, StringComparison.Ordinal);
                }
            }
            return result;
        }

        public static string BuildEffectiveSystemPrompt(string targetLanguage, string? lockedPrefix = null)
        {
            string basePrompt = string.Format(Prompt, targetLanguage);
            var sb = new StringBuilder(basePrompt);
            sb.Append("\n听写纠偏与断句要求：输入来自实时语音识别，若存在个别同音错字或断词瑕疵，请结合上下文自动纠偏后再输出自然译文；若原台词包含连续多句，请务必用标点（。！？）准确断句。");

            // 注入自定义术语表 / 角色名固定译法
            string glossary = Translator.Setting?.MainWindow?.Glossary ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(glossary))
            {
                var rules = new List<string>();
                foreach (string rawLine in glossary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                    int sep = line.IndexOf('=');
                    if (sep <= 0) sep = line.IndexOf('：');
                    if (sep <= 0) sep = line.IndexOf(':');
                    if (sep > 0 && sep < line.Length - 1)
                    {
                        string k = line[..sep].Trim();
                        string v = line[(sep + 1)..].Trim();
                        if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                            rules.Add($"{k} -> {v}");
                    }
                }
                if (rules.Count > 0)
                {
                    sb.Append("\n固定人名/专词译名（必须严格照用）：");
                    sb.Append(string.Join("；", rules));
                }
            }

            // LocalAgreement 前缀锁定约束：要求延续已确认的同传前半句，避免整行回跳重写
            if (!string.IsNullOrWhiteSpace(lockedPrefix))
            {
                sb.Append($"\n同传前缀锁定：若本句是前半句的延续，请严格以「{lockedPrefix}」开头顺畅补全后半句，不要推翻已说出的前缀措辞。");
            }

            return sb.ToString();
        }

        public static async Task<string> OpenAI(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["OpenAI"] as OpenAIConfig;
            string language = OpenAIConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;

            var messages = new List<BaseLLMConfig.Message>
            {
                new BaseLLMConfig.Message { role = "system", content = BuildEffectiveSystemPrompt(language) },
                new BaseLLMConfig.Message { role = "user", content = $"🔤 {text} 🔤" }
            };
            
            if (Translator.Setting.ContextAware)
            {
                foreach (var entry in Translator.Caption.AwareContexts)
                {
                    string translatedText = entry.TranslatedText;
                    if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]") ||
                        translatedText.Contains("[错误]") || translatedText.Contains("[警告]"))
                        continue;
                    translatedText = RegexPatterns.NoticePrefix().Replace(translatedText, "");

                    messages.InsertRange(1, [
                        new BaseLLMConfig.Message { role = "user", content = $"🔤 {entry.SourceText} 🔤" },
                        new BaseLLMConfig.Message { role = "assistant", content = $"{translatedText}" }
                    ]);
                }
            }

            HttpResponseMessage response;
            try
            {
                while (true)
                {
                    var requestData = LLMRequestDataFactory.Create(openai_fallback_index,
                        config.ModelName, messages, config.Temperature);
                    string jsonContent = JsonSerializer.Serialize(requestData, requestData.GetType());
                    using var req = new HttpRequestMessage(HttpMethod.Post, TextUtil.NormalizeUrl(config.ApiUrl));
                    req.Headers.Add("Authorization", $"Bearer {config.ApiKey}");
                    req.Content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

                    response = await client.SendAsync(req, token);
                    if (response.StatusCode != HttpStatusCode.BadRequest &&
                        response.StatusCode != HttpStatusCode.UnprocessableEntity)
                        break;
                    Thread.Sleep(15);

                    openai_fallback_index++;
                    if (openai_fallback_index >= LLMRequestDataFactory.FallbackCount)
                    {
                        openai_fallback_index = 0;
                        break;
                    }
                }
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[错误] 翻译超时（>8秒），请检查网络或更换更快的接口。";
                throw;
            }
            catch (Exception ex)
            {
                return $"[错误] 翻译失败：{ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                try
                {
                    using var udoc = JsonDocument.Parse(responseString);
                    if (udoc.RootElement.TryGetProperty("usage", out var uel) && uel.ValueKind == JsonValueKind.Object)
                    {
                        long pt = uel.TryGetProperty("prompt_tokens", out var p1) && p1.ValueKind == JsonValueKind.Number ? p1.GetInt64() : 0;
                        long ct = uel.TryGetProperty("completion_tokens", out var c1) && c1.ValueKind == JsonValueKind.Number ? c1.GetInt64() : 0;
                        long hit = uel.TryGetProperty("prompt_cache_hit_tokens", out var h1) && h1.ValueKind == JsonValueKind.Number ? h1.GetInt64() : 0;
                        ApiUsageTracker.Record(config.ModelName, pt, hit, ct);
                    }
                }
                catch { }
                var responseObj = JsonSerializer.Deserialize<OpenAIConfig.Response>(responseString);
                var output = responseObj.choices[0].message.content;
                return RegexPatterns.ModelThinking().Replace(output, "").Trim();
            }
            else
                return $"[错误] 翻译失败：HTTP {(int)response.StatusCode} ({response.StatusCode})";
        }

        public record GeneratedPromptPreset(string Name, string Description, string Prompt, string Glossary);

        /// <summary>
        /// 调用当前已接入的 LLM API（DeepSeek / OpenAI / OpenRouter / Ollama），
        /// 根据用户一句话需求自动生成结构化的专业实时字幕翻译提示词预设。
        /// </summary>
        public static async Task<(bool Ok, string Error, GeneratedPromptPreset? Result)> GenerateCustomPromptPresetAsync(
            string userIdea, CancellationToken token = default)
        {
            string idea = (userIdea ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(idea))
                return (false, "请先输入你想生成的片源类型或翻译风格", null);

            string? endpoint = null;
            string? apiKey = null;
            string? modelName = null;
            bool isOllama = false;

            if (Translator.Setting["OpenAI"] is OpenAIConfig oc && !string.IsNullOrWhiteSpace(oc.ApiUrl) && !string.IsNullOrWhiteSpace(oc.ApiKey))
            {
                endpoint = TextUtil.NormalizeUrl(oc.ApiUrl);
                apiKey = oc.ApiKey;
                modelName = string.IsNullOrWhiteSpace(oc.ModelName) ? "deepseek-chat" : oc.ModelName;
            }
            else if (Translator.Setting["OpenRouter"] is OpenRouterConfig orc && !string.IsNullOrWhiteSpace(orc.ApiKey))
            {
                endpoint = "https://openrouter.ai/api/v1/chat/completions";
                apiKey = orc.ApiKey;
                modelName = orc.ModelName;
            }
            else if (Translator.Setting["Ollama"] is OllamaConfig olc && !string.IsNullOrWhiteSpace(olc.ApiUrl))
            {
                endpoint = TextUtil.NormalizeUrl(olc.ApiUrl + "/api/chat");
                modelName = olc.ModelName;
                isOllama = true;
            }

            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(modelName))
                return (false, "当前未配置可用的大模型 API，请先在「引擎设置」填写接口与 API Key", null);

            string metaSystem =
                "你是实时同声语音识别与字幕翻译系统的提示词与ASR纠错词库设计师。根据用户给出的游戏/影片/直播/领域需求，同时设计：\n" +
                "1) 高质量的实时字幕翻译系统提示词；\n" +
                "2) 该场景下语音识别(ASR)最容易听错的「同音/近音错别字纠错表」。\n" +
                "【纠错表铁律（必须严格遵守，违反即不合格）】：\n" +
                "- 每一条格式为 \"错误听写词=正确常用词\"，左边必须是语音识别极易听错的同音/近音错别字或明显误拼，右边是玩家/观众平时口语里真正说的词。\n" +
                "- 严禁把口语简称扩写成书面全称！（绝对禁止：沙鹰=沙漠之鹰、野牛=PP-19野牛、阔剑=阔剑地雷、大狙=狙击步枪、98K=Kar98k）\n" +
                "- 严禁把中文音译/常用中文词改成英文！（绝对禁止：维克托=Vector、得尔塔=Delta、麦克=Mike）\n" +
                "- 严禁把日常高频正常词当错词误伤！（如不要把「大巴车」里的正常词乱改，尽量给 2~4 字精准错词，如「零号大巴=零号大坝」「哈弗克=哈夫克」「三角周=三角洲」「红郎=红狼」「微龙=威龙」「海爪=骇爪」「风医=蜂医」「巴克时=巴克什」「长功溪谷=长弓溪谷」「航天机地=航天基地」「摸筋=摸金」「满盖=满改」「拉抢=拉枪」「封眼=封烟」「非洲之星=非洲之心」）。\n" +
                "必须严格只返回一个合法 JSON 对象，禁止输出任何 Markdown 代码块或多余文字，字段如下：\n" +
                "{\n" +
                "  \"name\": \"2到6个中文字符的场景短名称，简洁直观\",\n" +
                "  \"description\": \"12到28字的一句话说明，概括适用片源与翻译语气\",\n" +
                "  \"prompt\": \"70到150字的完整系统提示词。必须包含 {0} 作为目标语言占位符，明确指示：将🔤内的台词结合上下文自然意译为贴合该场景语气、术语与节奏的{0}口语字幕，保留自然断句标点，不做审查删减，只输出一行译文，不要解释，去掉所有🔤。\",\n" +
                "  \"glossary\": [\n" +
                "    \"同音误识别错字=正确常用词（生成15到22条高命中率的纯ASR错字纠偏词条）\"\n" +
                "  ]\n" +
                "}";

            var messages = new List<BaseLLMConfig.Message>
            {
                new BaseLLMConfig.Message { role = "system", content = metaSystem },
                new BaseLLMConfig.Message { role = "user", content = $"请为以下场景生成实时字幕提示词及高频易误识别固定纠错词表：{idea}" }
            };

            try
            {
                string jsonBody;
                if (isOllama)
                {
                    jsonBody = JsonSerializer.Serialize(new
                    {
                        model = modelName,
                        messages,
                        stream = false
                    });
                }
                else
                {
                    jsonBody = JsonSerializer.Serialize(new
                    {
                        model = modelName,
                        messages,
                        temperature = 0.5,
                        max_tokens = 1500,
                        response_format = new { type = "json_object" },
                        stream = false
                    });
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                if (!string.IsNullOrEmpty(apiKey))
                    req.Headers.Add("Authorization", $"Bearer {apiKey}");
                req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                cts.CancelAfter(TimeSpan.FromSeconds(25));

                using var resp = await client.SendAsync(req, cts.Token);
                string rawResp = await resp.Content.ReadAsStringAsync(cts.Token);
                if (resp.IsSuccessStatusCode)
                {
                    try
                    {
                        using var udoc = JsonDocument.Parse(rawResp);
                        if (udoc.RootElement.TryGetProperty("usage", out var uel))
                        {
                            long pt = uel.TryGetProperty("prompt_tokens", out var p1) ? p1.GetInt64() : 0;
                            long ct = uel.TryGetProperty("completion_tokens", out var c1) ? c1.GetInt64() : 0;
                            long hit = uel.TryGetProperty("prompt_cache_hit_tokens", out var h1) ? h1.GetInt64() : 0;
                            ApiUsageTracker.Record(modelName, pt, hit, ct);
                        }
                    }
                    catch { }
                }

                if (!resp.IsSuccessStatusCode)
                    return (false, $"API 返回 HTTP {(int)resp.StatusCode}：{TextUtil.ShortenDisplaySentence(rawResp, 80)}", null);

                string content = string.Empty;
                using (var doc = JsonDocument.Parse(rawResp))
                {
                    var root = doc.RootElement;
                    if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0 &&
                        choices[0].TryGetProperty("message", out var msg) &&
                        msg.TryGetProperty("content", out var cel))
                    {
                        content = cel.GetString() ?? string.Empty;
                    }
                    else if (root.TryGetProperty("message", out var omsg) &&
                             omsg.TryGetProperty("content", out var ocel))
                    {
                        content = ocel.GetString() ?? string.Empty;
                    }
                }

                content = RegexPatterns.ModelThinking().Replace(content, "").Trim();
                if (string.IsNullOrWhiteSpace(content))
                    return (false, "API 返回内容为空，请重试", null);

                // 提取 JSON 主体（兼容模型偶尔包裹 ```json ... ```）
                int lBrace = content.IndexOf('{');
                int rBrace = content.LastIndexOf('}');
                string jsonSlice = (lBrace >= 0 && rBrace > lBrace)
                    ? content.Substring(lBrace, rBrace - lBrace + 1)
                    : content;

                string name = idea.Length <= 6 ? idea : idea[..6];
                string desc = $"AI 为「{idea}」定制的实时字幕译风";
                string promptText = string.Empty;
                var glossaryLines = new List<string>();
                void AddGlossaryItem(string? rawItem)
                {
                    if (string.IsNullOrWhiteSpace(rawItem)) return;
                    string s = rawItem.Trim().TrimStart('-', '*', '•', ' ');
                    int sep = s.IndexOf('=');
                    if (sep <= 0) sep = s.IndexOf('→');
                    if (sep <= 0) sep = s.IndexOf('：');
                    if (sep <= 0) sep = s.IndexOf(':');
                    if (sep > 0 && sep < s.Length - 1)
                    {
                        string k = s[..sep].Trim();
                        string v = s[(sep + 1)..].Trim();
                        if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v) &&
                            !string.Equals(k, v, StringComparison.OrdinalIgnoreCase))
                        {
                            // 防呆 1：禁止把中文口语词强行改成纯英文（如 维克托=Vector、得尔塔=Delta）
                            bool kHasCjk = k.Any(ch => ch >= '\u4E00' && ch <= '\u9FFF');
                            bool vAllAscii = v.All(ch => ch < 128);
                            if (kHasCjk && vAllAscii) return;

                            // 防呆 2：禁止把玩家简称扩写成包含原词的百科全称（如 阔剑=阔剑地雷、野牛=PP-19野牛）
                            if (kHasCjk && v.Length > k.Length && v.Contains(k, StringComparison.OrdinalIgnoreCase))
                                return;

                            string norm = $"{k}={v}";
                            if (!glossaryLines.Contains(norm, StringComparer.OrdinalIgnoreCase))
                                glossaryLines.Add(norm);
                        }
                    }
                }

                try
                {
                    using var pdoc = JsonDocument.Parse(jsonSlice, new JsonDocumentOptions { AllowTrailingCommas = true });
                    var r = pdoc.RootElement;
                    if (r.TryGetProperty("name", out var nEl) && !string.IsNullOrWhiteSpace(nEl.GetString()))
                        name = nEl.GetString()!.Trim();
                    if (r.TryGetProperty("description", out var dEl) && !string.IsNullOrWhiteSpace(dEl.GetString()))
                        desc = dEl.GetString()!.Trim();
                    if (r.TryGetProperty("prompt", out var pEl) && !string.IsNullOrWhiteSpace(pEl.GetString()))
                        promptText = pEl.GetString()!.Trim();
                    if (r.TryGetProperty("glossary", out var gEl))
                    {
                        if (gEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in gEl.EnumerateArray())
                                AddGlossaryItem(item.GetString());
                        }
                        else if (gEl.ValueKind == JsonValueKind.String)
                        {
                            foreach (var line in (gEl.GetString() ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                                AddGlossaryItem(line);
                        }
                    }
                }
                catch
                {
                    // 容错提取：即使第三方模型返回截断或非严格转义 JSON，也能分别拆出各字段，绝不把整段 JSON 塞进提示词框
                    var mName = System.Text.RegularExpressions.Regex.Match(content, "\"name\"\\s*:\\s*\"([^\"]+)\"");
                    if (mName.Success) name = mName.Groups[1].Value.Trim();
                    var mDesc = System.Text.RegularExpressions.Regex.Match(content, "\"description\"\\s*:\\s*\"([^\"]+)\"");
                    if (mDesc.Success) desc = mDesc.Groups[1].Value.Trim();
                    var mPrompt = System.Text.RegularExpressions.Regex.Match(content, "\"prompt\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                    if (mPrompt.Success)
                        promptText = System.Text.RegularExpressions.Regex.Unescape(mPrompt.Groups[1].Value).Trim();

                    foreach (System.Text.RegularExpressions.Match gm in System.Text.RegularExpressions.Regex.Matches(content, "\"([^\"\\r\\n]{1,30}=[^\"\\r\\n]{1,30})\""))
                        AddGlossaryItem(gm.Groups[1].Value);

                    if (string.IsNullOrWhiteSpace(promptText) && !content.TrimStart().StartsWith("{"))
                        promptText = content.Trim('`', ' ', '\r', '\n');
                }

                if (string.IsNullOrWhiteSpace(promptText))
                    return (false, "未能解析出有效提示词，请换个说法重试", null);

                // 确保自动符合本引擎占位符与输出协议，100% 拿来即用
                if (!promptText.Contains("{0}", StringComparison.Ordinal))
                    promptText += " 目标语言为{0}。";
                if (!promptText.Contains("🔤", StringComparison.Ordinal))
                    promptText = "将🔤内的台词结合上下文进行翻译。" + promptText + " 只输出一行译文，不要解释，去掉所有🔤。";

                if (name.Length > 8) name = name[..8];
                string glossaryText = string.Join(Environment.NewLine, glossaryLines);
                return (true, string.Empty, new GeneratedPromptPreset(name, desc, promptText, glossaryText));
            }
            catch (OperationCanceledException)
            {
                return (false, "生成超时，请检查网络或 API 状态", null);
            }
            catch (Exception ex)
            {
                return (false, $"生成失败：{ex.Message}", null);
            }
        }

        /// <summary>
        /// 根据当前生效的提示词/影片类型，单独让 AI 生成配套的纯 ASR 同音/近音错别字纠错词表。
        /// </summary>
        public static async Task<(bool Ok, string Error, string Glossary)> GenerateGlossaryForCurrentPromptAsync(
            string currentPrompt, CancellationToken token = default)
        {
            string hint = (currentPrompt ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(hint))
                return (false, "当前提示词为空", string.Empty);

            var (ok, err, res) = await GenerateCustomPromptPresetAsync($"仅根据此字幕场景生成纯同音误识别纠错词：{hint}", token);
            if (!ok || res == null)
                return (false, err, string.Empty);
            return (true, string.Empty, res.Glossary);
        }

        /// <summary>
        /// OpenAI / DeepSeek 真流式 SSE 翻译（支持 LocalAgreement 前缀锁定与术语表注入）
        /// </summary>
        public static async Task<string> OpenAIStream(string text, Action<string>? onPartial, CancellationToken token = default, string? lockedPrefix = null)
        {
            var config = Translator.Setting["OpenAI"] as OpenAIConfig;
            if (config == null)
                return await OpenAI(text, token);

            string language = OpenAIConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;

            var messages = new List<BaseLLMConfig.Message>
            {
                new BaseLLMConfig.Message { role = "system", content = BuildEffectiveSystemPrompt(language, lockedPrefix) },
                new BaseLLMConfig.Message { role = "user", content = $"🔤 {text} 🔤" }
            };

            if (Translator.Setting.ContextAware)
            {
                foreach (var entry in Translator.Caption.AwareContexts)
                {
                    string translatedText = entry.TranslatedText;
                    if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]") ||
                        translatedText.Contains("[错误]") || translatedText.Contains("[警告]"))
                        continue;
                    translatedText = RegexPatterns.NoticePrefix().Replace(translatedText, "");

                    messages.InsertRange(1, [
                        new BaseLLMConfig.Message { role = "user", content = $"🔤 {entry.SourceText} 🔤" },
                        new BaseLLMConfig.Message { role = "assistant", content = $"{translatedText}" }
                    ]);
                }
            }

            try
            {
                var reqPayload = new
                {
                    model = config.ModelName,
                    messages,
                    temperature = config.Temperature,
                    max_tokens = 128,
                    stream = true,
                    stream_options = new { include_usage = true }
                };
                string jsonContent = JsonSerializer.Serialize(reqPayload);
                using var req = new HttpRequestMessage(HttpMethod.Post, TextUtil.NormalizeUrl(config.ApiUrl));
                req.Headers.Add("Authorization", $"Bearer {config.ApiKey}");
                req.Content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

                using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                    return await OpenAI(text, token);

                using var stream = await response.Content.ReadAsStreamAsync(token);
                using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);

                var sb = new StringBuilder();
                long serverPromptTok = 0, serverCacheHitTok = 0, serverCompletionTok = 0;
                bool gotServerUsage = false;

                while (!reader.EndOfStream)
                {
                    token.ThrowIfCancellationRequested();
                    string? line = await reader.ReadLineAsync(token);
                    if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
                        continue;

                    string payload = line.Substring(5).Trim();
                    if (payload == "[DONE]")
                        break;

                    try
                    {
                        using var doc = JsonDocument.Parse(payload);
                        if (doc.RootElement.TryGetProperty("usage", out var uel) && uel.ValueKind == JsonValueKind.Object)
                        {
                            if (uel.TryGetProperty("prompt_tokens", out var p1) && p1.ValueKind == JsonValueKind.Number)
                                serverPromptTok = p1.GetInt64();
                            if (uel.TryGetProperty("completion_tokens", out var c1) && c1.ValueKind == JsonValueKind.Number)
                                serverCompletionTok = c1.GetInt64();
                            if (uel.TryGetProperty("prompt_cache_hit_tokens", out var h1) && h1.ValueKind == JsonValueKind.Number)
                                serverCacheHitTok = h1.GetInt64();
                            else if (uel.TryGetProperty("prompt_tokens_details", out var ptd) &&
                                     ptd.TryGetProperty("cached_tokens", out var ct2) && ct2.ValueKind == JsonValueKind.Number)
                                serverCacheHitTok = ct2.GetInt64();
                            if (serverPromptTok > 0 || serverCompletionTok > 0)
                                gotServerUsage = true;
                        }

                        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                            choices.GetArrayLength() > 0 &&
                            choices[0].TryGetProperty("delta", out var delta) &&
                            delta.TryGetProperty("content", out var contentEl) &&
                            contentEl.ValueKind == JsonValueKind.String)
                        {
                            string? piece = contentEl.GetString();
                            if (!string.IsNullOrEmpty(piece))
                            {
                                sb.Append(piece);
                                string current = sb.ToString().Replace("🔤", "").Trim();
                                if (!string.IsNullOrEmpty(current))
                                    onPartial?.Invoke(current);
                            }
                        }
                    }
                    catch { }
                }

                string finalOut = RegexPatterns.ModelThinking().Replace(sb.ToString(), "").Replace("🔤", "").Trim();
                if (gotServerUsage)
                {
                    ApiUsageTracker.Record(config.ModelName, serverPromptTok, serverCacheHitTok, serverCompletionTok);
                }
                else if (!string.IsNullOrEmpty(finalOut))
                {
                    long estIn = messages.Sum(m => ApiUsageTracker.EstimateTokens(m.content) + 4);
                    long estOut = ApiUsageTracker.EstimateTokens(finalOut);
                    ApiUsageTracker.Record(config.ModelName, estIn, 0, estOut);
                }
                return string.IsNullOrEmpty(finalOut) ? await OpenAI(text, token) : finalOut;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return await OpenAI(text, token);
            }
        }

        public static async Task<string> Ollama(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["Ollama"] as OllamaConfig;
            string language = OllamaConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl + "/api/chat");

            var messages = new List<BaseLLMConfig.Message>
            {
                new BaseLLMConfig.Message { role = "system", content = string.Format(Prompt, language) },
                new BaseLLMConfig.Message { role = "user", content = $"🔤 {text} 🔤" }
            };
            
            if (Translator.Setting.ContextAware)
            {
                foreach (var entry in Translator.Caption.AwareContexts)
                {
                    string translatedText = entry.TranslatedText;
                    if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]") ||
                        translatedText.Contains("[错误]") || translatedText.Contains("[警告]"))
                        continue;
                    translatedText = RegexPatterns.NoticePrefix().Replace(translatedText, "");

                    messages.InsertRange(1, [
                        new BaseLLMConfig.Message { role = "user", content = $"🔤 {entry.SourceText} 🔤" },
                        new BaseLLMConfig.Message { role = "assistant", content = $"{translatedText}" }
                    ]);
                }
            }

            var requestData = LLMRequestDataFactory.Create("Ollama", config.ModelName, messages, config.Temperature);

            string jsonContent = JsonSerializer.Serialize(requestData, requestData.GetType());
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");
            client.DefaultRequestHeaders.Clear();

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(apiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                var responseObj = JsonSerializer.Deserialize<OllamaConfig.Response>(responseString);
                var output = responseObj.message.content;
                return RegexPatterns.ModelThinking().Replace(output, "");
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }

        public static async Task<string> OpenRouter(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["OpenRouter"] as OpenRouterConfig;
            string language = OpenRouterConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;
            string apiUrl = "https://openrouter.ai/api/v1/chat/completions";

            var messages = new List<BaseLLMConfig.Message>
            {
                new BaseLLMConfig.Message { role = "system", content = string.Format(Prompt, language) },
                new BaseLLMConfig.Message { role = "user", content = $"🔤 {text} 🔤" }
            };
            
            if (Translator.Setting.ContextAware)
            {
                foreach (var entry in Translator.Caption.AwareContexts)
                {
                    string translatedText = entry.TranslatedText;
                    if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]") ||
                        translatedText.Contains("[错误]") || translatedText.Contains("[警告]"))
                        continue;
                    translatedText = RegexPatterns.NoticePrefix().Replace(translatedText, "");

                    messages.InsertRange(1, [
                        new BaseLLMConfig.Message { role = "user", content = $"🔤 {entry.SourceText} 🔤" },
                        new BaseLLMConfig.Message { role = "assistant", content = $"{translatedText}" }
                    ]);
                }
            }

            var requestData = LLMRequestDataFactory.Create("OpenRouter", config.ModelName, messages, config.Temperature);

            string jsonContent = JsonSerializer.Serialize(requestData, requestData.GetType());
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");
            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {config?.ApiKey}");

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(apiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                var responseContent = await response.Content.ReadAsStringAsync();
                var jsonResponse = JsonSerializer.Deserialize<JsonElement>(responseContent);
                var output = jsonResponse.GetProperty("choices")[0]
                                         .GetProperty("message")
                                         .GetProperty("content")
                                         .GetString() ?? string.Empty;
                return RegexPatterns.ModelThinking().Replace(output, "");
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }

        public static async Task<string> Google(string text, CancellationToken token = default)
        {
            var language = Translator.Setting?.TargetLanguage;

            string encodedText = Uri.EscapeDataString(text);
            var url = $"https://clients5.google.com/translate_a/t?" +
                      $"client=dict-chrome-ex&sl=auto&" +
                      $"tl={language}&" +
                      $"q={encodedText}";

            HttpResponseMessage response;
            try
            {
                response = await client.GetAsync(url, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();

                var responseObj = JsonSerializer.Deserialize<List<List<string>>>(responseString);

                string translatedText = responseObj[0][0];
                return translatedText;
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }

        public static async Task<string> Google2(string text, CancellationToken token = default)
        {
            string apiKey = "AIzaSyA6EEtrDCfBkHV8uU2lgGY-N383ZgAOo7Y";
            var language = Translator.Setting?.TargetLanguage;
            string strategy = "2";

            string encodedText = Uri.EscapeDataString(text);
            string url = $"https://dictionaryextension-pa.googleapis.com/v1/dictionaryExtensionData?" +
                         $"language={language}&" +
                         $"key={apiKey}&" +
                         $"term={encodedText}&" +
                         $"strategy={strategy}";

            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-referer", "chrome-extension://mgijmajocgfcbeboacabfgobmjgjcoja");

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync();

                using var jsonDoc = JsonDocument.Parse(responseBody);
                var root = jsonDoc.RootElement;

                if (root.TryGetProperty("translateResponse", out JsonElement translateResponse))
                {
                    string translatedText = translateResponse.GetProperty("translateText").GetString();
                    return translatedText;
                }
                else
                    return "[ERROR] Translation Failed: Unexpected API response format";
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }

        public static async Task<string> DeepL(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["DeepL"] as DeepLConfig;
            string language = DeepLConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl);

            var requestData = new
            {
                text = new[] { text },
                target_lang = language
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("Authorization", $"DeepL-Auth-Key {config?.ApiKey}");

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(apiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(responseString);

                if (doc.RootElement.TryGetProperty("translations", out var translations) &&
                    translations.ValueKind == JsonValueKind.Array && translations.GetArrayLength() > 0)
                {
                    return translations[0].GetProperty("text").GetString();
                }
                return "[ERROR] Translation Failed: No valid feedback";
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }


        public static async Task<string> Youdao(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["Youdao"] as YoudaoConfig;
            string language = YoudaoConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;

            string salt = DateTime.Now.Millisecond.ToString();
            string sign = BitConverter.ToString(
                MD5.Create().ComputeHash(
                    Encoding.UTF8.GetBytes($"{config.AppKey}{text}{salt}{config.AppSecret}"))).Replace("-", "").ToLower();

            var parameters = new Dictionary<string, string>
            {
                ["q"] = text,
                ["from"] = "auto",
                ["to"] = language,
                ["appKey"] = config.AppKey,
                ["salt"] = salt,
                ["sign"] = sign
            };

            var content = new FormUrlEncodedContent(parameters);
            client.DefaultRequestHeaders.Clear();

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(config.ApiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                var responseObj = JsonSerializer.Deserialize<YoudaoConfig.TranslationResult>(responseString);

                if (responseObj.errorCode != "0")
                    return $"[ERROR] Translation Failed: Youdao Error - {responseObj.errorCode}";

                return responseObj.translation?.FirstOrDefault() ?? "[ERROR] Translation Failed: No content";
            }
            else
            {
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
            }
        }

        public static async Task<string> MTranServer(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["MTranServer"] as MTranServerConfig;
            string targetLanguage = MTranServerConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;
            string sourceLanguage = config.SourceLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl);

            var requestData = new
            {
                text = text,
                to = targetLanguage,
                from = sourceLanguage
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {config?.ApiKey}");

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(apiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                var responseObj = JsonSerializer.Deserialize<MTranServerConfig.Response>(responseString);
                return responseObj.result;
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }

        public static async Task<string> Baidu(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["Baidu"] as BaiduConfig;
            string language = BaiduConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;

            string salt = DateTime.Now.Millisecond.ToString();
            string sign = BitConverter.ToString(
                MD5.Create().ComputeHash(
                    Encoding.UTF8.GetBytes($"{config.AppId}{text}{salt}{config.AppSecret}"))).Replace("-", "").ToLower();

            var parameters = new Dictionary<string, string>
            {
                ["q"] = text,
                ["from"] = "auto",
                ["to"] = language,
                ["appid"] = config.AppId,
                ["salt"] = salt,
                ["sign"] = sign
            };

            var content = new FormUrlEncodedContent(parameters);
            client.DefaultRequestHeaders.Clear();

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(config.ApiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                var responseObj = JsonSerializer.Deserialize<BaiduConfig.TranslationResult>(responseString);

                if (responseObj.error_code is not null && responseObj.error_code != "0")
                    return $"[ERROR] Translation Failed: Baidu Error - {responseObj.error_code}";

                return responseObj.trans_result?.FirstOrDefault()?.dst ?? "[ERROR] Translation Failed: No content";
            }
            else
            {
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
            }
        }

        public static async Task<string> LibreTranslate(string text, CancellationToken token = default)
        {
            var config = Translator.Setting["LibreTranslate"] as LibreTranslateConfig;
            string targetLanguage = LibreTranslateConfig.SupportedLanguages.TryGetValue(
                Translator.Setting.TargetLanguage, out var langValue) ? langValue : Translator.Setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl);

            var requestData = new
            {
                q = text,
                target = targetLanguage,
                source = "auto",
                format = "text",
                api_key = config?.ApiKey
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            client.DefaultRequestHeaders.Clear();

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(apiUrl, content, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return $"[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
                           $"please use a faster API or check network connection.";
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            if (response.IsSuccessStatusCode)
            {
                string responseString = await response.Content.ReadAsStringAsync();
                var responseObj = JsonSerializer.Deserialize<LibreTranslateConfig.Response>(responseString);
                return responseObj.translatedText;
            }
            else
                return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
        }
    }

    public class ConfigDictConverter : JsonConverter<Dictionary<string, List<TranslateAPIConfig>>>
    {
        public override Dictionary<string, List<TranslateAPIConfig>> Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected a StartObject token.");
            var configs = new Dictionary<string, List<TranslateAPIConfig>>();

            reader.Read();
            while (reader.TokenType == JsonTokenType.PropertyName)
            {
                string key = reader.GetString();
                reader.Read();

                var configType = Type.GetType($"LiveCaptionsTranslator.models.{key}Config");
                TranslateAPIConfig config;

                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    var list = new List<TranslateAPIConfig>();
                    reader.Read();

                    while (reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (configType != null && typeof(TranslateAPIConfig).IsAssignableFrom(configType))
                            config = (TranslateAPIConfig)JsonSerializer.Deserialize(ref reader, configType, options);
                        else
                            config = (TranslateAPIConfig)JsonSerializer.Deserialize(ref reader, typeof(TranslateAPIConfig), options);

                        list.Add(config);
                        reader.Read();
                    }
                    configs[key] = list;
                }
                else
                    throw new JsonException("Expected a StartObject token or a StartArray token.");

                reader.Read();
            }

            if (reader.TokenType != JsonTokenType.EndObject)
                throw new JsonException("Expected an EndObject token.");
            return configs;
        }

        public override void Write(
            Utf8JsonWriter writer, Dictionary<string, List<TranslateAPIConfig>> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var kvp in value)
            {
                writer.WritePropertyName(kvp.Key);
                var configType = Type.GetType($"LiveCaptionsTranslator.models.{kvp.Key}Config");

                if (kvp.Value is IEnumerable<TranslateAPIConfig> configList)
                {
                    writer.WriteStartArray();
                    foreach (var config in configList)
                    {
                        if (configType != null && typeof(TranslateAPIConfig).IsAssignableFrom(configType))
                            JsonSerializer.Serialize(writer, config, configType, options);
                        else
                            JsonSerializer.Serialize(writer, config, typeof(TranslateAPIConfig), options);
                    }
                    writer.WriteEndArray();
                }
                else
                    throw new JsonException($"Unsupported config type: {kvp.Value.GetType()}");
            }
            writer.WriteEndObject();
        }
    }
}
