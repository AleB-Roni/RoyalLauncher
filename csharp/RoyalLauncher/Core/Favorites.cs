using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RoyalLauncher.Core
{
    /// <summary>Favorit = Kunde in der Kundenliste (Royal-Server-Dokument oder lokale Datei). Gleiches Format wie die PowerShell-Version.</summary>
    public sealed class Favorite
    {
        public string Key;      // srv:<id> | file:<pfad>
        public string Name;
        public string Source;   // srv | file
        public string Id;
        public string Path;
        public string DocPw;    // DPAPI (Hex) – optional

        public JObject ToJson() => new JObject { ["Key"] = Key, ["Name"] = Name, ["Source"] = Source, ["Id"] = Id ?? "", ["Path"] = Path ?? "", ["DocPw"] = DocPw ?? "" };

        public static Favorite FromJson(JToken t) => new Favorite
        {
            Key = (string)t["Key"], Name = (string)t["Name"] ?? (string)t["Key"], Source = (string)t["Source"] ?? "srv",
            Id = (string)t["Id"] ?? "", Path = (string)t["Path"] ?? "", DocPw = (string)t["DocPw"] ?? "",
        };
    }

    public sealed class FavoriteStore
    {
        readonly AppSettings _s;
        public static readonly string CacheDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoyalLauncher", "cache");

        public FavoriteStore(AppSettings s) { _s = s; }

        public List<Favorite> All()
        {
            var list = new List<Favorite>();
            var t = _s.GetToken("Favorites");
            if (t is JArray a) foreach (var x in a) { if (x is JObject && !string.IsNullOrEmpty((string)x["Key"])) list.Add(Favorite.FromJson(x)); }
            else if (t is JObject o && !string.IsNullOrEmpty((string)o["Key"])) list.Add(Favorite.FromJson(o));   // PowerShell speichert eine einzelne Liste manchmal als Objekt
            return list;
        }

        public Favorite Get(string key) => All().FirstOrDefault(f => f.Key == key);

        public void Save(IEnumerable<Favorite> list)
        {
            _s.Set("Favorites", new JArray(list.Select(f => f.ToJson())));
            _s.Save();
        }

        public bool DiskCacheEnabled => _s.GetBool("DiskCache", true);

        // ---- verschlüsselter Zwischenspeicher (%LOCALAPPDATA%\RoyalLauncher\cache\<sha1>.bin, DPAPI CurrentUser)
        public static string CacheFile(string key)
        {
            using (var sha = SHA1.Create())
                return System.IO.Path.Combine(CacheDir, string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(key)).Select(b => b.ToString("x2"))) + ".bin");
        }

        public void WriteCache(string key, byte[] bytes)
        {
            if (!DiskCacheEnabled || bytes == null) return;
            try
            {
                Directory.CreateDirectory(CacheDir);
                File.WriteAllBytes(CacheFile(key), ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                Log.Write($"Zwischenspeicher geschrieben: {key} ({bytes.Length} Bytes)");
            }
            catch (Exception ex) { Log.Write("Zwischenspeicher-Fehler: " + ex.Message); }
        }

        public (byte[] Bytes, DateTime When)? ReadCache(string key)
        {
            if (!DiskCacheEnabled) return null;
            var f = CacheFile(key);
            if (!File.Exists(f)) return null;
            try { return (ProtectedData.Unprotect(File.ReadAllBytes(f), null, DataProtectionScope.CurrentUser), File.GetLastWriteTime(f)); }
            catch (Exception ex) { Log.Write($"Zwischenspeicher nicht lesbar ({key}): {ex.Message}"); return null; }
        }

        public static void RemoveCache(string key) { try { File.Delete(CacheFile(key)); } catch { } }

        public static void ClearCache() { try { if (Directory.Exists(CacheDir)) foreach (var f in Directory.GetFiles(CacheDir, "*.bin")) File.Delete(f); } catch { } }
    }
}
