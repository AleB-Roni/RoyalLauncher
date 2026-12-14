using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace RoyalLauncher.Sessions
{
    public static class Anim
    {
        public static void To(IAnimatable target, DependencyProperty prop, double to, int ms = 220, double? from = null, EasingMode ease = EasingMode.EaseOut, EventHandler done = null)
        {
            var a = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = new CubicEase { EasingMode = ease } };
            if (from.HasValue) a.From = from.Value;
            if (done != null) a.Completed += done;
            target.BeginAnimation(prop, a);
        }

        public static void Pulse(UIElement el)
        {
            var a = new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            el.BeginAnimation(UIElement.OpacityProperty, a);
        }

        public static void StopPulse(UIElement el)
        {
            el.BeginAnimation(UIElement.OpacityProperty, null);
            el.Opacity = 1;
        }
    }
}
