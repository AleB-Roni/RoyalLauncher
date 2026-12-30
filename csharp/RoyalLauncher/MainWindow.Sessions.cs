using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RoyalLauncher.Core;
using RoyalLauncher.Dialogs;
using RoyalLauncher.Royal;
using RoyalLauncher.Sessions;

namespace RoyalLauncher
{
    /// <summary>
    /// RDP-Sitzungen als Tabs im Hauptfenster (Microsoft-Remotedesktop-ActiveX, wie Royal TS / RDM),
    /// mit Seitenpanels links (Verbindungen) und rechts (Passwörter). Portiert aus der PowerShell-Version 2.1.
    /// </summary>
    public partial class MainWindow : ISessionHost
    {
        readonly List<RdpSession> _sessions = new List<RdpSession>();
        readonly DispatcherTimer _sessTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        readonly DispatcherTimer _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        readonly DispatcherTimer _sessToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        readonly DispatcherTimer _edgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        RdpSession _active;
        int _sessSeq;
        string _edgeSide = "";
        ConnFlyout _flyL;
        PwFlyout _flyR;
        static string _clsid;

        public RdpSession ActiveSession => _active;
        public IReadOnlyList<DocIndex> OpenDocs => _docs.Values.ToList();

        static readonly Dictionary<int, string> DiscTexts = new Dictionary<int, string>
        {
            [2] = "Die Sitzung wurde abgemeldet.", [3] = "Die Sitzung wurde wegen Leerlaufs vom Server getrennt.",
            [4] = "Zeitüberschreitung bei der Anmeldung.", [5] = "Eine andere Verbindung hat diese Sitzung übernommen.",
            [7] = "Der Server hat die Verbindung abgelehnt.", [9] = "Keine Berechtigung für die Remoteanmeldung.",
            [10] = "Der Server verlangt eine erneute Anmeldung.", [11] = "Die Sitzung wurde von einem anderen Benutzer getrennt.",
            [12] = "Die Sitzung wurde abgemeldet.",
        };

        void InitSessions()
        {
            _sessTimer.Tick += (s, e) => UpdateSessionStates();
            _resizeTimer.Tick += (s, e) => { _resizeTimer.Stop(); foreach (var x in _sessions) if (x.IsConnected) x.ResizeAt = DateTime.Now; };
            _sessToastTimer.Tick += (s, e) => { _sessToastTimer.Stop(); Anim.To(BrdSessToast, OpacityProperty, 0, 260, null, EasingMode.EaseIn); };
            _edgeTimer.Tick += (s, e) => { _edgeTimer.Stop(); if (_edgeSide != "") ShowFlyout(_edgeSide); };

            TabHome.MouseLeftButtonUp += (s, e) => SelectSession(null);
            TabHome.MouseEnter += (s, e) => { if (_active != null) TabHome.SetResourceReference(Border.BackgroundProperty, "Hover"); };
            TabHome.MouseLeave += (s, e) => UpdateTabs();
            BtnSessNew.Click += (s, e) => { if (_active != null) ShowFlyout("L"); else { SelectSession(null); TxtSearch.Focus(); } };
            BtnSessConns.Click += (s, e) => ShowFlyout("L");
            BtnSessPw.Click += (s, e) => ShowFlyout("R");
            BtnSessClose.Click += (s, e) => { if (_active != null) CloseSession(_active); };
            BtnSessReconnect.Click += (s, e) => { if (_active != null) Reconnect(_active); };
            BtnSessFit.Click += (s, e) => { if (_active != null) RepairSize(_active); };
            BtnSessFull.Click += (s, e) => { if (_active?.IsConnected == true && _active.IsRdp) SetAx(_active.Ax.Ocx, "FullScreen", true); };
            BtnSessBack.Click += (s, e) => { try { if (_active?.Web?.CanGoBack == true) _active.Web.GoBack(); } catch { } };
            BtnSessWart.Click += (s, e) => ToggleWartPanel();
            BtnSessFiles.Click += (s, e) => { if (_active != null) SessionAction(_active, "SendFiles"); };
            BtnSessType.Click += (s, e) => { if (_active != null) SessionAction(_active, "TypeClip"); };
            BtnSessMore.Click += (s, e) => { if (_active != null) ShowSessionMenu(_active, BtnSessMore); };
            foreach (var edge in new[] { EdgeL, EdgeR })
            {
                edge.MouseEnter += (s, e) =>
                {
                    var b = (Border)s;
                    b.SetResourceReference(Border.BackgroundProperty, "Accent");
                    _edgeSide = b == EdgeL ? "L" : "R";
                    _edgeTimer.Stop(); _edgeTimer.Start();
                };
                edge.MouseLeave += (s, e) => { ((Border)s).SetResourceReference(Border.BackgroundProperty, "Line"); _edgeSide = ""; _edgeTimer.Stop(); };
                edge.MouseLeftButtonUp += (s, e) => ShowFlyout(s == EdgeL ? "L" : "R");
            }
            SessHosts.SizeChanged += (s, e) => { _resizeTimer.Stop(); _resizeTimer.Start(); };
            // Fenster verschoben, vergrößert oder minimiert: Panels schließen (sie hängen sonst in der Luft)
            LocationChanged += (s, e) => HideFlyouts(true);
            SizeChanged += (s, e) => HideFlyouts(true);
            StateChanged += (s, e) => HideFlyouts(true);
        }

        // ---------------------------------------------------------------- Rückmeldung
        void SessionToast(string text)
        {
            TxtSessToast.Text = text;
            Anim.To(BrdSessToast, OpacityProperty, 1, 200);
            Anim.To(SessToastShift, TranslateTransform.YProperty, 0, 260, 8);
            _sessToastTimer.Stop(); _sessToastTimer.Start();
        }

