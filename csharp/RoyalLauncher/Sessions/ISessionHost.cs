using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Sessions
{
    /// <summary>Was die Seitenpanels vom Hauptfenster brauchen.</summary>
    public interface ISessionHost
    {
        IReadOnlyList<DocIndex> OpenDocs { get; }
        RdpSession ActiveSession { get; }
        void FlyConnect(ConnEntry c, bool choose);
        void FlyConnAction(ConnEntry c, string what);   // User | Pw | Type | Host
        void FlyCredAction(CredEntry e, string what);   // Pw | User | Type | Link
    }

    public static class Ui
    {
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static T FindAncestor<T>(object start) where T : DependencyObject
        {
            var cur = start as DependencyObject;
            while (cur != null)
            {
                if (cur is T t) return t;
                cur = cur is Visual || cur is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : (cur as FrameworkContentElement)?.Parent;
            }
            return null;
        }
    }
}
