using System;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace RoyalLauncher.Core
{
    /// <summary>
    /// DPAPI im Format von PowerShell (ConvertFrom-SecureString / ConvertTo-SecureString ohne Schlüssel):
    /// UTF-16-Text, mit CurrentUser geschützt, als Hex-Zeichenkette. So bleiben gespeicherte Passwörter beider Versionen lesbar.
    /// </summary>
    public static class Dpapi
    {
        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            var blob = ProtectedData.Protect(Encoding.Unicode.GetBytes(plain), null, DataProtectionScope.CurrentUser);
            return string.Concat(blob.Select(b => b.ToString("x2")));
        }

        public static string Unprotect(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return "";
            try
            {
                hex = hex.Trim();
                var blob = new byte[hex.Length / 2];
                for (int i = 0; i < blob.Length; i++) blob[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                return Encoding.Unicode.GetString(ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) { Log.Write("DPAPI: nicht entschlüsselbar – " + ex.Message); return ""; }
        }

        public static string Plain(SecureString s)
        {
            if (s == null || s.Length == 0) return "";
            var p = System.Runtime.InteropServices.Marshal.SecureStringToBSTR(s);
            try { return System.Runtime.InteropServices.Marshal.PtrToStringBSTR(p); }
            finally { System.Runtime.InteropServices.Marshal.ZeroFreeBSTR(p); }
        }
    }
}
