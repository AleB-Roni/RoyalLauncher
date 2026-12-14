using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RoyalLauncher.Core;

namespace RoyalLauncher.Royal
{
    public sealed class ServerLogin
    {
        public string Server;
        public int Port;
        public bool UseSsl;
        public string DestinationHost;
        public string User;
        public SecureString Password;
        public string Mfa;
        public int TimeoutSeconds = 60;
    }

    /// <summary>
    /// Zugriff auf Royal Server und Royal-Dokumente über die offiziellen Royal-PowerShell-Module (in-process, eigener Runspace).
    /// Alle Aufrufe laufen nacheinander im Hintergrund; die Oberfläche bleibt bedienbar.
    /// </summary>
    public sealed class RoyalBridge : IDisposable
    {
        Runspace _rs;
        readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        public string MfaCmd { get; private set; }
        public string MfaParam { get; private set; }
        public Type MfaType { get; private set; }
        public bool HasTimeout { get; private set; }
        public bool Ready => _rs != null && _rs.RunspaceStateInfo.State == RunspaceState.Opened;
        bool _perType;

        public static string AppDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFile(string name);

        // Aus dem Internet geladene ZIPs markieren jede Datei – .NET lädt die DLLs dann nicht (0x80131515)
        static void Unblock(string dir)
        {
            if (!Directory.Exists(dir)) return;
            try { foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) DeleteFile(f + ":Zone.Identifier"); } catch { }
        }

        public Task InitAsync() => Task.Run(() => Init());

