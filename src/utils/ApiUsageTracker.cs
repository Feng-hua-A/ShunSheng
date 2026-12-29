using System.IO;
using System.Text.Json;

namespace LiveCaptionsTranslator.utils
{
    public sealed class UsageBucket
    {
        public long RequestCount { get; set; }
        public long PromptTokens { get; set; }
        public long CacheHitTokens { get; set; }
        public long CompletionTokens { get; set; }
        public double CostCny { get; set; }

        public long TotalTokens => PromptTokens + CompletionTokens;

        public void Add(long prompt, long cacheHit, long completion, double costCny)
        {
            RequestCount++;
            PromptTokens += Math.Max(0, prompt);
            CacheHitTokens += Math.Max(0, Math.Min(cacheHit, prompt));
            CompletionTokens += Math.Max(0, completion);
            CostCny += Math.Max(0, costCny);
        }

        public void Reset()
        {
            RequestCount = 0;
            PromptTokens = 0;
            CacheHitTokens = 0;
            CompletionTokens = 0;
            CostCny = 0;
        }
    }

    public sealed class PersistedUsageData
    {
        public string TodayDate { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
        public UsageBucket Today { get; set; } = new();
        public UsageBucket Total { get; set; } = new();
        public double DailyBudgetCny { get; set; } = 5.0; // 今日等效金额预警阈值（¥），0 = 关闭提醒
    }

    public readonly record struct UsageSnapshot(
        long SessionRequests,
        long SessionTokens,
        double SessionCostCny,
        long TodayRequests,
        long TodayPromptTokens,
        long TodayCacheHitTokens,
        long TodayCompletionTokens,
        double TodayCostCny,
        long TotalRequests,
        long TotalTokens,
        double TotalCostCny,
        double DailyBudgetCny,
        string LastModelName);

    /// <summary>
    /// 类 CC Switch 的 AI API Token 消耗与等效金额实时统计器：
    /// - 精准接收 DeepSeek / OpenAI 的 usage（含 prompt_cache_hit_tokens 缓存命中折扣）；
    /// - 对不返回 usage 的中转站自动进行高精度中英文启发式估算；
    /// - 按主流模型公开费率实时折算等效人民币（¥）与美元（$），持久化到 usage_stats.json 并支持每日预算提醒。
    /// </summary>
    public static class ApiUsageTracker
    {
        private const string StatsFileName = "usage_stats.json";
        private const double UsdToCny = 7.25;

        private static readonly object SyncLock = new();
        private static readonly UsageBucket SessionBucket = new();
        private static PersistedUsageData data = LoadFromDisk();
        private static string lastModelName = "deepseek-chat";
        private static bool budgetAlertFiredToday = false;
        private static long lastSaveTick = 0;

        public static event Action<UsageSnapshot>? UsageChanged;
        public static event Action<double, double>? BudgetExceeded;

        private static string GetStatsPath() => Path.Combine(Directory.GetCurrentDirectory(), StatsFileName);

        private static PersistedUsageData LoadFromDisk()
        {
            try
            {
                string p = GetStatsPath();
                if (File.Exists(p))
                {
                    var loaded = JsonSerializer.Deserialize<PersistedUsageData>(File.ReadAllText(p));
                    if (loaded != null)
                    {
                        EnsureDateFreshUnsafe(loaded);
                        return loaded;
                    }
                }
            }
            catch { }
            return new PersistedUsageData();
        }

        private static void EnsureDateFreshUnsafe(PersistedUsageData d)
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!string.Equals(d.TodayDate, today, StringComparison.Ordinal))
            {
                d.TodayDate = today;
                d.Today.Reset();
                budgetAlertFiredToday = false;
            }
        }

        private static void SaveUnsafe(bool force = false)
        {
            long now = Environment.TickCount64;
            if (!force && now - lastSaveTick < 2500) return;
            lastSaveTick = now;
            try
            {
                string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(GetStatsPath(), json);
            }
            catch { }
        }

        /// <summary>
        /// 获取模型每百万 Token 单价（人民币 ¥ / 1M tokens）：(缓存命中输入, 普通输入, 输出)
        /// </summary>
        public static (double CacheHitCnyPerM, double InputCnyPerM, double OutputCnyPerM) GetModelPricingCnyPerMillion(string? modelName)
        {
            string m = (modelName ?? string.Empty).Trim().ToLowerInvariant();

            // DeepSeek V3 / chat 官方标准费率（CNY / 1M tokens）
            if (m.Contains("deepseek-chat") || m.Contains("deepseek-v3"))
                return (0.50, 2.00, 8.00);

            // DeepSeek R1 / reasoner
            if (m.Contains("deepseek-reasoner") || m.Contains("deepseek-r1"))
                return (1.00, 4.00, 16.00);

            // OpenAI GPT-4o-mini / GPT-4.1-mini
            if (m.Contains("4o-mini") || m.Contains("4.1-mini"))
                return (0.075 * UsdToCny, 0.15 * UsdToCny, 0.60 * UsdToCny);

            if (m.Contains("4.1-nano"))
                return (0.025 * UsdToCny, 0.10 * UsdToCny, 0.40 * UsdToCny);

            // OpenAI GPT-4o / GPT-4.1
            if (m.Contains("gpt-4o") || m.Contains("gpt-4.1"))
                return (1.25 * UsdToCny, 2.50 * UsdToCny, 10.0 * UsdToCny);

            // Gemini Flash 系列
            if (m.Contains("gemini") && m.Contains("flash"))
                return (0.04 * UsdToCny, 0.15 * UsdToCny, 0.60 * UsdToCny);

            // Qwen-Turbo / Plus
            if (m.Contains("qwen-turbo") || m.Contains("qwen-flash"))
                return (0.15, 0.30, 0.60);
            if (m.Contains("qwen"))
                return (0.40, 0.80, 2.00);

            // Claude Haiku / Sonnet
            if (m.Contains("haiku"))
                return (0.08 * UsdToCny, 0.80 * UsdToCny, 4.0 * UsdToCny);
            if (m.Contains("sonnet"))
                return (0.30 * UsdToCny, 3.00 * UsdToCny, 15.0 * UsdToCny);

            // 默认按 DeepSeek V3 通用档估算
            return (0.50, 2.00, 8.00);
        }

