using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using RoyalLauncher.Core;

namespace RoyalLauncher.Royal
{
    /// <summary>Konto für eine Verbindung: Hauptadmin, zugeordnetes/gewähltes Credential oder ohne gespeicherte Anmeldung.</summary>
    public sealed class Login
    {
        public string Kind;      // Main | Assigned | Picked | None
        public string User;
        public string Password;
        public string Label;
        public CredEntry Entry;

        public static Login None() => new Login { Kind = "None", User = "", Password = "", Label = "ohne gespeicherte Anmeldung" };
        public static Login FromEntry(CredEntry e, string kind)
        {
            string pw = "";
            try { pw = e.GetPassword(); } catch (Exception ex) { Log.Write("Passwort nicht lesbar: " + ex.Message); }
            return new Login { Kind = kind, User = e.Username, Password = pw, Label = e.Name, Entry = e };
        }
    }

    /// <summary>Hauptadmin pro Dokument – gespeichert wie in der PowerShell-Version (settings.MainAdmins, Passwort per DPAPI).</summary>
    public sealed class LoginService
    {
        readonly AppSettings _s;
        public LoginService(AppSettings s) { _s = s; }

        public (string User, string Password)? GetMainAdmin(string docKey)
        {
            if (string.IsNullOrEmpty(docKey)) return null;
            if (!(_s.GetToken("MainAdmins") is JObject all) || !(all[docKey] is JObject ma)) return null;
            var user = (string)ma["User"] ?? "";
            if (user == "") return null;
            return (user, Dpapi.Unprotect((string)ma["Pw"]));
        }

        public void SetMainAdmin(string docKey, string docName, string user, string password, bool keepPassword)
        {
            var all = _s.GetToken("MainAdmins") as JObject ?? new JObject();
            var old = all[docKey] as JObject;
            var enc = keepPassword && old != null ? (string)old["Pw"] ?? "" : Dpapi.Protect(password);
            all[docKey] = new JObject { ["User"] = user, ["Pw"] = enc, ["Doc"] = docName };
            _s.Set("MainAdmins", all);
            _s.Save();
        }

        public void RemoveMainAdmin(string docKey)
        {
            if (_s.GetToken("MainAdmins") is JObject all && all.Remove(docKey)) { _s.Set("MainAdmins", all); _s.Save(); }
        }

        // ---- Eigene Konten pro Verbindung (settings.ConnLogins["<Dokument>|<Verbindung>"] = { Preferred, Logins: [ { Id, Label, User, Pw } ] })
        public sealed class SavedLogin { public string Id, Label, User, PwEnc; }

        static string Key(ConnEntry c) => $"{c.DocKey}|{c.Id}";

        JObject Node(ConnEntry c, bool create)
        {
            var all = _s.GetToken("ConnLogins") as JObject;
            if (all == null) { if (!create) return null; all = new JObject(); _s.Set("ConnLogins", all); }
            var n = all[Key(c)] as JObject;
            if (n == null && create) { n = new JObject { ["Logins"] = new JArray() }; all[Key(c)] = n; }
            return n;
        }

        public System.Collections.Generic.List<SavedLogin> Saved(ConnEntry c)
        {
            var list = new System.Collections.Generic.List<SavedLogin>();
            if (Node(c, false)?["Logins"] is JArray a)
                foreach (var x in a) list.Add(new SavedLogin { Id = (string)x["Id"], Label = (string)x["Label"], User = (string)x["User"], PwEnc = (string)x["Pw"] });
            return list;
        }

        public SavedLogin AddSaved(ConnEntry c, string label, string user, string password)
        {
            var n = Node(c, true);
            var s = new SavedLogin { Id = Guid.NewGuid().ToString("N").Substring(0, 12), Label = string.IsNullOrWhiteSpace(label) ? user : label, User = user, PwEnc = Dpapi.Protect(password) };
            ((JArray)(n["Logins"] ?? (n["Logins"] = new JArray()))).Add(new JObject { ["Id"] = s.Id, ["Label"] = s.Label, ["User"] = s.User, ["Pw"] = s.PwEnc });
            n["Preferred"] = "saved:" + s.Id;
            _s.Save();
            return s;
        }

        public void RemoveSaved(ConnEntry c, string id)
        {
            var n = Node(c, false);
            if (!(n?["Logins"] is JArray a)) return;
            foreach (var x in a.ToArray()) if ((string)x["Id"] == id) x.Remove();
            if ((string)n["Preferred"] == "saved:" + id) n.Remove("Preferred");
            _s.Save();
        }

        public string Preferred(ConnEntry c) => (string)Node(c, false)?["Preferred"];

        public void SetPreferred(ConnEntry c, string tag)
        {
            var n = Node(c, true);
            n["Preferred"] = tag;
            _s.Save();
        }

        /// <summary>Konto zu einem Eintrag der Auswahl: Main | Assigned | None | saved:&lt;id&gt;; null, wenn nicht (mehr) vorhanden.</summary>
        public Login FromTag(ConnEntry c, string tag)
        {
            switch (tag)
            {
                case "Main":
                    var ma = GetMainAdmin(c.DocKey);
                    return ma == null ? null : new Login { Kind = "Main", User = ma.Value.User, Password = ma.Value.Password, Label = "Hauptadmin" };
                case "Assigned": return c.Cred == null ? null : Login.FromEntry(c.Cred, "Assigned");
                case "None": return Login.None();
            }
            if (tag != null && tag.StartsWith("saved:"))
            {
                var s = Saved(c).Find(x => x.Id == tag.Substring(6));
                if (s != null) return new Login { Kind = "Saved", User = s.User, Password = Dpapi.Unprotect(s.PwEnc), Label = s.Label };
            }
            return null;
        }

        /// <summary>Standard-Konto: zuletzt gewähltes Konto der Verbindung, sonst Hauptadmin bevorzugt (oder laut Einstellung das zugeordnete Credential).</summary>
        public Login Default(ConnEntry c)
        {
            var pref = FromTag(c, Preferred(c));
            if (pref != null) return pref;
            var ma = GetMainAdmin(c.DocKey);
            bool useMain = _s.GetString("DefaultLogin", "Main") == "Assigned" ? c.Cred == null && ma != null : ma != null;
            if (useMain) return new Login { Kind = "Main", User = ma.Value.User, Password = ma.Value.Password, Label = "Hauptadmin" };
            if (c.Cred != null) return Login.FromEntry(c.Cred, "Assigned");
            return Login.None();
        }
    }
}
