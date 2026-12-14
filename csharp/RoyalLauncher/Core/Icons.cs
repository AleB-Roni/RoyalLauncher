using System.Collections.Generic;
using System.Text.RegularExpressions;
using RoyalLauncher.Royal;

namespace RoyalLauncher.Core
{
    /// <summary>Symbol-Katalog und automatische Zuordnung – wie in der PowerShell-Version (gleiche Schlüssel in settings.ConnIcons).</summary>
    public static class Icons
    {
        public sealed class IconDef { public string Key; public int Glyph; public string Label; public string Color; public string GlyphText => ((char)Glyph).ToString(); }
        public static readonly List<IconDef> Catalog = new List<IconDef>
        {
            new IconDef { Key = "dc", Glyph = 0xE77B, Label = "Domain Controller", Color = "#2563EB" },
            new IconDef { Key = "users", Glyph = 0xE716, Label = "Benutzer / Gruppen", Color = "#7C3AED" },
            new IconDef { Key = "admin", Glyph = 0xE7EF, Label = "Administration", Color = "#4F46E5" },
            new IconDef { Key = "mail", Glyph = 0xE715, Label = "Exchange / Mail", Color = "#0EA5E9" },
            new IconDef { Key = "rds", Glyph = 0xE7F4, Label = "Terminalserver / RDS", Color = "#0D9488" },
            new IconDef { Key = "server", Glyph = 0xE7F4, Label = "Server (allgemein)", Color = "#64748B" },
            new IconDef { Key = "client", Glyph = 0xE7F8, Label = "Client / Notebook", Color = "#64748B" },
            new IconDef { Key = "file", Glyph = 0xE8B7, Label = "Fileserver", Color = "#D97706" },
            new IconDef { Key = "docs", Glyph = 0xE8A5, Label = "Dokumente / DMS", Color = "#B45309" },
            new IconDef { Key = "db", Glyph = 0xE8F1, Label = "Datenbank / SQL", Color = "#9333EA" },
            new IconDef { Key = "web", Glyph = 0xE774, Label = "Webserver / Portal", Color = "#0284C7" },
            new IconDef { Key = "print", Glyph = 0xE749, Label = "Druckserver", Color = "#475569" },
            new IconDef { Key = "cloud", Glyph = 0xE753, Label = "Cloud / M365", Color = "#0EA5E9" },
            new IconDef { Key = "network", Glyph = 0xE839, Label = "Netzwerk / Switch", Color = "#16A34A" },
            new IconDef { Key = "wifi", Glyph = 0xE701, Label = "WLAN", Color = "#22C55E" },
            new IconDef { Key = "firewall", Glyph = 0xEA18, Label = "Firewall / Security", Color = "#DC2626" },
            new IconDef { Key = "pki", Glyph = 0xE72E, Label = "Zertifikate / PKI", Color = "#CA8A04" },
            new IconDef { Key = "key", Glyph = 0xE8D7, Label = "Schlüssel / Tresor", Color = "#D97706" },
            new IconDef { Key = "linux", Glyph = 0xE756, Label = "Linux / Konsole", Color = "#6B7280" },
            new IconDef { Key = "dev", Glyph = 0xE943, Label = "Entwicklung", Color = "#0891B2" },
            new IconDef { Key = "mgmt", Glyph = 0xE713, Label = "Hypervisor / Management", Color = "#4B5563" },
            new IconDef { Key = "phone", Glyph = 0xE717, Label = "Telefonie", Color = "#059669" },
            new IconDef { Key = "camera", Glyph = 0xE722, Label = "Kamera / NVR", Color = "#E11D48" },
            new IconDef { Key = "backup", Glyph = 0xE81C, Label = "Backup", Color = "#15803D" },
            new IconDef { Key = "sync", Glyph = 0xE895, Label = "Replikation / Sync", Color = "#0F766E" },
            new IconDef { Key = "finance", Glyph = 0xE8EF, Label = "Buchhaltung / DATEV", Color = "#65A30D" },
            new IconDef { Key = "chat", Glyph = 0xE8BD, Label = "Chat / Teams", Color = "#6366F1" },
            new IconDef { Key = "power", Glyph = 0xE7E8, Label = "USV / Strom", Color = "#F97316" },
            new IconDef { Key = "site", Glyph = 0xE80F, Label = "Standort / Filiale", Color = "#0369A1" },
            new IconDef { Key = "warn", Glyph = 0xE7BA, Label = "Achtung / Altsystem", Color = "#F59E0B" },
        };

