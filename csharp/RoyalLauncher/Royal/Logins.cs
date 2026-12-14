using System;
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

        /// <summary>Standard-Konto: Hauptadmin bevorzugt (oder laut Einstellung das zugeordnete Credential).</summary>
        public Login Default(ConnEntry c)
        {
            var ma = GetMainAdmin(c.DocKey);
            bool useMain = _s.GetString("DefaultLogin", "Main") == "Assigned" ? c.Cred == null && ma != null : ma != null;
            if (useMain) return new Login { Kind = "Main", User = ma.Value.User, Password = ma.Value.Password, Label = "Hauptadmin" };
            if (c.Cred != null) return Login.FromEntry(c.Cred, "Assigned");
            return Login.None();
        }
    }
}
