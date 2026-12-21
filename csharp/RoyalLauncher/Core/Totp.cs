using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace RoyalLauncher.Core
{
    /// <summary>TOTP-Geheimnis (Base32 oder otpauth://totp/…-Link) mit Stellen, Intervall und Verfahren.</summary>
    public sealed class TotpSpec
    {
        public byte[] Key;
        public int Digits = 6;
        public int Period = 30;
        public string Algorithm = "SHA1";
    }

    /// <summary>Einmalcodes nach RFC 6238 (wie Authenticator-Apps) – nur im Arbeitsspeicher berechnet.</summary>
    public static class Totp
    {
        const string B32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        static readonly Regex Uri = new Regex(@"otpauth://totp/[^\s""'<>]+", RegexOptions.IgnoreCase);

        public static string FindUri(string text)
        {
            var m = Uri.Match(text ?? "");
            return m.Success ? m.Value : null;
        }

        static byte[] Base32(string s)
        {
            s = Regex.Replace(s ?? "", @"[\s\-=]", "").ToUpperInvariant();
            if (s.Length < 16 || s.Any(c => B32.IndexOf(c) < 0)) return null;   // zu kurz oder kein Base32 – kein TOTP-Geheimnis
            var bytes = new byte[s.Length * 5 / 8];
            int buffer = 0, bits = 0, i = 0;
            foreach (var c in s)
            {
                buffer = (buffer << 5) | B32.IndexOf(c);
                bits += 5;
                if (bits >= 8) { bytes[i++] = (byte)(buffer >> (bits - 8)); bits -= 8; }
            }
            return bytes;
        }

        public static TotpSpec Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            value = value.Trim();
            var uri = FindUri(value);
            if (uri != null)
            {
                var q = uri.Contains("?") ? uri.Substring(uri.IndexOf('?') + 1) : "";
                string Get(string k) => q.Split('&').Select(p => p.Split(new[] { '=' }, 2)).Where(p => p.Length == 2 && string.Equals(p[0], k, StringComparison.OrdinalIgnoreCase))
                                         .Select(p => System.Uri.UnescapeDataString(p[1])).FirstOrDefault();
                var key = Base32(Get("secret"));
                if (key == null) return null;
                var t = new TotpSpec { Key = key };
                if (int.TryParse(Get("digits"), out var d) && d >= 6 && d <= 8) t.Digits = d;
                if (int.TryParse(Get("period"), out var p2) && p2 >= 10 && p2 <= 300) t.Period = p2;
                var a = (Get("algorithm") ?? "SHA1").ToUpperInvariant();
                if (a == "SHA256" || a == "SHA512") t.Algorithm = a;
                return t;
            }
            var k2 = Base32(value);
            return k2 == null ? null : new TotpSpec { Key = k2 };
        }

        public static string Code(TotpSpec t, DateTime? utc = null)
        {
            var now = utc ?? DateTime.UtcNow;
            long counter = (long)Math.Floor((now - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds / t.Period);
            var msg = BitConverter.GetBytes(counter);
            if (BitConverter.IsLittleEndian) Array.Reverse(msg);
            HMAC h = t.Algorithm == "SHA256" ? new HMACSHA256(t.Key) : t.Algorithm == "SHA512" ? (HMAC)new HMACSHA512(t.Key) : new HMACSHA1(t.Key);
            byte[] hash;
            using (h) hash = h.ComputeHash(msg);
            int o = hash[hash.Length - 1] & 0x0F;
            int bin = ((hash[o] & 0x7F) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
            var mod = (int)Math.Pow(10, t.Digits);
            return (bin % mod).ToString(new string('0', t.Digits));
        }

        public static int SecondsLeft(TotpSpec t)
        {
            var s = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            return t.Period - (int)(s % t.Period);
        }
    }
}