        // ---------------------------------------------------------------- COM-Hilfen
        static bool SetAx(object o, string name, object value)
        {
            if (o == null) return false;
            try { Com.Set(o, name, value); return true; }
            catch (Exception ex) { Log.Write($"RDP: Einstellung {name} nicht gesetzt ({Log.Inner(ex)})"); return false; }
        }

        static object GetAx(object o, string name)
        {
            if (o == null) return null;
            try { return Com.Get(o, name); } catch { return null; }
        }

        /// <summary>Neueste installierte Version des Steuerelements (NotSafeForScripting = Passwort und alle Einstellungen erlaubt).</summary>
        static string RdpClsid()
        {
            if (_clsid != null) return _clsid;
            foreach (var id in new[] { "a0c63c30-f08d-4ab4-907c-34905d770c7d", "8b918b82-7985-4c24-89df-c33ad2bbfbcd", "a3bc03a0-041d-42e3-ad22-882b7865c9c5",
                                       "54d38bf7-b1ef-4479-9674-1bd6ea465258", "d2ea46a7-c2bf-426b-af24-e19c44456399" })
            {
                using (var k = Registry.ClassesRoot.OpenSubKey($@"CLSID\{{{id}}}\InprocServer32"))
                    if (k != null) { _clsid = id; return id; }
            }
            return null;
        }

        (int W, int H, int Scale) PixelSize()
        {
            double sx = 1, sy = 1;
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null) { sx = src.CompositionTarget.TransformToDevice.M11; sy = src.CompositionTarget.TransformToDevice.M22; }
            int w = (int)(Math.Floor(SessHosts.ActualWidth * sx / 2) * 2), h = (int)(Math.Floor(SessHosts.ActualHeight * sy / 2) * 2);
            w = Math.Max(640, Math.Min(8192, w)); h = Math.Max(480, Math.Min(8192, h));
            return (w, h, Math.Max(100, Math.Min(500, (int)Math.Round(sx * 100))));
        }

