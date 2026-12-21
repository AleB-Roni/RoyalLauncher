using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using RoyalLauncher.Core;

namespace RoyalLauncher.Royal
{
    /// <summary>
    /// Baut aus einem geöffneten Royal-Dokument die Listen für Verbindungen und Credentials
    /// (inkl. Inline-Anmeldungen, Vererbung vom Ordner und "verwendet in"). Entspricht Build-Index der PowerShell-Version.
    /// </summary>
    public sealed class Indexer
    {
        readonly RoyalBridge _royal;
        readonly Dictionary<string, object> _byId = new Dictionary<string, object>();
        readonly Dictionary<string, object> _parent = new Dictionary<string, object>();
        readonly Dictionary<string, string> _pathCache = new Dictionary<string, string>();

        public Indexer(RoyalBridge royal) { _royal = royal; }

        static string Id(object o) => Props.Str(o, "ID", "Id");
        static string TypeName(object o) => o.GetType().Name;
        static bool IsDocument(object o) => o == null || TypeName(o) == "RoyalDocument";

        public static string Proto(object o)
        {
            var t = TypeName(o);
            if (Regex.IsMatch(t, "RDS|RDP|RemoteDesktop")) return "RDP";
            if (Regex.IsMatch(t, "SSH|Terminal")) return "SSH";
            if (Regex.IsMatch(t, "Web")) return "Web";
            if (Regex.IsMatch(t, "VNC")) return "VNC";
            return "Andere";
        }

        public static string FriendlyType(object o)
        {
            var t = Regex.Replace(TypeName(o), "^Royal", "");
            if (t != "Connection") t = Regex.Replace(t, "Connection$", "");
            return t;
        }

        public static string CredLink(string url, string description)
        {
            if (!string.IsNullOrWhiteSpace(url)) return url.Trim();
            var m = Regex.Match(description ?? "", @"(?i)\b(https?://[^\s<>""']+|www\.[^\s<>""']+)");
            return m.Success ? m.Groups[1].Value.TrimEnd('.', ',', ';', ')', ']') : "";
        }

        object ParentOf(object o)
        {
            var p = Props.Get(o, "ParentFolder", "Parent");
            if (p != null) return p;
            var pid = Props.Str(o, "ParentID", "ParentId");
            if (pid != "" && _byId.TryGetValue(pid, out var x)) return x;
            return _parent.TryGetValue(Id(o), out var y) ? y : null;
        }

        string FolderPath(object folder, int depth = 0)
        {
            if (IsDocument(folder) || depth > 64) return "";
            var id = Id(folder);
            if (id != "" && _pathCache.TryGetValue(id, out var c)) return c;
            var path = FolderPath(ParentOf(folder), depth + 1) + "\\" + Props.Str(folder, "Name");
            if (id != "") _pathCache[id] = path;
            return path;
        }

        string ObjPath(object o)
        {
            var parts = FolderPath(ParentOf(o)).Split('\\').Select(s => s.Trim()).Where(s => s != "").ToArray();
            return parts.Length == 0 ? "\\" : "\\" + string.Join("\\", parts);
        }

        /// <summary>Alle Objekte des Dokuments (läuft innerhalb von RoyalBridge.Batch im Hintergrund).</summary>
        List<object> AllObjects(object root)
        {
            var sw = Stopwatch.StartNew();
            _royal.UsePerType(false);
            var items = _royal.ChildrenUnlocked(root);
            if (items.Count == 0) { _royal.UsePerType(true); items = _royal.ChildrenUnlocked(root); }
            var list = new List<object>();
            foreach (var c in items)
            {
                var id = Id(c);
                if (id == "" || _byId.ContainsKey(id)) continue;
                _byId[id] = c; _parent[id] = root; list.Add(c);
            }
            // Liefert Get-RoyalObject bereits rekursiv? Dann zeigt mindestens ein Objekt auf einen Ordner aus der Liste.
            bool recursive = list.Any(c => { var p = Props.Str(Props.Get(c, "ParentFolder", "Parent"), "ID", "Id"); if (p == "") p = Props.Str(c, "ParentID", "ParentId"); return p != "" && _byId.ContainsKey(p); });
            if (recursive)
            {
                foreach (var c in list)
                {
                    var p = Props.Str(Props.Get(c, "ParentFolder", "Parent"), "ID", "Id");
                    if (p == "") p = Props.Str(c, "ParentID", "ParentId");
                    if (p != "" && _byId.TryGetValue(p, out var po)) _parent[Id(c)] = po;
                }
            }
            else
            {
                var stack = new Stack<object>(list.Where(c => TypeName(c) == "RoyalFolder"));
                while (stack.Count > 0)
                {
                    var folder = stack.Pop();
                    foreach (var c in _royal.ChildrenUnlocked(folder))
                    {
                        var id = Id(c);
                        if (id == "" || _byId.ContainsKey(id)) continue;
                        _byId[id] = c; _parent[id] = folder; list.Add(c);
                        if (TypeName(c) == "RoyalFolder") stack.Push(c);
                    }
                }
            }
            Log.Write($"Objekte gesamt: {list.Count}, rekursiv={recursive}, {sw.ElapsedMilliseconds} ms");
            return list;
        }

