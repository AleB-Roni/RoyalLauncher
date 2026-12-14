using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RoyalLauncher.Core;

namespace RoyalLauncher.Royal
{
    /// <summary>Eigene Gruppe (persönliche Anordnung pro Dokument – das Royal-Dokument selbst bleibt unverändert).</summary>
    public sealed class GroupModel
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name;
        public List<string> Items = new List<string>();      // Verbindungs-IDs
        public List<GroupModel> Groups = new List<GroupModel>();
        public bool Expanded = true;

        public IEnumerable<string> AllConnIds() => Items.Concat(Groups.SelectMany(g => g.AllConnIds()));
        public IEnumerable<GroupModel> Descendants() => Groups.Concat(Groups.SelectMany(g => g.Descendants()));
    }

    /// <summary>settings.Layouts[&lt;Dokument&gt;] = { Doc, Groups: [...] } – gleiches Format wie die PowerShell-Version.</summary>
    public sealed class GroupLayout
    {
        public string DocKey;
        public List<GroupModel> Groups = new List<GroupModel>();

        static List<JToken> AsList(JToken t) => t is JArray a ? a.ToList() : t is JObject ? new List<JToken> { t } : new List<JToken>();

        static GroupModel Parse(JToken t)
        {
            var g = new GroupModel { Id = (string)t["Id"] ?? Guid.NewGuid().ToString("N"), Name = (string)t["Name"] ?? "Gruppe", Expanded = t["Expanded"]?.Type == JTokenType.Boolean ? (bool)t["Expanded"] : true };
            var items = t["Items"];
            if (items is JArray ia) g.Items.AddRange(ia.Select(x => (string)x).Where(x => !string.IsNullOrEmpty(x)));
            else if (items?.Type == JTokenType.String) g.Items.Add((string)items);
            foreach (var c in AsList(t["Groups"])) if (c is JObject) g.Groups.Add(Parse(c));
            return g;
        }

        static JObject ToJson(GroupModel g) => new JObject
        {
            ["Id"] = g.Id, ["Name"] = g.Name, ["Items"] = new JArray(g.Items.ToArray()),
            ["Groups"] = new JArray(g.Groups.Select(ToJson)), ["Expanded"] = g.Expanded,
        };

        public static GroupLayout Load(AppSettings s, string docKey)
        {
            var l = new GroupLayout { DocKey = docKey };
            if (s.GetToken("Layouts") is JObject all && all[docKey] is JObject doc)
                foreach (var g in AsList(doc["Groups"])) if (g is JObject) l.Groups.Add(Parse(g));
            return l;
        }

        public void Save(AppSettings s, string docName)
        {
            var all = s.GetToken("Layouts") as JObject ?? new JObject();
            all[DocKey] = new JObject { ["Doc"] = docName, ["Groups"] = new JArray(Groups.Select(ToJson)) };
            s.Set("Layouts", all);
            s.Save();
        }

        public IEnumerable<GroupModel> AllGroups() => Groups.Concat(Groups.SelectMany(g => g.Descendants()));
        public GroupModel Find(string id) => AllGroups().FirstOrDefault(g => g.Id == id);
        public List<GroupModel> ContainerOf(GroupModel g) => Groups.Contains(g) ? Groups : AllGroups().FirstOrDefault(p => p.Groups.Contains(g))?.Groups;
        public GroupModel GroupOfConn(string connId) => AllGroups().FirstOrDefault(g => g.Items.Contains(connId));
        public HashSet<string> GroupedIds() => new HashSet<string>(Groups.SelectMany(g => g.AllConnIds()));

        public void RemoveConn(string connId) { foreach (var g in AllGroups()) g.Items.Remove(connId); }

        /// <summary>Alle Gruppen mit Einrückung für Menüs ("A › B").</summary>
        public IEnumerable<(GroupModel Group, string Path)> Flat()
        {
            IEnumerable<(GroupModel, string)> Walk(List<GroupModel> list, string prefix)
            {
                foreach (var g in list)
                {
                    var p = prefix == "" ? g.Name : prefix + " › " + g.Name;
                    yield return (g, p);
                    foreach (var x in Walk(g.Groups, p)) yield return x;
                }
            }
            return Walk(Groups, "");
        }
    }
}
