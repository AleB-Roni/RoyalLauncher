using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RoyalLauncher.Core;
using RoyalLauncher.Dialogs;
using RoyalLauncher.Royal;
using RoyalLauncher.Wartung;

namespace RoyalLauncher
{
    /// <summary>
    /// Wartungsfenster: Befehle des Wartungstools (hello, match, docs, loadDoc, open, openHost, loadCustomer, openUrl)
    /// und die automatische Zuordnung der Geräte zu Royal-Verbindungen – wie in der PowerShell-Version.
    /// </summary>
    public partial class MainWindow
    {
        WartungWindow _wartung;

        void OpenWartung()
        {
            if (_wartung != null)
            {
                if (_wartung.WindowState == WindowState.Minimized) _wartung.WindowState = WindowState.Normal;
                _wartung.Activate();
                return;
            }
            var dir = WartungWindow.FindDir();
            if (dir == null) { ShowError("Das Wartungstool ist nicht vollständig installiert.\n\nNeben RoyalLauncher.exe wird der Ordner 'wartung' aus dem ZIP benötigt."); return; }
            try
            {
                _wartung = new WartungWindow(dir, OnWartungMessage) { Icon = Icon };
                _wartung.Closed += (s, e) => { _wartung = null; _wstate = null; UpdateWartPanel(); };
                _wartung.Show();
            }
            catch (Exception ex) { _wartung = null; ShowError("Das Wartungsfenster konnte nicht erstellt werden:\n\n" + Log.Inner(ex) + "\n\nIst die Microsoft Edge WebView2 Runtime installiert?"); }
        }

        /// <summary>Wartungstool informieren, dass sich die geladenen Dokumente geändert haben (es ordnet dann neu zu).</summary>
        void NotifyWartungDocs() => _wartung?.Post(new JObject { ["event"] = "docs", ["loaded"] = _docs.Count }.ToString(Formatting.None));

        // ---------------------------------------------------------------- Zuordnung Gerät ↔ Royal-Verbindung
        // "FW-01 (Sophos)" -> "fw01sophos"
        static string MatchKey(string text) => Regex.Replace((text ?? "").ToLowerInvariant(), "[^a-z0-9äöüß]", "");

        // Host ohne Protokoll/Port/Pfad; bei Namen nur der erste Teil (fw01.kunde.local -> fw01), IP-Adressen bleiben ganz
        static string HostKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var h = Launch.ExternalLauncher.SplitHostPort(value, 0).Host.ToLowerInvariant();
            if (Regex.IsMatch(h, @"^\d{1,3}(\.\d{1,3}){3}$")) return h;
            return MatchKey(h.Split('.')[0]);
        }

        static string ConnKey(ConnEntry c) => $"{c.DocKey}|{c.Id}";

        static bool NameFits(string docName, string ck)
        {
            var dk = MatchKey((docName ?? "").Split('\\', '/').Last());
            return dk != "" && (dk == ck || dk.Contains(ck) || (dk.Length >= 3 && ck.Contains(dk)));
        }

        // Dokumente (Kunden), deren Name zum Kundennamen im Wartungstool passt
        List<string> CustomerDocKeys(string customer)
        {
            var ck = MatchKey(customer);
            if (ck.Length < 2) return new List<string>();
            return _docs.Values.Where(d => NameFits(d.Name, ck)).Select(d => d.Key).ToList();
        }

        Favorite CustomerFavorite(string customer)
        {
            var ck = MatchKey(customer);
            return ck.Length < 2 ? null : _favs.All().FirstOrDefault(f => NameFits(f.Name, ck));
        }

        // Punktzahl, wie gut eine Royal-Verbindung zu einem Gerät passt (0 = gar nicht)
        static int MatchScore(ConnEntry c, string devKey, List<string> hostKeys)
        {
            var nk = MatchKey(c.Name);
            var hk = HostKey(c.Host);
            if (devKey != "" && nk == devKey) return 100;
            if (devKey != "" && hk != "" && hk == devKey) return 95;
            if (hk != "" && hostKeys.Contains(hk)) return 90;
            if (devKey.Length >= 3)
            {
                // Gerätename als eigenes Wort im Verbindungsnamen ("FW01 - Sophos XG")
                var words = Regex.Split((c.Name ?? "").ToLowerInvariant(), "[^a-z0-9äöüß]+").Where(w => w != "");
                if (words.Contains(devKey)) return 80;
                if (nk.StartsWith(devKey) || (nk.Length >= 3 && devKey.StartsWith(nk))) return 70;
                if (nk.Contains(devKey) || (hk != "" && hk.Contains(devKey))) return 55;
            }
            return 0;
        }

