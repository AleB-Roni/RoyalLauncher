using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using RoyalLauncher.Core;

namespace RoyalLauncher.Sessions
{
    /// <summary>
    /// SSH-Verbindung einer Terminal-Sitzung (SSH.NET). Anmeldung mit Passwort, Keyboard-Interactive (auch Rückfragen wie 2FA)
    /// und – falls vorhanden – den eigenen Schlüsseln aus %USERPROFILE%\.ssh (nur ohne Passphrase).
    /// Ausgaben kommen auf einem Hintergrund-Thread über <see cref="Output"/>; der Aufrufer reicht sie an die Oberfläche weiter.
    /// </summary>
    public sealed class SshTerminal : IDisposable
    {
        public string Host, User, Password;
        public int Port = 22;

        /// <summary>Host-Schlüssel prüfen: (Host:Port, Algorithmus, SHA256-Fingerabdruck) → vertrauen?</summary>
        public Func<string, string, string, bool> VerifyHostKey;
        /// <summary>Rückfrage des Servers beantworten (Text der Frage, wird angezeigt?) → Antwort oder null = abbrechen.</summary>
        public Func<string, bool, string> Ask;
        public event Action<string> Output;
        public event Action<string> Closed;

        SshClient _client;
        ShellStream _shell;
        readonly Decoder _utf8 = new UTF8Encoding(false).GetDecoder();
        readonly object _lock = new object();
        bool _closed, _pwUsed;

        public bool IsOpen => !_closed && _client?.IsConnected == true && _shell != null;

        static IEnumerable<string> KeyFiles()
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
            foreach (var n in new[] { "id_ed25519", "id_ecdsa", "id_rsa" })
            {
                var p = Path.Combine(dir, n);
                if (File.Exists(p)) yield return p;
            }
        }

        public static bool HasKeyFiles => KeyFiles().Any();

        public Task ConnectAsync(int cols, int rows) => Task.Run(() => Connect(cols, rows));

        void Connect(int cols, int rows)
        {
            var methods = new List<AuthenticationMethod>();
            var keys = new List<IPrivateKeySource>();
            foreach (var f in KeyFiles())
            {
                try { keys.Add(new PrivateKeyFile(f)); }
                catch (Exception ex) { Log.Write($"SSH: Schlüssel {Path.GetFileName(f)} übersprungen ({ex.GetType().Name})"); }   // z. B. mit Passphrase
            }
            if (keys.Count > 0) methods.Add(new PrivateKeyAuthenticationMethod(User, keys.ToArray()));
            if (!string.IsNullOrEmpty(Password)) methods.Add(new PasswordAuthenticationMethod(User, Password));
            var kbd = new KeyboardInteractiveAuthenticationMethod(User);
            kbd.AuthenticationPrompt += (s, e) =>
            {
                foreach (var p in e.Prompts)
                {
                    var req = (p.Request ?? "").Trim();
                    bool looksLikePw = !p.IsEchoed && req.IndexOf("passw", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (looksLikePw && !_pwUsed && !string.IsNullOrEmpty(Password)) { _pwUsed = true; p.Response = Password; continue; }
                    var text = string.IsNullOrEmpty(e.Instruction) ? req : e.Instruction.Trim() + "\n" + req;
                    p.Response = Ask?.Invoke(text, p.IsEchoed) ?? throw new SshAuthenticationException("Anmeldung abgebrochen.");
                }
            };
            methods.Add(kbd);
            var info = new ConnectionInfo(Host, Port, User, methods.ToArray()) { Timeout = TimeSpan.FromSeconds(15) };
            var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
            client.HostKeyReceived += (s, e) =>
            {
                var fp = "SHA256:" + e.FingerPrintSHA256;
                e.CanTrust = VerifyHostKey?.Invoke($"{Host}:{Port}", e.HostKeyName, fp) ?? false;
            };
            client.ErrorOccurred += (s, e) => Close(e.Exception is SshConnectionException ? "Die Verbindung wurde vom Server getrennt." : "Verbindungsfehler: " + e.Exception.Message);
            _client = client;
            client.Connect();
            var shell = client.CreateShellStream("xterm-256color", (uint)Math.Max(20, cols), (uint)Math.Max(5, rows), 0, 0, 65536);
            shell.DataReceived += (s, e) =>
            {
                string text;
                lock (_lock)
                {
                    var chars = new char[_utf8.GetCharCount(e.Data, 0, e.Data.Length)];
                    _utf8.GetChars(e.Data, 0, e.Data.Length, chars, 0);
                    text = new string(chars);
                }
                if (text.Length > 0) Output?.Invoke(text);
            };
            shell.Closed += (s, e) => Close("Die Sitzung wurde beendet.");
            shell.ErrorOccurred += (s, e) => Close("Verbindungsfehler: " + e.Exception.Message);
            _shell = shell;
        }

        public void Send(string text)
        {
            if (string.IsNullOrEmpty(text) || !IsOpen) return;
            try
            {
                var b = Encoding.UTF8.GetBytes(text);
                _shell.Write(b, 0, b.Length);
                _shell.Flush();
            }
            catch (Exception ex) { Close("Senden fehlgeschlagen: " + ex.Message); }
        }

        public void Resize(int cols, int rows)
        {
            if (!IsOpen || cols < 2 || rows < 2) return;
            try { _shell.ChangeWindowSize((uint)cols, (uint)rows, 0, 0); } catch { }
        }

        void Close(string reason)
        {
            lock (_lock) { if (_closed) return; _closed = true; }
            Closed?.Invoke(reason);
        }

        public void Dispose()
        {
            lock (_lock) _closed = true;
            var sh = _shell; var cl = _client;
            _shell = null; _client = null;
            Password = null;
            Task.Run(() =>
            {
                try { sh?.Dispose(); } catch { }
                try { if (cl?.IsConnected == true) cl.Disconnect(); } catch { }
                try { cl?.Dispose(); } catch { }
            });
        }
    }
}
