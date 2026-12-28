using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace LiveCaptionsTranslator.utils
{
    public static class ThemeManager
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        public static bool IsCurrentLight { get; private set; } = false;

        public static bool IsSystemLightTheme()
        {
            try
            {
                object? val = Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 0);
                return val is int i && i == 1;
            }
            catch
            {
                return false;
            }
        }

        public static bool ResolveIsLight(string? mode)
        {
            return (mode ?? "System").ToLowerInvariant() switch
            {
                "light" => true,
                "dark" => false,
                _ => IsSystemLightTheme()
            };
        }

        public static void ApplyTheme(string? mode, Window? targetWindow = null)
        {
            bool light = ResolveIsLight(mode);
            IsCurrentLight = light;

            ApplicationThemeManager.Apply(light ? ApplicationTheme.Light : ApplicationTheme.Dark);

            var res = Application.Current?.Resources;
            if (res == null) return;

            if (light)
            {
                // 参考 Apple macOS Sequoia / Stripe Dashboard 的柔和冷瓷亮色体系
                SetBrush(res, "BgRootBrush", "#F2F5FA");
                SetBrush(res, "BgHeaderBrush", "#FFFFFF");
                SetBrush(res, "BgCardBrush", "#FFFFFF");
                SetBrush(res, "BgCardHoverBrush", "#F8FAFF");
                SetBrush(res, "BgInputBrush", "#F8FAFC");
                SetBrush(res, "BgNavTrackBrush", "#EDF1F7");
                SetBrush(res, "BgNavActiveBrush", "#FFFFFF");
                SetBrush(res, "BgMonitorStartBrush", "#FFFFFF");
                SetBrush(res, "BgMonitorEndBrush", "#F1F5FD");
                SetBrush(res, "BgPreviewStartBrush", "#EEF3FA");
                SetBrush(res, "BgPreviewEndBrush", "#DCE6F5");
                SetBrush(res, "BgPillBrush", "#F1F5F9");
                SetBrush(res, "BgPillHoverBrush", "#E2E8F0");
                SetBrush(res, "BgBtnBrush", "#F1F5F9");
                SetBrush(res, "BgBtnHoverBrush", "#E2E8F0");
                SetBrush(res, "BgTableHeaderBrush", "#F8FAFC");
                SetBrush(res, "BgTableAltRowBrush", "#F8FAFC");
                SetBrush(res, "BgTableSelBrush", "#DBEAFE");
                SetBrush(res, "BgToggleTrackBrush", "#CBD5E1");
                SetBrush(res, "BgSliderTrackBrush", "#CBD5E1");
                SetBrush(res, "BgToastBrush", "#F5FFFFFF");
                SetBrush(res, "BgBadgeBrush", "#E8F0FE");
                SetBrush(res, "BgWarnBtnBrush", "#FEF3C7");
                SetBrush(res, "BgDangerBtnBrush", "#FEE2E2");
                SetBrush(res, "BgConfirmBarBrush", "#FEF2F2");

                SetBrush(res, "BorderSubtleBrush", "#DCE3EE");
                SetBrush(res, "BorderStrongBrush", "#B8C5D9");
                SetBrush(res, "BorderWindowBrush", "#CBD5E1");
                SetBrush(res, "BorderMonitorBrush", "#C7D7F2");
                SetBrush(res, "BorderWarnBrush", "#F59E0B");
                SetBrush(res, "BorderDangerBrush", "#EF4444");

                SetBrush(res, "TextPrimaryBrush", "#0F172A");
                SetBrush(res, "TextSecondaryBrush", "#475569");
                SetBrush(res, "TextMutedBrush", "#64748B");
                SetBrush(res, "TextBadgeBrush", "#1D4ED8");
                SetBrush(res, "TextWarnBrush", "#B45309");
                SetBrush(res, "TextDangerBrush", "#B91C1C");

                SetBrush(res, "AccentBrush", "#2563EB");
                SetBrush(res, "AccentHoverBrush", "#1D4ED8");
                SetBrush(res, "AccentSoftBrush", "#1E2563EB");
                SetBrush(res, "ScrollThumbBrush", "#CBD5E1");
                SetBrush(res, "WinCtrlHoverBrush", "#E2E8F0");
            }
            else
            {
                // 影院曜石深色体系
                SetBrush(res, "BgRootBrush", "#0C0F15");
                SetBrush(res, "BgHeaderBrush", "#10151F");
                SetBrush(res, "BgCardBrush", "#151B26");
                SetBrush(res, "BgCardHoverBrush", "#1B2331");
                SetBrush(res, "BgInputBrush", "#0F141D");
                SetBrush(res, "BgNavTrackBrush", "#0A0D13");
                SetBrush(res, "BgNavActiveBrush", "#243552");
                SetBrush(res, "BgMonitorStartBrush", "#131A29");
                SetBrush(res, "BgMonitorEndBrush", "#172033");
                SetBrush(res, "BgPreviewStartBrush", "#0E1C33");
                SetBrush(res, "BgPreviewEndBrush", "#0C1526");
                SetBrush(res, "BgPillBrush", "#1C2433");
                SetBrush(res, "BgPillHoverBrush", "#253147");
                SetBrush(res, "BgBtnBrush", "#1E2738");
                SetBrush(res, "BgBtnHoverBrush", "#273349");
                SetBrush(res, "BgTableHeaderBrush", "#10151F");
                SetBrush(res, "BgTableAltRowBrush", "#121722");
                SetBrush(res, "BgTableSelBrush", "#21314E");
                SetBrush(res, "BgToggleTrackBrush", "#273244");
                SetBrush(res, "BgSliderTrackBrush", "#253044");
                SetBrush(res, "BgToastBrush", "#EE162033");
                SetBrush(res, "BgBadgeBrush", "#1C2942");
                SetBrush(res, "BgWarnBtnBrush", "#3D2E12");
                SetBrush(res, "BgDangerBtnBrush", "#361820");
                SetBrush(res, "BgConfirmBarBrush", "#2E151B");

                SetBrush(res, "BorderSubtleBrush", "#232C3D");
                SetBrush(res, "BorderStrongBrush", "#3A4B66");
                SetBrush(res, "BorderWindowBrush", "#1F293B");
                SetBrush(res, "BorderMonitorBrush", "#273552");
                SetBrush(res, "BorderWarnBrush", "#D97706");
                SetBrush(res, "BorderDangerBrush", "#B91C1C");

                SetBrush(res, "TextPrimaryBrush", "#F1F5F9");
                SetBrush(res, "TextSecondaryBrush", "#94A3B8");
                SetBrush(res, "TextMutedBrush", "#64748B");
                SetBrush(res, "TextBadgeBrush", "#8FB4FF");
                SetBrush(res, "TextWarnBrush", "#FDE68A");
                SetBrush(res, "TextDangerBrush", "#FCA5A5");

                SetBrush(res, "AccentBrush", "#4F8CFF");
                SetBrush(res, "AccentHoverBrush", "#639BFF");
                SetBrush(res, "AccentSoftBrush", "#244F8CFF");
                SetBrush(res, "ScrollThumbBrush", "#334155");
                SetBrush(res, "WinCtrlHoverBrush", "#223047");
            }

            if (targetWindow != null)
            {
                var hwnd = new WindowInteropHelper(targetWindow).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int useDark = light ? 0 : 1;
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                }
            }
        }

        private static void SetBrush(ResourceDictionary res, string key, string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            res[key] = new SolidColorBrush(color);
        }
    }
}
