using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// 瞬声同译 (ShunSheng) 中英双语本地化引擎：
    /// - UiLanguage = "Auto" 时自动检测 Windows 系统界面语言：中文系统用简体中文，非中文系统自动切换英文；
    /// - 支持随时一键无重启切换中 / EN，基于附加属性保留原文实现无损往返切换。
    /// </summary>
    public static class I18n
    {
        public static readonly DependencyProperty OriginalZhTextProperty = DependencyProperty.RegisterAttached(
            "OriginalZhText",
            typeof(string),
            typeof(I18n),
            new PropertyMetadata(null));

        public static bool IsEnglish { get; private set; } = false;

        public static bool IsSystemChinese()
        {
            string name = CultureInfo.CurrentUICulture.Name ?? string.Empty;
            return name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ResolveIsEnglish(string? mode)
        {
            return (mode ?? "Auto").Trim().ToLowerInvariant() switch
            {
                "en" or "en-us" or "english" => true,
                "zh" or "zh-cn" or "chinese" => false,
                _ => !IsSystemChinese()
            };
        }

        public static void ApplyLanguage(string? mode)
        {
            IsEnglish = ResolveIsEnglish(mode);
        }

        public static string T(string zh, string en) => IsEnglish ? en : zh;

        // 完整静态 UI 文案对照表（覆盖 4 大视图、所有卡片、滑块标签、按钮、表头与提示）
        private static readonly Dictionary<string, string> ZhToEn = new(StringComparer.Ordinal)
        {
            // 品牌与顶栏导航
            ["瞬声同译"] = "ShunSheng",
            ["实时字幕"] = "ShunSheng",
            ["控制台"] = "Console",
            ["外观预览"] = "Appearance",
            ["引擎设置"] = "Engine",
            ["历史记录"] = "History",

            // 控制台监看屏
            ["点击译文可复制"] = "Click to copy",
            ["正在监听系统音频 · 播放视频即可自动出中文字幕"] = "Listening to system audio · Play any video for instant subtitles",
            ["看外语视频前，直接在下方点一下对应的源语音语种即可切换"] = "Pick the source speech language below before watching foreign videos",

            // 卡 1：声源净化
            ["1. 听写语种与声源净化"] = "1. Speech Language & Audio Isolation",
            ["系统黑条"] = "Sys Bar",
            ["切换模型"] = "Models",
            ["自动"] = "Auto",
            ["英语"] = "EN",
            ["日语"] = "JA",
            ["韩语"] = "KO",
            ["中文"] = "ZH",
            ["刷新"] = "Refresh",
            ["降噪"] = "Denoise",

            // 卡 2：悬浮窗控制
            ["2. 悬浮字幕窗控制"] = "2. Overlay Control",
            ["锁定穿透后鼠标直接点穿字幕不挡进度条；随时回来点这里即可解锁"] = "When click-through is locked, mouse clicks pass straight to your player. Unlock anytime here.",

            // 卡 3：翻译风格预设
            ["3. 翻译风格预设"] = "3. Translation Style Presets",
            ["+ AI 生成风格"] = "+ AI Style",
            ["收起"] = "Hide",
            ["生成并应用"] = "Generate",
            ["输入片源类型或口吻（如：电竞黑话、日综吐槽、科技评测），回车即生成"] = "Enter genre or tone (e.g. FPS esports, comedy, tech review) and press Enter",
            ["常规影视"] = "Cinema",
            ["二次元动漫"] = "Anime",
            ["成人类"] = "Adult",
            ["自定义"] = "Custom",

            // 卡 4：观影显示偏好
            ["4. 观影显示偏好"] = "4. Display Preferences",
            ["仅看译文"] = "Trans Only",
            ["中英双语"] = "Bilingual",
            ["仅看原文"] = "Source Only",
            ["同传快出（边说边翻）"] = "Live Streaming",
            ["主窗显示原文"] = "Show Source",
            ["多人区分"] = "Multi-Speaker",
            ["分人上色"] = "Speaker Colors",
            ["重置声纹"] = "Reset Voices",

            // 视图 2：外观预览
            ["实时字幕预览（下方调整立即同步到桌面悬浮窗）"] = "Live Subtitle Preview (changes sync instantly to desktop overlay)",
            ["字体与配色"] = "Typography & Colors",
            ["字幕字号"] = "Font Size",
            ["文字描边粗细"] = "Text Outline",
            ["行间距"] = "Line Spacing",
            ["字间距"] = "Letter Spacing",
            ["字体粗细"] = "Font Weight",
            ["常规"] = "Regular",
            ["译文加粗"] = "Bold Trans",
            ["全部加粗"] = "Bold All",
            ["字幕文字颜色"] = "Text Color",

            ["背景与行为"] = "Backdrop & Behavior",
            ["字幕栏宽度（也可直接拖悬浮窗左右边）"] = "Subtitle Width (or drag overlay edges)",
            ["背景不透明度（0% 为纯透明）"] = "Backdrop Opacity (0% = transparent)",
            ["背景底色"] = "Backdrop Color",
            ["文字对齐"] = "Alignment",
            ["居中"] = "Center",
            ["左对齐"] = "Left",
            ["静音自动隐藏时间"] = "Auto-Hide on Silence",
            ["保留显示上一句数"] = "Previous Lines Kept",
            ["0 句"] = "0",
            ["1 句"] = "1",
            ["2 句"] = "2",
            ["字幕入画特效"] = "Entrance Effect",
            ["歌词上推"] = "Slide Up",
            ["柔雾淡入"] = "Soft Fade",
            ["无动画"] = "None",
            ["启动自动开悬浮窗"] = "Open overlay on startup",
            ["复位居中"] = "Reset Center",

            // 视图 3：引擎设置
            ["窗口关闭与后台驻留"] = "Window Close & Background Tray",
            ["关闭主窗口时默认收起到右下角系统托盘，悬浮字幕与听写继续后台运行；也可切换为直接退出程序"] = "Minimize to system tray on close so live subtitles keep running, or exit directly",
            ["后台驻留（托盘）"] = "Minimize to Tray",
            ["直接退出程序"] = "Exit Directly",
            ["显卡硬件加速（自动区分核显 / 独显）"] = "GPU Hardware Acceleration (Auto dGPU / iGPU)",
            ["自动优选"] = "Auto Best",
            ["全卡 Vulkan"] = "Vulkan GPU",
            ["纯 CPU"] = "CPU Only",
            ["关闭主窗口时"] = "When Closing",
            ["直接退出"] = "Exit App",
            ["显卡硬件加速"] = "GPU Acceleration",
            ["听写模型库"] = "Speech Model Library",
            ["悬停条目看详情"] = "Hover item for details",
            ["点击「测试连接」验证接口"] = "Click 'Test' to verify API",
            ["API 地址"] = "API Endpoint",
            ["模型名称"] = "Model",
            ["API 消耗统计"] = "API Usage & Cost",
            ["AI 生成译风预设"] = "AI Style & Glossary Generator",
            ["AI 生成"] = "AI Generate",
            ["系统提示词"] = "System Prompt",
            ["误识别纠错与术语表"] = "ASR Fixes & Glossary",
            ["AI 补全词表"] = "AI Fill Terms",
            ["记录已暂停"] = "Recording Paused",
            ["正在记录"] = "Recording ON",
            ["正在监听音频 · 播放即自动出字幕"] = "Listening · Play audio for live subtitles",
            ["同传快出"] = "Fast Stream",
            ["实时预览"] = "Live Preview",
            ["字幕栏宽度"] = "Subtitle Width",
            ["背景不透明度"] = "Background Opacity",
            ["安装 CUDA 加速包"] = "Install CUDA Pack",
            ["安装全卡 Vulkan"] = "Install Vulkan Pack",
            ["API 消耗与等效金额统计"] = "API Token Usage & Equivalent Cost",
            ["按当前模型公开费率估算（含缓存命中折扣）"] = "Estimated by model pricing (incl. cache hit discount)",
            ["日预警(¥)"] = "Daily Alert (¥)",
            ["重置今日"] = "Reset Today",
            ["清空"] = "Clear",
            ["本次会话"] = "This Session",
            ["今日消耗"] = "Today",
            ["历史累计"] = "All-Time Total",
            ["听写模型库（按片源需求一键切换）"] = "Local ASR Model Library (One-Click Switch)",
            ["权重保存在程序 models 目录，支持 CPU / CUDA / Vulkan 自动调度"] = "Weights stored in models folder, auto-scheduled on CPU / CUDA / Vulkan",
            ["翻译接口与密钥"] = "Translation API & Key",
            ["DeepSeek 走 OpenAI 兼容协议，修改后自动保存"] = "DeepSeek uses OpenAI-compatible protocol; changes save automatically",
            ["其他引擎配置"] = "Other Engines",
            ["测试连接"] = "Test API",
            ["接口协议"] = "API Provider",
            ["目标语言"] = "Target Language",
            ["点击右上角「测试连接」验证当前 API 延迟与译文"] = "Click 'Test API' to verify latency and output",
            ["API 地址 (Endpoint)"] = "API Endpoint",
            ["模型名称 (Model)"] = "Model Name",
            ["隐藏密钥"] = "Mask Key",
            ["显示密钥"] = "Show Key",

            ["上下文语境与提示词"] = "Context & Prompt Studio",
            ["上下文联想"] = "Context Aware",
            ["参考前文句数"] = "Context Lines",
            ["显示翻译耗时"] = "Show Latency",
            ["AI 帮写与自定义提示词库（不用手打，输入类型让 API 自动生成）"] = "AI Prompt Generator & Custom Presets (No manual prompt writing)",
            ["生成后自动存入控制台预设"] = "Auto-saved to Console presets",
            ["AI 生成新风格"] = "AI Generate Style",
            ["存为预设"] = "Save Preset",
            ["系统翻译提示词 (Prompt，{0} 自动替换为目标语言)"] = "System Prompt ({0} is replaced with target language)",
            ["修改后自动生效"] = "Auto-saved",
            ["固定术语 / 人名译名表（每行一条：原文=译文，例如 Tifa=蒂法）"] = "Custom Glossary (One per line: Source=Target, e.g. Tifa=蒂法)",
            ["自动注入翻译提示词，固定译名永不翻歪"] = "Injected into prompt for consistent names & terms",

            // 视图 4：历史记录
            ["搜索"] = "Search",
            ["导出 CSV"] = "Export CSV",
            ["清空历史"] = "Clear All",
            ["确认永久清空所有历史翻译记录？此操作不可恢复。"] = "Permanently delete all translation history? This cannot be undone.",
            ["取消"] = "Cancel",
            ["确认清空"] = "Confirm Clear",
            ["时间"] = "Time",
            ["识别原文"] = "Source Speech",
            ["中文译文"] = "Translation",
            ["上一页"] = "Prev",
            ["下一页"] = "Next",
        };

        /// <summary>
        /// 递归本地化整个 WPF 视觉树（双向无损，支持反复中英切换）
        /// </summary>
        public static void LocalizeVisualTree(DependencyObject? root)
        {
            if (root == null) return;

            if (root is TextBlock tb)
            {
                LocalizeTextProperty(tb, () => tb.Text, v => tb.Text = v);
            }
            else if (root is ContentControl cc && cc.Content is string s)
            {
                LocalizeTextProperty(cc, () => s, v => cc.Content = v);
            }
            else if (root is DataGrid dg)
            {
                foreach (var col in dg.Columns)
                {
                    if (col.Header is string hs)
                    {
                        string zh = col.GetValue(OriginalZhTextProperty) as string ?? hs;
                        if (col.GetValue(OriginalZhTextProperty) == null && ZhToEn.ContainsKey(hs))
                            col.SetValue(OriginalZhTextProperty, hs);

                        if (ZhToEn.TryGetValue(zh, out string? en))
                            col.Header = IsEnglish ? en : zh;
                    }
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                LocalizeVisualTree(VisualTreeHelper.GetChild(root, i));
            }
        }

        private static void LocalizeTextProperty(DependencyObject obj, Func<string?> getter, Action<string> setter)
        {
            string? cur = getter();
            if (string.IsNullOrEmpty(cur)) return;

            string? origZh = obj.GetValue(OriginalZhTextProperty) as string;
            if (origZh == null)
            {
                if (!ZhToEn.ContainsKey(cur)) return;
                origZh = cur;
                obj.SetValue(OriginalZhTextProperty, origZh);
            }

            if (ZhToEn.TryGetValue(origZh, out string? en))
            {
                string target = IsEnglish ? en : origZh;
                if (!string.Equals(cur, target, StringComparison.Ordinal))
                    setter(target);
            }
        }
    }
}
