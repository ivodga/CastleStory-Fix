// Castle Story Fix - Manager de mods : activer / désactiver un mod depuis la colonne de gauche du menu MODS.
// Double-clic sur la case d'un mod = bascule (même logique que l'interrupteur « Mod activé » : Toggles, DLL renommée,
// dépendances prévenues ; son de bascule du jeu). Simple clic = ouvre la page comme avant. La ligne sous le nom ne
// porte qu'un texte court : rien pour un mod actif sans problème, sinon « Désactivé », « · Au prochain lancement » ou
// le problème éventuel (« Il manque Or »), ou « Mise à jour x.y.z » (Updates). Le Manager a sa case, sans bascule. Rien par image : texte posé quand le menu dessine ses cases et au
// double-clic.
using System;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using Brix.Audio;
using UnityEngine;

namespace CastleStoryFix
{
    static class ModToggle
    {
        static bool Moi(string id) { return string.Equals(id, "castlestoryfix.modmanager", StringComparison.OrdinalIgnoreCase); }

        static bool Charge(string id)
        {
            PluginInfo info;
            return Chainloader.PluginInfos.TryGetValue(id, out info) && info != null && info.Instance != null;
        }

        // texte de la ligne sous le nom (vide : mod actif, chargé, sans problème)
        internal static string Ligne(string id, string titre, string probleme)
        {
            if (Moi(id)) return probleme ?? "";   // le Manager : pas d'interrupteur (il ne se désactive pas lui-même)
            ConfigEntry<bool> e = Toggles.EntryFor(id, titre);
            if (e == null) return probleme ?? "";
            bool on = e.Value;
            string s = on ? "" : Txt.T("Désactivé", "Disabled");
            // actif mais pas chargé à cause d'un problème (dépendance absente…) : la cause d'abord
            if (on && !Charge(id) && !string.IsNullOrEmpty(probleme)) return probleme;
            string quand = Toggles.Effect(id);
            if (quand.Length > 0) s += (s.Length > 0 ? " · " : "") + quand;
            else if (on && !string.IsNullOrEmpty(probleme)) s += probleme;
            return s;
        }

        // pose le texte sur la ligne du sous-titre (le menu le garde dans subtitleText pour ses prochains dessins)
        internal static bool Poser(Container.Item it, string id, string titre, string probleme)
        {
            Containee inst = it != null ? it.instance : null;
            if (inst == null) return false;
            string s = Ligne(id, titre, probleme);
            it.IsSubtitleCaps = false;
            it.subtitleText = Txt.Lit(s); it.localizeSubtitle = it.subtitleText;
            if (inst.subtitle != null)
            {
                bool vide = s.Length == 0;
                if (inst.subtitle.gameObject.activeSelf == vide) inst.subtitle.gameObject.SetActive(!vide);
                inst.subtitle.enabled = true;
                inst.subtitle.text = s;
            }
            return true;
        }

        // double-clic : bascule, puis texte et son
        internal static void Basculer(Container.Item it, Container c, string id, string titre, string probleme)
        {
            if (Moi(id)) return;
            ConfigEntry<bool> e = Toggles.EntryFor(id, titre);
            if (e == null) { ModManagerPlugin.Log.LogWarning("Manager de mods : interrupteur introuvable pour " + id); return; }
            try { e.Value = !e.Value; } catch (Exception ex) { ModManagerPlugin.Log.LogWarning("Manager de mods : bascule de " + id + " impossible (" + ex.Message + ")"); }
            Poser(it, id, titre, probleme);
            try { SoundEngine.Play(MenuSound.GetSoundLabel(MenuSound.Suffix.Toggle, c)); } catch { }
        }
    }
}
