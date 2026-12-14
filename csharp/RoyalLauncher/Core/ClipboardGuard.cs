using System;
using System.Windows;
using System.Windows.Threading;

namespace RoyalLauncher.Core
{
    /// <summary>Passwörter in die Zwischenablage legen und nach X Sekunden wieder entfernen (nur wenn noch unverändert).</summary>
    public sealed class ClipboardGuard
    {
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string _secret;
        int _left;
        public event Action<string> Status;

        public ClipboardGuard()
        {
            _timer.Tick += (s, e) =>
            {
                _left--;
                if (_left > 0) { Status?.Invoke($"Passwort in der Zwischenablage – wird in {_left} s geleert"); return; }
                _timer.Stop();
                ClearIfOurs();
                Status?.Invoke("Zwischenablage geleert.");
            };
        }

        public static bool SetText(string text)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetText(text ?? ""); return true; }
                catch { System.Threading.Thread.Sleep(40); }   // Zwischenablage kurz von einem anderen Programm belegt
            }
            return false;
        }

        public bool CopySecret(string secret, int seconds)
        {
            if (string.IsNullOrEmpty(secret) || !SetText(secret)) return false;
            _secret = secret;
            _left = seconds;
            _timer.Stop(); _timer.Start();
            return true;
        }

        public void ClearIfOurs()
        {
            try { if (_secret != null && Clipboard.ContainsText() && Clipboard.GetText() == _secret) Clipboard.Clear(); } catch { }
            _secret = null;
        }
    }
}
