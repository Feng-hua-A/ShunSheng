using System.ComponentModel;
using System.Runtime.CompilerServices;
using LiveCaptionsTranslator.Utils;

namespace LiveCaptionsTranslator.models
{
    public class CustomPromptPreset
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Name { get; set; } = "自定义风格";
        public string Description { get; set; } = string.Empty;
        public string Prompt { get; set; } = string.Empty;
        public string Glossary { get; set; } = string.Empty; // 该场景专属高频易误识别纠错词 & 固定术语表（每行 误词/原词=正确词）
    }

    public class MainWindowState : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private bool topmost = true;
        private bool captionLogEnabled = false;
        private bool latencyShow = false;
        private bool showOriginalCaption = false;
        private bool autoOpenOverlay = true;
        private string themeMode = "System"; // System / Dark / Light
        private string uiLanguage = "Auto"; // Auto (detect OS) / zh / en
        private string asrEngine = "SenseVoice"; // SenseVoice / WhisperDistilEn / WhisperTurbo / LiveCaptions
        private string asrLanguage = "auto"; // auto / en / ja / ko / zh
        private bool simultaneousMode = true; // 同传快出：边说边解边翻
        private bool enableDenoiser = true; // GTCRN 神经网络人声降噪
        private bool enableSpeakerDiarization = false; // 多人声纹区分（默认关，看多人访谈/对谈时一键打开）
        private bool enableSpeakerColoring = false; // 多人区分时是否按说话人自动变色（默认关，严格尊重外观主色）
        private bool enableHistoryRecording = false; // 历史记录落盘开关（默认暂停不写盘，同声传译归档时手动开启）
        private bool minimizeToTrayOnClose = true; // 点击关闭按钮时是否最小化到系统托盘后台驻留（默认开启，可切直接退出）
        private string acceleratorMode = "Auto"; // Auto / Cuda / Vulkan / Cpu
        private string selectedGpuName = "Auto"; // Auto (自动优先独显) 或具体 DXGI 显卡名称
        private string audioSourceProcess = ""; // 空=全部系统声音，否则按进程名绑定独立抓音
        private string glossary = ""; // 当前生效的固定纠错与术语表（切换预设时自动联动）
        private Dictionary<string, string> builtInPresetGlossaries = new(); // 内置预设（general/anime/adult）各自独立的专属纠错词表
        private List<CustomPromptPreset> customPresets = new();

        public bool Topmost
        {
            get => topmost;
            set
            {
                topmost = value;
                OnPropertyChanged("Topmost");
            }
        }
        public bool CaptionLogEnabled
        {
            get => captionLogEnabled;
            set
            {
                captionLogEnabled = value;
                OnPropertyChanged("CaptionLogEnabled");
            }
        }
        public bool LatencyShow
        {
            get => latencyShow;
            set
            {
                latencyShow = value;
                OnPropertyChanged("LatencyShow");
            }
        }
        public bool ShowOriginalCaption
        {
            get => showOriginalCaption;
            set
            {
                showOriginalCaption = value;
                OnPropertyChanged("ShowOriginalCaption");
            }
        }
        public bool AutoOpenOverlay
        {
            get => autoOpenOverlay;
            set
            {
                autoOpenOverlay = value;
                OnPropertyChanged("AutoOpenOverlay");
            }
        }
        public string ThemeMode
        {
            get => themeMode;
            set
            {
                themeMode = string.IsNullOrWhiteSpace(value) ? "System" : value;
                OnPropertyChanged("ThemeMode");
            }
        }
        public string UiLanguage
        {
            get => uiLanguage;
            set
            {
                uiLanguage = string.IsNullOrWhiteSpace(value) ? "Auto" : value;
                OnPropertyChanged("UiLanguage");
            }
        }
        public string AsrEngine
        {
            get => asrEngine;
            set
            {
                asrEngine = string.IsNullOrWhiteSpace(value) ? "SenseVoice" : value;
                OnPropertyChanged("AsrEngine");
            }
        }
        public string AsrLanguage
        {
            get => asrLanguage;
            set
            {
                asrLanguage = string.IsNullOrWhiteSpace(value) ? "auto" : value;
                OnPropertyChanged("AsrLanguage");
            }
        }
        public bool SimultaneousMode
        {
            get => simultaneousMode;
            set
            {
                simultaneousMode = value;
                OnPropertyChanged("SimultaneousMode");
            }
        }
        public bool EnableDenoiser
        {
            get => enableDenoiser;
            set
            {
                enableDenoiser = value;
                OnPropertyChanged("EnableDenoiser");
            }
        }
        public bool EnableSpeakerDiarization
        {
            get => enableSpeakerDiarization;
            set
            {
                enableSpeakerDiarization = value;
                OnPropertyChanged("EnableSpeakerDiarization");
            }
        }
        public bool EnableSpeakerColoring
        {
            get => enableSpeakerColoring;
            set
            {
                enableSpeakerColoring = value;
                OnPropertyChanged("EnableSpeakerColoring");
            }
        }
        public bool EnableHistoryRecording
        {
            get => enableHistoryRecording;
            set
            {
                enableHistoryRecording = value;
                OnPropertyChanged("EnableHistoryRecording");
            }
        }
        public bool MinimizeToTrayOnClose
        {
            get => minimizeToTrayOnClose;
            set
            {
                minimizeToTrayOnClose = value;
                OnPropertyChanged("MinimizeToTrayOnClose");
            }
        }
        public string AcceleratorMode
        {
            get => acceleratorMode;
            set
            {
                acceleratorMode = string.IsNullOrWhiteSpace(value) ? "Auto" : value;
                OnPropertyChanged("AcceleratorMode");
            }
        }
        public string SelectedGpuName
        {
            get => selectedGpuName;
            set
            {
                selectedGpuName = string.IsNullOrWhiteSpace(value) ? "Auto" : value;
                OnPropertyChanged("SelectedGpuName");
            }
        }
        public string AudioSourceProcess
        {
            get => audioSourceProcess;
            set
            {
                audioSourceProcess = value ?? "";
                OnPropertyChanged("AudioSourceProcess");
            }
        }
        public string Glossary
        {
            get => glossary;
            set
            {
                glossary = value ?? "";
                OnPropertyChanged("Glossary");
            }
        }
        public Dictionary<string, string> BuiltInPresetGlossaries
        {
            get => builtInPresetGlossaries;
            set
            {
                builtInPresetGlossaries = value ?? new Dictionary<string, string>();
                OnPropertyChanged("BuiltInPresetGlossaries");
            }
        }

        public void NotifyBuiltInGlossariesChanged() => OnPropertyChanged("BuiltInPresetGlossaries");

        public List<CustomPromptPreset> CustomPresets
        {
            get => customPresets;
            set
            {
                customPresets = value ?? new List<CustomPromptPreset>();
                OnPropertyChanged("CustomPresets");
            }
        }

        public void NotifyCustomPresetsChanged() => OnPropertyChanged("CustomPresets");

        public void OnPropertyChanged([CallerMemberName] string propName = "")
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
            Translator.Setting?.Save();
        }
    }

    public class OverlayWindowState : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private int fontSize = 15;
        private Color fontColor = Color.White;
        private FontBold fontBold = FontBold.None;
        private double fontStroke = 0.0;
        
        private Color backgroundColor = Color.Black;
        private int opacity = 150;
        private CaptionVisible onlyMode = CaptionVisible.TranslationOnly;
        private int autoHideSeconds = 4;
        private bool clickThrough = false;
        private bool centerAlign = true;
        private int windowWidth = 860;
        private double lineSpacing = 1.35;
        private double letterSpacing = 0.5;
        private string transitionEffect = "SlideUp"; // SlideUp / Fade / None

        public int FontSize
        {
            get => fontSize;
            set
            {
                fontSize = value;
                OnPropertyChanged("FontSize");
            }
        }
        public Color FontColor
        {
            get => fontColor;
            set
            {
                fontColor = value;
                OnPropertyChanged("FontColor");
            }
        }
        public FontBold FontBold
        {
            get => fontBold;
            set
            {
                fontBold = value;
                OnPropertyChanged("FontBold");
            }
        }
        public double FontStroke
        {
            get => fontStroke;
            set
            {
                fontStroke = value;
                OnPropertyChanged("FontStroke");
            }
        }
        public Color BackgroundColor
        {
            get => backgroundColor;
            set
            {
                backgroundColor = value;
                OnPropertyChanged("BackgroundColor");
            }
        }
        public int Opacity
        {
            get => opacity;
            set
            {
                opacity = value;
                OnPropertyChanged("Opacity");
            }
        }
        public CaptionVisible OnlyMode
        {
            get => onlyMode;
            set
            {
                onlyMode = value;
                OnPropertyChanged("OnlyMode");
            }
        }
        public int AutoHideSeconds
        {
            get => autoHideSeconds;
            set
            {
                autoHideSeconds = value;
                OnPropertyChanged("AutoHideSeconds");
            }
        }
        public bool ClickThrough
        {
            get => clickThrough;
            set
            {
                clickThrough = value;
                OnPropertyChanged("ClickThrough");
            }
        }
        public bool CenterAlign
        {
            get => centerAlign;
            set
            {
                centerAlign = value;
                OnPropertyChanged("CenterAlign");
            }
        }
        public int WindowWidth
        {
            get => windowWidth;
            set
            {
                int clamped = Math.Clamp(value, 420, 1800);
                if (windowWidth == clamped) return;
                windowWidth = clamped;
                OnPropertyChanged("WindowWidth");
            }
        }
        public double LineSpacing
        {
            get => lineSpacing;
            set
            {
                double clamped = Math.Round(Math.Clamp(value, 1.0, 2.2), 2);
                if (Math.Abs(lineSpacing - clamped) < 0.001) return;
                lineSpacing = clamped;
                OnPropertyChanged("LineSpacing");
            }
        }
        public double LetterSpacing
        {
            get => letterSpacing;
            set
            {
                double clamped = Math.Round(Math.Clamp(value, 0.0, 8.0), 1);
                if (Math.Abs(letterSpacing - clamped) < 0.001) return;
                letterSpacing = clamped;
                OnPropertyChanged("LetterSpacing");
            }
        }
        public string TransitionEffect
        {
            get => transitionEffect;
            set
            {
                string val = string.IsNullOrWhiteSpace(value) ? "SlideUp" : value;
                if (transitionEffect == val) return;
                transitionEffect = val;
                OnPropertyChanged("TransitionEffect");
            }
        }

        public void OnPropertyChanged([CallerMemberName] string propName = "")
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
            Translator.Setting?.Save();
        }
    }
}