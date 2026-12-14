using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Sessions
{
    /// <summary>Linkes Panel: alle Verbindungen des Kunden (Royal-Ordnerstruktur; Ordner werden erst beim Aufklappen gefüllt).</summary>
    public partial class ConnFlyout : FlyoutWindow
    {
        sealed class Node
        {
            public readonly SortedSet<string> Folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly List<ConnEntry> Conns = new List<ConnEntry>();
        }
        sealed class FolderTag { public string Path; public bool Filled; }

        readonly ISessionHost _host;
        readonly DispatcherTimer _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        Dictionary<string, Node> _map = new Dictionary<string, Node>();
        Dictionary<string, int> _counts = new Dictionary<string, int>();
        DocIndex _doc;
        string _sig = "";
        bool _busy;

        protected override FrameworkElement Card => FlyCard;
        protected override TranslateTransform Shift => FlyShift;

        public ConnFlyout(ISessionHost host)
        {
            InitializeComponent();
            _host = host;
            Side = "L";
            BtnClose.Click += (s, e) => HideAnimated();
            Tree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler(OnExpanded));
            Tree.PreviewMouseLeftButtonUp += OnTreeClick;
            Tree.PreviewMouseRightButtonUp += OnTreeRightClick;
            Tree.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Return && Tree.SelectedItem is TreeViewItem ti && ti.Tag is ConnEntry c) { e.Handled = true; Connect(c, false); }
            };
            CmbDoc.SelectionChanged += (s, e) => { if (!_busy && CmbDoc.SelectedItem is DocIndex d) { _sig = ""; Rebuild(d, false); } };
            _searchTimer.Tick += (s, e) => { _searchTimer.Stop(); _sig = ""; Rebuild(_doc, false); };
            TxtSearch.TextChanged += (s, e) =>
            {
                TxtPh.Visibility = TxtSearch.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
                _searchTimer.Stop(); _searchTimer.Start();
            };
            TxtSearch.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && Tree.Items.Count > 0)
                {
                    if (Tree.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem first) { first.IsSelected = true; first.Focus(); }
                    e.Handled = true;
                }
                else if (e.Key == Key.Return)
                {
                    e.Handled = true;
                    var hit = Tree.Items.OfType<TreeViewItem>().Select(i => i.Tag).OfType<ConnEntry>().FirstOrDefault();
                    if (hit != null) Connect(hit, false);
                }
            };
        }

        protected override void FocusFirst() { TxtSearch.Focus(); TxtSearch.SelectAll(); }

        protected override void OnOpening()
        {
            var s = _host.ActiveSession;
            var docs = _host.OpenDocs.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var want = docs.FirstOrDefault(d => s != null && d.Key == s.Conn.DocKey) ?? docs.FirstOrDefault();
            _busy = true;
            try { CmbDoc.ItemsSource = docs; CmbDoc.SelectedItem = want; }
            finally { _busy = false; }
            TxtSub.Text = s != null ? "Sitzung: " + s.Title : "";
            if (want == null) { Tree.Items.Clear(); TxtInfo.Text = "Kein Royal-Dokument geöffnet."; return; }
            Rebuild(want, true);
        }

        void Connect(ConnEntry c, bool choose) { HideAnimated(); _host.FlyConnect(c, choose); }

        // ---- Baum
        void Rebuild(DocIndex doc, bool reveal)
        {
            if (doc == null) return;
            var q = TxtSearch.Text.Trim();
            var sig = doc.Key + "|" + q + "|" + doc.GetHashCode();
            _doc = doc;
            if (sig != _sig)
            {
                _sig = sig;
                Tree.Items.Clear();
                if (q != "")
                {
                    var terms = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    int n = 0;
                    foreach (var c in doc.Conns)
                    {
                        if (!terms.All(t => (c.SearchAll ?? "").IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                        if (n >= 300) break;
                        Tree.Items.Add(ConnItem(c, $"{c.Host}   {c.Path}".Trim()));
                        n++;
                    }
                    TxtInfo.Text = n >= 300 ? "Erste 300 Treffer – Suche verfeinern" : n > 0 ? $"{n} Treffer · Enter = ersten verbinden" : "Keine Treffer";
                }
                else
                {
                    BuildMap(doc.Conns);
                    AddChildren(Tree.Items, "\\");
                    TxtInfo.Text = $"{doc.Conns.Count} Verbindungen · Klick = verbinden · Rechtsklick = Konto wählen, kopieren";
                }
            }
            if (reveal && q == "") RevealCurrent();
        }

        void BuildMap(IEnumerable<ConnEntry> conns)
        {
            _map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            _counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Node Get(string p) { if (!_map.TryGetValue(p, out var n)) _map[p] = n = new Node(); return n; }
            foreach (var c in conns)
            {
                var p = string.IsNullOrEmpty(c.Path) ? "\\" : c.Path;
                Get(p).Conns.Add(c);
                var cur = p;
                while (true)
                {
                    _counts[cur] = (_counts.TryGetValue(cur, out var k) ? k : 0) + 1;
                    if (cur == "\\") break;
                    var i = cur.LastIndexOf('\\');
                    var parent = i <= 0 ? "\\" : cur.Substring(0, i);
                    Get(parent).Folders.Add(cur.Substring(i + 1));
                    cur = parent;
                }
            }
        }

        void AddChildren(ItemCollection items, string path)
        {
            if (!_map.TryGetValue(path, out var node)) return;
            foreach (var fn in node.Folders) items.Add(FolderItem(fn, path == "\\" ? "\\" + fn : path + "\\" + fn));
            foreach (var c in node.Conns.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)) items.Add(ConnItem(c, null));
        }

        static StackPanel Header(string glyph, Brush color, string title, string sub, bool bold)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 14, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = color });
            var tx = new StackPanel();
            tx.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal });
            if (!string.IsNullOrEmpty(sub))
            {
                var t2 = new TextBlock { Text = sub, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
                t2.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                tx.Children.Add(t2);
            }
            sp.Children.Add(tx);
            return sp;
        }

        TreeViewItem FolderItem(string name, string path)
        {
            _counts.TryGetValue(path, out var n);
            var ti = new TreeViewItem
            {
                Header = Header("", Core.ThemeManager.MakeBrush("#E8A93B"), name, n > 0 ? $"{n} Verbindung{(n != 1 ? "en" : "")}" : "", false),
                Tag = new FolderTag { Path = path },
            };
            ti.Items.Add("…");
            return ti;
        }

        TreeViewItem ConnItem(ConnEntry c, string sub)
        {
            var s = _host.ActiveSession;
            bool cur = s != null && s.Conn.DocKey == c.DocKey && s.Conn.Id == c.Id;
            var accent = (Brush)TryFindResource("Accent") ?? Brushes.SteelBlue;
            if (sub == null) sub = string.Join(" · ", new[] { c.Proto, c.Host }.Where(x => !string.IsNullOrEmpty(x)));
            return new TreeViewItem
            {
                Header = Header(c.ProtoGlyph, accent, c.Name, sub, cur),
                Tag = c,
                ToolTip = string.Join("\n", new[] { c.Name, c.Host, string.IsNullOrEmpty(c.Username) ? null : "Benutzer: " + c.Username, $"{c.DocName} {c.Path}" }.Where(x => !string.IsNullOrEmpty(x))),
            };
        }

        void OnExpanded(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is TreeViewItem ti && ti.Tag is FolderTag ft && !ft.Filled)
            {
                ft.Filled = true;
                ti.Items.Clear();
                AddChildren(ti.Items, ft.Path);
            }
        }

        void RevealCurrent()
        {
            var s = _host.ActiveSession;
            if (s == null || _doc == null || s.Conn.DocKey != _doc.Key) return;
            ItemCollection items = Tree.Items;
            TreeViewItem target = null;
            var path = "";
            foreach (var seg in (s.Conn.Path ?? "").Split('\\').Where(x => x != ""))
            {
                path += "\\" + seg;
                var hit = items.OfType<TreeViewItem>().FirstOrDefault(i => i.Tag is FolderTag ft && string.Equals(ft.Path, path, StringComparison.OrdinalIgnoreCase));
                if (hit == null) break;
                hit.IsExpanded = true;
                items = hit.Items;
                target = hit;
            }
            var conn = items.OfType<TreeViewItem>().FirstOrDefault(i => i.Tag is ConnEntry c && c.Id == s.Conn.Id);
            if (conn != null) target = conn;
            if (target != null)
            {
                target.IsSelected = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { try { target.BringIntoView(); } catch { } }));
            }
        }

        void OnTreeClick(object sender, MouseButtonEventArgs e)
        {
            if (Ui.FindAncestor<ToggleButton>(e.OriginalSource) != null) return;
            var ti = Ui.FindAncestor<TreeViewItem>(e.OriginalSource);
            if (ti == null) return;
            if (ti.Tag is FolderTag) { ti.IsExpanded = !ti.IsExpanded; e.Handled = true; }
            else if (ti.Tag is ConnEntry c) { e.Handled = true; Connect(c, false); }
        }

        void OnTreeRightClick(object sender, MouseButtonEventArgs e)
        {
            var ti = Ui.FindAncestor<TreeViewItem>(e.OriginalSource);
            if (ti?.Tag is ConnEntry c)
            {
                ti.IsSelected = true;
                e.Handled = true;
                var start = c.Proto == "RDP" || c.Proto == "SSH" || c.Proto == "Web";
                var cm = new ContextMenu { PlacementTarget = ti };
                cm.Items.Add(NewMenuItem("Verbinden", "", () => Connect(c, false), start));
                cm.Items.Add(NewMenuItem("Verbinden als … (Konto wählen)", "", () => Connect(c, true), start));
                cm.Items.Add(new Separator());
                cm.Items.Add(NewMenuItem("Host kopieren", "", () => { HideAnimated(); _host.FlyConnAction(c, "Host"); }, !string.IsNullOrEmpty(c.Host)));
                cm.Items.Add(NewMenuItem("Benutzer kopieren", "", () => { HideAnimated(); _host.FlyConnAction(c, "User"); }, true));
                cm.Items.Add(NewMenuItem("Passwort kopieren", "", () => { HideAnimated(); _host.FlyConnAction(c, "Pw"); }, true));
                cm.Items.Add(NewMenuItem("Passwort in die Sitzung eintippen", "", () => { HideAnimated(); _host.FlyConnAction(c, "Type"); }, true));
                cm.IsOpen = true;
            }
        }

        public static MenuItem NewMenuItem(string header, string glyph, Action click, bool enabled = true, string gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            if (glyph != null) mi.Icon = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 13 };
            mi.Click += (s, e) => click();
            return mi;
        }
    }
}
