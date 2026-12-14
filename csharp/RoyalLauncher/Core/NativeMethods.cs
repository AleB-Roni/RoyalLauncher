using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RoyalLauncher.Core
{
    /// <summary>Windows-Anmeldeinformationsspeicher (TERMSRV/&lt;host&gt;) – nur kurz für mstsc – und dunkle Titelleiste.</summary>
    public static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDENTIAL
        {
            public int Flags; public int Type; public string TargetName; public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist;
            public int AttributeCount; public IntPtr Attributes; public string TargetAlias; public string UserName;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CredWrite(ref CREDENTIAL cred, int flags);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CredDelete(string target, int type, int flags);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CredRead(string target, int type, int flags, out IntPtr cred);
        [DllImport("advapi32.dll")] static extern void CredFree(IntPtr cred);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static bool CredExists(string target)
        {
            foreach (var type in new[] { 1, 2 })
                if (CredRead(target, type, 0, out var p)) { CredFree(p); return true; }
            return false;
        }

        public static bool CredWriteGeneric(string target, string user, string pass)
        {
            var c = new CREDENTIAL { Type = 1, TargetName = target, UserName = user, Persist = 1 };   // GENERIC, nur diese Anmeldesitzung
            var b = Encoding.Unicode.GetBytes(pass ?? "");
            c.CredentialBlobSize = b.Length;
            c.CredentialBlob = Marshal.AllocCoTaskMem(Math.Max(b.Length, 1));
            Marshal.Copy(b, 0, c.CredentialBlob, b.Length);
            try { return CredWrite(ref c, 0); }
            finally { Marshal.FreeCoTaskMem(c.CredentialBlob); }
        }

        public static bool CredDeleteGeneric(string target) => CredDelete(target, 1, 0);

        public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return;
            int v = dark ? 1 : 0;
            try { if (DwmSetWindowAttribute(hwnd, 20, ref v, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref v, 4); } catch { }
        }
    }
}
