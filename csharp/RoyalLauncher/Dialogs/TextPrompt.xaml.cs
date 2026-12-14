using System.Windows;

namespace RoyalLauncher.Dialogs
{
    /// <summary>Benutzer + Passwort abfragen – für eine Sitzung ohne gespeicherte Anmeldung oder zum Festlegen des Hauptadmins.</summary>
    public partial class TextPrompt : Window
    {
        public string User => TxtUser.Text.Trim();
        public string Password => Core.Dpapi.Plain(PwdPass.SecurePassword);
        public bool Removed { get; private set; }
        public bool PasswordEmpty => PwdPass.SecurePassword.Length == 0;

        public TextPrompt(string title, string sub, string user, string hint, string okText, bool showRemove = false, bool allowEmptyPassword = false)
        {
            InitializeComponent();
            TxtTitle.Text = title;
            TxtSub.Text = sub;
            TxtUser.Text = user ?? "";
            TxtHint.Text = hint;
            BtnOk.Content = okText;
            BtnRemove.Visibility = showRemove ? Visibility.Visible : Visibility.Collapsed;
            BtnRemove.Click += (s, e) => { Removed = true; DialogResult = true; };
            BtnOk.Click += (s, e) =>
            {
                if (User == "") { TxtHint.Text = "Bitte einen Benutzernamen angeben."; return; }
                if (!allowEmptyPassword && PasswordEmpty) { TxtHint.Text = "Bitte ein Passwort angeben."; return; }
                DialogResult = true;
            };
            ContentRendered += (s, e) => { if (TxtUser.Text != "") PwdPass.Focus(); else TxtUser.Focus(); };
        }
    }
}
