// Castle Story Fix - Manager de mods : les ressources ajoutées par les mods dans la roue des palettes.
//
// La roue « Accepter seulement… » des palettes vient du livre du jeu (Info\Livre\PieMenu_Menus.txt, sous-menu
// StockpileExclusivityHub) : 20 boutons écrits à la main, un par ressource du jeu. Une ressource ajoutée par un mod
// (échelle, or, graines, baril de sable…) n'y figure donc jamais. Ici, à chaque construction de la roue
// (PieContenu.Menu.Batir), un bouton est ajouté pour chaque ressource enregistrée par un mod (fiche AdjectiveInfo de
// type Ressource qui n'est pas dans la fabrique « Adjectives » du jeu), avec son icône et son nom. Le bouton lance la
// commande du jeu « Event_Stockpile_Exclude_<code> » (même chemin réseau que les boutons du jeu) ; les commandes des
// ressources de mods, absentes car créées au démarrage avant les mods, sont créées alors par la fonction du jeu
// (Instructions.ExclusionEvents). Un mod ajouté plus tard est pris en compte sans rien changer ici.
using System;
using System.Collections.Generic;
using System.Reflection;
using Brix.External.Factories;
using Brix.Game.AI;
using Brix.Legacy;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix
{
    static class StockpileMods
    {
        const string Hub = "StockpileExclusivityHub", Prefix = "CSF_Exclusion_";
        static MethodInfo exclusionEvents;
        static int logged;

        public static void Patch(Harmony h)
        {
            try
            {
                exclusionEvents = AccessTools.Method(typeof(Instructions), "ExclusionEvents");
                h.Patch(AccessTools.Method(typeof(PieContenu.Menu), "Batir"), postfix: new HarmonyMethod(typeof(StockpileMods), "Post"));
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : ressources des mods dans la roue des palettes indisponibles (" + e.Message + ")"); }
        }

        // ressources enregistrées par des mods : fiches hors de la fabrique « Adjectives » du jeu
        static List<AdjectiveInfo> ModResources()
        {
            var list = new List<AdjectiveInfo>();
            var all = AccessTools.Field(typeof(AdjectiveInfo), "_allInfos").GetValue(null) as Dictionary<string, AdjectiveInfo>;
            if (all == null) return list;
            Transform game = null;
            try { Factory f = Factory.GetFactory("Adjectives"); if (f != null) game = ((Component)(object)f).transform; } catch { }
            foreach (AdjectiveInfo i in all.Values)
            {
                if (i == null || i.type != AdjectiveInfo.AdjectiveType.Ressource || i.baseType || string.IsNullOrEmpty(i.codeName)) continue;
                if (game != null && i.transform.IsChildOf(game)) continue;
                list.Add(i);
            }
            list.Sort((a, b) => string.Compare(a.codeName, b.codeName, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        static void Post(PieContenu.Menu __instance)
        {
            try
            {
                if (__instance == null || __instance.boutons == null) return;
                foreach (PieContenu.Bouton hub in __instance.boutons)
                {
                    if (hub == null || hub.nom != Hub || hub.submenu == null) continue;
                    List<AdjectiveInfo> mods = ModResources();
                    if (mods.Count == 0) return;
                    var have = new HashSet<string>();
                    foreach (PieContenu.Bouton b in hub.submenu) if (b != null && b.nom != null) have.Add(b.nom);
                    int added = 0;
                    foreach (AdjectiveInfo info in mods)
                    {
                        string nom = Prefix + info.codeName;
                        if (have.Contains(nom)) continue;
                        string code = info.codeName;
                        string name = string.IsNullOrEmpty(info.descriptiveName) ? code : info.descriptiveName;
                        Sprite sp = null;
                        try { if (info._storedIcon != null && !string.IsNullOrEmpty(info._storedIcon.key)) sp = info._storedIcon.Get64; } catch { }
                        try { if (sp == null && info._icon != null && !string.IsNullOrEmpty(info._icon.key)) sp = info._icon.Get64; } catch { }
                        hub.submenu.Insert(hub.submenu.Count, new PieContenu.Bouton
                        {
                            nom = nom, titre = name, tooltip = Txt.T("Accepte seulement ceci.", "Accepts only this."), testTerme = string.Empty, sprite = sp,
                            check = () => true,
                            accept = delegate { Exclude(code); }
                        });
                        added++;
                    }
                    if (added > 0 && logged++ < 3) ModManagerPlugin.Log.LogInfo("Manager de mods : " + added + " ressource(s) de mods ajoutée(s) à la roue des palettes");
                    return;
                }
            }
            catch (Exception e) { if (logged++ < 5) ModManagerPlugin.Log.LogWarning("Manager de mods : roue des palettes (" + e.Message + ")"); }
        }

        static void Exclude(string code)
        {
            string cmd = "Event_Stockpile_Exclude_" + code;
            try
            {
                if (!Instructions.commendes.ContainsKey(cmd) && exclusionEvents != null) exclusionEvents.Invoke(null, null);
                if (Instructions.commendes.ContainsKey(cmd)) Instructions.Execute(cmd);
                else ModManagerPlugin.Log.LogWarning("Manager de mods : palette, « " + code + " » inconnu du jeu");
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : palette, « " + code + " » (" + e.GetBaseException().Message + ")"); }
        }
    }
}