        void Init()
        {
            var modules = Path.Combine(AppDir, "Modules");
            Unblock(modules);
            var path = Environment.GetEnvironmentVariable("PSModulePath") ?? "";
            if (Directory.Exists(modules) && !path.Split(';').Contains(modules, StringComparer.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable("PSModulePath", modules + ";" + path);

            var iss = InitialSessionState.CreateDefault();
            iss.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
            _rs = RunspaceFactory.CreateRunspace(iss);
            _rs.Open();
            Run(ps => ps.AddScript("[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; Import-Module RoyalServer.PowerShell, RoyalDocument.PowerShell -ErrorAction Stop"));

            // MFA (TOTP): bietet die Modulversion einen Parameter für den Code an?
            var mfa = new Regex("(?i)mfa|totp|otp|twofactor|2fa|secondfactor|multifactor|verificationcode|authcode");
            foreach (var name in new[] { "New-RoyalServerConfig", "Invoke-RoyalServerCommand" })
            {
                var ci = Run(ps => ps.AddCommand("Get-Command").AddParameter("Name", name)).Select(o => o.BaseObject).OfType<CommandInfo>().FirstOrDefault();
                if (ci == null) continue;
                if (name == "Invoke-RoyalServerCommand") HasTimeout = ci.Parameters.ContainsKey("Timeout");
                if (MfaParam == null)
                {
                    var hit = ci.Parameters.Values.FirstOrDefault(p => mfa.IsMatch(p.Name));
                    if (hit != null) { MfaCmd = name; MfaParam = hit.Name; MfaType = hit.ParameterType; }
                }
            }
            Log.Write($"Royal-Module geladen (MFA-Parameter: {(MfaParam ?? "keiner")}, Timeout-Parameter: {HasTimeout})");
        }

        Collection<PSObject> Run(Action<PowerShell> build, CancellationToken ct = default(CancellationToken))
        {
            using (var ps = PowerShell.Create())
            {
                ps.Runspace = _rs;
                build(ps);
                using (ct.Register(() => { try { ps.BeginStop(null, null); } catch { } }))
                {
                    var r = ps.Invoke();
                    ct.ThrowIfCancellationRequested();
                    if ((r == null || r.Count == 0) && ps.Streams.Error.Count > 0)
                    {
                        var er = ps.Streams.Error[0];
                        throw er.Exception ?? new Exception(er.ToString());
                    }
                    return r;
                }
            }
        }

        T Locked<T>(Func<T> f)
        {
            _gate.Wait();
            try { return f(); } finally { _gate.Release(); }
        }

        object MfaValue(string code)
        {
            if (MfaType == typeof(SecureString)) { var ss = new SecureString(); foreach (var c in code) ss.AppendChar(c); ss.MakeReadOnly(); return ss; }
            if (MfaType == typeof(int) || MfaType == typeof(long)) return long.Parse(code);
            return code;
        }

        // ---------------------------------------------------------------- Royal Server
        public Task<List<object>> ServerCommandAsync(ServerLogin l, string command, Hashtable args, CancellationToken ct) => Task.Run(() => Locked(() =>
        {
            if (!string.IsNullOrEmpty(l.Mfa) && MfaParam == null)
                throw new Exception("Die mitgelieferte Version von RoyalServer.PowerShell bietet keinen Parameter für einen MFA-Code an.\n\nFeld 'MFA-Code' leer lassen oder 'Lokale Datei…' verwenden.");
            var cred = new PSCredential(l.User, l.Password);
            var cfg = Run(ps =>
            {
                ps.AddCommand("New-RoyalServerConfig").AddParameter("Host", l.Server).AddParameter("UseSSL", l.UseSsl).AddParameter("Port", l.Port).AddParameter("Credential", cred);
                if (!string.IsNullOrEmpty(l.Mfa) && MfaCmd == "New-RoyalServerConfig") ps.AddParameter(MfaParam, MfaValue(l.Mfa));
            }, ct).FirstOrDefault();
            if (cfg == null) throw new Exception("New-RoyalServerConfig hat keine Konfiguration geliefert.");
            var dest = string.IsNullOrWhiteSpace(l.DestinationHost) ? l.Server : l.DestinationHost;
            var resp = Run(ps =>
            {
                ps.AddCommand("Invoke-RoyalServerCommand").AddParameter("RoyalServerConfig", cfg).AddParameter("ModuleID", "RoyalDocumentStore")
                  .AddParameter("Command", command).AddParameter("Arguments", args ?? new Hashtable()).AddParameter("DestinationHost", dest);
                if (HasTimeout) ps.AddParameter("Timeout", l.TimeoutSeconds * 1000);
                if (!string.IsNullOrEmpty(l.Mfa) && MfaCmd == "Invoke-RoyalServerCommand") ps.AddParameter(MfaParam, MfaValue(l.Mfa));
            }, ct).FirstOrDefault();
            if (resp == null) throw new Exception("Keine Antwort vom Royal Server erhalten.");
            return Rows(resp);
        }));

        static List<object> Rows(PSObject resp)
        {
            var responses = Props.Get(resp, "Responses");
            object r = null;
            if (responses is IEnumerable en && !(responses is string)) foreach (var x in en) { r = x; break; }
            else r = responses;
            if (r == null) throw new Exception("Leere Antwort vom Royal Server.");
            var err = Props.Str(r, "Error", "ErrorMessage", "Message");
            var result = Props.Get(r, "Result");
            var rows = result == null ? null : Props.Get(result, "Rows");
            var list = new List<object>();
            if (rows is IEnumerable re && !(rows is string)) foreach (var x in re) list.Add(x);
            if (list.Count == 0)
            {
                var msg = string.IsNullOrEmpty(err) ? "keine Zeilen" : err;
                if (Regex.IsMatch(msg, "(?i)mfa|multi.?factor|two.?factor|second factor|totp|otp|verification"))
                    throw new Exception("Royal Server verlangt einen (neuen) MFA-Code. Bitte aktuellen Code eintragen und erneut versuchen.\n\nServer: " + msg);
                throw new Exception("Royal Server lieferte keine Daten: " + msg);
            }
            return list;
        }

        public async Task<List<ServerDoc>> GetDocumentListAsync(ServerLogin l, CancellationToken ct)
        {
            var rows = await ServerCommandAsync(l, "GetDocumentList", new Hashtable(), ct);
            var docs = new List<ServerDoc>();
            foreach (var row in rows)
            {
                var id = Props.Str(row, "DocumentId", "DocumentID", "ID", "Id", "Guid");
                var name = Props.Str(row, "DocumentName", "Name", "Title", "DisplayName", "FileName");
                docs.Add(new ServerDoc { Id = id, Name = string.IsNullOrEmpty(name) ? id : name });
            }
            return docs.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public async Task<byte[]> LoadDocumentAsync(ServerLogin l, ServerDoc d, CancellationToken ct)
        {
            var rows = await ServerCommandAsync(l, "LoadDocument", new Hashtable { ["DocumentId"] = d.Id, ["DocumentName"] = d.Name }, ct);
            var content = Props.Str(rows[0], "DocumentContent", "Content", "Document");
            if (string.IsNullOrEmpty(content))
                throw new Exception($"Dokument '{d.Name}' hat keinen Inhalt geliefert.\n\nMögliche Ursachen: abgelaufene Anmeldung/MFA am Royal Server, fehlende Berechtigung oder das Dokument wird gerade gespeichert.");
            return Convert.FromBase64String(content);
        }

        // ---------------------------------------------------------------- Dokumente
        public Task<(object Store, object Doc)> OpenFileAsync(string path, SecureString docPassword) => Task.Run(() => Locked(() =>
        {
            var store = Run(ps => ps.AddCommand("New-RoyalStore").AddParameter("UserName", $"{Environment.UserDomainName}\\{Environment.UserName}")).FirstOrDefault();
            var doc = Run(ps =>
            {
                ps.AddCommand("Open-RoyalDocument").AddParameter("Store", store).AddParameter("FileName", path);
                if (docPassword != null && docPassword.Length > 0) ps.AddParameter("Password", docPassword);
            }).FirstOrDefault();
            if (doc == null) throw new Exception("Open-RoyalDocument hat kein Dokument zurückgegeben (Dokument-Passwort?).");
            return (store?.BaseObject, doc.BaseObject);
        }));

        public async Task<(object Store, object Doc)> OpenBytesAsync(byte[] bytes, SecureString docPassword)
        {
            // Das Royal-Modul liest nur Dateien: kurz im EFS-verschlüsselten Arbeitsordner ablegen, danach überschreiben und löschen
            var tmp = SecureFiles.NewTempFile(".rtsz", bytes);
            try { return await OpenFileAsync(tmp, docPassword); }
            finally { SecureFiles.Remove(tmp); }
        }

        public void CloseDocument(object doc)
        {
            if (doc == null || !Ready) return;
            try { Locked(() => Run(ps => ps.AddCommand("Close-RoyalDocument").AddParameter("Document", doc))); } catch { }
        }

        /// <summary>Kinder eines Ordners/Dokuments (nur innerhalb von <see cref="Batch"/> aufrufen).</summary>
        public List<object> ChildrenUnlocked(object folder)
        {
            var list = new List<object>();
            if (!_perType)
            {
                foreach (var o in Run(ps => ps.AddCommand("Get-RoyalObject").AddParameter("Folder", folder).AddParameter("ErrorAction", "SilentlyContinue")))
                    if (o?.BaseObject != null) list.Add(o.BaseObject);
                return list;
            }
            foreach (var t in TypeNames())
                foreach (var o in Run(ps => ps.AddCommand("Get-RoyalObject").AddParameter("Folder", folder).AddParameter("Type", t).AddParameter("ErrorAction", "SilentlyContinue")))
                    if (o?.BaseObject != null) list.Add(o.BaseObject);
            return list;
        }

        string[] _typeNames;
        string[] TypeNames()
        {
            if (_typeNames != null) return _typeNames;
            var ci = Run(ps => ps.AddCommand("Get-Command").AddParameter("Name", "Get-RoyalObject")).Select(o => o.BaseObject).OfType<CommandInfo>().FirstOrDefault();
            var pt = ci?.Parameters.ContainsKey("Type") == true ? ci.Parameters["Type"].ParameterType : null;
            if (pt != null) pt = Nullable.GetUnderlyingType(pt) ?? pt;
            _typeNames = pt != null && pt.IsEnum ? Enum.GetNames(pt) : new string[0];
            return _typeNames;
        }

        /// <summary>Mehrere Aufrufe am Stück (z. B. Indizieren) – im Hintergrund, exklusiv.</summary>
        public Task<T> Batch<T>(Func<T> work) => Task.Run(() => Locked(work));

        /// <summary>Für den Index: liefert Get-RoyalObject ohne -Type nichts, wird pro Objekttyp abgefragt.</summary>
        public void UsePerType(bool on) => _perType = on;

        public void Dispose()
        {
            try { _rs?.Close(); } catch { }
            try { _rs?.Dispose(); } catch { }
        }
    }
}
