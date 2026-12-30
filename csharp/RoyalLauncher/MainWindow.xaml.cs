using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RoyalLauncher.Core;
using RoyalLauncher.Dialogs;
using RoyalLauncher.Royal;

namespace RoyalLauncher
{
    public partial class MainWindow : Window
    {
        readonly AppSettings _settings = AppSettings.Load();
        readonly RoyalBridge _royal = new RoyalBridge();
        readonly ClipboardGuard _clip = new ClipboardGuard();
        readonly DispatcherTimer _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        readonly DispatcherTimer _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        Task _royalInit;
        CancellationTokenSource _cts;
        DocIndex _doc;
        readonly Dictionary<string, DocIndex> _docs = new Dictionary<string, DocIndex>();
        readonly LoginService _logins;
        readonly Launch.ExternalLauncher _ext;
        bool _connTab = true;

        public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        public MainWindow()
        {
            InitializeComponent();
            _logins = new LoginService(_settings);
            _favs = new FavoriteStore(_settings);
            _ext = new Launch.ExternalLauncher(_settings, _clip, t => Toast(t));
            Title = $"RoyalLauncher {Version}";
            ThemeManager.Apply(_settings.Theme);
            UpdateThemeGlyph();

            TxtServer.Text = _settings.RoyalServer;
            TxtPort.Text = _settings.Port.ToString();
            ChkSsl.IsChecked = _settings.UseSsl;
            TxtUser.Text = string.IsNullOrEmpty(_settings.UserName) ? $"{Environment.UserDomainName}\\{Environment.UserName}" : _settings.UserName;
            if (_settings.LastTab == "Cred") SetTab(false);

            _searchTimer.Tick += (s, e) => { _searchTimer.Stop(); ApplyFilter(); };
            _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); Fade(BrdToast, 0, 250); };
            _clip.Status += t => SetStatus(t);
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += OnLoaded;
            Closing += OnClosing;
            SourceInitialized += (s, e) => UpdateTitleBar();
            InitSessions();
            InitConnectPanel();
            InitHome();
            InitGroups();
            GridConn.Sorting += OnGridConnSorting;
            InitUpdates();
            ApplyHotkeys();
        }

        // ---------------------------------------------------------------- Tastenkürzel (frei belegbar, Einstellungen)
        readonly List<(KeyGesture Gesture, string Action)> _hotkeys = new List<(KeyGesture, string)>();

        void ApplyHotkeys()
        {
            _hotkeys.Clear();
            foreach (var h in Hotkeys.All)
            {
                var g = Hotkeys.Parse(Hotkeys.Get(_settings, h.Action));
                if (g != null) _hotkeys.Add((g, h.Action));
            }
        }

        void RunAction(string action)
        {
            switch (action)
            {
                case "Connect": ConnectSelected(false); break;
                case "ConnectAs": ConnectSelected(true); break;
                case "CopyUser": CopyUser(); break;
                case "CopyPassword": CopyPassword(); break;
                case "CopyHost": CopyHost(); break;
                case "CopyTotp": CopyTotp(); break;
                case "OpenLink": OpenLink(); break;
                case "FocusSearch": TxtSearch.Focus(); TxtSearch.SelectAll(); break;
                case "SwitchTab": SetTab(!_connTab); break;
                case "ToggleFav": if (_connTab) ToggleConnFav(SelectedConns()); break;
                case "ChangeIcon": if (_connTab) ChangeIcon(SelectedConns()); break;
                case "ToggleLayout": SetLayout(_settings.ConnLayoutMode == "Tiles" ? "List" : "Tiles"); break;
                case "ToggleGroups": SetConnView(CustomView ? "Royal" : "Custom"); break;
                case "ZoomIn": StepZoom(1); break;
                case "ZoomOut": StepZoom(-1); break;
                case "ZoomReset": SetZoom(1.0); break;
                case "ToggleTheme": ToggleTheme(); break;
                case "OpenSettings": OpenSettings(); break;
                case "OpenWartung": OpenWartung(); break;
            }
        }

        void UpdateTitleBar() => NativeMethods.SetDarkTitleBar(new System.Windows.Interop.WindowInteropHelper(this).Handle, ThemeManager.Effective == "Dark");

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            SetStatus("Lade Royal-Module …");
            if (!string.IsNullOrEmpty(_settings.RoyalServer)) PwdServer.Focus();
            _royalInit = _royal.InitAsync();
            try
            {
                await _royalInit;
                SetStatus(_royal.MfaParam != null
                    ? $"Bereit. MFA wird unterstützt (Parameter -{_royal.MfaParam})."
                    : "Bereit. Passwort eingeben und Enter drücken (oder 'Anmelden & Liste laden').");
                if (_updater.CheckOnStart) _ = CheckForUpdates(true);
                await AskLoadFavoritesOnStart();
                Log.Write($"RoyalLauncher {Version} (.NET) gestartet – Arbeitsordner verschlüsselt (EFS): {(SecureFiles.GetWorkDir() != null && SecureFiles.Encrypted ? "ja" : "nein")}");
            }
            catch (Exception ex)
            {
                var msg = Log.Inner(ex);
                Log.Write("Royal-Module nicht geladen: " + msg);
                ShowError("Die Royal-PowerShell-Module konnten nicht geladen werden:\n\n" + msg +
                          "\n\nDer Ordner 'Modules' aus dem ZIP muss neben RoyalLauncher.exe liegen.");
            }
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_sessions.Count > 0 && !_updating)
            {
                var txt = _sessions.Count == 1 ? "Es läuft noch 1 Sitzung" : $"Es laufen noch {_sessions.Count} Sitzungen";
                if (MessageBox.Show(this, txt + ". Beim Beenden wird getrennt – auf dem Server bleibt die Anmeldung bestehen.\n\nRoyalLauncher beenden?",
                        "RoyalLauncher", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                HideFlyouts(true);
                CloseAllSessions();
            }
            _cts?.Cancel();
            _ext.Cleanup(true);
            _clip.ClearIfOurs();
            SaveServerFields();
            try { _wartung?.Close(); } catch { }
            foreach (var d in _docs.Values) _royal.CloseDocument(d.Doc);
            _royal.Dispose();
        }

        // ---------------------------------------------------------------- Status, Rückmeldung, Fehler
        void SetStatus(string text) => TxtStatus.Text = text;

        void Toast(string text)
        {
            // Während einer Sitzung liegt die Startseite verdeckt – Rückmeldung dann in der Sitzungsleiste
            if (_active != null) { SessionToast(text); return; }
            TxtToast.Text = text;
            Fade(BrdToast, 1, 180);
            _toastTimer.Stop(); _toastTimer.Start();
        }

        static void Fade(UIElement el, double to, int ms)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            el.BeginAnimation(OpacityProperty, a);
        }

        void ShowError(string message)
        {
            SetStatus("Fehler: " + message.Split('\n')[0]);
            Log.Write("FEHLER: " + message);
            MessageBox.Show(this, message, "RoyalLauncher – Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        void SetBusy(bool busy, string label = null)
        {
            BtnList.IsEnabled = BtnOpen.IsEnabled = BtnLocal.IsEnabled = !busy;
            BtnCancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            PrgBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            Cursor = busy ? Cursors.AppStarting : null;
            if (label != null) SetStatus(label);
        }

        void SetConnection(string state, string text)
        {
            string color = state == "ok" ? "#22C55E" : state == "busy" ? "#F59E0B" : state == "error" ? "#EF4444" : "#9CA3AF";
            string bg = state == "ok" ? "#3322C55E" : state == "busy" ? "#33F59E0B" : state == "error" ? "#33EF4444" : "#22808080";
            DotConn.Fill = ThemeManager.MakeBrush(color);
            PillConn.Background = ThemeManager.MakeBrush(bg);
            TxtConn.Text = text;
        }

        // ---------------------------------------------------------------- Royal Server
        void SaveServerFields()
        {
            _settings.RoyalServer = TxtServer.Text.Trim();
            if (int.TryParse(TxtPort.Text.Trim(), out var port)) _settings.Port = port;
            _settings.UseSsl = ChkSsl.IsChecked == true;
            _settings.UserName = TxtUser.Text.Trim();
            _settings.Save();
        }

        ServerLogin ReadLogin()
        {
            var server = TxtServer.Text.Trim();
            if (server == "") throw new Exception("Bitte den Royal Server angeben.");
            if (!int.TryParse(TxtPort.Text.Trim(), out var port)) throw new Exception("Ungültiger Port.");
            var user = TxtUser.Text.Trim();
            if (user == "") throw new Exception("Bitte Benutzername für den Royal Server angeben (DOMÄNE\\benutzer).");
            if (PwdServer.SecurePassword.Length == 0) throw new Exception("Bitte Passwort für den Royal Server eingeben.");
            var mfa = TxtMfa.Text.Replace(" ", "").Trim();
            if (mfa != "" && !System.Text.RegularExpressions.Regex.IsMatch(mfa, @"^\d{6,8}$")) throw new Exception("Der MFA-Code muss aus 6 Ziffern bestehen.");
            TxtMfa.Clear();   // TOTP-Codes sind einmalig gültig
            SaveServerFields();
            return new ServerLogin
            {
                Server = server, Port = port, UseSsl = ChkSsl.IsChecked == true, DestinationHost = _settings.DestinationHost,
                User = user, Password = PwdServer.SecurePassword.Copy(), Mfa = mfa == "" ? null : mfa, TimeoutSeconds = _settings.ServerTimeoutSeconds,
            };
        }

        async Task<bool> EnsureRoyal()
        {
            if (_royalInit == null) return false;
            try { await _royalInit; return true; }
            catch (Exception ex) { ShowError("Royal-Module nicht verfügbar:\n\n" + Log.Inner(ex)); return false; }
        }

        void PwdServer_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return && BtnList.IsEnabled) BtnList_Click(BtnList, new RoutedEventArgs());
        }

        async void BtnList_Click(object sender, RoutedEventArgs e)
        {
            ServerLogin login;
            try { login = ReadLogin(); } catch (Exception ex) { ShowError(ex.Message); return; }
            if (!await EnsureRoyal()) return;
            _cts = new CancellationTokenSource();
            SetBusy(true, "Lade Dokumentliste vom Royal Server …");
            SetConnection("busy", $"Verbinde mit {login.Server} …");
            var sw = Stopwatch.StartNew();
            bool ok = false;
            try
            {
                var docs = await _royal.GetDocumentListAsync(login, _cts.Token);
                CmbDoc.ItemsSource = docs;
                CmbDoc.SelectedItem = docs.FirstOrDefault(d => d.Id == _settings.DocumentId) ?? docs.FirstOrDefault();
                SetConnection("ok", $"Verbunden · {login.Server}");
                TxtConnSummary.Text = $"{login.User} @ {login.Server}";
                SetStatus($"{docs.Count} Dokumente verfügbar – Dokument wählen und 'Öffnen' klicken ({sw.Elapsed.TotalSeconds:0.0} s).");
                Log.Write($"GetDocumentList: {docs.Count} Dokumente, {sw.ElapsedMilliseconds} ms");
                CmbDoc.Focus();
                ok = true;
            }
            catch (OperationCanceledException) { SetConnection("idle", "Nicht verbunden"); SetStatus("Abgebrochen."); }
            catch (Exception ex) { SetConnection("error", "Fehler bei der Verbindung"); ShowError(Log.Inner(ex)); }
            finally { SetBusy(false); }
            if (ok) await AfterServerLogin();
        }

        void BtnCancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

        async void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            if (!(CmbDoc.SelectedItem is ServerDoc d)) { ShowError("Bitte zuerst 'Anmelden & Liste laden' und ein Dokument wählen."); return; }
            await OpenServerDoc(d, PwdDoc.SecurePassword.Copy());
        }

        /// <summary>Dokument vom Royal Server laden, öffnen und indizieren (auch für Favoriten und "Aktualisieren").</summary>
        async Task<bool> OpenServerDoc(ServerDoc d, System.Security.SecureString docPw)
        {
            ServerLogin login;
            try { login = ReadLogin(); } catch (Exception ex) { ShowError(ex.Message); return false; }
            if (!await EnsureRoyal()) return false;
            _cts = new CancellationTokenSource();
            SetBusy(true, $"Lade '{d.Name}' vom Royal Server …");
            try
            {
                var bytes = await _royal.LoadDocumentAsync(login, d, _cts.Token);
                Log.Write($"Dokumentinhalt: {bytes.Length} Bytes empfangen");
                _settings.DocumentId = d.Id; _settings.Save();
                var key = "srv:" + d.Id;
                var prot = System.Security.Cryptography.ProtectedData.Protect(bytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                // Favoriten mit neuem Stand im verschlüsselten Zwischenspeicher ablegen
                if (_favs.Get(key) != null && _favs.DiskCacheEnabled) WriteCacheFile(key, prot);
                SetStatus($"Öffne '{d.Name}' ({bytes.Length / 1024} KB) …");
                var opened = await _royal.OpenBytesAsync(bytes, docPw);
                Array.Clear(bytes, 0, bytes.Length);
                await ShowDocument(opened.Store, opened.Doc, key, d.Name, prot, Dpapi.Protect(Dpapi.Plain(docPw)), "Server");
                return true;
            }
            catch (OperationCanceledException) { SetStatus("Abgebrochen."); }
            catch (Exception ex) { ShowError(Log.Inner(ex)); }
            finally { SetBusy(false); }
            return false;
        }

        async void BtnLocal_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Royal TS-Dokumente (*.rtsz)|*.rtsz|Alle Dateien (*.*)|*.*", Title = "Royal-Dokument öffnen" };
            if (dlg.ShowDialog(this) != true) return;
            await OpenFileDoc(dlg.FileName, PwdDoc.SecurePassword.Copy());
        }

        async Task<bool> OpenFileDoc(string path, System.Security.SecureString docPw)
        {
            if (!await EnsureRoyal()) return false;
            SetBusy(true, $"Öffne '{path}' …");
            try
            {
                var opened = await _royal.OpenFileAsync(path, docPw);
                await ShowDocument(opened.Store, opened.Doc, "file:" + path, System.IO.Path.GetFileName(path) + " (lokal)", null, Dpapi.Protect(Dpapi.Plain(docPw)), "Datei");
                return true;
            }
            catch (Exception ex) { ShowError(Log.Inner(ex)); return false; }
            finally { SetBusy(false); }
        }

        async Task ShowDocument(object store, object doc, string key, string name, byte[] protectedBytes, string docPwEnc, string source)
        {
            SetStatus($"Indiziere '{name}' …");
            var idx = await _royal.Batch(() => new Indexer(_royal).Build(doc, key, name));
            idx.Store = store;
            idx.ProtectedBytes = protectedBytes;
            idx.DocPwEnc = docPwEnc ?? "";
            idx.Source = source;
            Decorate(idx);
            // Geöffnete Dokumente bleiben offen (Sitzungen und Seitenpanels greifen darauf zu); gleiches Dokument wird ersetzt
            if (_docs.TryGetValue(key, out var old) && old.Doc != doc) _ = Task.Run(() => _royal.CloseDocument(old.Doc));
            _docs[key] = idx;
            SwitchToDoc(key, false);
            SetStatus($"'{name}': {idx.Conns.Count} Verbindungen, {idx.Creds.Count} Credentials ({idx.ObjectCount} Objekte, Index {idx.IndexMs} ms, Quelle: {source}).");
            SetConnExpanded(false);
            NotifyWartungDocs();
            TxtSearch.Focus();
        }

        // ---------------------------------------------------------------- Suche & Listen
        void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtPlaceholder.Visibility = TxtSearch.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            _searchTimer.Stop(); _searchTimer.Start();
        }

        static bool Match(string hay, string[] terms)
        {
            hay = hay ?? "";
            foreach (var t in terms) if (hay.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        void ApplyFilter()
        {
            bool all = ChkAllDocs.IsChecked == true && _docs.Count > 1;
            ColConnDoc.Visibility = ColCredDoc.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
            var docs = all ? _docs.Values.ToList() : _doc != null ? new List<DocIndex> { _doc } : new List<DocIndex>();
            if (docs.Count == 0) return;
            var terms = TxtSearch.Text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            if (_connTab)
            {
                bool favOnly = ChkFavOnly.IsChecked == true;
                var list = docs.SelectMany(d => d.Conns).Where(c => (!favOnly || c.IsFav) && Match(c.SearchAll, terms))
                    .OrderByDescending(c => c.IsFav).ThenBy(c => all ? c.DocShort : "", cmp).ThenBy(c => c.Path, cmp).ThenBy(c => c.Name, cmp).ToList();
                list = SortConns(list);
                GridConn.ItemsSource = list;
                TxtCount.Text = $"{list.Count} von {docs.Sum(d => d.Conns.Count)}";
                if (list.Count > 0 && GridConn.SelectedIndex < 0) GridConn.SelectedIndex = 0;
                if (TilesMode) UpdateTiles(list, terms.Length > 0 || favOnly, all);
                if (GroupsMode) BuildGroupTree(list, terms.Length > 0 || favOnly);
            }
            else
            {
                var list = docs.SelectMany(d => d.Creds).Where(c => Match(c.SearchAll, terms))
                    .OrderBy(c => all ? c.DocShort : "", cmp).ThenBy(c => c.Path, cmp).ThenBy(c => c.Name, cmp).ToList();
                GridCred.ItemsSource = list;
                TxtCount.Text = $"{list.Count} von {docs.Sum(d => d.Creds.Count)}";
                if (list.Count > 0 && GridCred.SelectedIndex < 0) GridCred.SelectedIndex = 0;
            }
            UpdateDetail();
        }

        // ---------------------------------------------------------------- Sortierung der Verbindungen (Spaltenkopf anklicken: auf-, absteigend, aus)
        string SortMember => _settings.GetString("ConnSortColumn", "");
        bool SortDesc => _settings.GetString("ConnSortDir", "Asc") == "Desc";

        static object SortValue(ConnEntry c, string member)
        {
            switch (member)
            {
                case "IsFav": return c.IsFav ? 0 : 1;
                case "IconLabel": return c.IconLabel ?? "";
                case "Typ": return c.Typ ?? "";
                case "Host": return c.Host ?? "";
                case "Username": return c.Username ?? "";
                case "Path": return c.Path ?? "";
                case "DocShort": return c.DocShort ?? "";
                default: return c.Name ?? "";
            }
        }

        List<ConnEntry> SortConns(List<ConnEntry> list)
        {
            var m = SortMember;
            foreach (var col in GridConn.Columns)
                col.SortDirection = m != "" && col.SortMemberPath == m ? (SortDesc ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending) : (System.ComponentModel.ListSortDirection?)null;
            if (m == "") return list;
            var cmp = Comparer<object>.Create((a, b) => a is string sa && b is string sb ? StringComparer.CurrentCultureIgnoreCase.Compare(sa, sb) : Comparer<object>.Default.Compare(a, b));
            var sorted = SortDesc ? list.OrderByDescending(c => SortValue(c, m), cmp) : list.OrderBy(c => SortValue(c, m), cmp);
            return sorted.ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        void OnGridConnSorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            var m = e.Column.SortMemberPath;
            if (string.IsNullOrEmpty(m)) return;
            if (SortMember != m) { _settings.Set("ConnSortColumn", m); _settings.Set("ConnSortDir", "Asc"); }
            else if (!SortDesc) _settings.Set("ConnSortDir", "Desc");
            else { _settings.Set("ConnSortColumn", ""); _settings.Set("ConnSortDir", "Asc"); }   // dritter Klick: Standard (★ oben, dann Pfad)
            _settings.Save();
            ApplyFilter();
        }

        void SetTab(bool conn)
        {
            _connTab = conn;
            TabConn.Style = (Style)FindResource(conn ? "TabOn" : "TabOff");
            TabCred.Style = (Style)FindResource(conn ? "TabOff" : "TabOn");
            GridCred.Visibility = conn ? Visibility.Collapsed : Visibility.Visible;
            UpdateLayoutMode();
            _settings.LastTab = conn ? "Conn" : "Cred";
            ApplyFilter();
            UpdateDetail();
        }

        void TabConn_Click(object sender, RoutedEventArgs e) => SetTab(true);
        void TabCred_Click(object sender, RoutedEventArgs e) => SetTab(false);
        void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateDetail();

        void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (_connTab && SelConn != null) ConnectSelected(false); else CopyPassword();
        }

        ConnEntry SelConn => !_connTab ? null : TilesMode ? (LstTiles.SelectedItem as TileItem)?.Conn
            : GroupsMode ? (TreeGroups.SelectedItem as TreeViewItem)?.Tag as ConnEntry : GridConn.SelectedItem as ConnEntry;
        CredEntry SelCred => _connTab ? SelConn?.Cred : GridCred.SelectedItem as CredEntry;

        // ---------------------------------------------------------------- TOTP
        readonly DispatcherTimer _totpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        TotpSpec _totpShown;

        void ShowTotp(CredEntry cred)
        {
            _totpShown = cred?.Totp;
            PnlTotp.Visibility = _totpShown != null ? Visibility.Visible : Visibility.Collapsed;
            if (_totpShown == null) { _totpTimer.Stop(); return; }
            if (!_totpTimerHooked) { _totpTimer.Tick += (s, e) => UpdateTotpText(); _totpTimerHooked = true; }
            UpdateTotpText();
            _totpTimer.Start();
        }
        bool _totpTimerHooked;

        void UpdateTotpText()
        {
            if (_totpShown == null || PnlTotp.Visibility != Visibility.Visible || !IsVisible) { _totpTimer.Stop(); return; }
            var code = Totp.Code(_totpShown);
            TxtTotp.Text = code.Length == 6 ? code.Substring(0, 3) + " " + code.Substring(3) : code;
            var left = Totp.SecondsLeft(_totpShown);
            TxtTotpLeft.Text = $"noch {left} s";
            TxtTotpLeft.SetResourceReference(TextBlock.ForegroundProperty, left <= 5 ? "DangerFg" : "Muted");
        }

        void CopyTotp()
        {
            var cred = SelCred;
            if (cred?.Totp == null) { SetStatus("Für die Auswahl ist kein TOTP hinterlegt."); return; }
            var code = Totp.Code(cred.Totp);
            if (_clip.CopySecret(code, Math.Max(5, Totp.SecondsLeft(cred.Totp)))) Toast($"TOTP-Code kopiert – gültig noch {Totp.SecondsLeft(cred.Totp)} s");
        }

        void UpdateDetail()
        {
            object sel = _connTab ? (object)SelConn : GridCred.SelectedItem;
            ShowTotp(SelCred);
            if (sel == null) { PnlDetail.Visibility = Visibility.Collapsed; TxtDetailEmpty.Visibility = Visibility.Visible; return; }
            PnlDetail.Visibility = Visibility.Visible; TxtDetailEmpty.Visibility = Visibility.Collapsed;
            if (sel is ConnEntry c)
            {
                PnlConnect.Visibility = Visibility.Visible;
                PnlRdpOpts.Visibility = c.Proto == "RDP" ? Visibility.Visible : Visibility.Collapsed;
                BtnConnect.IsEnabled = BtnConnectAs.IsEnabled = (c.Proto == "RDP" || c.Proto == "SSH" || c.Proto == "Web") && !string.IsNullOrEmpty(c.Host);
                TxtConnectLabel.Text = c.Proto == "Web" ? "Öffnen" : "Verbinden";
                UpdateLoginCombo(c);
                TxtDetailIcon.Text = c.ProtoGlyph;
                TxtDetailName.Text = c.Name;
                TxtDetailPath.Text = $"{c.Typ} · {c.Path}";
                PnlHost.Visibility = Visibility.Visible;
                TxtDetailHost.Text = c.Port > 0 ? $"{c.Host}  (Port {c.Port})" : c.Host;
                TxtDetailUser.Text = c.Username;
                TxtDetailVia.Text = c.Cred != null ? $"Anmeldung: {c.CredName} ({c.CredVia})" : "Keine Anmeldedaten zugeordnet.";
                TxtDetailDesc.Text = c.Description;
                var link = c.Proto == "Web" ? c.Host : c.Cred?.Url;
                PnlLink.Visibility = string.IsNullOrEmpty(link) ? Visibility.Collapsed : Visibility.Visible;
                TxtDetailLink.Text = link;
            }
            else if (sel is CredEntry r)
            {
                PnlConnect.Visibility = Visibility.Collapsed;
                TxtDetailIcon.Text = "";
                TxtDetailName.Text = r.Name;
                TxtDetailPath.Text = r.Path;
                PnlHost.Visibility = Visibility.Collapsed;
                TxtDetailUser.Text = r.Username;
                TxtDetailVia.Text = r.UsageCount > 0 ? $"Verwendet in {r.UsageCount} Objekt(en): " + string.Join(", ", r.Usages.Take(6).Select(u => u.Name)) + (r.UsageCount > 6 ? " …" : "") : "Nicht verwendet.";
                TxtDetailDesc.Text = r.Description;
                PnlLink.Visibility = string.IsNullOrEmpty(r.Url) ? Visibility.Collapsed : Visibility.Visible;
                TxtDetailLink.Text = r.Url;
            }
        }

        // ---------------------------------------------------------------- Kopieren & Links
        void CopyUser()
        {
            var user = _connTab ? SelConn?.Username : SelCred?.Username;
            if (string.IsNullOrEmpty(user)) { SetStatus("Kein Benutzername hinterlegt."); return; }
            if (ClipboardGuard.SetText(user)) Toast($"Benutzername kopiert: {user}");
        }

        void CopyPassword()
        {
            var cred = SelCred;
            if (cred == null) { SetStatus(_connTab ? "Für diese Verbindung sind keine Anmeldedaten hinterlegt." : "Kein Credential ausgewählt."); return; }
            string pw;
            try { pw = cred.GetPassword(); } catch (Exception ex) { ShowError("Passwort nicht lesbar:\n\n" + Log.Inner(ex)); return; }
            if (string.IsNullOrEmpty(pw)) { SetStatus("Kein Passwort gespeichert (oder nicht lesbar – Dokument-Passwort korrekt?)."); return; }
            var sec = _settings.ClipboardClearSeconds;
            if (_clip.CopySecret(pw, sec)) Toast($"Passwort kopiert – wird in {sec} s gelöscht");
        }

        void CopyHost()
        {
            var c = SelConn;
            if (c == null || string.IsNullOrEmpty(c.Host)) { SetStatus("Keine Verbindung mit Host ausgewählt."); return; }
            if (ClipboardGuard.SetText(c.Host)) Toast($"Host kopiert: {c.Host}");
        }

        /// <summary>Nur echte Web-Adressen öffnen – keine Dateipfade oder Programme aus den Dokumentdaten.</summary>
        public static string ToWebUrl(string value)
        {
            var url = (value ?? "").Trim();
            if (url == "") return null;
            if (!System.Text.RegularExpressions.Regex.IsMatch(url, "^[a-z][a-z0-9+\\-.]*://", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) url = "https://" + url;
            return Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? u.AbsoluteUri : null;
        }

        void OpenLink()
        {
            var url = ToWebUrl(TxtDetailLink.Text);
            if (PnlLink.Visibility != Visibility.Visible || url == null) { SetStatus("Kein gültiger Web-Link (nur http/https)."); return; }
            string pw = null;
            try { pw = SelCred?.GetPassword(); } catch { }
            if (!string.IsNullOrEmpty(pw)) _clip.CopySecret(pw, _settings.ClipboardClearSeconds);
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { ShowError($"Link konnte nicht geöffnet werden:\n\n{url}\n\n{ex.Message}"); return; }
            Toast(string.IsNullOrEmpty(pw) ? $"Geöffnet: {url}" : "Link geöffnet – Passwort in der Zwischenablage");
        }

        void BtnCopyUser_Click(object sender, RoutedEventArgs e) => CopyUser();
        void BtnCopyPw_Click(object sender, RoutedEventArgs e) => CopyPassword();
        void BtnCopyHost_Click(object sender, RoutedEventArgs e) => CopyHost();
        void BtnOpenLink_Click(object sender, RoutedEventArgs e) => OpenLink();
        void BtnCopyTotp_Click(object sender, RoutedEventArgs e) => CopyTotp();

        // ---------------------------------------------------------------- Theme & Tastatur
        void UpdateThemeGlyph() => TxtThemeGlyph.Text = ThemeManager.Effective == "Dark" ? "" : "";

        void BtnTheme_Click(object sender, RoutedEventArgs e) => ToggleTheme();

        void ToggleTheme()
        {
            var next = ThemeManager.Effective == "Dark" ? "Light" : "Dark";
            ThemeManager.Apply(next);
            _settings.Theme = next; _settings.Save();
            UpdateThemeGlyph();
            UpdateTitleBar();
        }

        // ---------------------------------------------------------------- Verbinden
        void InitConnectPanel()
        {
            ChkRdpEmbed.IsChecked = _settings.RdpEmbedded;
            ChkRdpFull.IsChecked = _settings.RdpFullscreen;
            void UpdateOpts() => ChkRdpFull.IsEnabled = ChkRdpEmbed.IsChecked != true;
            UpdateOpts();
            ChkRdpEmbed.Click += (s, e) => { _settings.RdpEmbedded = ChkRdpEmbed.IsChecked == true; _settings.Save(); UpdateOpts(); };
            ChkRdpFull.Click += (s, e) => { _settings.RdpFullscreen = ChkRdpFull.IsChecked == true; _settings.Save(); };
            BtnConnect.Click += (s, e) => ConnectSelected(false);
            BtnConnectAs.Click += (s, e) => ConnectSelected(true);
            BtnLogins.Click += (s, e) => ShowLoginsMenu();
            CmbLoginAs.SelectionChanged += (s, e) =>
            {
                // gewähltes Konto pro Verbindung merken
                if (_loginComboBusy || SelConn == null || !(CmbLoginAs.SelectedItem is ComboBoxItem it)) return;
                _logins.SetPreferred(SelConn, (string)it.Tag);
            };
        }

        bool _loginComboBusy;

        void UpdateLoginCombo(ConnEntry c)
        {
            _loginComboBusy = true;
            try
            {
                var ma = _logins.GetMainAdmin(c.DocKey);
                var items = new List<ComboBoxItem>();
                if (ma != null) items.Add(new ComboBoxItem { Content = $"Hauptadmin ({ma.Value.User})", Tag = "Main" });
                if (c.Cred != null) items.Add(new ComboBoxItem { Content = $"Zugeordnet: {c.CredName} ({c.Username})", Tag = "Assigned" });
                foreach (var sv in _logins.Saved(c))
                    items.Add(new ComboBoxItem { Content = sv.Label == sv.User ? sv.User : $"{sv.Label} ({sv.User})", Tag = "saved:" + sv.Id });
                items.Add(new ComboBoxItem { Content = "Ohne gespeicherte Anmeldung", Tag = "None" });
                CmbLoginAs.ItemsSource = items;
                var pref = _logins.Preferred(c);
                var def = items.FirstOrDefault(i => (string)i.Tag == pref) ?? items.FirstOrDefault(i => (string)i.Tag == _logins.Default(c).Kind);
                CmbLoginAs.SelectedItem = def ?? items[0];
            }
            finally { _loginComboBusy = false; }
        }

        List<Login> SavedLogins(ConnEntry c) => _logins.Saved(c).Select(sv => _logins.FromTag(c, "saved:" + sv.Id)).Where(l => l != null).ToList();

        Login SelectedLogin(ConnEntry c) => _logins.FromTag(c, (CmbLoginAs.SelectedItem as ComboBoxItem)?.Tag as string) ?? Login.None();

        void ShowLoginsMenu()
        {
            var c = SelConn;
            if (c == null) return;
            var tag = (CmbLoginAs.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            var cm = new ContextMenu { PlacementTarget = BtnLogins, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            cm.Items.Add(Sessions.ConnFlyout.NewMenuItem("Konto hinzufügen …", "\uE8FA", () => AddLogin(c)));
            cm.Items.Add(Sessions.ConnFlyout.NewMenuItem("Credential aus dem Dokument übernehmen …", "\uE8D7", () => AddLoginFromCredential(c)));
            cm.Items.Add(Sessions.ConnFlyout.NewMenuItem("Ausgewähltes Konto entfernen", "\uE74D", () =>
            {
                _logins.RemoveSaved(c, tag.Substring(6));
                UpdateLoginCombo(c);
                Toast("Konto entfernt");
            }, tag.StartsWith("saved:")));
            cm.Items.Add(new Separator());
            cm.Items.Add(Sessions.ConnFlyout.NewMenuItem("Hauptadmin für das Dokument festlegen …", "\uE7EF", EditMainAdmin));
            cm.IsOpen = true;
        }

        void AddLogin(ConnEntry c)
        {
            var dlg = new TextPrompt("Konto hinzufügen: " + c.Name, "Erscheint unter „Anmelden als“ – nur für diese Verbindung", "",
                "Wird DPAPI-verschlüsselt gespeichert (nur dein Windows-Benutzer auf diesem PC).", "Speichern") { Owner = this, Title = "RoyalLauncher – Konto hinzufügen" };
            if (dlg.ShowDialog() != true) return;
            _logins.AddSaved(c, dlg.User, dlg.User, dlg.Password);
            UpdateLoginCombo(c);
            Toast("Konto gespeichert: " + dlg.User);
        }

        void AddLoginFromCredential(ConnEntry c)
        {
            var creds = _docs.TryGetValue(c.DocKey ?? "", out var d) ? d.Creds : _doc?.Creds;
            var dlg = new LoginChooser(c, creds, null, "") { Owner = this, Title = "RoyalLauncher – Credential übernehmen" };
            dlg.BtnOk.Content = "Übernehmen";
            if (dlg.ShowDialog() != true || dlg.Result == null || dlg.Result.Kind == "None") return;
            var l = dlg.Result;
            if (string.IsNullOrEmpty(l.User)) { Toast("Das Credential hat keinen Benutzernamen"); return; }
            _logins.AddSaved(c, l.Label == l.User ? l.User : $"{l.Label}", l.User, l.Password);
            UpdateLoginCombo(c);
            Toast("Konto übernommen: " + l.User);
        }

        void ConnectSelected(bool choose)
        {
            var c = SelConn;
            if (c == null) { SetStatus("Keine Verbindung ausgewählt."); return; }
            StartConnection(c, choose ? null : SelectedLogin(c), choose);
        }

        bool StartConnection(ConnEntry c, Login login, bool choose, Window owner = null)
        {
            if (c.Proto != "RDP" && c.Proto != "SSH" && c.Proto != "Web") { SetStatus($"Verbindungstyp '{c.Typ}' kann nicht direkt gestartet werden."); return false; }
            if (string.IsNullOrEmpty(c.Host)) { SetStatus($"Für '{c.Name}' ist kein Host hinterlegt."); return false; }
            if (choose || login == null || _settings.AskLoginOnConnect)
            {
                var creds = _docs.TryGetValue(c.DocKey ?? "", out var d) ? d.Creds : _doc?.Creds;
                var dlg = new LoginChooser(c, creds, _logins.GetMainAdmin(c.DocKey), _settings.GetString("DefaultLogin", "Main") == "Assigned" ? "Assigned" : "Main", SavedLogins(c)) { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) { SetStatus("Verbinden abgebrochen."); return false; }
                login = dlg.Result;
            }
            try
            {
                switch (c.Proto)
                {
                    case "RDP":
                        if (_settings.RdpEmbedded)
                        {
                            try { OpenRdpSession(c, login); return true; }
                            catch (Exception ex)
                            {
                                Log.Write("RDP im Launcher nicht möglich – mstsc wird verwendet: " + Log.Inner(ex));
                                Toast("RDP im Launcher nicht möglich – öffne Remotedesktop-Fenster");
                            }
                        }
                        _ext.StartRdp(c, login, ChkRdpAdmin.IsChecked == true);
                        break;
                    case "SSH":
                        if (_settings.GetBool("SshEmbedded", true))
                        {
                            try { OpenSshSession(c, login); return true; }
                            catch (Exception ex)
                            {
                                Log.Write("SSH im Launcher nicht möglich – externer Client wird verwendet: " + Log.Inner(ex));
                                Toast("SSH im Launcher nicht möglich – öffne externes Terminal");
                            }
                        }
                        _ext.StartSsh(c, login);
                        break;
                    case "Web":
                        if (_settings.GetBool("WebEmbedded", true))
                        {
                            try { OpenWebSession(c, login); return true; }
                            catch (Exception ex)
                            {
                                Log.Write("Web im Launcher nicht möglich – Browser wird verwendet: " + Log.Inner(ex));
                                Toast("Webseite im Launcher nicht möglich – öffne Browser");
                            }
                        }
                        _ext.StartWeb(c, login);
                        break;
                }
            }
            catch (Exception ex) { ShowError($"Verbindung '{c.Name}' konnte nicht gestartet werden:\n\n{Log.Inner(ex)}"); return false; }
            return true;
        }

        void EditMainAdmin()
        {
            var c = SelConn;
            var key = c?.DocKey ?? _doc?.Key;
            if (key == null) { Toast("Zuerst ein Dokument öffnen"); return; }
            var docName = _docs.TryGetValue(key, out var d) ? d.Name : key;
            var ma = _logins.GetMainAdmin(key);
            var dlg = new TextPrompt("Hauptadmin festlegen", "Gilt für Dokument: " + docName, ma?.User,
                (ma != null ? "Passwort leer lassen, um das gespeicherte beizubehalten. " : "") +
                "Wird verschlüsselt gespeichert (Windows DPAPI) – nur dein Windows-Benutzer auf diesem PC kann es entschlüsseln.",
                "Speichern", ma != null, ma != null) { Owner = this, Title = "RoyalLauncher – Hauptadmin" };
            dlg.TxtIcon.Text = "";
            if (dlg.ShowDialog() != true) return;
            if (dlg.Removed) { _logins.RemoveMainAdmin(key); Toast("Hauptadmin entfernt"); }
            else { _logins.SetMainAdmin(key, docName, dlg.User, dlg.Password, dlg.PasswordEmpty); Toast("Hauptadmin gespeichert: " + dlg.User); }
            if (c != null) UpdateLoginCombo(c);
        }

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_active != null && SessArea.Visibility == Visibility.Visible) return;   // Tastenkürzel gehören dann der Sitzung
            foreach (var h in _hotkeys)
                if (h.Gesture.Matches(null, e)) { e.Handled = true; RunAction(h.Action); return; }
            if (e.Key == Key.Escape && TxtSearch.IsKeyboardFocused) { TxtSearch.Clear(); e.Handled = true; }
            else if (e.Key == Key.Down && TxtSearch.IsKeyboardFocused)
            {
                var g = _connTab ? GridConn : GridCred;
                if (g.Items.Count > 0) { g.SelectedIndex = Math.Max(0, g.SelectedIndex); g.Focus(); e.Handled = true; }
            }
        }
    }
}