        // ---------------------------------------------------------------- Sitzung öffnen
        void OpenRdpSession(ConnEntry c, Login login)
        {
            var clsid = RdpClsid() ?? throw new Exception("Das Remotedesktop-Steuerelement (mstscax.dll) ist auf diesem PC nicht registriert.");
            var (host, port) = Launch.ExternalLauncher.SplitHostPort(c.Host, c.Port);
            string user = login.User ?? "", pw = _settings.RdpAutoLogin ? login.Password ?? "" : "";
            if (user == "" || pw == "")
            {
                var dlg = new TextPrompt("Anmelden: " + c.Name, c.Host, user, "Wird nur für diese Sitzung verwendet und nicht gespeichert.", "Verbinden") { Owner = this };
                if (dlg.ShowDialog() != true) { SetStatus("Verbinden abgebrochen."); return; }
                user = dlg.User; pw = dlg.Password;
                login = new Login { Kind = "None", User = user, Password = pw, Label = "eingegeben" };
            }
            var s = new RdpSession
            {
                Id = "s" + (++_sessSeq), Conn = c, Login = login, User = user, Pw = pw, HostName = host, Port = port,
                Title = string.IsNullOrEmpty(c.Name) ? host : c.Name, Admin = ChkRdpAdmin.IsChecked == true,
            };
            s.Ax = new RdpHost(clsid) { Dock = System.Windows.Forms.DockStyle.Fill };
            // Dateien per Drag & Drop: das RDP-Fenster selbst nimmt nichts an, Windows reicht das Ablegen an dieses Panel weiter
            var panel = new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Fill, AllowDrop = true, BackColor = System.Drawing.Color.FromArgb(11, 13, 18) };
            panel.Controls.Add(s.Ax);
            System.Windows.Forms.DragEventHandler over = (a, e) =>
                e.Effect = s.IsConnected && e.Data.GetDataPresent(System.Windows.Forms.DataFormats.FileDrop) ? System.Windows.Forms.DragDropEffects.Copy : System.Windows.Forms.DragDropEffects.None;
            panel.DragEnter += over;
            panel.DragOver += over;
            panel.DragDrop += (a, e) =>
            {
                if (e.Data.GetData(System.Windows.Forms.DataFormats.FileDrop) is string[] files && files.Length > 0)
                    Dispatcher.BeginInvoke(new Action(() => SendFilesToSession(s, files)));
            };
            s.Panel = panel;
            s.Wfh = new System.Windows.Forms.Integration.WindowsFormsHost { Child = panel };
            s.View = s.Wfh;
            s.Wart = TakePendingWart();
            s.Box = new Grid();
            s.Box.Children.Add(s.Wfh);
            BuildOverlay(s);
            s.Box.Children.Add(s.Overlay);
            BuildTab(s);
            _sessions.Add(s);
            SessHosts.Children.Add(s.Box);
            PnlSessTabs.Children.Insert(Math.Max(0, PnlSessTabs.Children.Count - 1), s.Tab);
            Anim.To(s.Tab, OpacityProperty, 1, 260, 0);
            Anim.To(s.TabShift, TranslateTransform.YProperty, 0, 300, 10);
            // Verbinden, sobald das Steuerelement im Fenster steckt (dann ist auch die Größe bekannt)
            s.Wfh.Loaded += (a, b) =>
            {
                if (s.State != "New") return;
                s.State = "Ready";
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    try { ConnectSession(s); }
                    catch (Exception ex) { s.State = "Failed"; s.Message = Log.Inner(ex); Log.Write($"RDP im Launcher fehlgeschlagen ({s.Title}): {s.Message}"); SetSessionVisual(s); }
                }));
            };
            SelectSession(s);
            if (!IsActive) Activate();
            _sessTimer.Start();
            AfterSessionOpened(s);
            Log.Write($"RDP im Launcher: {c.Name} -> {s.Address} (Konto: {login.Label}, Benutzer: {user})");
        }

        void ConnectSession(RdpSession s)
        {
            var ax = s.Ax;
            if (!ax.Created) ax.CreateControl();
            var ocx = ax.Ocx ?? throw new Exception("Das RDP-Steuerelement konnte nicht erstellt werden.");
            ax.ResetState();
            var z = PixelSize();
            string u = s.User, dom = "";
            var bs = u.IndexOf('\\');
            if (bs > 0) { dom = u.Substring(0, bs); u = u.Substring(bs + 1); }
            SetAx(ocx, "Server", s.HostName);
            SetAx(ocx, "UserName", u);
            SetAx(ocx, "Domain", dom);
            SetAx(ocx, "DesktopWidth", z.W);
            SetAx(ocx, "DesktopHeight", z.H);
            SetAx(ocx, "ColorDepth", 32);
            SetAx(ocx, "FullScreenTitle", $"{s.Title} – RoyalLauncher");
            SetAx(ocx, "ConnectingText", $"Verbinde mit {s.HostName} …");
            SetAx(ocx, "DisconnectedText", "Getrennt");
            object adv = null;
            foreach (var v in new[] { 9, 8, 7, 6, 5, 4, 3, 2 }) { adv = GetAx(ocx, "AdvancedSettings" + v); if (adv != null) break; }
            s.Adv = adv;
            if (adv != null)
            {
                if (s.Port > 0) SetAx(adv, "RDPPort", s.Port);
                SetAx(adv, "EnableCredSspSupport", true);
                SetAx(adv, "AuthenticationLevel", 2);
                SetAx(adv, "RedirectClipboard", true);
                SetAx(adv, "SmartSizing", s.SmartSized);
                SetAx(adv, "EnableAutoReconnect", true);
                SetAx(adv, "BitmapPersistence", 1);
                SetAx(adv, "allowBackgroundInput", 1);
                SetAx(adv, "GrabFocusOnConnect", true);
                if (s.Admin) SetAx(adv, "ConnectToAdministerServer", true);
                if (_settings.GetBool("RdpRedirectDrives", false)) SetAx(adv, "RedirectDrives", true);
            }
            if (!string.IsNullOrEmpty(s.Pw)) ax.SetPassword(s.Pw);
            s.State = "Connecting"; s.Seen = false; s.Message = ""; s.ResizeFails = 0;
            s.SizeKey = $"{z.W}x{z.H}@100";
            s.Started = DateTime.Now; s.ResizeAt = DateTime.MaxValue;
            Com.Call(ocx, "Connect");
            SetSessionVisual(s);
            _sessTimer.Start();
        }

        // ---------------------------------------------------------------- Zustand abfragen, Auflösung anpassen
        void UpdateSessionStates()
        {
            if (_sessions.Count == 0) { _sessTimer.Stop(); return; }
            var now = DateTime.Now;
            foreach (var s in _sessions.ToArray())
            {
                if (!s.IsRdp || (s.State != "Connecting" && s.State != "Connected")) continue;
                int st = -1;
                try { var v = GetAx(s.Ax.Ocx, "Connected"); if (v != null) st = Convert.ToInt32(v); } catch { }
                if (st == 1 || st == 2) s.Seen = true;
                if (st == 1 && s.State != "Connected")
                {
                    s.State = "Connected";
                    s.ResizeAt = now.AddSeconds(2);
                    SetSessionVisual(s);
                    Log.Write("RDP im Launcher verbunden: " + s.Title);
                }
                else if (st == 0 && (s.Seen || s.Ax.DisconnectSeen || (now - s.Started).TotalSeconds > 6))
                {
                    bool was = s.State == "Connected";
                    int ext = 0;
                    try { ext = Convert.ToInt32(GetAx(s.Ax.Ocx, "ExtendedDisconnectReason") ?? 0); } catch { }
                    var txt = s.Ax.ErrorText();
                    if (string.IsNullOrEmpty(txt) && DiscTexts.TryGetValue(ext, out var dt)) txt = dt;
                    if (string.IsNullOrEmpty(txt)) txt = was ? "Die Verbindung wurde getrennt." : $"Keine Verbindung zu {s.HostName} möglich.";
                    s.State = "Disconnected"; s.Message = txt;
                    Log.Write($"RDP im Launcher getrennt: {s.Title} (Grund {s.Ax.DiscReason}/{ext})");
                    if (s.Pending == "Reconnect")
                    {
                        s.Pending = "";
                        try { ConnectSession(s); } catch (Exception ex) { s.State = "Failed"; s.Message = Log.Inner(ex); SetSessionVisual(s); }
                    }
                    else SetSessionVisual(s);
                }
                if (s.IsConnected && now >= s.ResizeAt) { s.ResizeAt = DateTime.MaxValue; UpdateResolution(s); }
            }
        }

        void UpdateResolution(RdpSession s)
        {
            if (!s.IsRdp || !s.IsConnected || SessArea.Visibility != Visibility.Visible) return;
            var z = PixelSize();
            var key = $"{z.W}x{z.H}@{z.Scale}";
            if (s.SizeKey == key) return;
            // Erst nach der Anmeldung lässt sich die Auflösung ändern
            if (s.Ax.EventsAttached && !s.Ax.LoginComplete) { s.ResizeAt = DateTime.Now.AddSeconds(1.5); return; }
            try
            {
                try { s.Ax.SetResolution(z.W, z.H, z.Scale); } catch { s.Ax.SetResolution(z.W, z.H, 100); }
                s.SizeKey = key;
            }
            catch
            {
                if (++s.ResizeFails < 3) { s.ResizeAt = DateTime.Now.AddSeconds(3); return; }
                // ältere Server/Clients: Bild an die Fenstergröße skalieren
                if (!s.SmartSized) s.SmartSized = SetAx(s.Adv, "SmartSizing", true);
                s.SizeKey = key;
            }
        }

        void RepairSize(RdpSession s)
        {
            if (!s.IsRdp) { if (s.Kind == "SSH") PostTerm(s, new Newtonsoft.Json.Linq.JObject { ["t"] = "fit" }); return; }
            if (!s.IsConnected) { Reconnect(s); return; }
            if (s.SmartSized) SetSmartSizing(s, false, true);
            var z = PixelSize();
            try
            {
                try { s.Ax.SetResolution(z.W, z.H, z.Scale); } catch { s.Ax.SetResolution(z.W, z.H, 100); }
                s.SizeKey = $"{z.W}x{z.H}@{z.Scale}";
                SessionToast($"Auflösung angepasst: {z.W} × {z.H}");
            }
            catch
            {
                SessionToast("Live-Anpassung nicht möglich – verbinde mit neuer Größe neu");
                Reconnect(s);
            }
        }

        void SetSmartSizing(RdpSession s, bool on, bool quiet = false)
        {
            if (!SetAx(s.Adv, "SmartSizing", on)) return;
            s.SmartSized = on;
            if (!quiet) SessionToast(on ? "Bild wird an das Fenster skaliert" : "Skalierung aus – Auflösung folgt dem Fenster");
            if (!on) { s.SizeKey = ""; s.ResizeAt = DateTime.Now; }
        }

        void Reconnect(RdpSession s)
        {
            if (s.Kind == "SSH") { ReconnectSsh(s); return; }
            if (s.Kind == "Web") { ReloadWeb(s); return; }
            if (s.State == "Connected" || s.State == "Connecting")
            {
                s.Pending = "Reconnect";
                try { Com.Call(s.Ax.Ocx, "Disconnect"); } catch { s.Pending = ""; }
                return;
            }
            try { ConnectSession(s); }
            catch (Exception ex) { s.State = "Failed"; s.Message = Log.Inner(ex); SetSessionVisual(s); }
        }

        // ---------------------------------------------------------------- Tabs
        void BuildTab(RdpSession s)
        {
            var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 4, 5), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, Opacity = 0 };
            s.TabShift = new TranslateTransform();
            b.RenderTransform = s.TabShift;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            s.TabDot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Fill = ThemeManager.MakeBrush("#F59E0B") };
            var ic = new TextBlock { Text = s.Conn.ProtoGlyph, FontFamily = Ui.IconFont, FontSize = 13, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            ic.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            s.TabTitle = new TextBlock { Text = s.Title, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            var x = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Sitzung schließen (Mittelklick auf den Tab)" };
            var xt = new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 9 };
            xt.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            x.Content = xt;
            sp.Children.Add(s.TabDot); sp.Children.Add(ic); sp.Children.Add(s.TabTitle); sp.Children.Add(x);
            b.Child = sp;
            b.ToolTip = $"{s.Conn.Name}\n{s.Address}\nBenutzer: {s.User}\n{s.Conn.DocName}  {s.Conn.Path}";
            x.Click += (a, e) => { e.Handled = true; CloseSession(s); };
            b.MouseLeftButtonUp += (a, e) => SelectSession(s);
            b.MouseUp += (a, e) => { if (e.ChangedButton == MouseButton.Middle) CloseSession(s); };
            b.MouseRightButtonUp += (a, e) => { e.Handled = true; ShowSessionMenu(s, b); };
            b.MouseEnter += (a, e) => { if (_active != s) b.SetResourceReference(Border.BackgroundProperty, "Hover"); };
            b.MouseLeave += (a, e) => UpdateTabs();
            s.Tab = b;
        }

        void UpdateTabs()
        {
            bool home = _active == null;
            if (home) TabHome.SetResourceReference(Border.BackgroundProperty, "AccentLight");
            else if (TabHome.IsMouseOver) TabHome.SetResourceReference(Border.BackgroundProperty, "Hover");
            else TabHome.Background = Brushes.Transparent;
            TxtTabHome.SetResourceReference(TextBlock.ForegroundProperty, home ? "Accent" : "Text");
            TxtTabHomeIc.SetResourceReference(TextBlock.ForegroundProperty, home ? "Accent" : "Text");
            foreach (var s in _sessions)
            {
                bool on = _active == s;
                if (on) s.Tab.SetResourceReference(Border.BackgroundProperty, "AccentLight");
                else if (s.Tab.IsMouseOver) s.Tab.SetResourceReference(Border.BackgroundProperty, "Hover");
                else s.Tab.Background = Brushes.Transparent;
                s.TabTitle.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Text");
            }
            TxtSessCount.Text = _sessions.Count == 1 ? "1 Sitzung" : $"{_sessions.Count} Sitzungen";
            SessBar.Visibility = _sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void SelectSession(RdpSession s)
        {
            HideFlyouts(true);
            _active = s;
            foreach (var x in _sessions)
            {
                bool vis = x == s;
                // Hidden statt Collapsed: das RDP-Fenster behält seine Größe und wird nur ausgeblendet
                x.Box.Visibility = vis ? Visibility.Visible : Visibility.Hidden;
                x.View.Visibility = vis && x.State != "Disconnected" && x.State != "Failed" ? Visibility.Visible : Visibility.Hidden;
            }
            if (s != null)
            {
                RootGrid.Visibility = Visibility.Hidden;
                if (SessArea.Visibility != Visibility.Visible) { SessArea.Visibility = Visibility.Visible; Anim.To(SessArea, OpacityProperty, 1, 220, 0.4); }
                UpdateSessionToolbar();
                s.ResizeAt = DateTime.Now;
                FocusSession(s);
                try { s.Tab.BringIntoView(); } catch { }
            }
            else
            {
                SessArea.Visibility = _sessions.Count > 0 ? Visibility.Hidden : Visibility.Collapsed;
                if (RootGrid.Visibility != Visibility.Visible) { RootGrid.Visibility = Visibility.Visible; Anim.To(RootGrid, OpacityProperty, 1, 240, 0.3); }
            }
            UpdateTabs();
            UpdateWartPanel();
        }

        void FocusSession(RdpSession s)
        {
            if (s == null || !s.IsConnected) return;
            try
            {
                if (s.IsRdp) s.Ax.Focus();
                else { s.Web?.Focus(); if (s.Kind == "SSH") PostTerm(s, new Newtonsoft.Json.Linq.JObject { ["t"] = "focus" }); }
            }
            catch { }
        }

        void DisposeSessionView(RdpSession s)
        {
            if (s.IsRdp)
            {
                try { if (Convert.ToInt32(GetAx(s.Ax.Ocx, "Connected") ?? 0) != 0) Com.Call(s.Ax.Ocx, "Disconnect"); } catch { }
                try { s.Wfh.Child = null; } catch { }
                try { s.Ax.Dispose(); } catch { }
                try { s.Panel?.Dispose(); } catch { }
                try { s.Wfh.Dispose(); } catch { }
            }
            else
            {
                try { s.Ssh?.Dispose(); } catch { }
                s.Ssh = null;
                try { s.Web?.Dispose(); } catch { }
            }
            s.Pw = null;
        }

        void CloseSession(RdpSession s)
        {
            int idx = _sessions.IndexOf(s);
            if (idx < 0) return;
            s.State = "Closed";
            if (_wartCloseAfter == s) _wartCloseAfter = null;
            _sessions.RemoveAt(idx);
            SessHosts.Children.Remove(s.Box);
            DisposeSessionView(s);
            var tab = s.Tab;
            tab.IsHitTestVisible = false;
            Anim.To(tab, OpacityProperty, 0, 160, null, EasingMode.EaseIn, (a, e) => PnlSessTabs.Children.Remove(tab));
            Log.Write($"{s.Kind} im Launcher geschlossen: " + s.Title);
            if (_active == s) SelectSession(_sessions.Count > 0 ? _sessions[Math.Max(0, Math.Min(idx, _sessions.Count) - 1)] : null);
            else UpdateTabs();
        }

        void CloseAllSessions()
        {
            foreach (var s in _sessions.ToArray())
            {
                if (s.IsRdp) { try { Com.Call(s.Ax.Ocx, "Disconnect"); } catch { } try { s.Ax.Dispose(); } catch { } s.Pw = null; }
                else DisposeSessionView(s);
            }
            _sessions.Clear();
        }

        // ---------------------------------------------------------------- Hinweisfläche (Fehler, getrennt)
        void BuildOverlay(RdpSession s)
        {
            var root = new Border { Visibility = Visibility.Collapsed };
            root.SetResourceReference(Border.BackgroundProperty, "Bg");
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
            s.OvIcon = new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 42, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
            s.OvIcon.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            s.OvTitle = new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
            s.OvTitle.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            s.OvSub = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 18) };
            s.OvSub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var bp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var b1 = new Button { Style = (Style)FindResource("Primary"), Content = "Neu verbinden", Margin = new Thickness(0, 0, 8, 0) };
            var b2 = new Button { Content = "Tab schließen", Margin = new Thickness(0, 0, 8, 0) };
            var b3 = new Button { Style = (Style)FindResource("Ghost"), Content = s.IsRdp ? "Mit mstsc öffnen" : s.Kind == "SSH" ? "Extern öffnen" : "Im Browser öffnen",
                ToolTip = s.IsRdp ? "Diese Verbindung im normalen Remotedesktop-Fenster öffnen" : "Diese Verbindung außerhalb des Launchers öffnen" };
            b1.Click += (a, e) => Reconnect(s);
            b2.Click += (a, e) => CloseSession(s);
            b3.Click += (a, e) => SessionAction(s, "Mstsc");
            bp.Children.Add(b1); bp.Children.Add(b2); bp.Children.Add(b3);
            sp.Children.Add(s.OvIcon); sp.Children.Add(s.OvTitle); sp.Children.Add(s.OvSub); sp.Children.Add(bp);
            root.Child = sp;
            s.Overlay = root;
        }

        void SetSessionVisual(RdpSession s)
        {
            var color = s.State == "Connected" ? "#22C55E" : s.State == "Disconnected" ? "#9CA3AF" : s.State == "Failed" ? "#EF4444" : "#F59E0B";
            s.TabDot.Fill = ThemeManager.MakeBrush(color);
            if (s.State == "Connecting" || s.State == "Ready" || s.State == "New") Anim.Pulse(s.TabDot); else Anim.StopPulse(s.TabDot);
            bool down = s.State == "Disconnected" || s.State == "Failed";
            if (down)
            {
                s.OvTitle.Text = s.State == "Failed" ? "Verbindung nicht möglich" : "Sitzung getrennt";
                s.OvIcon.Text = s.State == "Failed" ? "" : "";
                s.OvSub.Text = $"{s.Title} · {s.HostName}\n{s.Message}";
                s.View.Visibility = Visibility.Hidden;
                if (s.Overlay.Visibility != Visibility.Visible) { s.Overlay.Visibility = Visibility.Visible; Anim.To(s.Overlay, OpacityProperty, 1, 320, 0); }
            }
            else
            {
                s.Overlay.Visibility = Visibility.Collapsed;
                if (_active == s) s.View.Visibility = Visibility.Visible;
            }
            if (_active == s) UpdateSessionToolbar();
        }

        void UpdateSessionToolbar()
        {
            var s = _active;
            if (s == null) return;
            TxtSessTitle.Text = s.Title;
            var state = s.State == "Connected" ? "verbunden" : s.State == "Disconnected" ? "getrennt" : s.State == "Failed" ? "Fehler" : "verbinde …";
            var cust = (s.Conn.DocName ?? "").Split('\\', '/').LastOrDefault() ?? "";
            var addr = s.Kind == "Web" ? (s.Web?.Source?.ToString() ?? s.Url) : s.Address;
            if (s.Kind == "Web" && s.State == "Connected") state = s.Web?.CoreWebView2?.DocumentTitle ?? "";
            TxtSessSub.Text = string.Join("   ·   ", new[] { addr, s.User, cust, state }.Where(x => !string.IsNullOrEmpty(x)));
            DotSess.Fill = s.TabDot.Fill;
            BtnSessFull.IsEnabled = BtnSessFiles.IsEnabled = s.IsConnected && s.IsRdp;
            BtnSessType.IsEnabled = s.IsConnected;
            BtnSessFit.Visibility = s.Kind != "Web" ? Visibility.Visible : Visibility.Collapsed;
            BtnSessFull.Visibility = BtnSessFiles.Visibility = s.IsRdp ? Visibility.Visible : Visibility.Collapsed;
            BtnSessBack.Visibility = s.Kind == "Web" ? Visibility.Visible : Visibility.Collapsed;
            BtnSessBack.IsEnabled = s.Web?.CanGoBack == true;
        }

        // ---------------------------------------------------------------- Sitzungsmenü (wie in RDM)
        void ShowSessionMenu(RdpSession s, FrameworkElement target)
        {
            bool on = s.IsConnected;
            var cm = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            void Add(string h, string g, string act, bool en = true, string gesture = null) => cm.Items.Add(ConnFlyout.NewMenuItem(h, g, () => SessionAction(s, act), en, gesture));
            if (!s.IsRdp) { ShowOtherSessionMenu(s, cm); return; }
            Add("Neu verbinden", "", "Reconnect");
            var sw = ConnFlyout.NewMenuItem("Konto wechseln (neu verbinden)", "\uE748", () => { });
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
            Add("Auflösung an Fenster anpassen", "", "Fit");
            var smart = ConnFlyout.NewMenuItem("Bild skalieren (Smart Sizing)", "", () => SessionAction(s, "Smart"), on);
            smart.IsChecked = s.SmartSized;
            cm.Items.Add(smart);
            Add("Vollbild", "", "Full", on, "Strg+Alt+Pause");
            cm.Items.Add(new Separator());
            Add("Zwischenablage eintippen", "", "TypeClip", on);
            Add("Passwort der Sitzung eintippen", "", "TypePw", on && !string.IsNullOrEmpty(s.Pw));
            Add("Strg+Alt+Entf senden", "", "CAD", on, "Strg+Alt+Ende");
            Add("Dateien senden …", "\uE8E5", "SendFiles", on, "oder hineinziehen");
            cm.Items.Add(new Separator());
            Add("Host kopieren", "", "CopyHost");
            Add("Benutzer kopieren", "", "CopyUser", !string.IsNullOrEmpty(s.User));
            Add("Passwort kopieren", "", "CopyPw", !string.IsNullOrEmpty(s.Pw));
            cm.Items.Add(new Separator());
            Add("Sitzung duplizieren", "", "Duplicate");
            Add("Im Remotedesktop-Fenster öffnen (mstsc)", "", "Mstsc");
            Add("Trennen (Tab bleibt offen)", "", "Disconnect", s.State == "Connected" || s.State == "Connecting");
            cm.Items.Add(new Separator());
            Add("Tab schließen", "", "Close", true, "Mittelklick");
            Add("Andere Tabs schließen", "", "CloseOthers", _sessions.Count > 1);
            cm.IsOpen = true;
        }

        void SessionAction(RdpSession s, string act)
        {
            if (!s.IsRdp && (act == "CAD" || act == "SendFiles" || act == "Smart" || act == "Full")) return;
            switch (act)
            {
                case "Reconnect": Reconnect(s); break;
                case "Fit": RepairSize(s); break;
                case "Smart": SetSmartSizing(s, !s.SmartSized); break;
                case "Full": if (s.IsConnected) SetAx(s.Ax.Ocx, "FullScreen", true); break;
                case "TypeClip":
                    string t = "";
                    try { if (Clipboard.ContainsText()) t = Clipboard.GetText(); } catch { }
                    TypeIntoSession(s, t, "Zwischenablage");
                    break;
                case "TypePw": TypeIntoSession(s, s.Pw, "Passwort"); break;
                case "CAD":
                    if (!EnterSessionInput(s)) return;
                    KeyTyper.CtrlAltEndAsync(350);
                    SessionToast("Strg+Alt+Entf gesendet");
                    break;
                case "SendFiles":
                    var ofd = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Dateien in die Sitzung senden" };
                    if (ofd.ShowDialog(this) == true) SendFilesToSession(s, ofd.FileNames);
                    break;
                case "CopyHost": if (ClipboardGuard.SetText(s.HostName)) SessionToast("Host kopiert: " + s.HostName); break;
                case "CopyUser": if (!string.IsNullOrEmpty(s.User) && ClipboardGuard.SetText(s.User)) SessionToast("Benutzer kopiert: " + s.User); break;
                case "CopyPw": if (_clip.CopySecret(s.Pw, _settings.ClipboardClearSeconds)) SessionToast($"Passwort kopiert – wird in {_settings.ClipboardClearSeconds} s geleert"); break;
                case "Duplicate":
                    try { if (s.IsRdp) OpenRdpSession(s.Conn, s.Login); else if (s.Kind == "SSH") OpenSshSession(s.Conn, s.Login); else OpenWebSession(s.Conn, s.Login, s.Url); }
                    catch (Exception ex) { ShowError(Log.Inner(ex)); }
                    break;
                case "Mstsc":
                    var c = s.Conn; var l = s.Login;
                    if (s.IsRdp) CloseSession(s);
                    try
                    {
                        if (s.IsRdp) _ext.StartRdp(c, l, ChkRdpAdmin.IsChecked == true);
                        else if (s.Kind == "SSH") _ext.StartSsh(c, l);
                        else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(s.Web?.Source?.ToString() ?? s.Url) { UseShellExecute = true });
                    }
                    catch (Exception ex) { ShowError(Log.Inner(ex)); }
                    break;
                case "Disconnect":
                    s.Pending = "";
                    if (s.IsRdp) { try { Com.Call(s.Ax.Ocx, "Disconnect"); } catch { } }
                    else if (s.Kind == "SSH") { s.Ssh?.Dispose(); s.Ssh = null; s.State = "Disconnected"; s.Message = "Getrennt."; SetSessionVisual(s); }
                    break;
                case "CopyUrl": if (ClipboardGuard.SetText(s.Web?.Source?.ToString() ?? s.Url)) SessionToast("Adresse kopiert"); break;
                case "Fill": FillWebLogin(s, true); break;
                case "TypeUser": TypeIntoSession(s, s.User, "Benutzer"); break;
                case "DevTools": try { s.Web?.CoreWebView2?.OpenDevToolsWindow(); } catch { } break;
                case "Close": CloseSession(s); break;
                case "CloseOthers": foreach (var x in _sessions.ToArray()) if (x != s) CloseSession(x); SelectSession(s); break;
            }
        }

        // ---------------------------------------------------------------- Konto der Sitzung wechseln
        List<(string Label, Login L)> SessionLoginChoices(RdpSession s)
        {
            var list = new List<(string, Login)>();
            var c = s.Conn;
            var ma = _logins.FromTag(c, "Main");
            if (ma != null) list.Add(($"Hauptadmin ({ma.User})", ma));
            var asg = _logins.FromTag(c, "Assigned");
            if (asg != null) list.Add(($"Zugeordnet: {c.CredName} ({asg.User})", asg));
            foreach (var sv in _logins.Saved(c))
            {
                var l = _logins.FromTag(c, "saved:" + sv.Id);
                if (l != null) list.Add((sv.Label == sv.User ? sv.User : $"{sv.Label} ({sv.User})", l));
            }
            return list;
        }

        void SwitchSessionLogin(RdpSession s, Login l)
        {
            if (l == null) return;
            string user = l.User ?? "", pw = _settings.RdpAutoLogin ? l.Password ?? "" : "";
            if (user == "" || pw == "")
            {
                var dlg = new TextPrompt("Anmelden: " + s.Conn.Name, s.Conn.Host, user, "Wird nur für diese Sitzung verwendet und nicht gespeichert.", "Verbinden") { Owner = this };
                if (dlg.ShowDialog() != true) return;
                user = dlg.User; pw = dlg.Password;
                l = new Login { Kind = "None", User = user, Password = pw, Label = "eingegeben" };
            }
            s.Login = l; s.User = user; s.Pw = pw;
            s.Tab.ToolTip = $"{s.Conn.Name}\n{s.Address}\nBenutzer: {s.User}\n{s.Conn.DocName}  {s.Conn.Path}";
            if (_active == s) UpdateSessionToolbar();
            Log.Write($"Sitzung '{s.Title}': Konto gewechselt auf {user}");
            SessionToast($"Verbinde neu als {user} …");
            Reconnect(s);
        }

        // ---------------------------------------------------------------- Dateien in die Sitzung (Drag & Drop)
        /// <summary>
        /// Dateien über die Zwischenablage in die Sitzung kopieren (wie Kopieren/Einfügen in mstsc): Dateiliste in die Zwischenablage,
        /// Sitzung fokussieren, Strg+V senden – sie landen im gerade aktiven Explorer-Fenster bzw. auf dem Desktop der Sitzung.
        /// </summary>
        void SendFilesToSession(RdpSession s, string[] files)
        {
            if (s == null || !s.IsConnected) { SessionToast("Keine verbundene Sitzung"); return; }
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(files);
            try { Clipboard.SetFileDropList(list); }
            catch (Exception ex) { ShowError("Dateien konnten nicht übergeben werden:\n\n" + ex.Message); return; }
            var names = files.Length == 1 ? $"'{System.IO.Path.GetFileName(files[0])}'" : $"{files.Length} Dateien";
            Log.Write($"Dateien an Sitzung '{s.Title}': {files.Length}");
            if (_settings.GetBool("DropAutoPaste", true))
            {
                if (!EnterSessionInput(s)) return;
                KeyTyper.CtrlVAsync(500);
                SessionToast($"{names} wird in die Sitzung eingefügt (Strg+V) – Ziel: aktives Explorer-Fenster bzw. Desktop");
            }
            else SessionToast($"{names} in der Zwischenablage – in der Sitzung mit Strg+V einfügen");
        }

        // ---------------------------------------------------------------- Eintippen (Tastatursimulation)
        bool EnterSessionInput(RdpSession s)
        {
            if (s == null || !s.IsConnected) { SessionToast("Keine verbundene Sitzung"); return false; }
            HideFlyouts(true);
            if (_active != s) SelectSession(s);
            Activate();
            FocusSession(s);
            return true;
        }

        void TypeIntoSession(RdpSession s, string text, string what)
        {
            if (string.IsNullOrEmpty(text)) { SessionToast(what + " ist leer"); return; }
            if (KeyTyper.Busy) { SessionToast("Es wird noch getippt …"); return; }
            if (text.Length > 2000 && MessageBox.Show(this, $"{text.Length} Zeichen als Tastatureingabe senden? Das kann eine Weile dauern.", "RoyalLauncher", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (s.Kind == "SSH")
            {
                // direkt in die SSH-Verbindung schreiben – kein Umweg über die Tastatur
                if (!s.IsConnected || s.Ssh == null) { SessionToast("Keine verbundene Sitzung"); return; }
                s.Ssh.Send(text.Replace("\r\n", "\r").Replace('\n', '\r'));
                if (_active != s) SelectSession(s);
                FocusSession(s);
                SessionToast(what + " gesendet");
                return;
            }
            if (s.Kind == "Web") { TypeIntoWeb(s, text, what); return; }
            if (!EnterSessionInput(s)) return;
            if (KeyTyper.TypeAsync(text, 450, _settings.TypeDelayMs))
            {
                SessionToast(what + " wird eingetippt …");
                Log.Write($"Eintippen in Sitzung '{s.Title}': {what} ({text.Length} Zeichen)");
            }
        }

        // ---------------------------------------------------------------- Seitenpanels
        void ShowFlyout(string side)
        {
            if (_active == null || SessArea.Visibility != Visibility.Visible) return;
            if (side == "L") { _flyR?.HideAnimated(true); if (_flyL == null) { _flyL = new ConnFlyout(this) { Owner = this }; _flyL.FlyoutHidden += OnFlyoutHidden; } }
            else { _flyL?.HideAnimated(true); if (_flyR == null) { _flyR = new PwFlyout(this) { Owner = this }; _flyR.FlyoutHidden += OnFlyoutHidden; } }
            var src = PresentationSource.FromVisual(SessHosts);
            if (src == null) return;
            var p = src.CompositionTarget.TransformFromDevice.Transform(SessHosts.PointToScreen(new Point(0, 0)));
            var area = new Rect(p.X, p.Y, SessHosts.ActualWidth, SessHosts.ActualHeight);
            if (side == "L") _flyL.ShowOver(area); else _flyR.ShowOver(area);
        }

        void HideFlyouts(bool instant)
        {
            _flyL?.HideAnimated(instant);
            _flyR?.HideAnimated(instant);
        }

        // Tastatur zurück an die Sitzung – aber nur, wenn das eigene Fenster aktiv ist
        void OnFlyoutHidden()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_active == null || !_active.IsConnected || !IsActive) return;
                if (_flyL?.IsOpenState == true || _flyR?.IsOpenState == true) return;
                FocusSession(_active);
            }));
        }

        public void FlyConnect(ConnEntry c, bool choose) => StartConnection(c, choose ? null : _logins.Default(c), choose);

        public void FlyConnAction(ConnEntry c, string what)
        {
            if (what == "Host") { if (ClipboardGuard.SetText(c.Host)) SessionToast("Host kopiert: " + c.Host); return; }
            var l = _logins.Default(c);
            if (what == "User") { if (!string.IsNullOrEmpty(l.User) && ClipboardGuard.SetText(l.User)) SessionToast("Benutzer kopiert: " + l.User); else SessionToast("Kein Benutzername hinterlegt"); }
            else if (string.IsNullOrEmpty(l.Password)) SessionToast("Kein Passwort hinterlegt");
            else if (what == "Type") TypeIntoSession(_active, l.Password, $"Passwort ({l.Label})");
            else if (_clip.CopySecret(l.Password, _settings.ClipboardClearSeconds)) SessionToast($"Passwort ({l.Label}) kopiert – wird in {_settings.ClipboardClearSeconds} s geleert");
        }

        public void FlyCredAction(CredEntry e, string what)
        {
            if (what == "User")
            {
                if (string.IsNullOrEmpty(e.Username)) { SessionToast("Kein Benutzername hinterlegt"); return; }
                if (ClipboardGuard.SetText(e.Username)) SessionToast("Benutzer kopiert: " + e.Username);
                return;
            }
            if (what == "Totp" || what == "TypeTotp")
            {
                if (e.Totp == null) { SessionToast("Kein TOTP hinterlegt"); return; }
                var code = Totp.Code(e.Totp);
                if (what == "TypeTotp") { TypeIntoSession(_active, code, "TOTP-Code"); return; }
                if (_clip.CopySecret(code, Math.Max(5, Totp.SecondsLeft(e.Totp)))) SessionToast($"TOTP-Code '{e.Name}' kopiert – gültig noch {Totp.SecondsLeft(e.Totp)} s");
                return;
            }
            string pw = "";
            try { pw = e.GetPassword(); } catch { }
            if (what == "Link")
            {
                var url = ToWebUrl(e.Url);
                if (url == null) { SessionToast("Kein gültiger Web-Link"); return; }
                if (pw != "" && _settings.CredLinkCopyPassword) _clip.CopySecret(pw, _settings.ClipboardClearSeconds);
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { SessionToast("Link konnte nicht geöffnet werden"); return; }
                SessionToast(pw != "" ? "Link geöffnet – Passwort in der Zwischenablage" : "Link geöffnet");
                return;
            }
            if (pw == "") { SessionToast("Kein Passwort gespeichert"); return; }
            if (what == "Type") { TypeIntoSession(_active, pw, $"Passwort '{e.Name}'"); return; }
            if (_clip.CopySecret(pw, _settings.ClipboardClearSeconds))
            {
                SessionToast($"Passwort '{e.Name}' kopiert – wird in {_settings.ClipboardClearSeconds} s geleert");
                Log.Write("Passwort aus der Sitzung kopiert: " + e.Name);
            }
        }
    }
}
