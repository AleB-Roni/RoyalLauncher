using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Renci.SshNet.Common;
using RoyalLauncher.Core;
using RoyalLauncher.Dialogs;
using RoyalLauncher.Royal;
using RoyalLauncher.Sessions;

namespace RoyalLauncher
{
    /// <summary>
    /// SSH- und Web-Sitzungen als Tabs im Launcher – neben den RDP-Sitzungen, mit denselben Seitenpanels, Menüs und dem Wartungs-Panel.
    /// SSH: SSH.NET + Terminal-Seite (xterm.js) im eingebetteten Edge. Web: eingebetteter Edge mit Anmelde-Hilfen.
    /// </summary>
    public partial class MainWindow
    {
        const string TermHost = "terminal.royallauncher";
        readonly HashSet<string> _certAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- gemeinsamer Aufbau
        RdpSession NewViewSession(ConnEntry c, Login login, string kind, string host, int port, string user, string pw)
        {
            return new RdpSession
            {
                Id = "s" + (++_sessSeq), Kind = kind, Conn = c, Login = login, User = user ?? "", Pw = pw ?? "", HostName = host, Port = port,
                Title = string.IsNullOrEmpty(c.Name) ? host : c.Name, Wart = TakePendingWart(),
            };
        }

        void AddViewSession(RdpSession s)
        {
            s.Box = new Grid();
            s.Box.Children.Add(s.View);
            BuildOverlay(s);
            s.Box.Children.Add(s.Overlay);
            BuildTab(s);
            _sessions.Add(s);
            SessHosts.Children.Add(s.Box);
            PnlSessTabs.Children.Insert(Math.Max(0, PnlSessTabs.Children.Count - 1), s.Tab);
            Anim.To(s.Tab, OpacityProperty, 1, 260, 0);
            Anim.To(s.TabShift, TranslateTransform.YProperty, 0, 300, 10);
            s.State = "Connecting";
            SetSessionVisual(s);
            bool started = false;
            s.Web.Loaded += async (a, b) =>
            {
                if (started) return;
                started = true;
                try { await s.Web.EnsureCoreWebView2Async(); }
                catch (Exception ex)
                {
                    s.State = "Failed";
                    s.Message = "Microsoft Edge WebView2 konnte nicht gestartet werden: " + Log.Inner(ex);
                    SetSessionVisual(s);
                }
            };
            SelectSession(s);
            if (!IsActive) Activate();
            AfterSessionOpened(s);
        }

        void WebViewFailed(RdpSession s, CoreWebView2InitializationCompletedEventArgs e)
        {
            s.State = "Failed";
            s.Message = "Microsoft Edge WebView2 konnte nicht gestartet werden: " + (e.InitializationException?.Message ?? "unbekannter Fehler");
            Log.Write($"{s.Kind} im Launcher: {s.Message}");
            SetSessionVisual(s);
        }

        // ---------------------------------------------------------------- Web
        void OpenWebSession(ConnEntry c, Login login, string url = null)
        {
            url = ToWebUrl(url ?? c.Host) ?? throw new Exception("Keine gültige Web-Adresse hinterlegt (nur http/https).");
            var uri = new Uri(url);
            var s = NewViewSession(c, login, "Web", uri.Host, uri.Port, login?.User, login?.Password);
            s.Url = url;
            var wv = WebViewSetup.Create(System.Drawing.Color.White);
            s.Web = wv; s.View = wv;
            wv.CoreWebView2InitializationCompleted += (a, e) =>
            {
                if (!e.IsSuccess) { WebViewFailed(s, e); return; }
                var core = wv.CoreWebView2;
                core.Settings.IsStatusBarEnabled = true;
                core.Settings.AreDevToolsEnabled = true;
                try { core.Settings.IsPasswordAutosaveEnabled = false; core.Settings.IsGeneralAutofillEnabled = false; } catch { }
                // Links, die ein neues Fenster wollen, im selben Tab öffnen
                core.NewWindowRequested += (x, n) => { n.Handled = true; if (ToWebUrl(n.Uri) != null) core.Navigate(n.Uri); };
                core.DocumentTitleChanged += (x, y) => { if (_active == s) UpdateSessionToolbar(); };
                core.SourceChanged += (x, y) => { if (_active == s) UpdateSessionToolbar(); };
                core.ServerCertificateErrorDetected += (x, ev) => OnCertError(s, ev);
                core.BasicAuthenticationRequested += (x, ev) =>
                {
                    // HTTP-Anmeldung (z. B. Switches, Drucker): einmal mit dem Konto der Verbindung antworten, danach fragt Edge selbst
                    if (s.AuthTried || string.IsNullOrEmpty(s.User) || string.IsNullOrEmpty(s.Pw)) return;
                    s.AuthTried = true;
                    ev.Response.UserName = s.User;
                    ev.Response.Password = s.Pw;
                };
                core.NavigationCompleted += (x, n) =>
                {
                    if (s.State == "Closed") return;
                    s.State = "Connected";
                    s.Message = n.IsSuccess ? "" : n.WebErrorStatus.ToString();
                    SetSessionVisual(s);
                    if (n.IsSuccess && _settings.GetBool("WebAutoFill", true)) FillWebLogin(s, false);
                };
                core.Navigate(url);
            };
            AddViewSession(s);
            Log.Write($"Web im Launcher: {c.Name} -> {url}");
        }

