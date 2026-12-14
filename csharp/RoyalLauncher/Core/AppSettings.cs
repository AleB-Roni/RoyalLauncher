using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RoyalLauncher.Core
{
    /// <summary>
    /// Einstellungen in %APPDATA%\RoyalLauncher\settings.json – dieselbe Datei wie die PowerShell-Version.
    /// Unbekannte Einträge bleiben beim Speichern erhalten, beide Versionen können parallel genutzt werden.
    /// </summary>
    public sealed class AppSettings
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoyalLauncher");
        public static string FilePath => Path.Combine(Dir, "settings.json");

        JObject _o = new JObject();

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    var t = JToken.Parse(File.ReadAllText(FilePath));
                    if (t is JObject o) s._o = o;
                }
            }
            catch (Exception ex) { Log.Write("Einstellungen nicht lesbar: " + ex.Message); }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, _o.ToString(Formatting.Indented), new UTF8Encoding(true));
            }
            catch (Exception ex) { Log.Write("Einstellungen nicht gespeichert: " + ex.Message); }
        }

        public string GetString(string key, string def = "")
        {
            var t = _o[key];
            return t == null || t.Type == JTokenType.Null ? def : t.ToString();
        }

        public bool GetBool(string key, bool def)
        {
            var t = _o[key];
            if (t == null || t.Type == JTokenType.Null) return def;
            try { return t.Value<bool>(); } catch { return def; }
        }

        public int GetInt(string key, int def)
        {
            var t = _o[key];
            if (t == null || t.Type == JTokenType.Null) return def;
            try { return t.Value<int>(); } catch { return def; }
        }

        public JToken GetToken(string key) => _o[key];

        public void Set(string key, object value) => _o[key] = value == null ? JValue.CreateNull() : value is JToken jt ? jt : JToken.FromObject(value);

        // ---- häufig genutzte Werte
        public string RoyalServer { get => GetString("RoyalServer"); set => Set("RoyalServer", value); }
        public int Port { get => GetInt("Port", 54899); set => Set("Port", value); }
        public bool UseSsl { get => GetBool("UseSSL", true); set => Set("UseSSL", value); }
        public string DestinationHost { get => GetString("DestinationHost"); set => Set("DestinationHost", value); }
        public string UserName { get => GetString("UserName"); set => Set("UserName", value); }
        public string DocumentId { get => GetString("DocumentId"); set => Set("DocumentId", value); }
        public string Theme { get => GetString("Theme", "System"); set => Set("Theme", value); }
        public string LastTab { get => GetString("LastTab", "Conn"); set => Set("LastTab", value); }
        public int ClipboardClearSeconds => Math.Max(5, GetInt("ClipboardClearSeconds", 20));
        public int ServerTimeoutSeconds => Math.Max(10, GetInt("ServerTimeoutSeconds", 60));

        // ---- Verbinden (gleiche Schlüssel wie die PowerShell-Version)
        public bool RdpEmbedded { get => GetBool("RdpEmbedded", true); set => Set("RdpEmbedded", value); }
        public bool RdpAutoLogin => GetBool("RdpAutoLogin", true);
        public bool RdpFullscreen { get => GetBool("RdpFullscreen", true); set => Set("RdpFullscreen", value); }
        public bool RdpMultimon { get => GetBool("RdpMultimon", false); set => Set("RdpMultimon", value); }
        public int RdpCredSeconds => Math.Max(10, GetInt("RdpCredSeconds", 45));
        public bool AskLoginOnConnect => GetBool("AskLoginOnConnect", false);
        public string SshClient => GetString("SshClient", "Auto");
        public bool WebCopyPassword => GetBool("WebCopyPassword", true);
        public bool CredLinkCopyPassword => GetBool("CredLinkCopyPassword", true);
        // ---- Kunden, Ansicht (gleiche Schlüssel wie die PowerShell-Version)
        public bool AutoLoadFavs { get => GetBool("AutoLoadFavs", false); set => Set("AutoLoadFavs", value); }
        public bool AutoIcons { get => GetBool("AutoIcons", true); set => Set("AutoIcons", value); }
        public int TileColumns { get { var v = GetInt("TileColumns", 5); return v < 1 || v > 10 ? 5 : v; } set => Set("TileColumns", value); }
        public string ConnLayoutMode { get => GetString("ConnLayoutMode", "List"); set => Set("ConnLayoutMode", value); }
        public bool FavOnly { get => GetBool("FavOnly", false); set => Set("FavOnly", value); }
        public double Zoom { get { try { var t = GetToken("Zoom"); var v = t == null ? 1.0 : (double)t; return v < 0.5 || v > 3 ? 1.0 : v; } catch { return 1.0; } } set => Set("Zoom", value); }

        public HashSet<string> ConnFavs
        {
            get
            {
                var set = new HashSet<string>();
                if (GetToken("ConnFavs") is JArray a) foreach (var x in a) { var v = (string)x; if (!string.IsNullOrEmpty(v)) set.Add(v); }
                else if (GetToken("ConnFavs") is JValue one && one.Type == JTokenType.String) set.Add((string)one);
                return set;
            }
            set => Set("ConnFavs", new JArray(value.ToArray()));
        }

        public string GetConnIcon(string id) => GetToken("ConnIcons") is JObject o ? (string)o[id] : null;

        public void SetConnIcon(string id, string key)
        {
            var o = GetToken("ConnIcons") as JObject ?? new JObject();
            if (string.IsNullOrEmpty(key)) o.Remove(id); else o[id] = key;
            Set("ConnIcons", o);
        }

        public int TypeDelayMs { get { var v = GetInt("TypeDelayMs", 15); return v < 1 || v > 500 ? 15 : v; } }
    }
}
