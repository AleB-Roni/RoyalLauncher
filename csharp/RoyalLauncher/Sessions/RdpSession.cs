using System;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Sessions
{
    /// <summary>Eine eingebettete RDP-Sitzung (ein Tab).</summary>
    public sealed class RdpSession
    {
        public string Id;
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
        public string Address => Port > 0 && Port != 3389 ? $"{HostName}:{Port}" : HostName;
    }
}
