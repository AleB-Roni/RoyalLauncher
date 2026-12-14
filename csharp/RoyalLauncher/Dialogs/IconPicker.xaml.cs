using System.Windows;
using System.Windows.Controls;
using RoyalLauncher.Core;
using RoyalLauncher.Sessions;

namespace RoyalLauncher.Dialogs
{
    public partial class IconPicker : Window
    {
        /// <summary>Gewählter Schlüssel; leer = automatisch.</summary>
        public string Result { get; private set; }

        public IconPicker(string current)
        {
            InitializeComponent();
            foreach (var ic in Icons.Catalog)
            {
                var sp = new StackPanel { Width = 112 };
                var border = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = ThemeManager.MakeBrush("#22" + ic.Color.Substring(1)), HorizontalAlignment = HorizontalAlignment.Center };
                border.Child = new TextBlock { Text = ic.GlyphText, FontFamily = Ui.IconFont, FontSize = 18, Foreground = ThemeManager.MakeBrush(ic.Color), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(border);
                sp.Children.Add(new TextBlock { Text = ic.Label, FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                var b = new Button { Style = (Style)FindResource(ic.Key == current ? "TabOn" : "Ghost"), Content = sp, Margin = new Thickness(2), Padding = new Thickness(4, 8, 4, 6), Tag = ic.Key };
                b.Click += (s, e) => { Result = (string)((Button)s).Tag; DialogResult = true; };
                PnlIcons.Children.Add(b);
            }
            BtnAuto.Click += (s, e) => { Result = ""; DialogResult = true; };
        }
    }
}