        // ---- TOTP: Royal speichert das Geheimnis je nach Version in eigenen Feldern; dazu otpauth://-Links in Beschreibung/Notizen
        static readonly Regex TotpName = new Regex("(?i)totp|onetime|one_time|(^|[^a-z])otp|otp(secret|key|seed)");
        static readonly Regex NoteName = new Regex("(?i)description|note|comment|custom");
        static readonly HashSet<Type> LoggedTypes = new HashSet<Type>();

        static TotpSpec FindTotp(object o, bool inline)
        {
            if (o == null) return null;
            var t = o.GetType();
            var props = t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0).ToArray();
            lock (LoggedTypes)
            {
                if (LoggedTypes.Add(t))
                {
                    var hits = props.Where(p => TotpName.IsMatch(p.Name)).Select(p => p.Name).ToArray();
                    // nur Feldnamen protokollieren, niemals Werte
                    Log.Write($"TOTP-Felder in {t.Name}: " + (hits.Length > 0 ? string.Join(", ", hits) : "keine – Eigenschaften: " + string.Join(", ", props.Select(p => p.Name))));
                }
            }
            foreach (var p in props)
            {
                if (!TotpName.IsMatch(p.Name)) continue;
                if (inline && !p.Name.StartsWith("Credential", StringComparison.OrdinalIgnoreCase) && props.Any(x => x.Name.StartsWith("Credential") && TotpName.IsMatch(x.Name))) continue;
                if (p.PropertyType != typeof(string) && p.PropertyType != typeof(System.Security.SecureString) && p.PropertyType != typeof(object)) continue;
                object v; try { v = p.GetValue(o, null); } catch { continue; }
                var spec = Core.Totp.Parse(Props.Plain(v));
                if (spec != null) return spec;
            }
            foreach (var p in props)
            {
                if (p.PropertyType != typeof(string) || !NoteName.IsMatch(p.Name)) continue;
                string v; try { v = p.GetValue(o, null) as string; } catch { continue; }
                var uri = Core.Totp.FindUri(v);
                if (uri != null) { var spec = Core.Totp.Parse(uri); if (spec != null) return spec; }
            }
            return null;
        }

