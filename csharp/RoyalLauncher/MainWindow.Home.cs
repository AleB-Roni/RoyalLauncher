using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RoyalLauncher.Core;
using RoyalLauncher.Dialogs;
using RoyalLauncher.Royal;
using RoyalLauncher.Sessions;

namespace RoyalLauncher
{
    /// <summary>Eine Kachel: Ordner, Kunde (Dokument) oder Verbindung.</summary>
    public sealed class TileItem
    {
        public string Kind;          // Folder | Doc | Conn
        public string Path;
        public DocIndex Doc;
        public ConnEntry Conn;
        public string Title { get; set; }
        public string Sub { get; set; }
        public string Glyph { get; set; }
        public Brush IconBrush { get; set; }
        public Brush IconBg { get; set; }
        public Visibility StarVis { get; set; } = Visibility.Collapsed;
    }

    /// <summary>Startseite: Kundenliste (Favoriten) mit verschlüsseltem Zwischenspeicher, alle Kunden durchsuchen, Symbole, Favoriten-Verbindungen, Kacheln, Zoom.</summary>
    public partial class MainWindow
    {
        FavoriteStore _favs;
        readonly List<Favorite> _favQueue = new List<Favorite>();
        Favorite _pendingFav;
        DocIndex _tileDoc;
        string _tilePath = "\\";
        static readonly double[] ZoomLevels = { 0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6, 1.8, 2.0 };

        bool TilesMode => _connTab && _settings.ConnLayoutMode == "Tiles";

