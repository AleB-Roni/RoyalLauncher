using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RoyalLauncher.Core;

namespace RoyalLauncher.Dialogs
{
    /// <summary>Einstellungen – dieselben Schlüssel wie die PowerShell-Version.</summary>
    public partial class SettingsDialog : Window
    {
        readonly AppSettings _s;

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
        }

        void Save()
        {
            _s.Set("DefaultLogin", GetTag(CmbDefaultLogin) ?? "Main");
            _s.Set("AskLoginOnConnect", ChkAskLogin.IsChecked == true);
            _s.RdpEmbedded = ChkEmbed.IsChecked == true;
            _s.Set("RdpAutoLogin", ChkAutoLogin.IsChecked == true);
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
            _s.Save();
            DialogResult = true;
        }
    }
}
