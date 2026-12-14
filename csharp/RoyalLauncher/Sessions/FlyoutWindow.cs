using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RoyalLauncher.Sessions
{
    /// <summary>
    /// Seitenpanel über der laufenden Sitzung: eigenes transparentes Fenster (WPF-Inhalte können das RDP-Fenster sonst nicht überdecken),
    /// gleitet herein und verschwindet nach der Auswahl, mit Esc oder beim Klick daneben.
    /// </summary>
    public class FlyoutWindow : Window
    {
        public string Side = "L";
        public bool IsOpenState { get; private set; }
        public event Action FlyoutHidden;

        protected virtual FrameworkElement Card => null;
        protected virtual TranslateTransform Shift => null;
        protected virtual void OnOpening() { }
        protected virtual void FocusFirst() { }

        public FlyoutWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = true;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            SetResourceReference(ForegroundProperty, "Text");
            Deactivated += (s, e) => HideAnimated();
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { HideAnimated(); e.Handled = true; } };
        }

        public void ShowOver(Rect area)
        {
            if (IsOpenState) { Activate(); return; }
            var card = Card;
            double cardW = Math.Min(380, Math.Max(260, area.Width - 40));
            card.Width = cardW;
            card.HorizontalAlignment = Side == "L" ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            card.Margin = Side == "L" ? new Thickness(0, 0, 32, 0) : new Thickness(32, 0, 0, 0);
            Width = cardW + 32;
            Height = area.Height;
            Top = area.Top;
            Left = Side == "L" ? area.Left : area.Right - Width;
            OnOpening();
            IsOpenState = true;
            card.Opacity = 0;
            Show();
            Activate();
            Anim.To(Shift, TranslateTransform.XProperty, 0, 280, Side == "L" ? -(cardW + 30) : cardW + 30);
            Anim.To(card, OpacityProperty, 1, 200, 0);
            FocusFirst();
        }

        public void HideAnimated(bool instant = false)
        {
            if (!IsOpenState) return;
            IsOpenState = false;
            if (instant || !IsVisible)
            {
                Shift.BeginAnimation(TranslateTransform.XProperty, null);
                Hide();
            }
            else
            {
                var w = Card.Width;
                Anim.To(Shift, TranslateTransform.XProperty, Side == "L" ? -(w + 30) : w + 30, 200, null, EasingMode.EaseIn, (s, e) => { if (!IsOpenState) Hide(); });
                Anim.To(Card, OpacityProperty, 0, 200, null, EasingMode.EaseIn);
            }
            FlyoutHidden?.Invoke();
        }
    }
}