        static readonly (string Key, Regex Rx)[] Rules =
        {
            ("dc", new Regex(@"(^|[^a-z])(a?dc|pdc|domaincontroller)\d*([^a-z]|$)|domain.?controller", RegexOptions.IgnoreCase)),
            ("mail", new Regex(@"exch|(^|[^a-z])(ex|mx)\d|mail|smtp|owa", RegexOptions.IgnoreCase)),
            ("db", new Regex(@"sql|(^|[^a-z])db\d|datenbank|database|oracle|mariadb|postgres", RegexOptions.IgnoreCase)),
            ("rds", new Regex(@"(^|[^a-z])(rds|rdsh|rdgw|ts)\d*([^a-z]|$)|terminal|citrix|(^|[^a-z])ctx|xenapp|avd", RegexOptions.IgnoreCase)),
            ("file", new Regex(@"(^|[^a-z])(fs|nas|dfs)\d*([^a-z]|$)|file|datei|synology|qnap", RegexOptions.IgnoreCase)),
            ("print", new Regex(@"print|(^|[^a-z])prn|drucker", RegexOptions.IgnoreCase)),
            ("firewall", new Regex(@"(^|[^a-z])fw\d*([^a-z]|$)|firewall|sophos|fortigate|pfsense|opnsense|utm|watchguard", RegexOptions.IgnoreCase)),
            ("backup", new Regex(@"backup|veeam|(^|[^a-z])bkp|sicherung", RegexOptions.IgnoreCase)),
            ("camera", new Regex(@"nvr|frigate|kamera|camera|(^|[^a-z])cam\d*([^a-z]|$)|video", RegexOptions.IgnoreCase)),
            ("phone", new Regex(@"(^|[^a-z])tel|pbx|3cx|voip|starface|telefon", RegexOptions.IgnoreCase)),
            ("finance", new Regex(@"datev|lexware|finanz|buchhaltung", RegexOptions.IgnoreCase)),
            ("pki", new Regex(@"(^|[^a-z])(ca|pki)\d*([^a-z]|$)|cert|zertifikat", RegexOptions.IgnoreCase)),
            ("mgmt", new Regex(@"esx|vcenter|hyper-?v|(^|[^a-z])hv\d|proxmox|(^|[^a-z])pve|idrac|ilo|ipmi|xclarity", RegexOptions.IgnoreCase)),
            ("network", new Regex(@"(^|[^a-z])(sw|core)\d*([^a-z]|$)|switch|router|unifi|meraki|aruba", RegexOptions.IgnoreCase)),
            ("cloud", new Regex(@"azure|m365|office365|entra|intune|sharepoint", RegexOptions.IgnoreCase)),
            ("docs", new Regex(@"dms|elo|docuware|d\.velop|archiv", RegexOptions.IgnoreCase)),
            ("power", new Regex(@"usv|ups|apc", RegexOptions.IgnoreCase)),
        };

        public static IconDef Get(string key) => Catalog.Find(i => i.Key == key) ?? Catalog.Find(i => i.Key == "server");

        public static string AutoKey(ConnEntry c)
        {
            var txt = ((c.Name ?? "") + " " + (c.Host ?? "")).ToLowerInvariant();
            foreach (var r in Rules) if (r.Rx.IsMatch(txt)) return r.Key;
            return c.Proto == "SSH" ? "linux" : c.Proto == "Web" ? "web" : "server";
        }
    }
}
