using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Newtonsoft.Json.Linq;
using System.Windows;
using System.Windows.Controls;
using RoyalLauncher.Core;

namespace RoyalLauncher.Dialogs
{
    /// <summary>Einstellungen – dieselben Schlüssel wie die PowerShell-Version.</summary>
    public partial class SettingsDialog : Window
    {
        readonly AppSettings _s;
        bool _clearToken;
        public bool CheckUpdatesNow { get; private set; }

        static void Select(ComboBox cb, string tag)
        {
            cb.SelectedItem = cb.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? cb.Items[0];
        }

        static string GetTag(ComboBox cb) => (cb.SelectedItem as ComboBoxItem)?.Tag as string;

        public SettingsDialog(AppSettings s)
        {
            InitializeComponent();
            _s = s;
            Select(CmbDefaultLogin, s.GetString("DefaultLogin", "Main"));
            ChkAskLogin.IsChecked = s.AskLoginOnConnect;
            ChkEmbed.IsChecked = s.RdpEmbedded;
            ChkAutoLogin.IsChecked = s.RdpAutoLogin;
            ChkDropPaste.IsChecked = s.GetBool("DropAutoPaste", true);
            ChkSshEmbed.IsChecked = s.GetBool("SshEmbedded", true);
            ChkWebEmbed.IsChecked = s.GetBool("WebEmbedded", true);
            ChkWebFill.IsChecked = s.GetBool("WebAutoFill", true);
            ChkDrives.IsChecked = s.GetBool("RdpRedirectDrives", false);
            ChkWebPw.IsChecked = s.WebCopyPassword;
            ChkLinkPw.IsChecked = s.CredLinkCopyPassword;
            Select(CmbSsh, s.SshClient);
            TxtTypeDelay.Text = s.TypeDelayMs.ToString();
            TxtClipSec.Text = s.ClipboardClearSeconds.ToString();
            ChkAutoLoad.IsChecked = s.AutoLoadFavs;
            ChkDiskCache.IsChecked = s.GetBool("DiskCache", true);
            Select(CmbTheme, s.Theme);
            foreach (var z in new[] { 0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6, 1.8, 2.0 }) CmbZoom.Items.Add(new ComboBoxItem { Content = $"{z * 100:0} %", Tag = z.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            Select(CmbZoom, s.Zoom.ToString(System.Globalization.CultureInfo.InvariantCulture));
            for (int i = 3; i <= 8; i++) CmbTileCols.Items.Add(new ComboBoxItem { Content = i.ToString(), Tag = i.ToString() });
            Select(CmbTileCols, s.TileColumns.ToString());
            ChkAutoIcons.IsChecked = s.AutoIcons;
            BtnSave.Click += (a, e) => Save();
            ChkUpdateCheck.IsChecked = s.GetBool("UpdateCheck", true);
            TxtUpdateRepo.Text = string.IsNullOrWhiteSpace(s.GetString("UpdateRepo")) ? "AleB-Roni/RoyalLauncher" : s.GetString("UpdateRepo");
            if (!string.IsNullOrEmpty(s.GetString("UpdateToken"))) TxtTokenHint.Text = "Token ist gespeichert. " + TxtTokenHint.Text;
            BtnTokenClear.Click += (a, e) => { _clearToken = true; PwdUpdateToken.Clear(); TxtTokenHint.Text = "Token wird beim Speichern entfernt."; };
            BtnCheckNow.Click += (a, e) => { CheckUpdatesNow = true; Save(); };
            BuildHotkeys();
        }

        // ---- Tastenkürzel: Feld anklicken, Kombination drücken; Entf/Rücktaste = entfernen
        readonly Dictionary<string, TextBox> _keyBoxes = new Dictionary<string, TextBox>();

        void BuildHotkeys()
        {
            int row = 0;
            foreach (var h in Hotkeys.All)
            {
                GridKeys.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var lbl = new TextBlock { Text = h.Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
                Grid.SetRow(lbl, row);
                var tb = new TextBox { IsReadOnly = true, IsReadOnlyCaretVisible = false, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand };
                tb.Tag = Hotkeys.Get(_s, h.Action);
                tb.Text = Hotkeys.Display((string)tb.Tag);
                tb.PreviewKeyDown += (s, e) =>
                {
                    e.Handled = true;
                    var key = e.Key == Key.System ? e.SystemKey : e.Key;
                    if (key == Key.Tab) { e.Handled = false; return; }
                    if ((key == Key.Delete || key == Key.Back) && Keyboard.Modifiers == ModifierKeys.None) { tb.Tag = ""; tb.Text = Hotkeys.Display(""); CheckDuplicates(); return; }
                    var text = Hotkeys.FromKey(key, Keyboard.Modifiers);
                    if (text == null) return;
                    tb.Tag = text;
                    tb.Text = Hotkeys.Display(text);
                    CheckDuplicates();
                };
                Grid.SetRow(tb, row); Grid.SetColumn(tb, 1);
                var reset = new Button { Style = (Style)FindResource("Ghost"), Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 6), ToolTip = "Standard: " + Hotkeys.Display(h.Default) };
                reset.Content = new TextBlock { Text = "\uE777", FontFamily = Sessions.Ui.IconFont, FontSize = 12 };
                var def = h.Default;
                reset.Click += (s, e) => { tb.Tag = def; tb.Text = Hotkeys.Display(def); CheckDuplicates(); };
                Grid.SetRow(reset, row); Grid.SetColumn(reset, 2);
                GridKeys.Children.Add(lbl); GridKeys.Children.Add(tb); GridKeys.Children.Add(reset);
                _keyBoxes[h.Action] = tb;
                row++;
            }
            BtnKeysDefault.Click += (s, e) =>
            {
                foreach (var h in Hotkeys.All) { _keyBoxes[h.Action].Tag = h.Default; _keyBoxes[h.Action].Text = Hotkeys.Display(h.Default); }
                CheckDuplicates();
            };
        }

        bool CheckDuplicates()
        {
            var dup = _keyBoxes.Where(k => (string)k.Value.Tag != "").GroupBy(k => ((string)k.Value.Tag).ToLowerInvariant()).FirstOrDefault(g => g.Count() > 1);
            TxtKeyHint.Text = dup == null ? "" : $"{Hotkeys.Display((string)dup.First().Value.Tag)} ist doppelt belegt.";
            return dup == null;
        }

        void Save()
        {
            if (!CheckDuplicates()) return;   // nichts übernehmen, solange ein Kürzel doppelt belegt ist
            _s.Set("DefaultLogin", GetTag(CmbDefaultLogin) ?? "Main");
            _s.Set("AskLoginOnConnect", ChkAskLogin.IsChecked == true);
            _s.RdpEmbedded = ChkEmbed.IsChecked == true;
            _s.Set("RdpAutoLogin", ChkAutoLogin.IsChecked == true);
            _s.Set("DropAutoPaste", ChkDropPaste.IsChecked == true);
            _s.Set("SshEmbedded", ChkSshEmbed.IsChecked == true);
            _s.Set("WebEmbedded", ChkWebEmbed.IsChecked == true);
            _s.Set("WebAutoFill", ChkWebFill.IsChecked == true);
            _s.Set("RdpRedirectDrives", ChkDrives.IsChecked == true);
            _s.Set("WebCopyPassword", ChkWebPw.IsChecked == true);
            _s.Set("CredLinkCopyPassword", ChkLinkPw.IsChecked == true);
            _s.Set("SshClient", GetTag(CmbSsh) ?? "Auto");
            if (int.TryParse(TxtTypeDelay.Text.Trim(), out var d) && d >= 1 && d <= 500) _s.Set("TypeDelayMs", d);
            if (int.TryParse(TxtClipSec.Text.Trim(), out var c) && c >= 5 && c <= 600) _s.Set("ClipboardClearSeconds", c);
            _s.AutoLoadFavs = ChkAutoLoad.IsChecked == true;
            _s.Set("DiskCache", ChkDiskCache.IsChecked == true);
            _s.Theme = GetTag(CmbTheme) ?? "System";
            if (double.TryParse(GetTag(CmbZoom), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z)) _s.Zoom = z;
            if (int.TryParse(GetTag(CmbTileCols), out var t)) _s.TileColumns = t;
            _s.AutoIcons = ChkAutoIcons.IsChecked == true;
            _s.Set("UpdateCheck", ChkUpdateCheck.IsChecked == true);
            _s.Set("UpdateRepo", TxtUpdateRepo.Text.Trim());
            if (_clearToken) _s.Set("UpdateToken", "");
            if (PwdUpdateToken.SecurePassword.Length > 0) _s.Set("UpdateToken", Dpapi.Protect(Dpapi.Plain(PwdUpdateToken.SecurePassword)));
            var keys = new JObject();
            foreach (var k in _keyBoxes) keys[k.Key] = (string)k.Value.Tag;
            _s.Set("Hotkeys", keys);
            _s.Save();
            DialogResult = true;
        }
    }
}
