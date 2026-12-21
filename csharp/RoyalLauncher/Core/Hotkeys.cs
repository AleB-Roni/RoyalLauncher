using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Newtonsoft.Json.Linq;

namespace RoyalLauncher.Core
{
    /// <summary>Frei belegbare Tastenkürzel – gespeichert wie in der PowerShell-Version (settings.Hotkeys, KeyGesture-Text; leer = aus).</summary>
    public static class Hotkeys
    {
        public static readonly (string Action, string Label, string Default)[] All =
        {
            ("Connect", "Verbinden", "Ctrl+Return"),
            ("ConnectAs", "Verbinden als … (Konto wählen)", "Ctrl+Shift+Return"),
            ("CopyUser", "Benutzer kopieren", "Ctrl+B"),
            ("CopyPassword", "Passwort kopieren", "Ctrl+P"),
            ("CopyTotp", "TOTP-Code kopieren", "Ctrl+Shift+P"),
            ("CopyHost", "Host kopieren", "Ctrl+H"),
            ("OpenLink", "Link öffnen", "Ctrl+O"),
            ("FocusSearch", "Suche", "Ctrl+F"),
            ("SwitchTab", "Verbindungen / Credentials", "Ctrl+T"),
            ("ToggleFav", "Favorit an/aus", "Ctrl+D"),
            ("ChangeIcon", "Symbol ändern", "Ctrl+I"),
            ("ToggleLayout", "Liste / Kacheln", "Ctrl+L"),
            ("ToggleGroups", "Royal-Ordner / eigene Gruppen", "Ctrl+G"),
            ("ZoomIn", "Vergrößern", "Ctrl+OemPlus"),
            ("ZoomOut", "Verkleinern", "Ctrl+OemMinus"),
            ("ZoomReset", "Größe 100 %", "Ctrl+D0"),
            ("ToggleTheme", "Hell / Dunkel", "Ctrl+Shift+D"),
            ("OpenSettings", "Einstellungen", "Ctrl+OemComma"),
            ("OpenWartung", "Wartung", "Ctrl+M"),
        };

        static readonly KeyGestureConverter Conv = new KeyGestureConverter();

        public static string Default(string action) => All.FirstOrDefault(a => a.Action == action).Default ?? "";

        public static string Get(AppSettings s, string action)
        {
            if (s.GetToken("Hotkeys") is JObject o && o.TryGetValue(action, out var v)) return v.Type == JTokenType.Null ? "" : (string)v ?? "";
            return Default(action);
        }

        public static KeyGesture Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return (KeyGesture)Conv.ConvertFromInvariantString(text); } catch { return null; }
        }

        /// <summary>Gedrückte Tasten als Kürzel-Text ("Ctrl+Shift+K"), null wenn ungültig (z. B. nur Umschalt).</summary>
        public static string FromKey(Key key, ModifierKeys mods)
        {
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin || key == Key.System) return null;
            try { return Conv.ConvertToInvariantString(new KeyGesture(key, mods)); } catch { return null; }
        }

        /// <summary>Anzeige auf Deutsch ("Strg+Umschalt+Enter").</summary>
        public static string Display(string text)
        {
            if (string.IsNullOrEmpty(text)) return "–";
            var map = new Dictionary<string, string>
            {
                ["Ctrl"] = "Strg", ["Shift"] = "Umschalt", ["Alt"] = "Alt", ["Return"] = "Enter", ["Enter"] = "Enter", ["OemPlus"] = "+", ["OemMinus"] = "-",
                ["OemComma"] = ",", ["OemPeriod"] = ".", ["Add"] = "Num +", ["Subtract"] = "Num -", ["Escape"] = "Esc", ["Delete"] = "Entf", ["Back"] = "Rücktaste",
            };
            return string.Join("+", text.Split('+').Select(p =>
            {
                p = p.Trim();
                if (map.TryGetValue(p, out var m)) return m;
                if (p.Length == 2 && p[0] == 'D' && char.IsDigit(p[1])) return p.Substring(1);
                return p;
            }));
        }
    }
}
