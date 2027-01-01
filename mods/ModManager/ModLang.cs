// Castle Story Fix - Mod Manager : libellés traduits pour n'importe quel mod (1.27.0).
//
// Un mod écrit ses réglages (sections, clés, descriptions) et son manifeste dans UNE langue, celle de son code. Pour les
// afficher dans la langue du jeu, il ajoute dans son dossier un fichier par langue : lang/fr.json, lang/en.json…
// (code de langue en deux lettres : fr pour le français, en pour toute autre langue). Le Manager lit le fichier de la
// langue du jeu, s'il existe, et remplace à l'affichage :
//  - "description", "details" : description courte et texte long du manifeste ;
//  - "name" : nom du mod affiché ;
//  - "dependencies" : { "id du mod visé" : { "name" : "...", "reason" : "..." } } (champs « name » et « reason » des
//    requires / optional / conflicts du manifeste) ;
//  - "sections" : { "Section du code" : "Titre affiché" } (une section imbriquée se traduit segment par segment) ;
//  - "settings" : { "Section/Clé" : { "name" : "Nom affiché", "description" : "Description affichée",
//                                      "format" : "{0} blocs",
//                                      "values" : { "Valeur du code" : "Valeur affichée" } } } (format : unité d'une
//                                      valeur numérique, comme le tag "format:" du réglage ; values, 1.32.0 : texte
//                                      affiché pour chaque choix d'une liste (AcceptableValueList, énumération), sur le
//                                      bouton du réglage et dans « (par défaut : …) » ; la clé est la valeur telle que le
//                                      .cfg l'écrit, casse ignorée ; un choix absent de la table garde sa valeur du code).
// Les clés du fichier .cfg ne changent pas : la traduction n'est que de l'affichage, les réglages du joueur restent (un
// choix traduit est toujours enregistré avec sa valeur du code). Un Manager plus ancien ignore "values".
// Langue lue comme le reste du Manager (Txt), pas à chaque image ; fichiers relus à chaque Rafraîchir.
// API publique pour les mods : ModLang.French, ModLang.Code, ModLang.T("texte fr", "text en").
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;

namespace CastleStoryFix
{
    public static class ModLang
    {
        /// <summary>True when the game is in French.</summary>
        public static bool French { get { return Txt.IsFrench; } }

        /// <summary>Language code of the lang/&lt;code&gt;.json file read for the game language: "fr" or "en".</summary>
        public static string Code { get { return French ? "fr" : "en"; } }

        /// <summary>French or English text, following the game language.</summary>
        public static string T(string fr, string en) { return French ? fr : en; }

        internal sealed class Table
        {
            public string Name, Description, Details;
            public readonly Dictionary<string, string> DepNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Sections = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Formats = new Dictionary<string, string>(StringComparer.Ordinal);
            // 1.32.0 : "values" d'un réglage à choix : valeur du code (telle que le .cfg l'écrit) -> texte affiché
            public readonly Dictionary<string, Dictionary<string, string>> Values = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

            public string Section(string path, string segment)
            {
                string t;
                if (path != null && Sections.TryGetValue(path, out t)) return t;
                return segment != null && Sections.TryGetValue(segment, out t) ? t : segment;
            }
        }

        static readonly Dictionary<string, Table> cache = new Dictionary<string, Table>(StringComparer.OrdinalIgnoreCase);

        // fichier de la langue du jeu dans le dossier du mod ; null s'il n'y en a pas (réponse gardée jusqu'au Rafraîchir)
        internal static Table For(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            string key = folder + "|" + Code;
            Table t;
            if (cache.TryGetValue(key, out t)) return t;
            t = null;
            string file = Path.Combine(Path.Combine(folder, "lang"), Code + ".json");
            try
            {
                if (File.Exists(file))
                {
                    JObject j = JObject.Parse(File.ReadAllText(file, System.Text.Encoding.UTF8).TrimStart('\uFEFF'));
                    t = new Table { Name = (string)j["name"], Description = (string)j["description"], Details = (string)j["details"] };
                    var deps = j["dependencies"] as JObject;
                    if (deps != null)
                        foreach (var p in deps.Properties())
                        {
                            var o = p.Value as JObject;
                            if (o == null) continue;
                            string n = (string)o["name"], r = (string)o["reason"];
                            if (!string.IsNullOrEmpty(n)) t.DepNames[p.Name] = n;
                            if (r != null) t.Reasons[p.Name] = r;
                        }
                    var sec = j["sections"] as JObject;
                    if (sec != null) foreach (var p in sec.Properties()) if (p.Value.Type == JTokenType.String) t.Sections[p.Name] = (string)p.Value;
                    var set = j["settings"] as JObject;
                    if (set != null)
                        foreach (var p in set.Properties())
                        {
                            var o = p.Value as JObject;
                            if (o == null) continue;
                            string n = (string)o["name"], d = (string)o["description"], f = (string)o["format"];
                            if (!string.IsNullOrEmpty(n)) t.Names[p.Name] = n;
                            if (d != null) t.Descriptions[p.Name] = d;
                            if (!string.IsNullOrEmpty(f)) t.Formats[p.Name] = f;
                            var vals = o["values"] as JObject;
                            if (vals != null)
                            {
                                var vd = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                foreach (var v in vals.Properties())
                                    if (v.Value.Type == JTokenType.String && !string.IsNullOrEmpty((string)v.Value)) vd[v.Name] = (string)v.Value;
                                if (vd.Count > 0) t.Values[p.Name] = vd;
                            }
                        }
                }
            }
            catch (Exception e)
            {
                t = null;
                ModManagerPlugin.Log.LogWarning("Mod Manager : fichier de langue illisible (" + file + ") : " + e.Message);
            }
            cache[key] = t;
            return t;
        }

        // manifeste traduit (description courte / texte long), sinon celui du manifeste
        // nom affiché du mod (« name »), sinon celui du manifeste
        internal static string Name(Manifest m)
        {
            if (m == null) return null;
            Table t = For(m.Folder);
            return t != null && !string.IsNullOrEmpty(t.Name) ? t.Name : m.Name;
        }

        // nom affiché d'un mod visé par une dépendance quand il n'est pas installé (« dependencies » : { id : { name } })
        internal static string DepName(Dep d)
        {
            if (d == null) return null;
            Table t = For(d.Folder);
            string n;
            if (t != null && d.Id != null && t.DepNames.TryGetValue(d.Id, out n)) return n;
            return d.Name;
        }

        // raison affichée d'une dépendance ou d'un conflit (« dependencies » : { id : { reason } })
        internal static string Reason(Dep d)
        {
            if (d == null) return null;
            Table t = For(d.Folder);
            string r;
            if (t != null && d.Id != null && t.Reasons.TryGetValue(d.Id, out r)) return r;
            return d.Reason;
        }

        internal static string Description(Manifest m)
        {
            if (m == null) return null;
            Table t = For(m.Folder);
            return t != null && !string.IsNullOrEmpty(t.Description) ? t.Description : m.Description;
        }

        internal static string Details(Manifest m)
        {
            if (m == null) return null;
            Table t = For(m.Folder);
            return t != null && !string.IsNullOrEmpty(t.Details) ? t.Details : m.Details;
        }

        internal static void Clear() { cache.Clear(); }
    }
}
