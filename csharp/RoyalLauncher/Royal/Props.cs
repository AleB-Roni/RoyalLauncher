using System;
using System.Collections.Generic;
using System.Management.Automation;
using System.Reflection;

namespace RoyalLauncher.Royal
{
    /// <summary>
    /// Eigenschaften lesen wie in der PowerShell-Version (Get-Prop): erster Name mit nicht-leerem Wert gewinnt.
    /// Schnell über Reflection; ist ein Name keine echte .NET-Eigenschaft (z. B. DataRow-Spalten, PowerShell-Erweiterungen),
    /// wird der PowerShell-Adapter verwendet.
    /// </summary>
    public static class Props
    {
        static readonly Dictionary<string, PropertyInfo> Cache = new Dictionary<string, PropertyInfo>();

        static PropertyInfo Find(Type t, string n)
        {
            string k = t.FullName + "|" + n;
            lock (Cache) { if (Cache.TryGetValue(k, out var p)) return p; }
            PropertyInfo found = null;
            try { found = t.GetProperty(n, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase); }
            catch (AmbiguousMatchException)
            {
                for (var x = t; x != null && found == null; x = x.BaseType)
                    foreach (var q in x.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                        if (string.Equals(q.Name, n, StringComparison.OrdinalIgnoreCase) && q.GetIndexParameters().Length == 0) { found = q; break; }
            }
            if (found != null && found.GetIndexParameters().Length != 0) found = null;
            lock (Cache) { Cache[k] = found; }
            return found;
        }

        static bool HasValue(object v) => v != null && !(v is DBNull) && v.ToString() != "";

        public static object Get(object o, params string[] names)
        {
            if (o == null) return null;
            if (o is PSObject pso) return GetPs(pso, names);
            var t = o.GetType();
            foreach (var n in names)
            {
                var p = Find(t, n);
                if (p == null) return GetPs(PSObject.AsPSObject(o), names);
                object v;
                try { v = p.GetValue(o, null); } catch { continue; }
                if (HasValue(v)) return v;
            }
            return null;
        }

        static object GetPs(PSObject pso, string[] names)
        {
            foreach (var n in names)
            {
                PSPropertyInfo p = null;
                try { p = pso.Properties[n]; } catch { }
                if (p == null) continue;
                object v = null;
                try { v = p.Value; } catch { }
                if (v is PSObject inner && !(inner.BaseObject is PSCustomObject)) v = inner.BaseObject;
                if (HasValue(v)) return v;
            }
            return null;
        }

        public static string Str(object o, params string[] names) => Get(o, names)?.ToString() ?? "";

        public static int Int(object o, params string[] names)
        {
            var v = Get(o, names);
            if (v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return int.TryParse(v.ToString(), out var i) ? i : 0; }
        }

        public static bool IsTrue(object o, string name)
        {
            var v = Get(o, name);
            return v is bool b ? b : string.Equals(v?.ToString(), "True", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Wert als Klartext (SecureString wird entschlüsselt).</summary>
        public static string Plain(object v)
        {
            if (v == null) return "";
            if (v is System.Security.SecureString ss)
            {
                var ptr = System.Runtime.InteropServices.Marshal.SecureStringToBSTR(ss);
                try { return System.Runtime.InteropServices.Marshal.PtrToStringBSTR(ptr); }
                finally { System.Runtime.InteropServices.Marshal.ZeroFreeBSTR(ptr); }
            }
            return v.ToString();
        }
    }
}
