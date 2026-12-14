using System.Windows;

namespace RoyalLauncher.Dialogs
{
    public partial class InputDialog : Window
    {
        public string Value => TxtValue.Text.Trim();

        public InputDialog(string title, string value)
        {
            InitializeComponent();
            TxtTitle.Text = title;
            TxtValue.Text = value ?? "";
            BtnOk.Click += (s, e) => { if (Value != "") DialogResult = true; };
            ContentRendered += (s, e) => { TxtValue.Focus(); TxtValue.SelectAll(); };
        }
    }
}