        JObject FindWartungMatches(string customer, JArray devices, string docKey)
        {
            var all = _docs.Values.SelectMany(d => d.Conns).ToList();
            var needsLoad = "";
            List<string> custKeys;
            if (!string.IsNullOrEmpty(docKey))
            {
                // fest verknüpftes Kundendokument: nur dort suchen (ggf. erst laden)
                custKeys = new List<string> { docKey };
                if (!_docs.ContainsKey(docKey)) needsLoad = docKey;
            }
            else custKeys = CustomerDocKeys(customer);
            // Gibt es ein passendes Kundendokument, wird nur dort gesucht – sonst in allen geladenen
            var pool = custKeys.Count > 0 ? all.Where(c => custKeys.Contains(c.DocKey)).ToList() : all;
            var fav = custKeys.Count == 0 ? CustomerFavorite(customer) : null;
            var result = new JArray();
            foreach (var d in devices ?? new JArray())
            {
                var dk = MatchKey((string)d["name"]);
                var hks = new[] { HostKey((string)d["rdp"]), HostKey((string)d["link"]) }.Where(x => x != "").ToList();
                var hits = new List<(int Score, ConnEntry C)>();
                foreach (var c in pool)
                {
                    var sc = MatchScore(c, dk, hks);
                    if (sc <= 0) continue;
                    if (c.Proto == "RDP" || c.Proto == "SSH" || c.Proto == "Web") sc += 2;
                    hits.Add((sc, c));
                }
                // im Wartungstool selbst zugewiesene Royal-Verbindung: immer an erster Stelle (auch außerhalb des Kundendokuments)
                var pin = (string)d["pin"];
                if (!string.IsNullOrEmpty(pin))
                {
                    hits.RemoveAll(h => ConnKey(h.C) == pin);
                    var pc = all.FirstOrDefault(c => ConnKey(c) == pin);
                    if (pc != null) hits.Add((200, pc));
                }
                var matches = new JArray(hits.OrderByDescending(h => h.Score).ThenBy(h => h.C.Name, StringComparer.CurrentCultureIgnoreCase).Take(6).Select(h => new JObject
                {
                    ["key"] = ConnKey(h.C), ["name"] = h.C.Name, ["proto"] = h.C.Proto, ["typ"] = h.C.Typ, ["host"] = h.C.Host,
                    ["doc"] = h.C.DocName, ["path"] = h.C.Path, ["user"] = h.C.Username, ["score"] = h.Score,
                    ["canStart"] = (h.C.Proto == "RDP" || h.C.Proto == "SSH" || h.C.Proto == "Web") && !string.IsNullOrEmpty(h.C.Host),
                }));
                result.Add(new JObject { ["name"] = (string)d["name"], ["matches"] = matches });
            }
            return new JObject
            {
                ["devices"] = result,
                ["docs"] = new JArray(custKeys.Where(_docs.ContainsKey).Select(k => _docs[k].Name)),
                ["loaded"] = _docs.Count,
                ["favorite"] = fav?.Name ?? "",
                ["favKey"] = fav?.Key ?? "",
                ["needsLoad"] = needsLoad,
            };
        }

        // Verbindungen zum Selbst-Zuweisen im Wartungstool: Kundendokument(e), sonst alle geladenen; Suche über alle Felder
        JArray WartungConns(string q, string cust, string docKey)
        {
            var keys = !string.IsNullOrEmpty(docKey) && _docs.ContainsKey(docKey) ? new List<string> { docKey } : CustomerDocKeys(cust);
            var pool = _docs.Values.Where(d => keys.Count == 0 || keys.Contains(d.Key)).SelectMany(d => d.Conns);
            var terms = (q ?? "").ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var list = pool.Where(c => terms.All(t => (c.SearchAll ?? (c.Name + " " + c.Host)).ToLowerInvariant().Contains(t)))
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Take(80);
            return new JArray(list.Select(c => new JObject
            {
                ["key"] = ConnKey(c), ["name"] = c.Name, ["proto"] = c.Proto, ["typ"] = c.Typ, ["host"] = c.Host,
                ["doc"] = c.DocShort, ["path"] = c.Path, ["user"] = c.Username,
                ["canStart"] = (c.Proto == "RDP" || c.Proto == "SSH" || c.Proto == "Web") && !string.IsNullOrEmpty(c.Host),
            }));
        }

