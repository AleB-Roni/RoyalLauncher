using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using RoyalLauncher.Core;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Launch
{
    /// <summary>Verbindungen in externen Programmen starten: mstsc (RDP), PuTTY/Windows Terminal/ssh (SSH), Browser (Web).</summary>
    public sealed class ExternalLauncher
    {
        readonly AppSettings _s;
        readonly ClipboardGuard _clip;
        readonly Action<string> _toast;
        readonly List<(string Kind, string Target, DateTime Due)> _cleanup = new List<(string, string, DateTime)>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        public ExternalLauncher(AppSettings s, ClipboardGuard clip, Action<string> toast)
        {
            _s = s; _clip = clip; _toast = toast;
            _timer.Tick += (a, b) => Cleanup(false);
        }

        public static (string Host, int Port) SplitHostPort(string value, int port)
        {
            var v = Regex.Replace(Regex.Replace((value ?? "").Trim(), "^[a-z]+://", "", RegexOptions.IgnoreCase), "/.*$", "");
            var m = Regex.Match(v, @"^\[(.+)\]:(\d+)$");
            if (m.Success) return (m.Groups[1].Value, int.Parse(m.Groups[2].Value));
            m = Regex.Match(v, @"^([^:]+):(\d+)$");
            if (m.Success) return (m.Groups[1].Value, int.Parse(m.Groups[2].Value));
            return (v, port);
        }

        void AddCleanup(string kind, string target, int seconds)
        {
            _cleanup.Add((kind, target, DateTime.Now.AddSeconds(seconds)));
            _timer.Start();
        }

        public void Cleanup(bool all)
        {
            foreach (var item in _cleanup.ToArray())
            {
                if (!all && item.Due > DateTime.Now) continue;
                try
                {
                    if (item.Kind == "Cred") { NativeMethods.CredDeleteGeneric(item.Target); Log.Write("Temporäre Anmeldung entfernt: " + item.Target); }
                    else SecureFiles.Remove(item.Target);
                }
                catch { }
                _cleanup.Remove(item);
            }
            if (_cleanup.Count == 0) _timer.Stop();
        }

        public void StartRdp(ConnEntry c, Login login, bool admin)
        {
            if (string.IsNullOrWhiteSpace(c.Host)) throw new Exception("Kein Host hinterlegt.");
            var (host, port) = SplitHostPort(c.Host, c.Port);
            var address = port > 0 && port != 3389 ? $"{host}:{port}" : host;
            string autoMsg = "";
            if (_s.RdpAutoLogin && !string.IsNullOrEmpty(login.User) && !string.IsNullOrEmpty(login.Password))
            {
                var target = "TERMSRV/" + host;
                if (NativeMethods.CredExists(target) && !_cleanup.Any(x => x.Kind == "Cred" && x.Target == target))
                    autoMsg = "vorhandene gespeicherte Windows-Anmeldung wird verwendet";
                else if (NativeMethods.CredWriteGeneric(target, login.User, login.Password))
                {
                    AddCleanup("Cred", target, _s.RdpCredSeconds);
                    autoMsg = "automatische Anmeldung";
                }
                else Log.Write("RDP: CredWrite für " + target + " fehlgeschlagen");
            }
            var full = _s.RdpFullscreen;
            var lines = new List<string>
            {
                "full address:s:" + address, "screen mode id:i:" + (full ? 2 : 1), "use multimon:i:" + (_s.RdpMultimon ? 1 : 0),
                "smart sizing:i:1", "dynamic resolution:i:1", "authentication level:i:2", "enablecredsspsupport:i:1",
                "redirectclipboard:i:1", "autoreconnection enabled:i:1",
            };
            if (!full) { lines.Add("desktopwidth:i:1600"); lines.Add("desktopheight:i:900"); }
            if (!string.IsNullOrEmpty(login.User)) { lines.Add("username:s:" + login.User); lines.Add("prompt for credentials:i:0"); }
            var safe = Regex.Replace(c.Name ?? "", @"[^\w\-\. ]", "_").Trim();
            if (safe == "") safe = "rdp";
            var file = Path.Combine(SecureFiles.GetWorkDir(), $"{safe}-{Guid.NewGuid().ToString("N").Substring(0, 6)}.rdp");
            File.WriteAllLines(file, lines, Encoding.Unicode);
            AddCleanup("File", file, 60);
            var args = $"\"{file}\"" + (admin ? " /admin" : "");
            Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "mstsc.exe"), args);
            Log.Write($"RDP gestartet: {c.Name} -> {address} (Konto: {login.Label}, Benutzer: {login.User}, {autoMsg})");
            var suffix = autoMsg != "" ? $" als {login.User} ({autoMsg})" : !string.IsNullOrEmpty(login.User) ? $" als {login.User} – Passwort wird abgefragt" : "";
            _toast($"RDP: {address}{suffix}");
        }

        static string Which(string exe)
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { var p = Path.Combine(dir.Trim(), exe); if (File.Exists(p)) return p; } catch { }
            }
            return null;
        }

        public void StartSsh(ConnEntry c, Login login)
        {
            if (string.IsNullOrWhiteSpace(c.Host)) throw new Exception("Kein Host hinterlegt.");
            var (host, port) = SplitHostPort(c.Host, c.Port);
            var target = string.IsNullOrEmpty(login.User) ? host : $"{login.User}@{host}";
            var client = _s.SshClient;
            var putty = new[] { Which("putty.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PuTTY", "putty.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "PuTTY", "putty.exe") }
                .FirstOrDefault(p => p != null && File.Exists(p));
            var wt = Which("wt.exe");
            var ssh = Which("ssh.exe") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "OpenSSH", "ssh.exe");
            if (!File.Exists(ssh)) ssh = null;
            if (client == "PuTTY")
            {
                if (putty == null) throw new Exception("PuTTY wurde nicht gefunden (putty.exe im PATH oder unter Programme\\PuTTY).");
                Process.Start(putty, $"-ssh {target}" + (port > 0 ? $" -P {port}" : ""));
            }
            else
            {
                if (ssh == null) throw new Exception("ssh.exe wurde nicht gefunden. Windows-Feature \"OpenSSH-Client\" installieren oder in den Einstellungen PuTTY wählen.");
                var sshArgs = target + (port > 0 && port != 22 ? $" -p {port}" : "");
                if (wt != null && client != "OpenSSH") Process.Start(wt, $"new-tab --title \"{c.Name}\" ssh {sshArgs}");
                else Process.Start(ssh, sshArgs);
            }
            if (!string.IsNullOrEmpty(login.Password) && _clip.CopySecret(login.Password, _s.ClipboardClearSeconds))
                _toast("SSH gestartet – Passwort in der Zwischenablage (Rechtsklick im Terminal fügt ein)");
            else _toast("SSH: " + target);
            Log.Write($"SSH gestartet: {c.Name} -> {target} Port {port} ({client})");
        }

        public void StartWeb(ConnEntry c, Login login)
        {
            var url = MainWindow.ToWebUrl(c.Host);
            if (url == null) throw new Exception("Keine gültige Web-Adresse hinterlegt (nur http/https).");
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            if (!string.IsNullOrEmpty(login.Password) && _s.WebCopyPassword && _clip.CopySecret(login.Password, _s.ClipboardClearSeconds))
                _toast("Webseite geöffnet – Passwort in der Zwischenablage");
            else _toast("Geöffnet: " + url);
            Log.Write($"Web geöffnet: {c.Name} -> {url}");
        }
    }
}
