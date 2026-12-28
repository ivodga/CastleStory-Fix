// Castle Story Fix - Manager de mods : dépendances et compatibilité des mods.
//
// Chaque mod dit dans son manifest.json :
//   "requires"  : les mods sans lesquels il ne tourne pas (id, version minimale, nom, raison) ;
//   "optional"  : les mods qui lui ajoutent quelque chose (il tourne sans eux) ;
//   "conflicts" : les mods à ne pas installer avec lui.
// Exemple : "requires": [ { "id": "castlestoryfix.modmanager", "version": "1.12.0", "name": "Mod Manager",
//                           "reason": "lecteur des modèles de l’Atelier" } ]
// (l'ancienne forme, un simple identifiant en texte, reste lue).
//
// Le Manager vérifie l'état réel de chacun : absent, désactivé, installé mais pas démarré, trop ancien, mis à jour
// sur le disque sans relance. Au premier menu principal, une fenêtre prévient s'il manque quelque chose (et dit quoi
// faire) ; la page de chaque mod dans le menu MODS détaille ses dépendances ; désactiver un mod dont d'autres ont
// besoin, ou activer un mod dont une dépendance est éteinte, affiche un avertissement.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;

namespace CastleStoryFix
{
    public class Dep
    {
        public string Id, Min = "", Name, Reason;
        internal string Folder; // dossier du mod qui déclare la dépendance (lang/<code>.json : « dependencies », 1.27.0)
    }

    static class Deps
    {
        enum State { Ok, Missing, Disabled, NotStarted, Outdated }

        // ---- lecture du manifeste
        internal static void Parse(JToken list, List<Dep> into, string file, string folder = null)
        {
            if (list == null || list.Type != JTokenType.Array) return;
            foreach (JToken t in list)
            {
                try
                {
                    Dep d;
                    if (t.Type == JTokenType.String) d = new Dep { Id = (string)t };
                    else d = new Dep { Id = (string)t["id"], Min = (string)t["version"] ?? "", Name = (string)t["name"], Reason = (string)t["reason"] };
                    d.Folder = folder;
                    if (string.IsNullOrEmpty(d.Id)) continue;
                    into.Add(d);
                }
                catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manifeste " + file + " : dépendance illisible (" + e.Message + ")"); }
            }
        }

        // ---- état d'un mod
        // Version d'un mod = celle de son manifeste (version du paquet : un mod à plusieurs plugins, comme Siege Plus,
        // n'a pas la même version dans chacun), relevée au lancement du jeu : c'est le code qui tourne. Si le
        // manifeste change ensuite sur le disque, il faut relancer le jeu.
        static readonly Dictionary<string, string> startVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal static void NoteStart(Manifest m)
        {
            if (!startVersion.ContainsKey(m.Id)) startVersion[m.Id] = m.Version ?? "";
        }