        void ReloadWeb(RdpSession s)
        {
            try
            {
                s.AuthTried = false;
                if (s.Web?.CoreWebView2 == null) return;
                if (s.Web.Source == null || s.Web.Source.ToString() == "about:blank") s.Web.CoreWebView2.Navigate(s.Url); else s.Web.CoreWebView2.Reload();
            }
            catch (Exception ex) { SessionToast("Neu laden nicht möglich: " + ex.Message); }
        }

        /// <summary>Ungültiges Zertifikat (bei Firewalls, Switches, Druckern meist selbst signiert): einmal fragen, Entscheidung pro Host merken.</summary>
        void OnCertError(RdpSession s, CoreWebView2ServerCertificateErrorDetectedEventArgs ev)
        {
            string host, thumb = "";
            try { host = new Uri(ev.RequestUri).Authority; } catch { host = ev.RequestUri; }
            try { thumb = ev.ServerCertificate?.ToX509Certificate2()?.Thumbprint ?? ""; } catch { }
            var known = _settings.GetToken("WebCertHosts") as JObject ?? new JObject();
            var saved = (string)known[host];
            if (thumb != "" && saved == thumb) { ev.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow; return; }
            var def = ev.GetDeferral();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    string subj = "", until = "";
                    try { var x5 = ev.ServerCertificate?.ToX509Certificate2(); if (x5 != null) { subj = x5.Subject; until = x5.NotAfter.ToString("dd.MM.yyyy"); } } catch { }
                    var changed = saved != null && thumb != "" && saved != thumb;
                    var msg = (changed
                        ? $"ACHTUNG: Das Zertifikat von {host} hat sich geändert, seit du es zuletzt zugelassen hast.\n\n"
                        : $"Das Zertifikat von {host} ist nicht vertrauenswürdig ({ev.ErrorStatus}).\n\nBei internen Geräten (Firewall, Switch, Drucker, NAS) ist das meist ein selbst signiertes Zertifikat.\n\n") +
                        (subj != "" ? $"Ausgestellt für: {subj}\nGültig bis: {until}\nFingerabdruck: {thumb}\n\n" : "") +
                        "Trotzdem öffnen? (Die Entscheidung wird für diesen Host und dieses Zertifikat gespeichert.)";
                    var r = MessageBox.Show(this, msg, "RoyalLauncher – Zertifikat", MessageBoxButton.YesNo, MessageBoxImage.Warning, changed ? MessageBoxResult.No : MessageBoxResult.Yes);
                    if (r == MessageBoxResult.Yes)
                    {
                        ev.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow;
                        if (thumb != "") { known[host] = thumb; _settings.Set("WebCertHosts", known); _settings.Save(); }
                        Log.Write($"Web: Zertifikat für {host} zugelassen");
                    }
                    else ev.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
                }
                catch { ev.Action = CoreWebView2ServerCertificateErrorAction.Cancel; }
                finally { def.Complete(); }
            }));
        }

        /// <summary>Text in das gerade fokussierte Feld der Webseite einfügen (zuverlässiger als Tastatursimulation); sonst eintippen.</summary>
        async void TypeIntoWeb(RdpSession s, string text, string what)
        {
            if (s.Web?.CoreWebView2 == null) { SessionToast("Seite noch nicht geladen"); return; }
            const string js = "(function(t){var e=document.activeElement;while(e&&e.shadowRoot&&e.shadowRoot.activeElement)e=e.shadowRoot.activeElement;" +
                "if(!e||!(e.isContentEditable||/^(INPUT|TEXTAREA)$/.test(e.tagName)))return false;e.focus();" +
                "if(!document.execCommand('insertText',false,t)){e.value+=t;e.dispatchEvent(new Event('input',{bubbles:true}));}return true;})";
            string r = "false";
            try { r = await s.Web.CoreWebView2.ExecuteScriptAsync(js + "(" + JsonConvert.ToString(text) + ")"); } catch { }
            if (r == "true") { FocusSession(s); SessionToast(what + " eingefügt"); return; }
            if (KeyTyper.Busy) { SessionToast("Es wird noch getippt …"); return; }
            if (!EnterSessionInput(s)) return;
            if (KeyTyper.TypeAsync(text, 450, _settings.TypeDelayMs)) SessionToast(what + " wird eingetippt …");
        }

        /// <summary>Benutzer und Passwort in das Anmeldeformular der Seite eintragen (nicht absenden).</summary>
        async void FillWebLogin(RdpSession s, bool manual)
        {
            var core = s.Web?.CoreWebView2;
            if (core == null) return;
            if (string.IsNullOrEmpty(s.User) && string.IsNullOrEmpty(s.Pw)) { if (manual) SessionToast("Keine Anmeldedaten hinterlegt"); return; }
            // automatisch nur auf dem Host der Verbindung – nie auf fremden Seiten, zu denen weitergeleitet wurde
            if (!manual)
            {
                try { if (!string.Equals(new Uri(core.Source).Host, s.HostName, StringComparison.OrdinalIgnoreCase)) return; } catch { return; }
            }
            const string js = "(function(U,P,force){function vis(e){return !!(e.offsetWidth||e.offsetHeight||e.getClientRects().length);}" +
                "function setV(e,v){var d=Object.getOwnPropertyDescriptor(Object.getPrototypeOf(e),'value');if(d&&d.set)d.set.call(e,v);else e.value=v;" +
                "e.dispatchEvent(new Event('input',{bubbles:true}));e.dispatchEvent(new Event('change',{bubbles:true}));}" +
                "var pw=Array.prototype.filter.call(document.querySelectorAll('input[type=password]'),vis)[0];if(!pw)return 'nopw';" +
                "if(pw.value&&!force)return 'filled';var f=pw.form||document;var ins=Array.prototype.filter.call(f.querySelectorAll('input'),vis);" +
                "var i=ins.indexOf(pw),u=null;for(var k=i-1;k>=0;k--){var t=(ins[k].getAttribute('type')||'text').toLowerCase();if(t==='text'||t==='email'||t==='tel'){u=ins[k];break;}}" +
                "if(u&&U&&(force||!u.value))setV(u,U);if(P)setV(pw,P);(P?pw:u||pw).focus();return 'ok';})";
            string r = "";
            try { r = await core.ExecuteScriptAsync(js + $"({JsonConvert.ToString(s.User ?? "")},{JsonConvert.ToString(s.Pw ?? "")},{(manual ? "true" : "false")})"); } catch { }
            if (r == "\"ok\"") SessionToast(manual ? "Anmeldedaten eingetragen" : "Anmeldedaten eingetragen – mit Enter anmelden");
            else if (manual) SessionToast(r == "\"nopw\"" ? "Kein Anmeldeformular gefunden – Feld anklicken und „Passwort eintippen“ nutzen" : "Anmeldedaten nicht eingetragen");
        }

        // ---------------------------------------------------------------- SSH
        void OpenSshSession(ConnEntry c, Login login)
        {
            var dir = WebViewSetup.FindDir("terminal", "terminal.html") ?? throw new Exception("Das Terminal fehlt (Ordner 'terminal' neben RoyalLauncher.exe).");
            var (host, port) = Launch.ExternalLauncher.SplitHostPort(c.Host, c.Port);
            if (port <= 0) port = 22;
            string user = login?.User ?? "", pw = login?.Password ?? "";
            if (user == "" || (pw == "" && !SshTerminal.HasKeyFiles))
            {
                var dlg = new TextPrompt("SSH: " + c.Name, $"{host}:{port}", user, "Wird nur für diese Sitzung verwendet und nicht gespeichert.", "Verbinden", false, true) { Owner = this };
                if (dlg.ShowDialog() != true) { SetStatus("Verbinden abgebrochen."); return; }
                user = dlg.User; pw = dlg.Password;
                login = new Login { Kind = "None", User = user, Password = pw, Label = "eingegeben" };
            }
            var s = NewViewSession(c, login, "SSH", host, port, user, pw);
            bool light = ThemeManager.Effective == "Light";
            var wv = WebViewSetup.Create(light ? System.Drawing.Color.White : System.Drawing.Color.FromArgb(255, 11, 13, 18));
            s.Web = wv; s.View = wv;
            wv.CoreWebView2InitializationCompleted += (a, e) =>
            {
                if (!e.IsSuccess) { WebViewFailed(s, e); return; }
                var core = wv.CoreWebView2;
                core.SetVirtualHostNameToFolderMapping(TermHost, dir, CoreWebView2HostResourceAccessKind.Allow);
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.NewWindowRequested += (x, n) => n.Handled = true;
                core.NavigationStarting += (x, n) => { if (!(n.Uri ?? "").StartsWith($"https://{TermHost}/", StringComparison.OrdinalIgnoreCase)) n.Cancel = true; };
                core.WebMessageReceived += (x, m) =>
                {
                    if (!(m.Source ?? "").StartsWith($"https://{TermHost}/", StringComparison.OrdinalIgnoreCase)) return;
                    OnTermMessage(s, m.WebMessageAsJson);
                };
                var size = Math.Max(9, Math.Min(28, _settings.GetInt("SshFontSize", 14)));
                core.Navigate($"https://{TermHost}/terminal.html?theme={(light ? "light" : "dark")}&size={size}");
            };
            AddViewSession(s);
            Log.Write($"SSH im Launcher: {c.Name} -> {user}@{host}:{port} (Konto: {login.Label})");
        }

        void PostTerm(RdpSession s, JObject msg)
        {
            try { s.Web?.CoreWebView2?.PostWebMessageAsJson(msg.ToString(Formatting.None)); } catch { }
        }

        void OnTermMessage(RdpSession s, string json)
        {
            JObject m;
            try { m = JObject.Parse(json); } catch { return; }
            switch ((string)m["t"])
            {
                case "ready":
                    s.PageReady = true;
                    SetTermSize(s, m);
                    StartSsh(s);
                    break;
                case "size":
                    SetTermSize(s, m);
                    s.Ssh?.Resize(s.Cols, s.Rows);
                    break;
                case "in": s.Ssh?.Send((string)m["d"]); break;
                case "copy":
                    var t = (string)m["d"];
                    if (!string.IsNullOrEmpty(t) && ClipboardGuard.SetText(t)) SessionToast("Markierung kopiert");
                    break;
                case "paste":
                    string clip = "";
                    try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
                    if (clip != "") s.Ssh?.Send(clip.Replace("\r\n", "\r").Replace('\n', '\r'));
                    break;
            }
        }

        static void SetTermSize(RdpSession s, JObject m)
        {
            int c = (int?)m["c"] ?? 0, r = (int?)m["r"] ?? 0;
            if (c >= 20 && r >= 5) { s.Cols = c; s.Rows = r; }
        }

        void OnSshOutput(RdpSession s, string text)
        {
            lock (s.OutBuf)
            {
                s.OutBuf.Append(text);
                if (s.OutScheduled) return;
                s.OutScheduled = true;
            }
            // Ausgaben bündeln: ein Paket pro Oberflächen-Durchlauf statt Tausender kleiner Nachrichten
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => FlushTerm(s)));
        }

        void FlushTerm(RdpSession s)
        {
            string t;
            lock (s.OutBuf) { t = s.OutBuf.ToString(); s.OutBuf.Clear(); s.OutScheduled = false; }
            if (t.Length > 0 && s.State != "Closed") PostTerm(s, new JObject { ["t"] = "o", ["d"] = t });
        }

        async void StartSsh(RdpSession s)
        {
            if (!s.PageReady || s.State == "Closed") return;
            s.Ssh?.Dispose();
            var t = new SshTerminal { Host = s.HostName, Port = s.Port, User = s.User, Password = s.Pw };
            bool keyRejected = false;
            t.VerifyHostKey = (hp, alg, fp) =>
            {
                var ok = (bool)Dispatcher.Invoke(new Func<bool>(() => CheckHostKey(hp, alg, fp)));
                if (!ok) keyRejected = true;
                return ok;
            };
            t.Ask = (text, echo) => (string)Dispatcher.Invoke(new Func<string>(() => AskSsh(s, text, echo)));
            t.Output += x => OnSshOutput(s, x);
            t.Closed += reason => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (s.Ssh != t || s.State == "Closed") return;
                FlushTerm(s);
                s.State = "Disconnected"; s.Message = reason;
                Log.Write($"SSH im Launcher getrennt: {s.Title} ({reason})");
                SetSessionVisual(s);
            }));
            s.Ssh = t;
            s.State = "Connecting"; s.Message = "";
            SetSessionVisual(s);
            PostTerm(s, new JObject { ["t"] = "info", ["d"] = $"Verbinde mit {s.User}@{s.HostName}:{s.Port} …" });
            try { await t.ConnectAsync(s.Cols, s.Rows); }
            catch (Exception ex)
            {
                if (s.Ssh != t) return;
                s.Ssh = null; t.Dispose();
                s.State = "Failed";
                s.Message = keyRejected ? "Der Host-Schlüssel wurde nicht bestätigt – Verbindung abgebrochen." : SshError(ex, s);
                Log.Write($"SSH im Launcher fehlgeschlagen ({s.Title}): {Log.Inner(ex)}");
                SetSessionVisual(s);
                return;
            }
            if (s.Ssh != t) { t.Dispose(); return; }
            s.State = "Connected";
            SetSessionVisual(s);
            if (_active == s) FocusSession(s);
            Log.Write("SSH im Launcher verbunden: " + s.Title);
        }

        void ReconnectSsh(RdpSession s)
        {
            if (!s.PageReady) return;
            var old = s.Ssh;
            s.Ssh = null;
            old?.Dispose();
            PostTerm(s, new JObject { ["t"] = "info", ["d"] = "— neu verbinden —" });
            StartSsh(s);
        }

        static string SshError(Exception ex, RdpSession s)
        {
            var inner = ex is AggregateException ae && ae.InnerException != null ? ae.InnerException : ex;
            switch (inner)
            {
                case SshAuthenticationException _: return "Anmeldung fehlgeschlagen – Benutzer, Passwort oder Schlüssel wurden abgelehnt.";
                case SshOperationTimeoutException _: return $"Zeitüberschreitung – {s.HostName}:{s.Port} antwortet nicht.";
                case System.Net.Sockets.SocketException se: return $"Keine Verbindung zu {s.HostName}:{s.Port} möglich ({se.Message}).";
                case SshConnectionException ce: return "Verbindung abgelehnt: " + ce.Message;
                default: return inner.Message;
            }
        }

        /// <summary>Host-Schlüssel prüfen wie ssh/known_hosts: beim ersten Mal bestätigen, bei Änderung deutlich warnen.</summary>
        bool CheckHostKey(string hostPort, string alg, string fp)
        {
            var known = _settings.GetToken("SshHostKeys") as JObject ?? new JObject();
            var cur = (string)known[hostPort];
            var val = $"{alg} {fp}";
            if (cur == val) return true;
            var msg = cur == null
                ? $"Erste Verbindung zu {hostPort}.\n\nHost-Schlüssel ({alg}):\n{fp}\n\nDem Schlüssel vertrauen und speichern?"
                : $"ACHTUNG: Der Host-Schlüssel von {hostPort} hat sich geändert!\n\nGespeichert:\n{cur}\n\nJetzt:\n{val}\n\n" +
                  "Das kann ein neu installiertes Gerät sein – oder ein Angriff (Man-in-the-Middle). Nur fortfahren, wenn die Änderung erklärbar ist.\n\nNeuen Schlüssel speichern und verbinden?";
            var r = MessageBox.Show(this, msg, "RoyalLauncher – SSH", MessageBoxButton.YesNo, cur == null ? MessageBoxImage.Question : MessageBoxImage.Warning,
                cur == null ? MessageBoxResult.Yes : MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return false;
            known[hostPort] = val;
            _settings.Set("SshHostKeys", known);
            _settings.Save();
            Log.Write($"SSH: Host-Schlüssel gespeichert für {hostPort}");
            return true;
        }

        string AskSsh(RdpSession s, string text, bool echo)
        {
            if (echo)
            {
                var d = new InputDialog(text, "") { Owner = this };
                return d.ShowDialog() == true ? d.Value : null;
            }
            var dlg = new TextPrompt("SSH: " + s.Title, string.IsNullOrWhiteSpace(text) ? "Der Server fragt nach dem Passwort" : text, s.User, "Antwort an den Server – wird nicht gespeichert.", "Senden", false, true) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.Password : null;
        }

        // ---------------------------------------------------------------- Menü für SSH- und Web-Tabs
        void ShowOtherSessionMenu(RdpSession s, ContextMenu cm)
        {
            bool on = s.IsConnected, web = s.Kind == "Web";
            void Add(string h, string g, string act, bool en = true, string gesture = null) => cm.Items.Add(ConnFlyout.NewMenuItem(h, g, () => SessionAction(s, act), en, gesture));
            Add(web ? "Neu laden" : "Neu verbinden", "\uE72C", "Reconnect");
            var sw = ConnFlyout.NewMenuItem(web ? "Konto wechseln" : "Konto wechseln (neu verbinden)", "\uE748", () => { });
            foreach (var (label, l) in SessionLoginChoices(s))
            {
                var login = l;
                var mi = ConnFlyout.NewMenuItem(label, null, () => SwitchSessionLogin(s, login));
                mi.IsChecked = !string.IsNullOrEmpty(login.User) && string.Equals(login.User, s.User, StringComparison.OrdinalIgnoreCase);
                sw.Items.Add(mi);
            }
            sw.Items.Add(new Separator());
            sw.Items.Add(ConnFlyout.NewMenuItem("Anderes Konto wählen …", "\uE77B", () =>
            {
                var creds = _docs.TryGetValue(s.Conn.DocKey ?? "", out var d) ? d.Creds : _doc?.Creds;
                var dlg = new LoginChooser(s.Conn, creds, _logins.GetMainAdmin(s.Conn.DocKey), "", SavedLogins(s.Conn)) { Owner = this };
                if (dlg.ShowDialog() == true) SwitchSessionLogin(s, dlg.Result);
            }));
            cm.Items.Add(sw);
            cm.Items.Add(new Separator());
            if (web)
            {
                Add("Anmeldedaten eintragen", "\uE8D7", "Fill", on && (!string.IsNullOrEmpty(s.User) || !string.IsNullOrEmpty(s.Pw)));
                Add("Benutzer eintippen", "\uE77B", "TypeUser", on && !string.IsNullOrEmpty(s.User));
            }
            Add(web ? "Passwort eintippen" : "Passwort senden", "\uE765", "TypePw", on && !string.IsNullOrEmpty(s.Pw));
            Add(web ? "Zwischenablage eintippen" : "Zwischenablage senden", "\uE77F", "TypeClip", on, web ? null : "Rechtsklick");
            cm.Items.Add(new Separator());
            if (web) Add("Adresse kopieren", "\uE71B", "CopyUrl");
            else Add("Host kopieren", "\uE8C8", "CopyHost");
            Add("Benutzer kopieren", "\uE8C8", "CopyUser", !string.IsNullOrEmpty(s.User));
            Add("Passwort kopieren", "\uE8C8", "CopyPw", !string.IsNullOrEmpty(s.Pw));
            cm.Items.Add(new Separator());
            Add("Sitzung duplizieren", "\uE8C8", "Duplicate");
            Add(web ? "Im Browser öffnen" : "Extern öffnen (ssh / PuTTY)", "\uE8A7", "Mstsc");
            if (web) Add("Entwicklertools", "\uEC7A", "DevTools", on);
            else Add("Trennen (Tab bleibt offen)", "\uE8CD", "Disconnect", s.State == "Connected" || s.State == "Connecting");
            cm.Items.Add(new Separator());
            Add("Tab schließen", "\uE711", "Close", true, "Mittelklick");
            Add("Andere Tabs schließen", "\uE8BB", "CloseOthers", _sessions.Count > 1);
            cm.IsOpen = true;
        }
    }
}
