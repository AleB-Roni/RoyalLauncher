using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RoyalLauncher.Royal;
using RoyalLauncher.Sessions;

namespace RoyalLauncher.Dialogs
{
    /// <summary>Konto wählen: Hauptadmin, zugeordnetes Credential, ohne Anmeldung oder ein beliebiges Credential des Dokuments (mit Suche).</summary>
    public partial class LoginChooser : Window
    {
        readonly List<ListBoxItem> _fixed = new List<ListBoxItem>();
        readonly IEnumerable<CredEntry> _creds;
        public Login Result { get; private set; }

        public LoginChooser(ConnEntry c, IEnumerable<CredEntry> creds, (string User, string Password)? mainAdmin, string defaultKind, IEnumerable<Login> saved = null)
        {
            InitializeComponent();
            _creds = creds ?? Enumerable.Empty<CredEntry>();
            TxtTitle.Text = "Verbinden: " + c.Name;
            TxtSub.Text = $"{c.Proto}  ·  {c.Host}";
            if (mainAdmin != null)
                _fixed.Add(Item("", "Accent", "Hauptadmin", mainAdmin.Value.User, new Login { Kind = "Main", User = mainAdmin.Value.User, Password = mainAdmin.Value.Password, Label = "Hauptadmin" }));
            if (c.Cred != null)
                _fixed.Add(Item("", "KeyIcon", "Zugeordnet: " + c.Cred.Name, $"{c.Cred.Username}   ·   {c.CredVia}", null, c.Cred, "Assigned"));
            foreach (var sv in saved ?? Enumerable.Empty<Login>())
                _fixed.Add(Item("\uE8FA", "Accent", sv.Label, sv.User + "   ·   gespeichert für diese Verbindung", sv));
            _fixed.Add(Item("", "Muted", "Ohne gespeicherte Anmeldung", "Benutzer und Passwort werden beim Verbinden abgefragt", Login.None()));
            Fill();
            var want = _fixed.FirstOrDefault(i => (i.Tag is Login l && l.Kind == defaultKind) || (i.Tag is Tuple<CredEntry, string> t && t.Item2 == defaultKind));
            if (want != null) Lst.SelectedItem = want;

            TxtSearch.TextChanged += (s, e) => { TxtPh.Visibility = TxtSearch.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; Fill(); };
            TxtSearch.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && Lst.SelectedIndex < Lst.Items.Count - 1) { Lst.SelectedIndex++; Lst.ScrollIntoView(Lst.SelectedItem); e.Handled = true; }
                else if (e.Key == Key.Up && Lst.SelectedIndex > 0) { Lst.SelectedIndex--; Lst.ScrollIntoView(Lst.SelectedItem); e.Handled = true; }
                else if (e.Key == Key.Return) { Accept(); e.Handled = true; }
            };
            Lst.MouseDoubleClick += (s, e) => { if (Ui.FindAncestor<ListBoxItem>(e.OriginalSource) != null) Accept(); };
            BtnOk.Click += (s, e) => Accept();
            ContentRendered += (s, e) => TxtSearch.Focus();
        }

        ListBoxItem Item(string glyph, string glyphKey, string title, string sub, Login login, CredEntry entry = null, string entryKind = "Picked")
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            ic.SetResourceReference(TextBlock.ForegroundProperty, glyphKey);
            var tx = new StackPanel();
            tx.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            var t2 = new TextBlock { Text = sub, FontSize = 12 };
            t2.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            tx.Children.Add(t2);
            sp.Children.Add(ic); sp.Children.Add(tx);
            // Credentials werden erst beim Bestätigen entschlüsselt
            object tag = login ?? (object)new Tuple<CredEntry, string>(entry, entryKind);
            return new ListBoxItem { Content = sp, Padding = new Thickness(8, 6, 8, 6), Tag = tag };
        }

        void Fill()
        {
            Lst.Items.Clear();
            var q = TxtSearch.Text.Trim();
            var terms = q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (q == "") foreach (var f in _fixed) Lst.Items.Add(f);
            int n = 0;
            foreach (var e in _creds)
            {
                var hay = $"{e.Name} {e.Username} {e.Path}";
                if (terms.Length > 0 && !terms.All(t => hay.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (n >= 200) break;
                Lst.Items.Add(Item("", "KeyIcon", e.Name, $"{e.Username}   ·   {e.Path}", null, e));
                n++;
            }
            TxtInfo.Text = n >= 200 ? "Erste 200 Treffer – Suche verfeinern" : $"{n} Credentials";
            if (Lst.SelectedIndex < 0 && Lst.Items.Count > 0) Lst.SelectedIndex = 0;
        }

        void Accept()
        {
            if (!(Lst.SelectedItem is ListBoxItem li)) return;
            Result = li.Tag is Login l ? l : li.Tag is Tuple<CredEntry, string> t ? Login.FromEntry(t.Item1, t.Item2) : null;
            if (Result != null) DialogResult = true;
        }
    }
}
