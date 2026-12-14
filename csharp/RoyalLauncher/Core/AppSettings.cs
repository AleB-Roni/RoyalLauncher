using System;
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

        public void Set(string key, object value) => _o[key] = value == null ? JValue.CreateNull() : JToken.FromObject(value);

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
    }
}