        // Alle Royal-Dokumente, die man einem Kunden zuordnen kann: Favoriten, Dokumentliste des Royal Servers, geöffnete
        JArray WartungDocs()
        {
            var list = new Dictionary<string, JObject>();
            foreach (var f in _favs.All()) list[f.Key] = new JObject { ["key"] = f.Key, ["name"] = f.Name, ["fav"] = true };
            if (CmbDoc.ItemsSource is IEnumerable<ServerDoc> srv)
                foreach (var d in srv) { var k = "srv:" + d.Id; if (!list.ContainsKey(k)) list[k] = new JObject { ["key"] = k, ["name"] = d.Name, ["fav"] = false }; }
            foreach (var d in _docs.Values) if (!list.ContainsKey(d.Key)) list[d.Key] = new JObject { ["key"] = d.Key, ["name"] = d.Name, ["fav"] = false };
            foreach (var kv in list) kv.Value["loaded"] = _docs.ContainsKey(kv.Key);
            return new JArray(list.Values.OrderBy(o => (string)o["name"], StringComparer.CurrentCultureIgnoreCase));
        }

        // Royal-Dokument laden (Favorit, Royal-Server-Dokument oder bereits geöffnet)
        string OpenWartungDoc(string key, string name)
        {
            if (_docs.ContainsKey(key)) return "loaded";
            var fav = _favs.Get(key);
            if (fav == null && key.StartsWith("srv:")) fav = new Favorite { Key = key, Name = name, Source = "srv", Id = key.Substring(4) };
            if (fav == null) throw new Exception($"Dokument '{name}' ist weder Kunde noch auf dem Royal Server bekannt. Bitte einmal im Launcher öffnen.");
            _ = OpenFavorite(fav);
            return "loading";
        }

