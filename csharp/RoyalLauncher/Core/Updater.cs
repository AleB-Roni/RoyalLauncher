using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RoyalLauncher.Core
{
    public sealed class UpdateInfo
    {
        public Version Version;
        public string Tag;
        public string Notes;
        public string AssetName;
        public string AssetApiUrl;    // https://api.github.com/repos/<o>/<r>/releases/assets/<id>
        public long Size;
    }

    /// <summary>
    /// Updates aus den GitHub-Releases: neuere Version erkennen, RoyalLauncher-&lt;Version&gt;.zip laden, Dateien ersetzen, neu starten.
    /// Für ein privates Repository wird ein GitHub-Token (nur Leserechte) benötigt – DPAPI-verschlüsselt in den Einstellungen.
    /// </summary>
    public sealed class Updater
    {
        readonly AppSettings _s;
        public Updater(AppSettings s) { _s = s; }

        public string Repo => string.IsNullOrWhiteSpace(_s.GetString("UpdateRepo")) ? "AleB-Roni/RoyalLauncher" : _s.GetString("UpdateRepo").Trim();
        public bool CheckOnStart => _s.GetBool("UpdateCheck", true);
        string Token => Dpapi.Unprotect(_s.GetString("UpdateToken"));

        public static Version Current
        {
            get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }
        }

        HttpClient Client(bool redirects = true)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirects }) { Timeout = TimeSpan.FromMinutes(5) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("RoyalLauncher-Updater");
            return c;
        }

        HttpRequestMessage Request(string url, string accept)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, url);
            r.Headers.Accept.ParseAdd(accept);
            var t = Token;
            if (!string.IsNullOrEmpty(t)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t);
            return r;
        }

        /// <summary>Neueste Version prüfen; null = kein Update.</summary>
        public async Task<UpdateInfo> CheckAsync(CancellationToken ct = default(CancellationToken))
        {
            using (var c = Client())
            using (var resp = await c.SendAsync(Request($"https://api.github.com/repos/{Repo}/releases/latest", "application/vnd.github+json"), ct))
            {
                if (resp.StatusCode == HttpStatusCode.NotFound || resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                    throw new Exception(string.IsNullOrEmpty(Token)
                        ? "Das Repository ist privat – bitte in den Einstellungen unter „Updates“ ein GitHub-Token eintragen."
                        : $"GitHub hat den Zugriff verweigert ({(int)resp.StatusCode}). Ist das Token gültig und hat es Lesezugriff auf {Repo}?");
                resp.EnsureSuccessStatusCode();
                var j = JObject.Parse(await resp.Content.ReadAsStringAsync());
                var tag = (string)j["tag_name"] ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) throw new Exception("Unbekanntes Versionsformat im Release: " + tag);
                v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
                if (v <= Current) return null;
                var want = $"RoyalLauncher-{tag.TrimStart('v', 'V')}.zip";
                var asset = (j["assets"] as JArray)?.FirstOrDefault(a => string.Equals((string)a["name"], want, StringComparison.OrdinalIgnoreCase))
                            ?? (j["assets"] as JArray)?.FirstOrDefault(a => ((string)a["name"] ?? "").StartsWith("RoyalLauncher-") && !((string)a["name"]).Contains("PowerShell") && ((string)a["name"]).EndsWith(".zip"));
                if (asset == null) throw new Exception($"Version {tag} ist veröffentlicht, aber das ZIP ist noch nicht angehängt (GitHub baut noch?). Bitte später erneut prüfen.");
                return new UpdateInfo { Version = v, Tag = tag, Notes = (string)j["body"] ?? "", AssetName = (string)asset["name"], AssetApiUrl = (string)asset["url"], Size = (long?)asset["size"] ?? 0 };
            }
        }

        /// <summary>Prüft, ob der Programmordner beschreibbar ist (sonst kann sich die App nicht selbst ersetzen).</summary>
        public static bool AppDirWritable()
        {
            try
            {
                var f = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".rl_write_test");
                File.WriteAllText(f, "x");
                File.Delete(f);
                return true;
            }
            catch { return false; }
        }

        /// <summary>ZIP laden und entpacken; liefert den Ordner mit den neuen Dateien.</summary>
        public async Task<string> DownloadAsync(UpdateInfo u, IProgress<int> progress, CancellationToken ct)
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoyalLauncher", "update");
            if (Directory.Exists(root)) { try { Directory.Delete(root, true); } catch { } }
            Directory.CreateDirectory(root);
            var zip = Path.Combine(root, u.AssetName);
            // GitHub leitet auf einen vorsignierten Download um – dorthin ohne Token (sonst lehnt der Speicher ab)
            string location;
            using (var c = Client(false))
            using (var resp = await c.SendAsync(Request(u.AssetApiUrl, "application/octet-stream"), ct))
            {
                if ((int)resp.StatusCode >= 300 && (int)resp.StatusCode < 400 && resp.Headers.Location != null) location = resp.Headers.Location.ToString();
                else { resp.EnsureSuccessStatusCode(); await Save(resp, zip, u.Size, progress, ct); location = null; }
            }
            if (location != null)
                using (var c = Client())
                using (var resp = await c.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    await Save(resp, zip, u.Size, progress, ct);
                }
            var dir = Path.Combine(root, "files");
            ZipFile.ExtractToDirectory(zip, dir);
            if (!File.Exists(Path.Combine(dir, "RoyalLauncher.exe"))) throw new Exception("Das heruntergeladene ZIP enthält keine RoyalLauncher.exe.");
            Log.Write($"Update {u.Tag} geladen und entpackt ({new FileInfo(zip).Length} Bytes)");
            return dir;
        }

        static async Task Save(HttpResponseMessage resp, string file, long size, IProgress<int> progress, CancellationToken ct)
        {
            using (var src = await resp.Content.ReadAsStreamAsync())
            using (var dst = File.Create(file))
            {
                var buf = new byte[81920];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                {
                    await dst.WriteAsync(buf, 0, n, ct);
                    total += n;
                    if (size > 0) progress?.Report((int)(total * 100 / size));
                }
            }
        }

        /// <summary>
        /// Hilfsskript starten, das wartet, bis RoyalLauncher beendet ist, die Dateien ersetzt und das Programm neu startet.
        /// Danach muss sich die App selbst beenden.
        /// </summary>
        public static void StartInstaller(string newFiles)
        {
            var app = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            var exe = Path.Combine(app, "RoyalLauncher.exe");
            var pid = Process.GetCurrentProcess().Id;
            var root = Path.GetDirectoryName(newFiles);
            var script = Path.Combine(root, "install.cmd");
            var cmd = new StringBuilder()
                .AppendLine("@echo off")
                .AppendLine("title RoyalLauncher - Update")
                .AppendLine("echo RoyalLauncher wird aktualisiert ...")
                .AppendLine(":wait")
                .AppendLine($"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto wait)")
                .AppendLine($"robocopy \"{newFiles}\" \"{app}\" /E /R:5 /W:1 /NFL /NDL /NJH /NJS /NP >nul")
                .AppendLine("if %ERRORLEVEL% GEQ 8 (echo Update fehlgeschlagen - Dateien bitte manuell aus dem ZIP kopieren. & pause & exit /b 1)")
                .AppendLine($"start \"\" \"{exe}\"")
                .AppendLine($"rmdir /s /q \"{newFiles}\"")
                .ToString();
            File.WriteAllText(script, cmd, Encoding.Default);
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { WindowStyle = ProcessWindowStyle.Minimized, UseShellExecute = true, WorkingDirectory = root });
            Log.Write("Update-Installation gestartet");
        }
    }
}