        public DocIndex Build(object doc, string key, string name)
        {
            var sw = Stopwatch.StartNew();
            var all = AllObjects(doc);
            var idx = new DocIndex { Key = key, Name = name, Doc = doc, ObjectCount = all.Count };
            var byId = new Dictionary<string, CredEntry>();
            var byName = new Dictionary<string, List<CredEntry>>(StringComparer.OrdinalIgnoreCase);
            var inlineById = new Dictionary<string, CredEntry>();

            foreach (var o in all)
            {
                if (TypeName(o) != "RoyalCredential") continue;
                var desc = Props.Str(o, "Description");
                var e = new CredEntry
                {
                    Kind = "Credential", Name = Props.Str(o, "Name"), Username = Props.Str(o, "UserName", "Username"),
                    Path = ObjPath(o), Description = desc, Url = CredLink(Props.Str(o, "URL", "Url", "URI", "Uri"), desc),
                    Source = o, PwProp = "Password", DocKey = key, DocName = name,
                };
                idx.Creds.Add(e);
                byId[Id(o)] = e;
                if (!byName.TryGetValue(e.Name, out var l)) byName[e.Name] = l = new List<CredEntry>();
                l.Add(e);
            }

            // Inline-Anmeldungen (CredentialMode 2) an Verbindungen/Ordnern
            foreach (var o in all)
            {
                if (TypeName(o) == "RoyalCredential" || Props.Int(o, "CredentialMode") != 2) continue;
                var user = Props.Str(o, "CredentialUsername", "CredentialUserName");
                if (user == "") continue;
                var desc = Props.Str(o, "Description");
                var link = Proto(o) == "Web" ? Props.Str(o, "URI", "Uri", "URL") : "";
                var e = new CredEntry
                {
                    Kind = "Inline", Name = Props.Str(o, "Name") + "  [inline]", Username = user, Path = ObjPath(o), Description = desc,
                    Url = CredLink(link, desc), Source = o, PwProp = "CredentialPassword", DocKey = key, DocName = name,
                };
                idx.Creds.Add(e);
                inlineById[Id(o)] = e;
            }

            // Effektives Credential eines Objekts (inkl. Vererbung)
            (List<CredEntry> Entries, string Via)? Resolve(object obj, int depth)
            {
                if (depth > 64) return null;
                if (Props.IsTrue(obj, "CredentialFromParent"))
                {
                    var p = ParentOf(obj);
                    if (IsDocument(p)) return null;
                    var r = Resolve(p, depth + 1);
                    return r == null ? null : (r.Value.Entries, $"geerbt von '{Props.Str(p, "Name")}'");
                }
                switch (Props.Int(obj, "CredentialMode"))
                {
                    case 2: if (inlineById.TryGetValue(Id(obj), out var ie)) return (new List<CredEntry> { ie }, "direkt (inline)"); break;
                    case 3: if (byId.TryGetValue(Props.Str(obj, "CredentialId", "CredentialID"), out var ce)) return (new List<CredEntry> { ce }, "per ID"); break;
                    case 4: if (byName.TryGetValue(Props.Str(obj, "CredentialName"), out var ne)) return (ne, "per Name"); break;
                }
                return null;
            }

            foreach (var o in all)
            {
                var t = TypeName(o);
                if (t == "RoyalCredential") continue;
                var r = Resolve(o, 0);
                if (t.StartsWith("Royal") && t.EndsWith("Connection"))
                {
                    var cred = r?.Entries.FirstOrDefault();
                    var c = new ConnEntry
                    {
                        Id = Id(o), Name = Props.Str(o, "Name"), Proto = Proto(o), Typ = FriendlyType(o),
                        Host = Props.Str(o, "URI", "Uri", "URL"), Port = Props.Int(o, "Port", "RDPPort"), Path = ObjPath(o),
                        Description = Props.Str(o, "Description"), Cred = cred, Username = cred?.Username ?? "", CredName = cred?.Name ?? "",
                        CredVia = r?.Via ?? "keine", Source = o, DocKey = key, DocName = name,
                    };
                    c.SearchAll = string.Join(" | ", c.Name, c.Host, c.Username, c.Path, c.Description, c.Proto, c.CredName);
                    idx.Conns.Add(c);
                }
                if (r == null) continue;
                foreach (var e in r.Value.Entries)
                    e.Usages.Add(new Usage { Name = Props.Str(o, "Name"), Typ = FriendlyType(o), Host = Props.Str(o, "URI", "Uri", "URL"), Pfad = ObjPath(o), Via = r.Value.Via });
            }

            foreach (var e in idx.Creds)
            {
                e.Totp = FindTotp(e.Source, e.Kind == "Inline");
                e.UsageCount = e.Usages.Count;
                e.HasPassword = Props.Get(e.Source, e.PwProp) != null ? "ja" : "–";
                var usage = string.Join(" ", e.Usages.Select(u => $"{u.Name} {u.Host} {u.Pfad}"));
                e.SearchAll = string.Join(" | ", e.Name, e.Username, e.Path, e.Description, e.Url, usage);
            }
            idx.IndexMs = sw.ElapsedMilliseconds;
            Log.Write($"Index: {idx.Creds.Count} Credentials, {idx.Conns.Count} Verbindungen, {idx.IndexMs} ms");
            return idx;
        }
    }
}