        // ---------------------------------------------------------------- Nachrichten des Wartungstools
        void OnWartungMessage(WartungWindow w, string json)
        {
            JObject m;
            try { m = JObject.Parse(json); } catch { return; }
            var cmd = (string)m["cmd"];
            if (string.IsNullOrEmpty(cmd)) return;
            // Stand der laufenden Wartung (ohne Antwort) – für das Wartungs-Panel in den Sitzungen
            if (cmd == "wstate") { OnWartState(m["state"] as JObject); return; }
            // Aus dem Panel angestoßen: Dialoge (Kontoauswahl) über dem Hauptfenster zeigen
            Window owner = (bool?)m["panel"] == true ? (Window)this : w;
            var reply = new JObject { ["id"] = m["id"], ["ok"] = true, ["data"] = null, ["error"] = "" };
            try
            {
                switch (cmd)
                {
                    case "hello": reply["data"] = new JObject { ["version"] = Version, ["loaded"] = _docs.Count, ["features"] = new JArray("wstate", "webTab", "devOpen", "assign") }; break;
                    case "match": reply["data"] = FindWartungMatches((string)m["cust"], m["devices"] as JArray, (string)m["docKey"]); break;
                    case "docs": reply["data"] = WartungDocs(); break;
                    case "conns": reply["data"] = WartungConns((string)m["q"], (string)m["cust"], (string)m["docKey"]); break;
                    case "loadDoc": reply["data"] = OpenWartungDoc((string)m["key"], (string)m["name"]); break;
                    case "open":
                    {
                        var key = (string)m["key"];
                        var c = _docs.Values.SelectMany(d => d.Conns).FirstOrDefault(x => ConnKey(x) == key) ?? throw new Exception("Verbindung nicht (mehr) geladen.");
                        _pendingWart = WartFromMessage(m);
                        reply["data"] = StartFromWartung(owner, c, (bool?)m["choose"] == true);
                        break;
                    }
                    case "openHost":
                    {
                        // RDP-Ziele, die im Wartungstool selbst gepflegt sind: passende Royal-Verbindung bevorzugen
                        var host = (string)m["host"] ?? "";
                        var hk = HostKey(host);
                        var proto = (string)m["proto"] == "SSH" ? "SSH" : "RDP";
                        _pendingWart = WartFromMessage(m);
                        var c = _docs.Values.SelectMany(d => d.Conns).FirstOrDefault(x => x.Proto == proto && hk != "" && HostKey(x.Host) == hk);
                        if (c == null)
                        {
                            // Kein Royal-Eintrag: Anmeldung aus dem Dokument des Kunden anbieten
                            var docKey = (string)m["docKey"];
                            if (string.IsNullOrEmpty(docKey)) docKey = CustomerDocKeys((string)m["cust"]).FirstOrDefault() ?? _doc?.Key;
                            var label = (string)m["label"];
                            c = new ConnEntry { Name = string.IsNullOrEmpty(label) ? host : label, Host = host, Proto = proto, Typ = proto, DocKey = docKey, CredVia = "", Path = "", DocName = docKey != null && _docs.ContainsKey(docKey) ? _docs[docKey].Name : "" };
                            Decorate(c, _settings.ConnFavs);
                            if ((bool?)m["choose"] != true && !_settings.AskLoginOnConnect)
                            {
                                var ma = _logins.GetMainAdmin(docKey);
                                var user = (string)m["user"];
                                var login = ma != null && string.IsNullOrEmpty(user)
                                    ? new Login { Kind = "Main", User = ma.Value.User, Password = ma.Value.Password, Label = "Hauptadmin" }
                                    : new Login { Kind = "None", User = user ?? "", Password = "", Label = "aus dem Wartungstool" };
                                StartConnection(c, login, false, owner);
                                reply["data"] = true;
                                break;
                            }
                        }
                        reply["data"] = StartFromWartung(owner, c, (bool?)m["choose"] == true);
                        break;
                    }
                    case "loadCustomer":
                    {
                        var f = CustomerFavorite((string)m["cust"]) ?? throw new Exception($"Kein Kunde für '{m["cust"]}' gefunden.");
                        _ = OpenFavorite(f);
                        reply["data"] = f.Name;
                        break;
                    }
                    case "openUrl":
                    {
                        var url = ToWebUrl((string)m["url"]);
                        if ((bool?)m["tab"] != true || url == null || !_settings.GetBool("WebEmbedded", true)) { WartungWindow.ExternalLink((string)m["url"]); reply["data"] = true; break; }
                        _pendingWart = WartFromMessage(m);
                        // gibt es eine Royal-Web-Verbindung zum selben Host, deren Anmeldung verwenden
                        var hk = HostKey(url);
                        var rc = _docs.Values.SelectMany(d => d.Conns).FirstOrDefault(x => x.Proto == "Web" && hk != "" && HostKey(x.Host) == hk);
                        var docKey = (string)m["docKey"];
                        if (string.IsNullOrEmpty(docKey)) docKey = CustomerDocKeys((string)m["cust"]).FirstOrDefault() ?? _doc?.Key;
                        var c = new ConnEntry { Name = (string)m["name"] ?? url, Host = url, Proto = "Web", Typ = "Web", DocKey = rc?.DocKey ?? docKey, Id = rc?.Id, CredVia = rc?.CredVia ?? "", CredName = rc?.CredName,
                            Username = rc?.Username, Path = rc?.Path ?? "", DocName = rc?.DocName ?? (docKey != null && _docs.ContainsKey(docKey) ? _docs[docKey].Name : "") };
                        Decorate(c, _settings.ConnFavs);
                        var login = rc != null ? _logins.Default(rc) : Login.None();
                        OpenWebSession(c, login, url);
                        reply["data"] = true;
                        break;
                    }
                    default: throw new Exception("Unbekannter Befehl: " + cmd);
                }
            }
            catch (Exception ex)
            {
                _pendingWart = null;
                reply["ok"] = false;
                reply["error"] = Log.Inner(ex);
                Log.Write($"Wartung ({cmd}): {Log.Inner(ex)}");
            }
            _pendingWart = null;
            w.Post(reply.ToString(Formatting.None));
        }

        bool StartFromWartung(Window owner, ConnEntry c, bool choose)
        {
            if (c.Proto != "RDP" && c.Proto != "SSH" && c.Proto != "Web") throw new Exception($"Verbindungstyp '{c.Typ}' kann nicht direkt gestartet werden.");
            return StartConnection(c, choose ? null : _logins.Default(c), choose, owner);
        }
    }
}
