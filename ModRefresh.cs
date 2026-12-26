// Castle Story Fix - Manager de mods : contrat « Refresh » (voir l'en-tête de ModManager.cs).
// Au bouton « Rafraîchir » du menu principal seulement : chaque plugin chargé qui déclare
// `public void Refresh()` est appelé, chacun dans son try/catch ; une ligne de compte rendu dans le journal.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;

namespace CastleStoryFix
{
    static class RafraichirMods
    {
        // méthode trouvée (ou null) par type de plugin
        static readonly Dictionary<Type, MethodInfo> cache = new Dictionary<Type, MethodInfo>();

        static MethodInfo Methode(Type t)
        {
            MethodInfo m;
            if (cache.TryGetValue(t, out m)) return m;
            try
            {
                m = t.GetMethod("Refresh", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (m != null && m.ReturnType != typeof(void)) m = null;
            }
            catch { m = null; }
            cache[t] = m;
            return m;
        }

        // Renvoie une ligne courte pour la fenêtre (vide si aucun mod ne déclare Refresh).
        internal static string Tous()
        {
            var ok = new List<string>();
            var ko = new List<string>();
            foreach (PluginInfo info in new List<PluginInfo>(Chainloader.PluginInfos.Values))
            {
                if (info == null || info.Instance == null) continue;
                MethodInfo m = Methode(info.Instance.GetType());
                if (m == null) continue;
                string nom = Nom(info);
                try { m.Invoke(info.Instance, null); ok.Add(nom); }
                catch (Exception e)
                {
                    Exception b = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                    ko.Add(nom + " (" + b.Message + ")");
                }
            }
            if (ok.Count == 0 && ko.Count == 0) return "";
            ModManagerPlugin.Log.LogInfo("Rafraîchi : " + ok.Count + " mod(s) réappliqué(s) (" + string.Join(", ", ok.ToArray()) + ")"
                + (ko.Count > 0 ? " ; échecs : " + string.Join(", ", ko.ToArray()) : ""));
            string l = Txt.T("Réglages réappliqués : ", "Settings reapplied: ") + ok.Count + Txt.T(" mod(s).", " mod(s).");
            if (ko.Count > 0) l += "\n" + Txt.T("Erreur : ", "Error: ") + string.Join(", ", ko.ToArray());
            return l;
        }

        static string Nom(PluginInfo info)
        {
            string n = info.Metadata.Name ?? info.Metadata.GUID;
            const string prefix = "Castle Story Fix - ";
            return n.StartsWith(prefix) ? n.Substring(prefix.Length) : n;
        }
    }
}
