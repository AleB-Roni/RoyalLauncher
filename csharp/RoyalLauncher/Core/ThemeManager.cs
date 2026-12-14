using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace RoyalLauncher.Core
{
    /// <summary>Hell/Dunkel – dieselben Farben wie die PowerShell-Version 2.1.</summary>
    public static class ThemeManager
    {
        public static readonly Dictionary<string, Dictionary<string, string>> Palettes = new Dictionary<string, Dictionary<string, string>>
        {
            ["Light"] = new Dictionary<string, string>
            {
                ["Bg"] = "#F5F6FA", ["CardBg"] = "#FFFFFF", ["Text"] = "#111827", ["Muted"] = "#6B7280", ["Line"] = "#E4E7EF", ["Hover"] = "#F1F2F7",
                ["Accent"] = "#4F46E5", ["AccentHover"] = "#4338CA", ["AccentLight"] = "#EEF0FF", ["OnAccent"] = "#FFFFFF",
                ["InputBg"] = "#FFFFFF", ["FieldBg"] = "#F6F7FB", ["AltRow"] = "#FAFAFD", ["SearchBg"] = "#F6F7FB", ["Badge"] = "#EEF0F6",
                ["Placeholder"] = "#9CA3AF", ["ToastBg"] = "#111827", ["ToastText"] = "#FFFFFF", ["DangerFg"] = "#DC2626", ["DangerLine"] = "#FECACA",
                ["SelText"] = "#111827", ["ScrollThumb"] = "#CBD0DC", ["KeyIcon"] = "#D97706",
            },
            ["Dark"] = new Dictionary<string, string>
            {
                ["Bg"] = "#0E1015", ["CardBg"] = "#161920", ["Text"] = "#E6E8EE", ["Muted"] = "#8B93A3", ["Line"] = "#262B35", ["Hover"] = "#1F232C",
                ["Accent"] = "#6366F1", ["AccentHover"] = "#4F46E5", ["AccentLight"] = "#272B55", ["OnAccent"] = "#FFFFFF",
                ["InputBg"] = "#11141A", ["FieldBg"] = "#1C2029", ["AltRow"] = "#191C24", ["SearchBg"] = "#11141A", ["Badge"] = "#242935",
                ["Placeholder"] = "#5F6675", ["ToastBg"] = "#2A2F3B", ["ToastText"] = "#FFFFFF", ["DangerFg"] = "#F87171", ["DangerLine"] = "#7F1D1D",
                ["SelText"] = "#F3F4F6", ["ScrollThumb"] = "#363C49", ["KeyIcon"] = "#F59E0B",
            },
        };

        public static string Effective { get; private set; } = "Light";

        public static string SystemTheme()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    if (k?.GetValue("AppsUseLightTheme") is int v && v == 0) return "Dark";
            }
            catch { }
            return "Light";
        }

        public static Brush MakeBrush(string color)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            return b;
        }

        public static void Apply(string mode)
        {
            if (mode != "Light" && mode != "Dark") mode = SystemTheme();
            Effective = mode;
            var res = Application.Current.Resources;
            foreach (var kv in Palettes[mode]) res[kv.Key] = MakeBrush(kv.Value);
            // Auswahlfarben (auch ohne Fokus) passend zum Theme
            res[SystemColors.HighlightBrushKey] = MakeBrush(Palettes[mode]["AccentLight"]);
            res[SystemColors.InactiveSelectionHighlightBrushKey] = MakeBrush(Palettes[mode]["AccentLight"]);
            res[SystemColors.HighlightTextBrushKey] = MakeBrush(Palettes[mode]["SelText"]);
            res[SystemColors.InactiveSelectionHighlightTextBrushKey] = MakeBrush(Palettes[mode]["SelText"]);
        }
    }
}
