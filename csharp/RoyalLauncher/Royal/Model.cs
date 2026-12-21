using System.Collections.Generic;
using System.Linq;

namespace RoyalLauncher.Royal
{
    public sealed class ServerDoc
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public override string ToString() => Name;
    }

    public sealed class Usage
    {
        public string Name { get; set; }
        public string Typ { get; set; }
        public string Host { get; set; }
        public string Pfad { get; set; }
        public string Via { get; set; }
    }

    /// <summary>Credential (eigenes Objekt) oder Inline-Anmeldung einer Verbindung/eines Ordners.</summary>
    public sealed class CredEntry
    {
        public string Kind { get; set; }            // Credential | Inline
        public string Name { get; set; }
        public string Username { get; set; }
        public string Path { get; set; }
        public string Description { get; set; }
        public string Url { get; set; }
        public string HasPassword { get; set; }
        public int UsageCount { get; set; }
        public List<Usage> Usages { get; } = new List<Usage>();
        public object Source { get; set; }
        public string PwProp { get; set; }
        public string SearchAll { get; set; }
        public string DocKey { get; set; }
        public string DocName { get; set; }

        public string DocShort => (DocName ?? "").Split('\\', '/').LastOrDefault() ?? "";

        public string GetPassword() => Props.Plain(Props.Get(Source, PwProp));

        /// <summary>TOTP-Geheimnis (falls im Credential hinterlegt) – nur im Arbeitsspeicher.</summary>
        public Core.TotpSpec Totp { get; set; }
        public bool HasTotp => Totp != null;
        public string TotpMark => Totp != null ? "ja" : "";
    }

    public sealed class ConnEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Proto { get; set; }           // RDP | SSH | Web | VNC | Andere
        public string Typ { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string Path { get; set; }
        public string Description { get; set; }
        public CredEntry Cred { get; set; }
        public string Username { get; set; }
        public string CredName { get; set; }
        public string CredVia { get; set; }
        public object Source { get; set; }
        public string SearchAll { get; set; }
        public string DocKey { get; set; }
        public string DocName { get; set; }
        // ---- Darstellung (Symbol, Favorit) – wird von der Oberfläche gesetzt
        public string IconKey { get; set; }
        public string IconLabel { get; set; }
        public string IconGlyph { get; set; }
        public System.Windows.Media.Brush IconBrush { get; set; }
        public System.Windows.Media.Brush IconBg { get; set; }
        public bool IsFav { get; set; }
        public string StarGlyph => IsFav ? "\uE735" : "\uE734";
        public double StarOpacity => IsFav ? 1.0 : 0.3;
        public string DocShort => (DocName ?? "").Split('\\', '/').LastOrDefault() ?? "";

        public string ProtoGlyph => Proto == "RDP" ? "" : Proto == "SSH" ? "" : Proto == "Web" ? "" : "";
    }

    public sealed class DocIndex
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public object Doc { get; set; }
        public object Store { get; set; }
        public List<CredEntry> Creds { get; } = new List<CredEntry>();
        public List<ConnEntry> Conns { get; } = new List<ConnEntry>();
        public byte[] ProtectedBytes { get; set; }   // Server-Dokument, DPAPI-geschützt (gleiches Format wie der Zwischenspeicher)
        public string DocPwEnc { get; set; } = "";   // Dokument-Passwort, DPAPI (Hex)
        public string Source { get; set; } = "";
        public System.DateTime LoadedAt { get; set; } = System.DateTime.Now;
        public int ObjectCount { get; set; }
        public long IndexMs { get; set; }
    }
}