        void InitHome()
        {
            HdrConn.MouseLeftButtonUp += (s, e) => SetConnExpanded(PnlConn.Visibility != Visibility.Visible);
            BtnFavToggle.Click += (s, e) => ToggleCurrentFavorite();
            BtnLoadAll.Click += async (s, e) => await LoadAllFavorites();
            BtnRefreshDoc.Click += async (s, e) => await RefreshCurrentDoc();
            ChkAllDocs.Click += (s, e) => { _tileDoc = null; _tilePath = "\\"; ApplyFilter(); };
            ChkFavOnly.IsChecked = _settings.FavOnly;
            ChkFavOnly.Click += (s, e) => { _settings.FavOnly = ChkFavOnly.IsChecked == true; _settings.Save(); ApplyFilter(); };
            BtnViewList.Click += (s, e) => SetLayout("List");
            BtnViewTiles.Click += (s, e) => SetLayout("Tiles");
            BtnSettings.Click += (s, e) => OpenSettings();
            BtnWartung.Click += (s, e) => OpenWartung();
            BtnZoomIn.Click += (s, e) => StepZoom(1);
            BtnZoomOut.Click += (s, e) => StepZoom(-1);
            TxtZoom.MouseLeftButtonUp += (s, e) => SetZoom(1.0);
            PreviewMouseWheel += (s, e) =>
            {
                if (Keyboard.Modifiers == ModifierKeys.Control && RootGrid.Visibility == Visibility.Visible) { StepZoom(e.Delta > 0 ? 1 : -1); e.Handled = true; }
            };
            PreviewKeyDown += OnHomeKeyDown;

            // Stern in der Liste anklicken = Favorit umschalten
            GridConn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is TextBlock tb && (tb.Tag as string) == "star" && tb.DataContext is ConnEntry c) { ToggleConnFav(new[] { c }); e.Handled = true; }
            };
            GridConn.ContextMenuOpening += (s, e) => { GridConn.ContextMenu = BuildConnMenu(); };
            GridConn.ContextMenu = new ContextMenu();
            LstTiles.ContextMenu = new ContextMenu();
            LstTiles.ContextMenuOpening += (s, e) =>
            {
                if (SelectedConns().Count == 0) { e.Handled = true; return; }
                LstTiles.ContextMenu = BuildConnMenu();
            };
            LstTiles.SelectionChanged += (s, e) => UpdateDetail();
            LstTiles.PreviewMouseLeftButtonUp += (s, e) =>
            {
                var li = Ui.FindAncestor<ListBoxItem>(e.OriginalSource);
                if (li?.DataContext is TileItem t && t.Kind != "Conn") { EnterTile(t); e.Handled = true; }
            };
            LstTiles.MouseDoubleClick += (s, e) =>
            {
                if (Ui.FindAncestor<ListBoxItem>(e.OriginalSource)?.DataContext is TileItem t && t.Kind == "Conn") ConnectSelected(false);
            };
            LstTiles.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Back) { TileUp(); e.Handled = true; }
                else if (e.Key == Key.Return && Keyboard.Modifiers == ModifierKeys.None && LstTiles.SelectedItem is TileItem t)
                {
                    if (t.Kind == "Conn") ConnectSelected(false); else EnterTile(t);
                    e.Handled = true;
                }
            };

            Resources["TileCols"] = _settings.TileColumns;
            SetZoom(_settings.Zoom, false);
            UpdateLayoutMode();
            UpdateDocsSidebar();
        }

        // ---------------------------------------------------------------- Anmeldebereich ein-/ausklappen
        void SetConnExpanded(bool expanded)
        {
            PnlConn.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            TxtConnChevron.Text = expanded ? "" : "";
        }

        // ---------------------------------------------------------------- Symbole & Favoriten-Verbindungen
        void Decorate(DocIndex idx)
        {
            var favs = _settings.ConnFavs;
            foreach (var c in idx.Conns) Decorate(c, favs);
        }

        void Decorate(ConnEntry c, HashSet<string> favs)
        {
            var key = _settings.GetConnIcon(c.Id);
            if (string.IsNullOrEmpty(key) || key.StartsWith("file:")) key = _settings.AutoIcons ? Icons.AutoKey(c) : c.Proto == "SSH" ? "linux" : c.Proto == "Web" ? "web" : "server";
            var ic = Icons.Get(key);
            c.IconKey = ic.Key;
            c.IconLabel = ic.Label;
            c.IconGlyph = ic.GlyphText;
            c.IconBrush = ThemeManager.MakeBrush(ic.Color);
            c.IconBg = ThemeManager.MakeBrush("#22" + ic.Color.Substring(1));
            c.IsFav = favs.Contains(c.Id);
        }

        void RedecorateAll()
        {
            var favs = _settings.ConnFavs;
            foreach (var d in _docs.Values) foreach (var c in d.Conns) Decorate(c, favs);
        }

        List<ConnEntry> SelectedConns()
        {
            if (TilesMode) return LstTiles.SelectedItems.OfType<TileItem>().Where(t => t.Conn != null).Select(t => t.Conn).ToList();
            if (GroupsMode) return (TreeGroups.SelectedItem as TreeViewItem)?.Tag is ConnEntry gc ? new List<ConnEntry> { gc } : new List<ConnEntry>();
            return GridConn.SelectedItems.OfType<ConnEntry>().ToList();
        }

        void ToggleConnFav(IList<ConnEntry> conns)
        {
            if (conns.Count == 0) return;
            var set = _settings.ConnFavs;
            bool allFav = conns.All(c => set.Contains(c.Id));
            foreach (var c in conns) { if (allFav) set.Remove(c.Id); else set.Add(c.Id); }
            _settings.ConnFavs = set;
            _settings.Save();
            foreach (var c in conns) c.IsFav = !allFav;
            ApplyFilter();
            Toast(allFav ? "Favorit entfernt" : "★ Als Favorit markiert – steht jetzt oben");
        }

        void ChangeIcon(IList<ConnEntry> conns)
        {
            if (conns.Count == 0) return;
            var dlg = new IconPicker(conns[0].IconKey) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            foreach (var c in conns) _settings.SetConnIcon(c.Id, dlg.Result);
            _settings.Save();
            var favs = _settings.ConnFavs;
            foreach (var c in conns) Decorate(c, favs);
            ApplyFilter();
        }

        ContextMenu BuildConnMenu()
        {
            var sel = SelectedConns();
            var c = sel.FirstOrDefault();
            var cm = new ContextMenu();
            if (c == null) return cm;
            bool start = (c.Proto == "RDP" || c.Proto == "SSH" || c.Proto == "Web") && !string.IsNullOrEmpty(c.Host);
            cm.Items.Add(ConnFlyout.NewMenuItem(c.Proto == "Web" ? "Öffnen" : "Verbinden", "", () => ConnectSelected(false), start && sel.Count == 1, "Strg+Enter"));
            cm.Items.Add(ConnFlyout.NewMenuItem("Verbinden als … (Konto wählen)", "", () => ConnectSelected(true), start && sel.Count == 1, "Strg+Umschalt+Enter"));
            cm.Items.Add(new Separator());
            bool allFav = sel.All(x => x.IsFav);
            cm.Items.Add(ConnFlyout.NewMenuItem(allFav ? "Favorit entfernen" : "Als Favorit markieren", "", () => ToggleConnFav(sel), true, "Strg+D"));
            cm.Items.Add(ConnFlyout.NewMenuItem("Symbol ändern …", "", () => ChangeIcon(sel), true, "Strg+I"));
            cm.Items.Add(new Separator());
            cm.Items.Add(ConnFlyout.NewMenuItem("Host kopieren", "", CopyHost, sel.Count == 1, "Strg+H"));
            cm.Items.Add(ConnFlyout.NewMenuItem("Benutzer kopieren", "", CopyUser, sel.Count == 1, "Strg+B"));
            cm.Items.Add(ConnFlyout.NewMenuItem("Passwort kopieren", "", CopyPassword, sel.Count == 1, "Strg+P"));
            return cm;
        }

        // ---------------------------------------------------------------- Liste / Kacheln
        void SetLayout(string mode)
        {
            _settings.ConnLayoutMode = mode;
            _settings.Save();
            if (!_connTab) SetTab(true); else UpdateLayoutMode();
        }

        void UpdateLayoutMode()
        {
            bool tiles = TilesMode, groups = GroupsMode;
            BtnViewList.Style = (Style)FindResource(_settings.ConnLayoutMode == "Tiles" ? "TabOff" : "TabOn");
            BtnViewTiles.Style = (Style)FindResource(_settings.ConnLayoutMode == "Tiles" ? "TabOn" : "TabOff");
            BtnViewRoyal.Style = (Style)FindResource(CustomView ? "TabOff" : "TabOn");
            BtnViewGroups.Style = (Style)FindResource(CustomView ? "TabOn" : "TabOff");
            BrdViewGroups.Visibility = _connTab && !tiles ? Visibility.Visible : Visibility.Collapsed;
            GridConn.Visibility = _connTab && !tiles && !groups ? Visibility.Visible : Visibility.Collapsed;
            PnlTiles.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
            PnlGroups.Visibility = groups ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
        }

        static TileItem ConnTile(ConnEntry c, bool showDoc) => new TileItem
        {
            Kind = "Conn", Conn = c, Title = c.Name, Glyph = c.IconGlyph, IconBrush = c.IconBrush, IconBg = c.IconBg,
            Sub = showDoc ? $"{c.DocShort} · {c.Host}" : string.IsNullOrEmpty(c.Host) ? c.Typ : c.Host,
            StarVis = c.IsFav ? Visibility.Visible : Visibility.Collapsed,
        };

        TileItem FolderTile(string name, string path, DocIndex doc, int count) => new TileItem
        {
            Kind = "Folder", Path = path, Doc = doc, Title = name, Sub = $"{count} Verbindung{(count != 1 ? "en" : "")}", Glyph = "",
            IconBrush = ThemeManager.MakeBrush("#E8A93B"), IconBg = ThemeManager.MakeBrush("#22E8A93B"),
        };

        void UpdateTiles(List<ConnEntry> filtered, bool flat, bool all)
        {
            var items = new List<TileItem>();
            var cmp = StringComparer.CurrentCultureIgnoreCase;
            if (flat)
            {
                items.AddRange(filtered.Select(c => ConnTile(c, all)));
            }
            else if (all && _tileDoc == null)
            {
                foreach (var d in _docs.Values.OrderBy(x => x.Name, cmp))
                    items.Add(new TileItem
                    {
                        Kind = "Doc", Doc = d, Path = "\\", Title = d.Name, Sub = $"{d.Conns.Count} Verbindungen", Glyph = "",
                        IconBrush = (Brush)FindResource("Accent"), IconBg = (Brush)FindResource("AccentLight"),
                    });
            }
            else
            {
                var doc = all ? _tileDoc : _doc;
                if (doc != null)
                {
                    var prefix = _tilePath == "\\" ? "\\" : _tilePath + "\\";
                    var sub = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var c in doc.Conns)
                    {
                        var p = string.IsNullOrEmpty(c.Path) ? "\\" : c.Path;
                        if (p.Length <= prefix.Length - (prefix == "\\" ? 0 : 1) || !p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        var rest = p.Substring(prefix.Length);
                        if (rest == "") continue;
                        var name = rest.Split('\\')[0];
                        sub[name] = (sub.TryGetValue(name, out var n) ? n : 0) + 1;
                    }
                    var here = SortConns(doc.Conns.Where(c => string.Equals(string.IsNullOrEmpty(c.Path) ? "\\" : c.Path, _tilePath, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(c => c.Name, cmp).ToList());
                    // markierte Verbindungen zuerst, dann Ordner, dann der Rest
                    items.AddRange(here.Where(c => c.IsFav).Select(c => ConnTile(c, false)));
                    items.AddRange(sub.OrderBy(k => k.Key, cmp).Select(k => FolderTile(k.Key, prefix + k.Key, doc, k.Value)));
                    items.AddRange(here.Where(c => !c.IsFav).Select(c => ConnTile(c, false)));
                }
            }
            LstTiles.ItemsSource = items;
            UpdateCrumbs(flat, all);
        }

        void UpdateCrumbs(bool flat, bool all)
        {
            PnlCrumbs.Children.Clear();
            Button Crumb(string text, Action go)
            {
                var b = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(8, 4, 8, 4), Content = text };
                b.Click += (s, e) => go();
                return b;
            }
            TextBlock Sep() { var t = new TextBlock { Text = "", FontFamily = Ui.IconFont, FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) }; t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); return t; }
            if (flat) { PnlCrumbs.Children.Add(new TextBlock { Text = "Suchergebnis", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 4, 0, 4), FontWeight = FontWeights.SemiBold }); return; }
            var doc = all ? _tileDoc : _doc;
            PnlCrumbs.Children.Add(Crumb(all ? "Alle Kunden" : doc?.Name ?? "", () => { if (all) _tileDoc = null; _tilePath = "\\"; ApplyFilter(); }));
            if (all && _tileDoc != null) { PnlCrumbs.Children.Add(Sep()); PnlCrumbs.Children.Add(Crumb(_tileDoc.Name, () => { _tilePath = "\\"; ApplyFilter(); })); }
            var acc = "";
            foreach (var seg in _tilePath.Split('\\').Where(x => x != ""))
            {
                acc += "\\" + seg;
                var target = acc;
                PnlCrumbs.Children.Add(Sep());
                PnlCrumbs.Children.Add(Crumb(seg, () => { _tilePath = target; ApplyFilter(); }));
            }
        }

        void EnterTile(TileItem t)
        {
            if (t.Kind == "Doc") { _tileDoc = t.Doc; _tilePath = "\\"; }
            else if (t.Kind == "Folder") _tilePath = t.Path;
            ApplyFilter();
            LstTiles.Focus();
        }

        void TileUp()
        {
            if (_tilePath != "\\") { var i = _tilePath.LastIndexOf('\\'); _tilePath = i <= 0 ? "\\" : _tilePath.Substring(0, i); }
            else if (ChkAllDocs.IsChecked == true) _tileDoc = null;
            ApplyFilter();
        }

        // ---------------------------------------------------------------- Kundenliste (Favoriten)
        void SwitchToDoc(string key, bool clearSearch = true)
        {
            if (!_docs.TryGetValue(key, out var d)) return;
            _doc = d;
            _tileDoc = null; _tilePath = "\\";
            TxtDocTitle.Text = d.Name;
            Title = $"RoyalLauncher {Version} – {d.Name}";
            TxtEmpty.Visibility = Visibility.Collapsed;
            if (clearSearch && TxtSearch.Text != "") TxtSearch.Clear();
            ChkAllDocs.Visibility = _docs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_docs.Count <= 1) ChkAllDocs.IsChecked = false;
            ApplyFilter();
            UpdateDocsSidebar();
        }

        void WriteCacheFile(string key, byte[] protectedBytes)
        {
            try
            {
                Directory.CreateDirectory(FavoriteStore.CacheDir);
                File.WriteAllBytes(FavoriteStore.CacheFile(key), protectedBytes);
                Log.Write("Zwischenspeicher geschrieben: " + key);
            }
            catch (Exception ex) { Log.Write("Zwischenspeicher-Fehler: " + ex.Message); }
        }

        static SecureString Secure(string plain)
        {
            var s = new SecureString();
            foreach (var ch in plain ?? "") s.AppendChar(ch);
            s.MakeReadOnly();
            return s;
        }

        void UpdateDocsSidebar()
        {
            var favs = _favs.All();
            var others = _docs.Values.Where(d => favs.All(f => f.Key != d.Key)).ToList();
            bool show = favs.Count > 0 || _docs.Count > 0;
            CardDocs.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ColDocs.Width = show ? new GridLength(230) : new GridLength(0);
            ColDocsGap.Width = show ? new GridLength(12) : new GridLength(0);
            bool isFav = _doc != null && favs.Any(f => f.Key == _doc.Key);
            TxtFavGlyph.Text = isFav ? "" : "";
            BtnFavToggle.IsEnabled = _doc != null;
            BtnRefreshDoc.IsEnabled = _doc != null;
            BtnLoadAll.Visibility = favs.Any(f => !_docs.ContainsKey(f.Key)) ? Visibility.Visible : Visibility.Collapsed;
            PnlDocs.Children.Clear();
            int i = 0;
            foreach (var f in favs) PnlDocs.Children.Add(DocButton(f.Key, f.Name, f, ++i));
            if (others.Count > 0)
            {
                var h = new TextBlock { Text = "Weitere geöffnete Dokumente", FontSize = 11.5, Margin = new Thickness(4, 10, 0, 4) };
                h.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                PnlDocs.Children.Add(h);
                foreach (var d in others) PnlDocs.Children.Add(DocButton(d.Key, d.Name, null, 0));
            }
            int loaded = favs.Count(f => _docs.ContainsKey(f.Key));
            TxtDocsInfo.Text = favs.Count == 0 ? "Noch keine Kunden – Dokument öffnen und mit ☆ merken."
                : $"{loaded} von {favs.Count} geöffnet · Strg+1 … 9 wechselt · Rechtsklick: sortieren, entfernen";
        }

        Button DocButton(string key, string name, Favorite fav, int number)
        {
            bool loaded = _docs.TryGetValue(key, out var d);
            bool queued = _favQueue.Any(q => q.Key == key) || _pendingFav?.Key == key;
            bool active = _doc != null && _doc.Key == key;
            var b = new Button
            {
                Style = (Style)FindResource(active ? "TabOn" : "TabOff"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(10, 7, 10, 7), Tag = key,
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Fill = ThemeManager.MakeBrush(loaded ? "#22C55E" : queued ? "#F59E0B" : "#9CA3AF") });
            var tb = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(tb, 1);
            g.Children.Add(tb);
            var cnt = new TextBlock { FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Text = loaded ? d.Conns.Count.ToString() : "" };
            Grid.SetColumn(cnt, 2);
            g.Children.Add(cnt);
            b.Content = g;
            b.ToolTip = loaded ? $"{name} – {d.Conns.Count} Verbindungen, {d.Creds.Count} Credentials ({d.Source}, Stand {d.LoadedAt:HH:mm})" + (number > 0 && number < 10 ? $"\nStrg+{number}" : "")
                               : $"{name} – noch nicht geöffnet (Klick öffnet)";
            b.Click += async (s, e) =>
            {
                if (_docs.ContainsKey(key)) { ChkAllDocs.IsChecked = false; SwitchToDoc(key); }
                else if (fav != null) await OpenFavorite(fav);
            };
            b.ContextMenu = new ContextMenu();
            b.ContextMenuOpening += (s, e) =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(ConnFlyout.NewMenuItem(loaded ? "Wechseln" : "Öffnen", "", async () => { if (_docs.ContainsKey(key)) SwitchToDoc(key); else if (fav != null) await OpenFavorite(fav); }));
                cm.Items.Add(ConnFlyout.NewMenuItem("Neu laden", "", async () => { if (_docs.ContainsKey(key)) SwitchToDoc(key); await RefreshCurrentDoc(); }, loaded));
                if (fav != null)
                {
                    cm.Items.Add(new Separator());
                    cm.Items.Add(ConnFlyout.NewMenuItem("Nach oben", "", () => MoveFavorite(key, -1)));
                    cm.Items.Add(ConnFlyout.NewMenuItem("Nach unten", "", () => MoveFavorite(key, 1)));
                    cm.Items.Add(ConnFlyout.NewMenuItem("Aus Kunden entfernen", "", () => RemoveFavorite(key)));
                }
                else cm.Items.Add(ConnFlyout.NewMenuItem("Als Kunde merken", "", () => { if (_docs.ContainsKey(key)) { SwitchToDoc(key); ToggleCurrentFavorite(); } }));
                b.ContextMenu = cm;
            };
            return b;
        }

        void MoveFavorite(string key, int dir)
        {
            var list = _favs.All();
            int i = list.FindIndex(f => f.Key == key), j = i + dir;
            if (i < 0 || j < 0 || j >= list.Count) return;
            var t = list[i]; list[i] = list[j]; list[j] = t;
            _favs.Save(list);
            UpdateDocsSidebar();
        }

        void RemoveFavorite(string key)
        {
            _favs.Save(_favs.All().Where(f => f.Key != key));
            FavoriteStore.RemoveCache(key);
            UpdateDocsSidebar();
        }

        void ToggleCurrentFavorite()
        {
            if (_doc == null) return;
            var list = _favs.All();
            if (list.Any(f => f.Key == _doc.Key))
            {
                _favs.Save(list.Where(f => f.Key != _doc.Key));
                FavoriteStore.RemoveCache(_doc.Key);
                Toast($"'{_doc.Name}' aus den Kunden entfernt");
            }
            else
            {
                bool isFile = _doc.Key.StartsWith("file:");
                list.Add(new Favorite
                {
                    Key = _doc.Key, Name = _doc.Name, Source = isFile ? "file" : "srv",
                    Id = isFile ? "" : _doc.Key.Substring(4), Path = isFile ? _doc.Key.Substring(5) : "", DocPw = _doc.DocPwEnc,
                });
                _favs.Save(list);
                if (!isFile && _doc.ProtectedBytes != null && _favs.DiskCacheEnabled) WriteCacheFile(_doc.Key, _doc.ProtectedBytes);
                Toast($"'{_doc.Name}' als Kunde gespeichert");
            }
            UpdateDocsSidebar();
        }

        /// <summary>Favorit öffnen: bereits offen → wechseln, sonst Datei, verschlüsselter Zwischenspeicher oder Royal Server.</summary>
        async Task OpenFavorite(Favorite fav)
        {
            if (_docs.ContainsKey(fav.Key)) { SwitchToDoc(fav.Key); return; }
            var docPw = Secure(Dpapi.Unprotect(fav.DocPw));
            if (fav.Source == "file")
            {
                if (!File.Exists(fav.Path)) { ShowError("Datei nicht gefunden: " + fav.Path); return; }
                await OpenFileDoc(fav.Path, docPw);
                return;
            }
            var cached = _favs.ReadCache(fav.Key);
            if (cached != null && await OpenCached(fav, cached.Value.Bytes, cached.Value.When, docPw)) return;
            await LoadFavoriteFromServer(fav, docPw);
        }

        async Task<bool> OpenCached(Favorite fav, byte[] bytes, DateTime when, SecureString docPw)
        {
            if (!await EnsureRoyal()) return false;
            SetBusy(true, $"Öffne '{fav.Name}' aus dem Zwischenspeicher …");
            try
            {
                var prot = System.Security.Cryptography.ProtectedData.Protect(bytes, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
                var opened = await _royal.OpenBytesAsync(bytes, docPw);
                Array.Clear(bytes, 0, bytes.Length);
                await ShowDocument(opened.Store, opened.Doc, fav.Key, fav.Name, prot, fav.DocPw, $"Zwischenspeicher {when:dd.MM. HH:mm}");
                return true;
            }
            catch (Exception ex) { Log.Write($"Zwischenspeicher für '{fav.Name}' nicht nutzbar: {Log.Inner(ex)}"); return false; }
            finally { SetBusy(false); }
        }

        async Task LoadFavoriteFromServer(Favorite fav, SecureString docPw)
        {
            if (PwdServer.SecurePassword.Length == 0)
            {
                _pendingFav = fav;
                SetConnExpanded(true);
                PwdServer.Focus();
                Toast($"Für '{fav.Name}' bitte am Royal Server anmelden (Passwort eingeben)");
                UpdateDocsSidebar();
                return;
            }
            await OpenServerDoc(new ServerDoc { Id = fav.Id, Name = fav.Name }, docPw);
            UpdateDocsSidebar();
        }

        /// <summary>Nach erfolgreicher Anmeldung: wartenden Favoriten bzw. Warteschlange laden.</summary>
        async Task AfterServerLogin()
        {
            if (_pendingFav != null)
            {
                var f = _pendingFav; _pendingFav = null;
                await OpenServerDoc(new ServerDoc { Id = f.Id, Name = f.Name }, Secure(Dpapi.Unprotect(f.DocPw)));
            }
            while (_favQueue.Count > 0)
            {
                var f = _favQueue[0];
                _favQueue.RemoveAt(0);
                if (_docs.ContainsKey(f.Key)) continue;
                SetStatus($"Lade Kunde '{f.Name}' vom Royal Server …");
                if (!await OpenServerDoc(new ServerDoc { Id = f.Id, Name = f.Name }, Secure(Dpapi.Unprotect(f.DocPw)))) break;
            }
            UpdateDocsSidebar();
        }

        async Task LoadAllFavorites()
        {
            var favs = _favs.All();
            if (favs.Count == 0) return;
            var first = _doc?.Key;
            _favQueue.Clear();
            int i = 0;
            foreach (var f in favs)
            {
                i++;
                if (_docs.ContainsKey(f.Key)) continue;
                SetStatus($"Lade Kunden {i} / {favs.Count}: {f.Name} …");
                var docPw = Secure(Dpapi.Unprotect(f.DocPw));
                try
                {
                    if (f.Source == "file") { if (File.Exists(f.Path)) await OpenFileDoc(f.Path, docPw); continue; }
                    var cached = _favs.ReadCache(f.Key);
                    if (cached == null || !await OpenCached(f, cached.Value.Bytes, cached.Value.When, docPw)) _favQueue.Add(f);
                }
                catch (Exception ex) { Log.Write($"Kunde '{f.Name}' konnte nicht geladen werden: {ex.Message}"); }
            }
            if (first == null) first = favs.FirstOrDefault(f => _docs.ContainsKey(f.Key))?.Key;
            if (first != null && _docs.ContainsKey(first)) SwitchToDoc(first, false);
            UpdateDocsSidebar();
            if (_favQueue.Count > 0)
            {
                if (PwdServer.SecurePassword.Length > 0) await AfterServerLogin();
                else
                {
                    SetConnExpanded(true);
                    PwdServer.Focus();
                    Toast($"{_favQueue.Count} Kunde(n) brauchen den Royal Server – bitte anmelden");
                }
            }
            int loaded = favs.Count(f => _docs.ContainsKey(f.Key));
            SetStatus($"{loaded} von {favs.Count} Kunden geöffnet" + (_favQueue.Count > 0 ? $" – {_favQueue.Count} warten auf Royal-Server-Anmeldung." : "."));
        }

        async Task RefreshCurrentDoc()
        {
            if (_doc == null) return;
            var docPw = Secure(Dpapi.Unprotect(_doc.DocPwEnc));
            if (_doc.Key.StartsWith("file:")) { await OpenFileDoc(_doc.Key.Substring(5), docPw); return; }
            var fav = _favs.Get(_doc.Key) ?? new Favorite { Key = _doc.Key, Name = _doc.Name, Id = _doc.Key.Substring(4), Source = "srv", DocPw = _doc.DocPwEnc };
            await LoadFavoriteFromServer(fav, docPw);
        }

        /// <summary>Beim Start: Kunden vorhanden → fragen, ob alle geöffnet werden sollen (Einstellung wie in der PowerShell-Version).</summary>
        async Task AskLoadFavoritesOnStart()
        {
            var n = _favs.All().Count;
            if (n == 0 || !_settings.AutoLoadFavs) return;
            var r = MessageBox.Show(this, $"Sollen wieder alle {n} Kunden-Dokumente geöffnet werden?\n\nNein: Die Kunden stehen in der Liste und werden erst geöffnet, wenn du sie anklickst.",
                "RoyalLauncher – Kunden öffnen", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (r == MessageBoxResult.Yes) await LoadAllFavorites();
            else SetStatus($"{n} Kunden bereit – Kunde anklicken, um ihn zu öffnen.");
        }

        // ---------------------------------------------------------------- Zoom, Einstellungen, Tastenkürzel
        void SetZoom(double v, bool save = true)
        {
            v = ZoomLevels.OrderBy(z => Math.Abs(z - v)).First();
            ZoomTransform.ScaleX = ZoomTransform.ScaleY = v;
            TxtZoom.Text = $"{v * 100:0} %";
            if (save) { _settings.Zoom = v; _settings.Save(); }
        }

        void StepZoom(int dir)
        {
            var cur = ZoomLevels.OrderBy(z => Math.Abs(z - ZoomTransform.ScaleX)).First();
            var i = Math.Max(0, Math.Min(ZoomLevels.Length - 1, Array.IndexOf(ZoomLevels, cur) + dir));
            SetZoom(ZoomLevels[i]);
        }

        void OpenSettings()
        {
            var dlg = new SettingsDialog(_settings) { Owner = this };
            if (dlg.ShowDialog() != true) return;
            if (dlg.CheckUpdatesNow) _ = CheckForUpdates(false);
            ThemeManager.Apply(_settings.Theme);
            UpdateThemeGlyph();
            UpdateTitleBar();
            SetZoom(_settings.Zoom, false);
            Resources["TileCols"] = _settings.TileColumns;
            ApplyHotkeys();
            if (!_favs.DiskCacheEnabled) FavoriteStore.ClearCache();
            RedecorateAll();
            ApplyFilter();
            Toast("Einstellungen gespeichert");
        }

        async void OnHomeKeyDown(object sender, KeyEventArgs e)
        {
            if (_active != null && SessArea.Visibility == Visibility.Visible) return;
            var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (!ctrl) return;
            if (e.Handled) return;
            // Ziffernblock-Varianten für die Größe
            if (key == Key.Add) { StepZoom(1); e.Handled = true; }
            else if (key == Key.Subtract) { StepZoom(-1); e.Handled = true; }
            else if (key == Key.NumPad0) { SetZoom(1.0); e.Handled = true; }
            else if (key >= Key.D1 && key <= Key.D9)
            {
                var favs = _favs.All();
                int i = key - Key.D1;
                e.Handled = true;
                if (i < favs.Count) { ChkAllDocs.IsChecked = false; await OpenFavorite(favs[i]); }
            }
        }
    }
}
