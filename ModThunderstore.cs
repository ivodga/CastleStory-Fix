// Castle Story Fix - Mod Manager : paquets au format Thunderstore (r2modman, Gale, Thunderstore Mod Manager).
//
// Un manifest.json qui a « version_number » est un manifeste Thunderstore : name, version_number, website_url,
// description, dependencies ["Auteur-Nom-1.2.3", …]. Le paquet est installé dans plugins\Auteur-Nom\ : son id est
// ce nom de dossier. Il est relié à son plugin BepInEx (GUID) une fois les plugins chargés (Link) : le plugin dont la
// DLL est dans le dossier du paquet. Une dépendance « Auteur-Nom » est alors satisfaite par ce plugin ; la dépendance
// au pack BepInEx (BepInEx-BepInExPack) est toujours satisfaite. icon.png sert d'aperçu (si pas de preview.png) et
// README.md de texte long dans la fiche du mod.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;

namespace CastleStoryFix
{
    static class Thunderstore
    {
        internal static bool Linked;
        // id Thunderstore (« Auteur-Nom ») -> GUID du plugin BepInEx
        static readonly Dictionary<string, string> alias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static Manifest Read(JObject j, string file)
        {
            string folder = Path.GetDirectoryName(file);
            string name = (string)j["name"] ?? Path.GetFileName(folder);
            string id = IdOf(folder, name);
            string author = id.IndexOf('-') > 0 ? id.Substring(0, id.IndexOf('-')) : "";
            var m = new Manifest
            {
                Id = id, Name = name.Replace('_', ' '), Version = (string)j["version_number"] ?? "", Author = author,
                Description = (string)j["description"] ?? "", Website = (string)j["website_url"] ?? "",
                Multiplayer = "shared", Folder = folder, File = file, Thunderstore = true,
            };
            m.Details = Readme(folder);
            JToken deps = j["dependencies"];
            if (deps != null && deps.Type == JTokenType.Array)
                foreach (JToken t in deps)
                {
                    string s = t.Type == JTokenType.String ? (string)t : null;
                    if (string.IsNullOrEmpty(s)) continue;
                    Dep d = ParseDep(s);
                    if (d != null) m.Requires.Add(d);
                }
            return m;
        }

        // id du paquet : nom du dossier « Auteur-Nom » (r2modman ; « -1.2.3 » final retiré, dossier d'un zip), sinon le nom
        internal static string IdOf(string folder, string name)
        {
            string dir = string.IsNullOrEmpty(folder) ? "" : Path.GetFileName(folder.TrimEnd('\\', '/'));
            int last = dir.LastIndexOf('-');
            if (last > 0 && last < dir.Length - 1 && char.IsDigit(dir[last + 1]) && dir.IndexOf('-') < last) dir = dir.Substring(0, last);
            return dir.IndexOf('-') > 0 ? dir : (name ?? dir);
        }

        // paquet déjà installé de même id (mise à jour par « Ajouter (.zip) »), sinon null
        internal static Manifest Find(string id)
        {
            foreach (Manifest m in Manifests.ById.Values)
                if (m.Thunderstore && string.Equals(IdOf(m.Folder, m.Name), id, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }

        // « Auteur-Nom-1.2.3 » -> id « Auteur-Nom », version minimale 1.2.3 ; le pack BepInEx est ignoré (toujours là)
        static Dep ParseDep(string s)
        {
            int last = s.LastIndexOf('-');
            string id = s, min = "";
            if (last > 0 && last < s.Length - 1 && char.IsDigit(s[last + 1])) { id = s.Substring(0, last); min = s.Substring(last + 1); }
            if (id.StartsWith("BepInEx-BepInExPack", StringComparison.OrdinalIgnoreCase)) return null;
            int dash = id.IndexOf('-');
            string shown = (dash > 0 ? id.Substring(dash + 1) : id).Replace('_', ' ');
            return new Dep { Id = id, Min = min, Name = shown };
        }

        // README.md du paquet, en texte simple (titres, liens et images retirés), limité pour la fiche
        static string Readme(string folder)
        {
            try
            {
                string p = Path.Combine(folder, "README.md");
                if (!File.Exists(p)) return "";
                var sb = new StringBuilder();
                foreach (string raw in File.ReadAllLines(p, Encoding.UTF8))
                {
                    string l = raw.Trim();
                    if (l.StartsWith("![")) continue;                       // images
                    l = l.TrimStart('#', ' ').Replace("**", "").Replace("__", "").Replace("`", "");
                    // [texte](lien) -> texte
                    int a;
                    while ((a = l.IndexOf("](")) > 0)
                    {
                        int o = l.LastIndexOf('[', a), c = l.IndexOf(')', a);
                        if (o < 0 || c < 0) break;
                        l = l.Substring(0, o) + l.Substring(o + 1, a - o - 1) + l.Substring(c + 1);
                    }
                    sb.Append(l).Append('\n');
                    if (sb.Length > 1500) { sb.Append("…"); break; }
                }
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        // Une fois les plugins chargés : chaque paquet Thunderstore est relié au plugin dont la DLL est dans son dossier.
        internal static void Link()
        {
            if (Linked) return;
            Linked = true;
            alias.Clear();
            var ts = new List<Manifest>();
            foreach (Manifest m in Manifests.ById.Values) if (m.Thunderstore) ts.Add(m);
            foreach (Manifest m in ts)
            {
                string dir;
                try { dir = Path.GetFullPath(m.Folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; } catch { continue; }
                foreach (var kv in Chainloader.PluginInfos)
                {
                    PluginInfo info = kv.Value;
                    if (info == null || string.IsNullOrEmpty(info.Location)) continue;
                    string loc;
                    try { loc = Path.GetFullPath(info.Location); } catch { continue; }
                    if (!loc.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                    string guid = info.Metadata.GUID;
                    if (Manifests.ById.ContainsKey(guid)) break;   // le plugin a déjà son propre manifeste
                    alias[m.Id] = guid;
                    Manifests.ById.Remove(m.Id);
                    m.Id = guid;                                    // une seule entrée : celle du plugin
                    Manifests.ById[guid] = m;
                    break;
                }
            }
        }

        // id à chercher : GUID du plugin pour un id Thunderstore relié (« Auteur-Nom »), sinon l'id tel quel
        internal static string Resolve(string id)
        {
            string g;
            if (id == null) return null;   // avant Link (plugins pas tous chargés) : id tel quel
            return alias.TryGetValue(id, out g) ? g : id;
        }

        // aperçu : preview.png, sinon icon.png (paquets Thunderstore)
        internal static string Preview(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            string p = Path.Combine(folder, "preview.png");
            if (File.Exists(p)) return p;
            p = Path.Combine(folder, "icon.png");
            return File.Exists(p) ? p : null;
        }
    }
}