        public static long EstimateTokens(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double est = 0;
            foreach (char c in text)
                est += c >= 0x2E80 ? 1.05 : 0.32;
            return Math.Max(1, (long)Math.Ceiling(est));
        }

        public static void Record(string? modelName, long promptTokens, long cacheHitTokens, long completionTokens)
        {
            if (promptTokens <= 0 && completionTokens <= 0) return;

            UsageSnapshot snap;
            bool fireBudget = false;
            double todayCost = 0, budget = 0;

            lock (SyncLock)
            {
                EnsureDateFreshUnsafe(data);
                if (!string.IsNullOrWhiteSpace(modelName))
                    lastModelName = modelName.Trim();

                var (hitPrice, missPrice, outPrice) = GetModelPricingCnyPerMillion(lastModelName);
                long hit = Math.Clamp(cacheHitTokens, 0, Math.Max(0, promptTokens));
                long miss = Math.Max(0, promptTokens - hit);
                double costCny = (hit * hitPrice + miss * missPrice + Math.Max(0, completionTokens) * outPrice) / 1_000_000.0;

                SessionBucket.Add(promptTokens, hit, completionTokens, costCny);
                data.Today.Add(promptTokens, hit, completionTokens, costCny);
                data.Total.Add(promptTokens, hit, completionTokens, costCny);
                SaveUnsafe();

                if (data.DailyBudgetCny > 0 && data.Today.CostCny >= data.DailyBudgetCny && !budgetAlertFiredToday)
                {
                    budgetAlertFiredToday = true;
                    fireBudget = true;
                    todayCost = data.Today.CostCny;
                    budget = data.DailyBudgetCny;
                }

                snap = BuildSnapshotUnsafe();
            }

            UsageChanged?.Invoke(snap);
            if (fireBudget) BudgetExceeded?.Invoke(todayCost, budget);
        }

        public static UsageSnapshot GetSnapshot()
        {
            lock (SyncLock)
            {
                EnsureDateFreshUnsafe(data);
                return BuildSnapshotUnsafe();
            }
        }

        public static void SetDailyBudgetCny(double cny)
        {
            UsageSnapshot snap;
            lock (SyncLock)
            {
                data.DailyBudgetCny = Math.Max(0, Math.Round(cny, 2));
                if (data.Today.CostCny < data.DailyBudgetCny)
                    budgetAlertFiredToday = false;
                SaveUnsafe(force: true);
                snap = BuildSnapshotUnsafe();
            }
            UsageChanged?.Invoke(snap);
        }

        public static void ResetToday()
        {
            UsageSnapshot snap;
            lock (SyncLock)
            {
                data.TodayDate = DateTime.Now.ToString("yyyy-MM-dd");
                data.Today.Reset();
                SessionBucket.Reset();
                budgetAlertFiredToday = false;
                SaveUnsafe(force: true);
                snap = BuildSnapshotUnsafe();
            }
            UsageChanged?.Invoke(snap);
        }

        public static void ResetAll()
        {
            UsageSnapshot snap;
            lock (SyncLock)
            {
                data.TodayDate = DateTime.Now.ToString("yyyy-MM-dd");
                data.Today.Reset();
                data.Total.Reset();
                SessionBucket.Reset();
                budgetAlertFiredToday = false;
                SaveUnsafe(force: true);
                snap = BuildSnapshotUnsafe();
            }
            UsageChanged?.Invoke(snap);
        }

        public static string FormatTokens(long tokens)
        {
            if (tokens >= 1_000_000) return $"{tokens / 1_000_000.0:0.00}M";
            if (tokens >= 1_000) return $"{tokens / 1_000.0:0.0}K";
            return tokens.ToString();
        }

        public static string FormatCny(double cny)
        {
            if (cny <= 0) return "¥0.00";
            if (cny < 0.01) return $"¥{cny:0.0000}";
            if (cny < 1.0) return $"¥{cny:0.000}";
            return $"¥{cny:0.00}";
        }

        public static string FormatUsdFromCny(double cny)
        {
            double usd = cny / UsdToCny;
            if (usd <= 0) return "$0.00";
            if (usd < 0.01) return $"${usd:0.0000}";
            return $"${usd:0.000}";
        }

        private static UsageSnapshot BuildSnapshotUnsafe() => new(
            SessionBucket.RequestCount,
            SessionBucket.TotalTokens,
            SessionBucket.CostCny,
            data.Today.RequestCount,
            data.Today.PromptTokens,
            data.Today.CacheHitTokens,
            data.Today.CompletionTokens,
            data.Today.CostCny,
            data.Total.RequestCount,
            data.Total.TotalTokens,
            data.Total.CostCny,
            data.DailyBudgetCny,
            lastModelName);
    }
}