        // un plugin redémarré à chaud depuis cette DLL : son mod reprend la version de son manifeste au prochain Load
        internal static void Restarted(string dllPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(dllPath));
                foreach (Manifest m in Manifests.ById.Values)
                    if (m.Folder != null && string.Equals(Path.GetFullPath(m.Folder), dir, StringComparison.OrdinalIgnoreCase)) startVersion.Remove(m.Id);
            }
            catch { }
        }

        static bool Running(string id, out string version)
        {
            PluginInfo info;
            version = null;
            id = Thunderstore.Resolve(id);
            if (!Chainloader.PluginInfos.TryGetValue(id, out info) || info == null || info.Instance == null) return false;
            string v;
            version = startVersion.TryGetValue(id, out v) && !string.IsNullOrEmpty(v) ? v : info.Metadata.Version.ToString();
            return true;
        }

        internal static bool IsDisabled(string id)
        {
            id = Thunderstore.Resolve(id);
            string dll = Toggles.DllOf(id);
            return dll != null && !File.Exists(dll) && File.Exists(dll + ".disabled");
        }

        // « 1.2 » = « 1.2.0 » ; suffixe retiré (« 1.2.0-beta » → 1.2.0) ; au plus 4 champs
        internal static string Norm(string v)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            int i = 0;
            while (i < v.Length && (char.IsDigit(v[i]) || v[i] == '.')) i++;
            var parts = new List<string>(v.Substring(0, i).Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries));
            if (parts.Count == 0) parts.Add("0");
            while (parts.Count < 3) parts.Add("0");
            if (parts.Count > 4) parts.RemoveRange(4, parts.Count - 4);
            return string.Join(".", parts.ToArray());
        }

        static bool AtLeast(string have, string need)
        {
            if (string.IsNullOrEmpty(need)) return true;
            try { return new Version(Norm(have)) >= new Version(Norm(need)); } catch { return true; }
        }

        static State StateOf(Dep d, out string have)
        {
            if (Running(d.Id, out have)) return AtLeast(have, d.Min) ? State.Ok : State.Outdated;
            if (!Manifests.ById.ContainsKey(Thunderstore.Resolve(d.Id))) return State.Missing;
            return IsDisabled(d.Id) ? State.Disabled : State.NotStarted;
        }

        internal static string NameOf(Dep d)
        {
            Manifest m;
            if (Manifests.ById.TryGetValue(Thunderstore.Resolve(d.Id), out m) && !string.IsNullOrEmpty(m.Name)) return ModLang.Name(m);
            string n = ModLang.DepName(d);
            return !string.IsNullOrEmpty(n) ? n : d.Id;
        }

        static string MinText(Dep d) { return string.IsNullOrEmpty(d.Min) ? "" : " " + d.Min + Txt.T(" ou plus", " or later"); }
        static string Why(Dep d) { string r = ModLang.Reason(d); return string.IsNullOrEmpty(r) ? "" : " (" + r + ")"; }

        // ce qui ne va pas pour une dépendance, et quoi faire ; null si elle est en place
        static string Trouble(Dep d, bool required)
        {
            string have;
            State st = StateOf(d, out have);
            string n = NameOf(d);
            switch (st)
            {
                case State.Missing:
                    return (required ? Txt.T("il lui faut ", "it needs ") : Txt.T("sans ", "without ")) + n + MinText(d) + Why(d)
                        + Txt.T(" : pas installé → installe-le (bouton « Ajouter (.zip) »).", ": not installed → install it (\"Add (.zip)\" button).");
                case State.Disabled:
                    return (required ? Txt.T("il lui faut ", "it needs ") : Txt.T("sans ", "without ")) + n + Why(d)
                        + Txt.T(" : désactivé → réactive-le dans le menu MODS (le texte sous son nom dit quand).", ": disabled → enable it in the MODS menu (the line under its name says when).");
                case State.NotStarted:
                    return (required ? Txt.T("il lui faut ", "it needs ") : Txt.T("sans ", "without ")) + n + Why(d)
                        + Txt.T(" : installé mais pas démarré (voir ses propres problèmes ou BepInEx\\LogOutput.log).", ": installed but not started (see its own problems or BepInEx\\LogOutput.log).");
                case State.Outdated:
                    return Txt.T("il lui faut ", "it needs ") + n + MinText(d) + Why(d) + Txt.T(" : version ", ": version ") + have
                        + Txt.T(" trop ancienne → mets-le à jour.", " too old → update it.");
            }
            return null;
        }

        // ---- ce qui empêche un mod de tourner (lignes), ce qui lui manque en option (lignes)
        static List<string> Blocking(Manifest m)
        {
            var o = new List<string>();
            foreach (Dep d in m.Requires) { string t = Trouble(d, true); if (t != null) o.Add(t); }
            foreach (Dep c in m.Conflicts)
            {
                string have;
                if (Running(c.Id, out have))
                    o.Add(Txt.T("incompatible avec ", "conflicts with ") + NameOf(c) + Why(c) + Txt.T(" → garde l'un des deux (désactive ou supprime l'autre).", " → keep only one of them."));
            }
            return o;
        }

        static List<string> Missing(Manifest m)
        {
            var o = new List<string>();
            foreach (Dep d in m.Optional)
            {
                string have;
                State st = StateOf(d, out have);
                if (st == State.Outdated) o.Add(Trouble(d, false)); // présent mais trop ancien : la fonction peut casser
            }
            return o;
        }

        // le mod lui-même : démarré, désactivé, pas démarré, ou mis à jour sur le disque sans relance
        static string SelfState(Manifest m, out bool running)
        {
            string have;
            running = Running(m.Id, out have);
            if (!running) return IsDisabled(m.Id) ? null : Txt.T("n'a pas démarré", "did not start");
            if (!string.IsNullOrEmpty(m.Version) && have != null && have != m.Version)
                return Txt.T("version " + m.Version + " installée, " + have + " en cours → relance le jeu", "version " + m.Version + " installed, " + have + " running → restart the game");
            return null;
        }

        // ---- textes

        // court (résumé de la page du mod, rapport de rafraîchissement, log) ; vide si tout va bien
        internal static string Short(Manifest m)
        {
            if (IsDisabled(m.Id)) return "";
            var parts = new List<string>();
            foreach (Dep d in m.Requires)
            {
                string have;
                State st = StateOf(d, out have);
                if (st == State.Ok) continue;
                string n = NameOf(d);
                parts.Add(st == State.Missing ? Txt.T("il manque ", "missing ") + n + MinText(d)
                        : st == State.Disabled ? n + Txt.T(" est désactivé", " is disabled")
                        : st == State.NotStarted ? n + Txt.T(" n'a pas démarré", " did not start")
                        : n + " " + have + Txt.T(" trop ancien (il faut ", " too old (needs ") + d.Min + Txt.T(" ou plus)", " or later)"));
            }
            foreach (Dep c in m.Conflicts) { string have; if (Running(c.Id, out have)) parts.Add(Txt.T("incompatible avec ", "conflicts with ") + NameOf(c)); }
            foreach (string t in Missing(m)) parts.Add(t);
            return string.Join(" ; ", parts.ToArray());
        }

        // pour la page du mod dans le menu MODS : « ✓ Prêt » si tout va bien, puis toujours les dépendances en lignes
        // courtes (✓ présente, – absente mais optionnelle, ✗ absente et nécessaire) sous « Nécessite », « Optionnel »,
        // « Incompatible », avec la version entre parenthèses ; l'explication seulement sur ce qui ne va pas
        internal static string Details(Manifest m)
        {
            bool running;
            string self = SelfState(m, out running);
            bool souci = self != null || Blocking(m).Count > 0 || Missing(m).Count > 0;
            var sb = new StringBuilder();
            if (!souci) sb.Append("✓ ").Append(Txt.T("Prêt", "Ready")).Append('\n');
            if (self != null) sb.Append("⚠ ").Append(Cap(self)).Append('\n');
            if (m.Requires.Count > 0)
            {
                sb.Append(Txt.T("Nécessite", "Requires")).Append('\n');
                foreach (Dep d in m.Requires) sb.Append("  ").Append(Line(d, true)).Append('\n');
            }
            if (m.Optional.Count > 0)
            {
                sb.Append(Txt.T("Optionnel", "Optional")).Append('\n');
                foreach (Dep d in m.Optional) sb.Append("  ").Append(Line(d, false)).Append('\n');
            }
            // incompatibles : seulement ceux qui sont réellement installés (un mod absent ne gêne pas)
            bool titre = false;
            foreach (Dep c in m.Conflicts)
            {
                string have;
                if (!Running(c.Id, out have)) continue;
                if (!titre) { sb.Append(Txt.T("Incompatible", "Conflicts")).Append('\n'); titre = true; }
                sb.Append("  ✗ ").Append(NameOf(c));
                if (!string.IsNullOrEmpty(have)) sb.Append(" (").Append(have).Append(')');
                sb.Append(Txt.T(" — installé, garde l'un des deux", " — installed, keep only one")).Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        // une dépendance : icône, nom, et ce qui ne va pas (avec quoi faire) seulement en cas de problème
        static string Line(Dep d, bool required)
        {
            string have;
            State st = StateOf(d, out have);
            // nom et version entre parenthèses : celle installée si on l'a, sinon la version minimale demandée
            string v = !string.IsNullOrEmpty(have) ? have : d.Min;
            string n = NameOf(d) + (string.IsNullOrEmpty(v) ? "" : " (" + v + ")");
            switch (st)
            {
                case State.Ok: return "✓ " + n;
                case State.Missing: return (required ? "✗ " : "– ") + n + (required ? Txt.T(" — absent : Ajouter (.zip)", " — missing: Add (.zip)") : "");
                case State.Disabled: return (required ? "✗ " : "– ") + n + (required ? Txt.T(" — désactivé : réactive-le", " — disabled: enable it") : Txt.T(" — désactivé", " — disabled"));
                case State.NotStarted: return (required ? "✗ " : "– ") + n + Txt.T(" — pas démarré", " — not started");
                default: return "✗ " + n + Txt.T(" — trop ancien, il faut ", " — too old, needs ") + d.Min;
            }
        }

        static string Cap(string t) { return t.Length > 0 ? char.ToUpper(t[0]) + t.Substring(1) : t; }

        // fenêtre du premier menu principal : chaque mod qui ne peut pas tourner (ou dont une option est trop
        // ancienne), avec quoi faire ; vide si tout va bien
        internal static string Warning()
        {
            var sb = new StringBuilder();
            var mods = new List<Manifest>(Manifests.ById.Values);
            mods.Sort((a, b) => string.Compare(a.Name ?? a.Id, b.Name ?? b.Id, StringComparison.OrdinalIgnoreCase));
            int n = 0;
            foreach (Manifest m in mods)
            {
                if (IsDisabled(m.Id)) continue;
                bool running;
                string self = SelfState(m, out running);
                List<string> block = Blocking(m), opt = Missing(m);
                if (self == null && block.Count == 0 && opt.Count == 0) continue;
                n++;
                string name = string.IsNullOrEmpty(m.Name) ? m.Id : m.Name;
                sb.Append("• ").Append(name);
                if (!running && self != null) sb.Append(Txt.T(" ne tourne pas", " is not running"));
                else if (block.Count > 0) sb.Append(Txt.T(" risque de ne pas fonctionner", " may not work"));
                else if (self != null) sb.Append(" : ").Append(self);
                sb.Append("\n");
                foreach (string t in block) sb.Append("    ").Append(Cap(t)).Append("\n");
                foreach (string t in opt) sb.Append("    ").Append(Cap(t)).Append("\n");
                if (!running && block.Count == 0) sb.Append(Txt.T("    Cause inconnue : voir BepInEx\\LogOutput.log.\n", "    Unknown cause: see BepInEx\\LogOutput.log.\n"));
            }
            foreach (string d in Manifests.Duplicates)
            {
                n++;
                sb.Append(Txt.T("• Mod en double (un seul est pris) : ", "• Duplicate mod (only one is used): ")).Append(d).Append("\n");
            }
            if (n == 0) return "";
            return sb.ToString().TrimEnd('\n');
        }

        // ---- activer / désactiver depuis le menu MODS : prévenir de ce que ça entraîne
        internal static void OnToggled(string id, bool on)
        {
            try
            {
                Manifest self;
                Manifests.ById.TryGetValue(id, out self);
                string name = self != null && !string.IsNullOrEmpty(self.Name) ? self.Name : id;
                var lines = new List<string>();
                if (!on)
                {
                    foreach (Manifest m in Manifests.ById.Values)
                    {
                        if (m.Id == id || IsDisabled(m.Id)) continue;
                        foreach (Dep d in m.Requires)
                            if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                                lines.Add("• " + (string.IsNullOrEmpty(m.Name) ? m.Id : m.Name) + Txt.T(" ne tournera plus", " will stop working") + Why(d));
                        foreach (Dep d in m.Optional)
                            if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                                lines.Add("• " + (string.IsNullOrEmpty(m.Name) ? m.Id : m.Name) + Txt.T(" perdra une fonction", " will lose a feature") + Why(d));
                    }
                    if (lines.Count == 0) return;
                    ModManagerPlugin.ShowDialog(Txt.T("DÉSACTIVER « " + name + " »", "DISABLE \"" + name + "\""),
                        Txt.T("Au prochain lancement :\n", "At next game start:\n") + string.Join("\n", lines.ToArray()));
                }
                else if (self != null)
                {
                    foreach (Dep d in self.Requires)
                    {
                        string have;
                        State st = StateOf(d, out have);
                        if (st == State.Missing || st == State.Disabled || st == State.Outdated) lines.Add("• " + Cap(Trouble(d, true)));
                    }
                    if (lines.Count == 0) return;
                    ModManagerPlugin.ShowDialog(Txt.T("ACTIVER « " + name + " »", "ENABLE \"" + name + "\""),
                        Txt.T("Ce mod ne tournera pas tant que :\n", "This mod will not run until:\n") + string.Join("\n", lines.ToArray()));
                }
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Dépendances : avertissement impossible (" + e.Message + ")"); }
        }
    }
}
