using System;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Sessions
{
    /// <summary>Verknüpfung einer Sitzung mit einem Gerät der laufenden Wartung (Wartungstool).</summary>
    public sealed class WartLink
    {
        public string Sid;      // Kennung der laufenden Wartung
        public int Dev;         // Index des Geräts
        public string Name;     // Gerätename (zur Kontrolle, falls sich die Liste ändert)
    }

    /// <summary>Eine Sitzung im Launcher (ein Tab): RDP (Remotedesktop-Steuerelement), SSH (Terminal) oder Web (Edge).</summary>
    public sealed class RdpSession
    {
        public string Id;
        public string Kind = "RDP";             // RDP | SSH | Web
        public System.Windows.FrameworkElement View;   // das sichtbare Steuerelement (WindowsFormsHost bzw. WebView2)
        public Microsoft.Web.WebView2.Wpf.WebView2 Web;
        public SshTerminal Ssh;
        public string Url;
        public bool PageReady;
        public int Cols = 120, Rows = 32;
        public bool AuthTried;
        public readonly System.Text.StringBuilder OutBuf = new System.Text.StringBuilder();
        public bool OutScheduled;
        public WartLink Wart;
        public ConnEntry Conn;
        public Login Login;
        public string User, Pw, HostName, Title;
        public int Port;
        public bool Admin;

        public string State = "New";            // New | Ready | Connecting | Connected | Disconnected | Failed | Closed
        public bool Seen;
        public DateTime Started = DateTime.MinValue;
        public string Pending = "";
        public string Message = "";
        public string SizeKey = "";
        public DateTime ResizeAt = DateTime.MaxValue;
        public int ResizeFails;
        public bool SmartSized;
        public object Adv;

        public RdpHost Ax;
        public System.Windows.Forms.Panel Panel;
        public System.Windows.Forms.Integration.WindowsFormsHost Wfh;
        public Grid Box;

        public Border Overlay;
        public TextBlock OvIcon, OvTitle, OvSub;

        public Border Tab;
        public TranslateTransform TabShift;
        public Ellipse TabDot;
        public TextBlock TabTitle;

        public bool IsConnected => State == "Connected";
        public bool IsRdp => Kind == "RDP";
        public string Address => Kind == "Web" ? Url : Port > 0 && Port != (Kind == "SSH" ? 22 : 3389) ? $"{HostName}:{Port}" : HostName;
    }
}
