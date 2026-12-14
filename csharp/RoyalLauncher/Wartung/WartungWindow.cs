using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RoyalLauncher.Core;

namespace RoyalLauncher.Wartung
{
    /// <summary>
    /// Wartungsfenster: das Wartungstool (HTML) im eingebetteten Edge. Gleicher Profilordner und gleiche Adresse wie die
    /// PowerShell-Version – Kunden, Vorlagen und laufende Wartungen bleiben in beiden Versionen dieselben.
    /// Kein Webserver, kein offener Port: das Tool spricht über chrome.webview-Nachrichten mit dem Launcher.
    /// </summary>
    public sealed class WartungWindow : Window
    {
        public const string HostName = "wartung.royallauncher";
        readonly WebView2 _wv = new WebView2();
        readonly Action<WartungWindow, string> _onMessage;
        public CoreWebView2 Core { get; private set; }

        public static string FindDir()
        {
            foreach (var d in new[] { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wartung") })
                if (File.Exists(Path.Combine(d, "Wartungstool.html"))) return d;
            return null;
        }

        public WartungWindow(string dir, Action<WartungWindow, string> onMessage)
        {
            _onMessage = onMessage;
            Title = $"RoyalLauncher {MainWindow.Version} – Wartung";
            var wa = SystemParameters.WorkArea;
            Width = Math.Min(1100, wa.Width * 0.9);
            Height = Math.Min(900, wa.Height * 0.9);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = ThemeManager.MakeBrush("#08090D");
            _wv.CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoyalLauncher", "WebView2"),
            };
            _wv.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 8, 9, 13);
            Content = _wv;
            _wv.CoreWebView2InitializationCompleted += (s, e) =>
            {
                if (!e.IsSuccess)
                {
                    MessageBox.Show(this, "Microsoft Edge WebView2 konnte nicht gestartet werden:\n\n" + (e.InitializationException?.Message ?? "unbekannter Fehler") +
                        "\n\nBitte die WebView2 Runtime installieren (bei Windows 11 bereits enthalten).", "RoyalLauncher – Wartung", MessageBoxButton.OK, MessageBoxImage.Error);
                    Close();
                    return;
                }
                Core = _wv.CoreWebView2;
                Core.SetVirtualHostNameToFolderMapping(HostName, dir, CoreWebView2HostResourceAccessKind.Allow);
                Core.Settings.AreDevToolsEnabled = false;
                Core.Settings.IsStatusBarEnabled = false;
                Core.WebMessageReceived += (a, m) =>
                {
                    // Nur Nachrichten der eigenen Seite annehmen
                    if (!(m.Source ?? "").StartsWith($"https://{HostName}/", StringComparison.OrdinalIgnoreCase)) return;
                    var json = m.WebMessageAsJson;
                    // Erst nach dem Ereignis abarbeiten (die Kontoauswahl ist ein modaler Dialog)
                    Dispatcher.BeginInvoke(new Action(() => _onMessage(this, json)));
                };
                Core.NewWindowRequested += (a, n) => { n.Handled = true; ExternalLink(n.Uri); };
                Core.NavigationStarting += (a, n) =>
                {
                    if (!(n.Uri ?? "").StartsWith($"https://{HostName}/", StringComparison.OrdinalIgnoreCase)) { n.Cancel = true; ExternalLink(n.Uri); }
                };
                Core.Navigate($"https://{HostName}/Wartungstool.html");
            };
            Loaded += async (s, e) =>
            {
                try { await _wv.EnsureCoreWebView2Async(); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Das Wartungsfenster konnte nicht erstellt werden:\n\n" + Log.Inner(ex) + "\n\nIst die Microsoft Edge WebView2 Runtime installiert?",
                        "RoyalLauncher – Wartung", MessageBoxButton.OK, MessageBoxImage.Error);
                    Close();
                }
            };
            Closed += (s, e) => { Core = null; try { _wv.Dispose(); } catch { } };
            Log.Write("Wartungsfenster geöffnet");
        }

        /// <summary>Nur Web- und Mail-Links nach außen geben (Browser bzw. Mailprogramm).</summary>
        public static void ExternalLink(string uri)
        {
            try
            {
                if ((uri ?? "").StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) { System.Diagnostics.Process.Start(uri); return; }
                var url = MainWindow.ToWebUrl(uri);
                if (url != null) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                else Log.Write("Wartung: Link blockiert (" + uri + ")");
            }
            catch (Exception ex) { Log.Write("Wartung: Link nicht geöffnet – " + ex.Message); }
        }

        public void Post(string json)
        {
            try { Core?.PostWebMessageAsJson(json); } catch (Exception ex) { Log.Write("Wartung: Senden fehlgeschlagen: " + ex.Message); }
        }
    }
}
