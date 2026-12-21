using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Sessions
{
    /// <summary>Rechtes Panel: Passwortsuche im Kundenordner, im Dokument oder in allen Kunden.</summary>
    public partial class PwFlyout : FlyoutWindow
    {
        readonly ISessionHost _host;
        readonly DispatcherTimer _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        string _scope = "";
        bool _scopeManual;

        protected override FrameworkElement Card => FlyCard;
        protected override TranslateTransform Shift => FlyShift;

        public PwFlyout(ISessionHost host)
        {
            InitializeComponent();
            _host = host;
            Side = "R";
            BtnClose.Click += (s, e) => HideAnimated();
            BtnScFolder.Click += (s, e) => { _scope = "Folder"; _scopeManual = true; Refresh(); };
            BtnScDoc.Click += (s, e) => { _scope = "Doc"; _scopeManual = true; Refresh(); };
            BtnScAll.Click += (s, e) => { _scope = "All"; _scopeManual = true; Refresh(); };
            _searchTimer.Tick += (s, e) => { _searchTimer.Stop(); Refresh(); };
            TxtSearch.TextChanged += (s, e) =>
            {
                TxtPh.Visibility = TxtSearch.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
                _searchTimer.Stop(); _searchTimer.Start();
            };
            TxtSearch.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && Lst.SelectedIndex < Lst.Items.Count - 1) { Lst.SelectedIndex++; Lst.ScrollIntoView(Lst.SelectedItem); e.Handled = true; }
                else if (e.Key == Key.Up && Lst.SelectedIndex > 0) { Lst.SelectedIndex--; Lst.ScrollIntoView(Lst.SelectedItem); e.Handled = true; }
                else if (e.Key == Key.Return && Lst.SelectedItem is ListBoxItem li && li.Tag is CredEntry ce)
                {
                    e.Handled = true;
                    var m = Keyboard.Modifiers;
                    Act(ce, (m & ModifierKeys.Control) != 0 ? "Type" : (m & ModifierKeys.Shift) != 0 ? "User" : "Pw");
                }
            };
            Lst.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (Ui.FindAncestor<Button>(e.OriginalSource) != null) return;
                if (Ui.FindAncestor<ListBoxItem>(e.OriginalSource)?.Tag is CredEntry ce) { e.Handled = true; Act(ce, "Pw"); }
            };
            Lst.PreviewMouseRightButtonUp += (s, e) =>
            {
                if (Ui.FindAncestor<ListBoxItem>(e.OriginalSource)?.Tag is CredEntry ce) { e.Handled = true; Act(ce, "User"); }
            };
        }

        protected override void FocusFirst() { TxtSearch.Focus(); TxtSearch.SelectAll(); }

        protected override void OnOpening()
        {
            if (!_scopeManual)
            {
                // Sammeldokument (viele Kunden als Ordner): nur den Kundenordner zeigen, sonst das ganze Dokument
                var doc = CurrentDoc();
                var tops = doc == null ? 0 : doc.Creds.Select(c => TopFolder(c.Path)).Where(x => x != "").Distinct(StringComparer.OrdinalIgnoreCase).Count();
                _scope = CustomerFolder() != "" && tops >= 6 ? "Folder" : "Doc";
            }
            Refresh();
        }

        void Act(CredEntry e, string what) { HideAnimated(); _host.FlyCredAction(e, what); }

        static string TopFolder(string path) => (path ?? "").Split('\\').FirstOrDefault(x => x != "") ?? "";

        string CustomerFolder()
        {
            var s = _host.ActiveSession;
            var top = s == null ? "" : TopFolder(s.Conn.Path);
            return top == "" ? "" : "\\" + top;
        }

        DocIndex CurrentDoc()
        {
            var s = _host.ActiveSession;
            return _host.OpenDocs.FirstOrDefault(d => s != null && d.Key == s.Conn.DocKey) ?? _host.OpenDocs.FirstOrDefault();
        }

        void Refresh()
        {
            var s = _host.ActiveSession;
            var folder = CustomerFolder();
            var doc = CurrentDoc();
            if (_scope == "Folder" && folder == "") _scope = "Doc";
            BtnScFolder.IsEnabled = folder != "";
            TxtScFolder.Text = folder != "" ? folder.TrimStart('\\') : "Kunde";
            BtnScFolder.ToolTip = folder != "" ? "Nur Credentials im Ordner " + folder : "Die Verbindung liegt in keinem Kundenordner";
            var on = (Style)FindResource("TabOn"); var off = (Style)FindResource("TabOff");
            BtnScFolder.Style = _scope == "Folder" ? on : off;
            BtnScDoc.Style = _scope == "Doc" ? on : off;
            BtnScAll.Style = _scope == "All" ? on : off;
            var docName = doc?.Name ?? "";
            TxtSub.Text = _scope == "Folder" ? $"{docName}  {folder}" : _scope == "Doc" ? docName : $"{_host.OpenDocs.Count} geöffnete Dokumente";

            IEnumerable<CredEntry> src = _scope == "All" ? _host.OpenDocs.SelectMany(d => d.Creds) : doc?.Creds ?? Enumerable.Empty<CredEntry>();
            if (_scope == "Folder")
                src = src.Where(c => string.Equals(c.Path, folder, StringComparison.OrdinalIgnoreCase) || (c.Path ?? "").StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));
            var terms = TxtSearch.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var assigned = s?.Conn.Cred;
            Lst.Items.Clear();
            int n = 0;
            if (assigned != null && terms.Length == 0) { Lst.Items.Add(Item(assigned, _scope == "All", true)); n++; }
            foreach (var e in src)
            {
                if (assigned != null && terms.Length == 0 && ReferenceEquals(e, assigned)) continue;
                if (terms.Length > 0 && !terms.All(t => (e.SearchAll ?? "").IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (n >= 200) break;
                Lst.Items.Add(Item(e, _scope == "All", false));
                n++;
            }
            if (Lst.Items.Count > 0) Lst.SelectedIndex = 0;
            TxtInfo.Text = n >= 200 ? "Erste 200 Treffer – Suche verfeinern"
                : n > 0 ? $"{n} Credentials · Klick/Enter = Passwort kopieren · Strg+Enter = eintippen · Rechtsklick/Umschalt+Enter = Benutzer"
                : "Keine Treffer";
        }

        Button Btn(string glyph, string tip, CredEntry e, string what)
        {
            var b = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(7, 5, 7, 5), ToolTip = tip, Content = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 13 } };
            b.Click += (s, a) => { a.Handled = true; Act(e, what); };
            if (what == "Totp") b.MouseRightButtonUp += (s, a) => { a.Handled = true; Act(e, "TypeTotp"); };
            return b;
        }

        ListBoxItem Item(CredEntry e, bool showDoc, bool assigned)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = new TextBlock { Text = assigned ? "" : "", FontFamily = Ui.IconFont, FontSize = 14, Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            ic.SetResourceReference(TextBlock.ForegroundProperty, "KeyIcon");
            var tx = new StackPanel();
            Grid.SetColumn(tx, 1);
            tx.Children.Add(new TextBlock { Text = e.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var where = showDoc && !string.IsNullOrEmpty(e.DocName) ? $"{e.DocName}  {e.Path}" : e.Path;
            var t2 = new TextBlock { Text = string.Join("   ·   ", new[] { e.Username, where }.Where(x => !string.IsNullOrEmpty(x))), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            t2.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            tx.Children.Add(t2);
            var bp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(bp, 2);
            bp.Children.Add(Btn("", "Benutzer kopieren (Rechtsklick / Umschalt+Enter)", e, "User"));
            bp.Children.Add(Btn("", "Passwort kopieren (Klick / Enter)", e, "Pw"));
            bp.Children.Add(Btn("", "Passwort in die Sitzung eintippen (Strg+Enter) – auch für Anmeldemasken", e, "Type"));
            if (e.HasTotp) bp.Children.Add(Btn("\uE916", "TOTP-Code kopieren (2FA) – Rechtsklick auf den Knopf: eintippen", e, "Totp"));
            if (!string.IsNullOrEmpty(e.Url)) bp.Children.Add(Btn("", "Link öffnen: " + e.Url, e, "Link"));
            g.Children.Add(ic); g.Children.Add(tx); g.Children.Add(bp);
            return new ListBoxItem
            {
                Content = g, Tag = e, Padding = new Thickness(6, 5, 6, 5), Cursor = Cursors.Hand,
                ToolTip = string.Join("\n", new[] { e.Name, string.IsNullOrEmpty(e.Username) ? null : "Benutzer: " + e.Username, $"{e.DocName} {e.Path}", e.Description }.Where(x => !string.IsNullOrWhiteSpace(x))),
            };
        }
    }
}
