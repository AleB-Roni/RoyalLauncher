// Eingebettetes Remotedesktop-Steuerelement (mstscax), Ereignisse und Tastatursimulation – übernommen aus der PowerShell-Version 2.1
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RoyalLauncher.Sessions {
    [ComImport, Guid("C1E6743A-41C1-4A74-832A-0DD06C1C7A0E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMsTscNonScriptable {
        void SetClearTextPassword([MarshalAs(UnmanagedType.BStr)] string password);
    }

    [ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IMsTscAxEvents {
        [DispId(1)] void OnConnecting();
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int discReason);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class RdpEvents : IMsTscAxEvents {
        public RdpHost Owner;
        public void OnConnecting() { }
        public void OnConnected() { if (Owner != null) Owner.WasConnected = true; }
        public void OnLoginComplete() { if (Owner != null) Owner.LoginComplete = true; }
        public void OnDisconnected(int discReason) { if (Owner != null) { Owner.DiscReason = discReason; Owner.DisconnectSeen = true; } }
    }

    public class RdpHost : AxHost {
        private AxHost.ConnectionPointCookie cookie;
        public bool WasConnected;
        public bool LoginComplete;
        public bool DisconnectSeen;
        public int DiscReason = -1;

        public RdpHost(string clsid) : base(clsid) { }

        public object Ocx { get { return GetOcx(); } }
        public bool EventsAttached { get { return cookie != null; } }

        public void ResetState() { WasConnected = false; LoginComplete = false; DisconnectSeen = false; DiscReason = -1; }

        protected override void CreateSink() {
            try {
                RdpEvents ev = new RdpEvents();
                ev.Owner = this;
                cookie = new AxHost.ConnectionPointCookie(GetOcx(), ev, typeof(IMsTscAxEvents));
            } catch { cookie = null; }
        }

        protected override void DetachSink() {
            try { if (cookie != null) { cookie.Disconnect(); } } catch { }
            cookie = null;
        }

        public void SetPassword(string password) {
            object ocx = GetOcx();
            try { ((IMsTscNonScriptable)ocx).SetClearTextPassword(password); return; } catch { }
            object adv = Com.Get(ocx, "AdvancedSettings2");
            Com.Set(adv, "ClearTextPassword", password);
        }

        public string ErrorText() {
            if (DiscReason <= 0) return "";
            try {
                object ocx = GetOcx();
                uint ext = Convert.ToUInt32(Com.Get(ocx, "ExtendedDisconnectReason"));
                object r = ocx.GetType().InvokeMember("GetErrorDescription", BindingFlags.InvokeMethod, null, ocx,
                    new object[] { (uint)Math.Max(0, DiscReason), ext });
                return r == null ? "" : r.ToString();
            } catch { return ""; }
        }

        public void SetResolution(int width, int height, int scale) {
            object ocx = GetOcx();
            ocx.GetType().InvokeMember("UpdateSessionDisplaySettings", BindingFlags.InvokeMethod, null, ocx,
                new object[] { (uint)width, (uint)height, (uint)width, (uint)height, (uint)0, (uint)scale, (uint)100 });
        }
    }

    // Text als Tastatureingaben senden (für Anmeldemasken, in die man nicht einfügen kann)
    public static class KeyTyper {
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public INPUTUNION u; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern short VkKeyScanExW(char ch, IntPtr hkl);
        [DllImport("user32.dll")] static extern uint MapVirtualKeyExW(uint code, uint mapType, IntPtr hkl);
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
        const uint KEYUP = 2, UNICODE = 4, SCANCODE = 8, EXTENDED = 1;
        public static volatile bool Busy;
        public static volatile bool Cancel;

        static void Send(ushort vk, ushort scan, uint flags) {
            INPUT[] a = new INPUT[1];
            a[0].type = 1;
            a[0].u.ki.wVk = vk; a[0].u.ki.wScan = scan; a[0].u.ki.dwFlags = flags;
            SendInput(1, a, Marshal.SizeOf(typeof(INPUT)));
        }
        static void Key(ushort vk, bool up, bool extended, IntPtr hkl) {
            ushort sc = (ushort)MapVirtualKeyExW(vk, 0, hkl);
            Send(0, sc, SCANCODE | (up ? KEYUP : 0) | (extended ? EXTENDED : 0));
        }
        static void TypeChar(char ch, IntPtr hkl) {
            if (ch == '\r') return;
            if (ch == '\n') { Key(0x0D, false, false, hkl); Key(0x0D, true, false, hkl); return; }
            short r = VkKeyScanExW(ch, hkl);
            if (r == -1 || (r & 0xFF) == 0xFF) { Send(0, ch, UNICODE); Send(0, ch, UNICODE | KEYUP); return; }
            ushort vk = (ushort)(r & 0xFF);
            int mods = (r >> 8) & 0xFF;
            bool shift = (mods & 1) != 0, ctrl = (mods & 2) != 0, alt = (mods & 4) != 0;
            if (char.IsLetter(ch) && (GetKeyState(0x14) & 1) != 0) shift = !shift;
            if (ctrl) Key(0xA2, false, false, hkl);
            if (alt) Key(0xA4, false, false, hkl);
            if (shift) Key(0xA0, false, false, hkl);
            Key(vk, false, false, hkl); Key(vk, true, false, hkl);
            if (shift) Key(0xA0, true, false, hkl);
            if (alt) Key(0xA4, true, false, hkl);
            if (ctrl) Key(0xA2, true, false, hkl);
        }
        public static bool TypeAsync(string text, int startDelay, int charDelay) {
            if (Busy || string.IsNullOrEmpty(text)) return false;
            Busy = true; Cancel = false;
            IntPtr hkl = GetKeyboardLayout(0);
            System.Threading.Thread t = new System.Threading.Thread(delegate() {
                try {
                    System.Threading.Thread.Sleep(startDelay);
                    foreach (char ch in text) {
                        if (Cancel) break;
                        TypeChar(ch, hkl);
                        System.Threading.Thread.Sleep(charDelay);
                    }
                } catch { }
                finally { Busy = false; }
            });
            t.IsBackground = true;
            t.Start();
            return true;
        }
        // Strg+V in der Sitzung (z. B. nach dem Ablegen von Dateien)
        public static void CtrlVAsync(int startDelay) {
            IntPtr hkl = GetKeyboardLayout(0);
            System.Threading.Thread t = new System.Threading.Thread(delegate() {
                try {
                    System.Threading.Thread.Sleep(startDelay);
                    Key(0xA2, false, false, hkl); Key(0x56, false, false, hkl);
                    Key(0x56, true, false, hkl); Key(0xA2, true, false, hkl);
                } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Strg+Alt+Ende = Strg+Alt+Entf in der Remotesitzung
        public static void CtrlAltEndAsync(int startDelay) {
            IntPtr hkl = GetKeyboardLayout(0);
            System.Threading.Thread t = new System.Threading.Thread(delegate() {
                try {
                    System.Threading.Thread.Sleep(startDelay);
                    Key(0xA2, false, false, hkl); Key(0xA4, false, false, hkl);
                    Key(0x23, false, true, hkl); Key(0x23, true, true, hkl);
                    Key(0xA4, true, false, hkl); Key(0xA2, true, false, hkl);
                } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    public static class Com {
        public static object Get(object o, string name) {
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
        }
        public static void Set(object o, string name, object value) {
            o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { value });
        }
        public static object Call(object o, string name) {
            return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, null);
        }
    }
}
