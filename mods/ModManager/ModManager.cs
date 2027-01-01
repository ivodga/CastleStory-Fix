// Castle Story Fix - Manager de mods (BepInEx 5 + Harmony, .NET 3.5)
//
// Ajoute un bouton "MODS" au menu principal, entre "OPTIONS" et "QUITTER", construit avec
// le système de menus du jeu (Container / Containee) et ses propres modèles d'éléments :
//  - à gauche : la liste des mods (même bouton à deux lignes que les catégories d'options),
//    puis "RETOUR" ;
//  - au centre : une page par mod, construite comme les pages d'options du jeu
//    (cases "Activé / Désactivé", curseurs, champs texte).
// Les réglages viennent des fichiers de configuration BepInEx de chaque plugin
// (BepInEx\config\*.cfg) : ils sont appliqués en direct et enregistrés aussitôt.
// N'importe quel autre plugin BepInEx qui déclare des réglages apparaît aussi.
// Le bouton "Rafraîchir les mods" démarre les mods ajoutés, arrête ceux qui ont été retirés, relit les réglages
// et les fichiers Lua des mods, et signale ce qui ne sera pris en compte qu'au prochain lancement du jeu : DLL
// modifiées d'un mod déjà chargé (le moteur du jeu ne remplace pas proprement une DLL chargée), modèles de
// l'Atelier et autres fichiers de mods.
//
// Rafraîchir sans relancer (auteurs de mods) : déclarez sur votre plugin `public void Refresh()` (sans
// paramètre). Le Manager l'appelle au bouton « Rafraîchir » du menu principal (jamais en partie), après la
// relecture des configs : recopiez-y vos réglages dans vos champs et réappliquez ce qui en dépend. Appelez-la
// aussi vous-même à la fin de votre Awake. Elle doit être idempotente et ne rien coûter en jeu.
//
// Format de mod (pour partager) : un dossier dans BepInEx\plugins contenant
//  - manifest.json : id (= GUID BepInEx), nom, version, auteur, description, dépendances, conflits ;
//  - la ou les DLL du mod ;
//  - lua\... : fichiers Lua du jeu modifiés SANS toucher au jeu :
//      lua\<chemin sous Info\Lua>          remplace le fichier du jeu ;
//      lua\<chemin sous Info\Lua>.append   code ajouté au fichier du jeu, juste avant son « return » final.
// Le Manager sert ces fichiers au chargeur Lua du jeu : le dossier Info\Lua reste d'origine.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using Brix.External.Signals;
using Brix.UI.Builder.Menu;
using Brix.UI.Scripts;
using Brix.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using HarmonyLib;
using Newtonsoft.Json.Linq;

namespace CastleStoryFix
{
    [BepInPlugin("castlestoryfix.modmanager", "Castle Story Fix - Mod Manager", ModManagerPlugin.Version)]
    public class ModManagerPlugin : BaseUnityPlugin
    {
        public const string Version = "1.32.0";
        internal static ManualLogSource Log;
        internal static ModManagerPlugin Instance;
        // Vrai dès qu'une action du menu MODS (activation, désactivation, suppression, import, nouvelle version)
        // n'agira qu'au prochain lancement : ce qui tourne n'est plus ce qui est sur le disque. Lu par le mod
        // Multijoueur (réflexion) pour refuser d'héberger ou de rejoindre tant que le jeu n'est pas relancé.
        public static bool RestartPending { get { return restartPending || Toggles.AnyPending; } internal set { restartPending = value; } }
        static bool restartPending;
        internal const string MenuScene = "SceneMenu";
        bool refreshing;
        internal static bool Busy { get { return Instance != null && Instance.refreshing; } }

        void Awake()
        {
            Log = Logger;
            Instance = this;
            Reloader.Snapshot();
            Importer.EnsureInbox();
            Manifests.Load();
            Toggles.Bind(Config);
            Updates.Bind(Config);
            var h = new Harmony("castlestoryfix.modmanager");
            LuaOverlay.Patch(h);
            StockpileMods.Patch(h);
            SaveFallback.Patch(h);
            LoggerThreadFix.Patch(h);
            TypesScanGuard.Patch(h);
            Importer.CleanOld();
            SceneManager.sceneLoaded += OnSceneLoaded;
            Log.LogInfo("Manager de mods prêt (bouton MODS du menu principal)");
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            Txt.Ready = true;
            Manifests.Report();
            if (scene.name == MenuScene)
            {
                StartCoroutine(InjectWhenReady(scene));
                // import en attente : une seule fenêtre (compte rendu + dépendances), pas deux qui se remplacent
                if (!autoImportChecked) { autoImportChecked = true; if (Importer.HasPending()) { depsShown = true; withDeps = true; StartCoroutine(AutoImport()); } }
                if (!depsShown) { depsShown = true; StartCoroutine(DepsWarning()); }
                Updates.Lancer(this);   // nouvelles versions sur GitHub : une fois par lancement, en arrière-plan
            }
        }

        // Appelé par le bouton "Rafraîchir les mods" : le travail se fait à l'image suivante,
        // une fois sorti du clic (le bouton lui-même est détruit puis reconstruit).
        internal static void RequestRefresh()
        {
            if (Instance == null || Instance.refreshing) return;
            Instance.refreshing = true;
            Instance.StartCoroutine(Instance.Refresh());
        }

        // Au premier menu principal : fenêtre de prévention si des mods n'ont pas ce qu'il leur faut
        static bool depsShown;
        IEnumerator DepsWarning()
        {
            yield return new WaitForSeconds(2.5f);
            string text = null;
            try { text = Deps.Warning(); }
            catch (Exception e) { Log.LogError("Dépendances des mods : vérification impossible\n" + e); }
            if (!string.IsNullOrEmpty(text))
            {
                Log.LogWarning("Dépendances des mods :\n" + text);
                ShowDialog(Txt.T("MODS : IL MANQUE QUELQUE CHOSE", "MODS: SOMETHING IS MISSING"), text);
            }
            else Log.LogInfo("Dépendances des mods : tout est en place");
        }

        // Un mod attend dans mods-to-install au lancement : import automatique une fois le menu affiché.
        bool autoImportChecked, withDeps;
        IEnumerator AutoImport()
        {
            yield return new WaitForSeconds(2f);
            RequestRefresh();
        }

        IEnumerator Refresh()
        {
            yield return null;
            string report, imported = "";
            bool importing = false;
            try { importing = Importer.HasPending(); } catch { }
            if (importing) { ShowDialog("MODS", Txt.T("Import…", "Importing…")); yield return null; yield return null; } // gros zip : le jeu se fige un moment
            try { imported = Importer.Run(); }
            catch (Exception e) { Log.LogError("Import des mods : erreur inattendue\n" + e); }
            try
            {
                report = Reloader.Run();
                if (imported.Length > 0) report = imported + "\n" + report;
                Manifests.Load();
                LuaOverlay.Scan();
                foreach (var m in Manifests.ById.Values)
                {
                    string w = Manifests.Problems(m);
                    if (w.Length > 0) report += "\n⚠ " + m.Name + " : " + w;
                }
                if (withDeps)
                {
                    withDeps = false;
                    string d = Deps.Warning();
                    if (!string.IsNullOrEmpty(d)) report += "\n\n" + d;
                }
            }
            catch (Exception e)
            {
                Log.LogError("Rafraîchissement des mods : erreur inattendue\n" + e);
                report = Txt.T("Erreur pendant le rechargement (détails dans BepInEx\\LogOutput.log).", "Error while reloading (see BepInEx\\LogOutput.log).");
            }
            try { ModColumn.ViderApercus(); } catch { }
            ModLang.Clear();   // fichiers lang/<code>.json relus
            try
            {
                if (!MenuInjector.Rebuild())
                    report += "\n" + Txt.T("Le menu Mods n'a pas pu être reconstruit.", "The Mods menu could not be rebuilt.");
            }
            catch (Exception e)
            {
                Log.LogError("Rafraîchissement des mods : reconstruction du menu impossible\n" + e);
            }
            if (!string.IsNullOrEmpty(pendingMessage)) { report = pendingMessage + "\n" + report; pendingMessage = null; }
            Log.LogInfo("Rafraîchissement des mods :\n" + report);
            ShowDialog(Txt.T("MODS RAFRAÎCHIS", "MODS REFRESHED"), report);
            refreshing = false;
        }

        // « Ajouter un mod » : sélecteur de fichiers de Windows, le zip choisi est copié dans
        // mods-to-install puis importé comme par « Rafraîchir les mods ».
        internal static void RequestAdd()
        {
            if (Instance == null || Instance.refreshing) return;
            Instance.StartCoroutine(Instance.AddNextFrame());
        }

        IEnumerator AddNextFrame()
        {
            yield return null;
            string msg = Importer.PickAndQueue();
            if (msg == null) RequestRefresh();          // un zip a été choisi : import
            else if (msg.Length > 0) ShowDialog(Txt.T("AJOUTER UN MOD", "ADD A MOD"), msg);
        }

        // « Supprimer le mod sélectionné » : confirmation, puis le dossier du mod part dans
        // mods-to-install\removed (récupérable) et le plugin est arrêté.
        internal static void RequestRemove(string id)
        {
            if (Instance == null || Instance.refreshing) return;
            string why = Importer.CannotRemove(id);
            if (why != null) { ShowDialog(Txt.T("SUPPRIMER UN MOD", "REMOVE A MOD"), why); return; }
            string name = Importer.DisplayName(id);
            string text = Txt.T("Supprimer « " + name + " » ?\nSon dossier sera rangé dans BepInEx\\mods-to-install\\removed (tu pourras le remettre).",
                                "Remove \"" + name + "\"?\nIts folder will be moved to BepInEx\\mods-to-install\\removed (you can put it back).");
            string deps = Importer.Dependents(id);
            if (deps.Length > 0) text += "\n⚠ " + Txt.T("Ces mods en dépendent : ", "These mods depend on it: ") + deps;
            text += "\n" + Txt.T("Les parties jouées avec ce mod peuvent changer sans lui (objets ou réglages qu'il ajoutait).",
                                 "Games played with this mod may change without it (items or settings it added).");
            try
            {
                Action close = () => Brix.Engine.GameSignals.Invoke(Brix.Engine.GameSignals.OnCloseDialog);
                var yes = new OkDialogContainerPopulator.GenericDialog.Btn(Txt.T("SUPPRIMER", "REMOVE"), () =>
                {
                    close();
                    Instance.StartCoroutine(Instance.RemoveNextFrame(id));
                }, string.Empty);
                var no = new OkDialogContainerPopulator.GenericDialog.Btn(Txt.T("ANNULER", "CANCEL"), () => close(), string.Empty);
                Brix.Engine.GameSignals.Invoke(Brix.Engine.GameSignals.OnDisplayGenericDialog,
                    new OkDialogContainerPopulator.GenericDialog(Txt.T("SUPPRIMER UN MOD", "REMOVE A MOD"), text, new[] { yes, no }));
            }
            catch (Exception e) { Log.LogWarning("Confirmation de suppression impossible à afficher : " + e.Message); }
        }

        IEnumerator RemoveNextFrame(string id)
        {
            yield return null;
            if (refreshing) yield break;
            refreshing = true;
            string msg;
            try { msg = Importer.Remove(id); }
            catch (Exception e) { msg = Txt.T("Suppression impossible : ", "Removal failed: ") + e.Message; Log.LogWarning("Suppression de " + id + " impossible\n" + e); }
            refreshing = false;
            pendingMessage = msg;
            RequestRefresh(); // arrête le plugin dont la DLL a disparu, relit manifestes et Lua, reconstruit le menu
        }

        static string pendingMessage;

        internal static void ShowDialog(string title, string content)
        {
            try
            {
                var ok = new OkDialogContainerPopulator.GenericDialog.Btn("OK",
                    () => Brix.Engine.GameSignals.Invoke(Brix.Engine.GameSignals.OnCloseDialog), string.Empty);
                Brix.Engine.GameSignals.Invoke(Brix.Engine.GameSignals.OnDisplayGenericDialog,
                    new OkDialogContainerPopulator.GenericDialog(title, content, new[] { ok }));
            }
            catch (Exception e)
            {
                Log.LogWarning("Fenêtre de résultat impossible à afficher : " + e.Message);
            }
        }

        static readonly WaitForSeconds waitInjected = new WaitForSeconds(1f), waitSearch = new WaitForSeconds(0.25f);
        IEnumerator InjectWhenReady(Scene scene)
        {
            // Le menu principal est instancié après le chargement de la scène : on l'attend (30 s au plus),
            // puis on vérifie de temps en temps qu'il n'a pas été reconstruit (sinon on réinjecte).
            bool injected = false;
            for (int i = 0; ; i++)
            {
                yield return injected ? waitInjected : waitSearch;   // 1.30.1 : attentes réutilisées (avant : une neuve par seconde au menu)
                if (!scene.isLoaded) yield break; // la partie a commencé
                MenuInjector.Result r = MenuInjector.TryInject(scene);
                if (r == MenuInjector.Result.Failed) yield break;
                if (r == MenuInjector.Result.Done || r == MenuInjector.Result.AlreadyThere) { injected = true; continue; }
                if (!injected && i >= 120)
                {
                    Log.LogWarning("Manager de mods : menu principal introuvable, bouton MODS non ajouté");
                    yield break;
                }
            }
        }
    }

    // ------------------------------------------------------------------ garde-fou : recherche des types de l'interface
    // L'interface du jeu (LuaWidget) liste au démarrage les types de TOUTES les DLL chargées : si un seul type d'un
    // mod ne se charge pas, toute l'interface du menu casse (plus aucun bouton). On refait la même liste en sautant
    // les types qui ne se chargent pas, et on écrit dans le log lesquels et pourquoi.
    static class TypesScanGuard
    {
        public static void Patch(Harmony h)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(Brix.UI.Builder.Widget.LuaWidget), "InitHandleTypeNameMap"),
                    prefix: new HarmonyMethod(typeof(TypesScanGuard), "Prefix"));
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Garde-fou des types de l'interface non posé : " + e.Message); }
        }

        static bool Prefix()
        {
            try
            {
                var map = AccessTools.Field(typeof(Brix.UI.Builder.Widget.LuaWidget), "HandleNameTypeMap").GetValue(null) as System.Collections.IDictionary;
                if (map == null) return true;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type[] types;
                    try { types = a.GetTypes(); }
                    catch (ReflectionTypeLoadException e)
                    {
                        types = e.Types;
                        var why = new List<string>();
                        if (e.LoaderExceptions != null)
                            foreach (Exception le in e.LoaderExceptions)
                                if (le != null && !why.Contains(le.ToString())) why.Add(le.ToString());
                        ModManagerPlugin.Log.LogError("DLL « " + a.GetName().Name + " » : des types ne se chargent pas (sautés pour que l'interface du jeu marche) :\n" + string.Join("\n", why.ToArray()));
                    }
                    catch (Exception e) { ModManagerPlugin.Log.LogError("DLL « " + a.GetName().Name + " » illisible : " + e.Message); continue; }
                    foreach (Type t in types)
                    {
                        if (t == null) continue;
                        try
                        {
                            if (!typeof(Brix.UI.Builder.Menu.IWidgetHandle).IsAssignableFrom(t)) continue;
                            string name = t.Name.TrimStart('I').Replace("Get", string.Empty);
                            if (!map.Contains(name)) map.Add(name, t);
                        }
                        catch { }
                    }
                }
                return false;
            }
            catch (Exception e)
            {
                ModManagerPlugin.Log.LogWarning("Garde-fou des types de l'interface : " + e.Message);
                return true;
            }
        }
    }

    // ------------------------------------------------------------------ rechargement à chaud

    // Mono ne sait pas décharger une DLL : un mod déjà chargé (ou désactivé, supprimé, mis à jour) change au
    // prochain lancement. Seule une DLL jamais chargée, d'un mod « local », est démarrée à chaud.
    static class Reloader
    {
        const string SelfGuid = "castlestoryfix.modmanager";
        static readonly Dictionary<string, DateTime> stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> retry = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // forcés en échec : nouvel essai

        static string Norm(string p)
        {
            try { return Path.GetFullPath(p); } catch { return p; }
        }

        static string[] PluginFiles()
        {
            try { return Directory.GetFiles(Paths.PluginPath, "*.dll", SearchOption.AllDirectories); }
            catch { return new string[0]; }
        }

        // Fichiers de données : par dossier de mod (tout sauf DLL, .disabled et lua\, déjà servis à chaud), et les
        // modèles de l'Atelier (CSF_Modeles) par nom (balista2.json et balista2.anim.json → « balista2 »).
        static readonly Dictionary<string, DateTime> dataStamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, DateTime> modelStamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, DateTime> luaStamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        static string ModelsDir { get { return Path.Combine(Paths.BepInExRootPath, "CSF_Modeles"); } }

        static string ModelKey(string file)
        {
            string n = Path.GetFileName(file);
            int i = n.IndexOf('.');
            return (i > 0 ? n.Substring(0, i) : n).ToLowerInvariant();
        }

        static void ScanData(Dictionary<string, DateTime> data, Dictionary<string, DateTime> models, Dictionary<string, DateTime> lua)
        {
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in PluginFiles()) dirs.Add(Norm(Path.GetDirectoryName(f)));
            string root = Norm(Paths.PluginPath);
            foreach (string d in dirs)
            {
                if (string.Equals(d, root, StringComparison.OrdinalIgnoreCase)) continue; // DLL posée seule dans plugins
                DateTime newest = DateTime.MinValue, newestLua = DateTime.MinValue;
                try
                {
                    foreach (string f in Directory.GetFiles(d, "*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext == ".dll" || ext == ".disabled" || ext == ".pdb" || ext == ".mdb" || ext == ".log" || ext == ".cfg" || ext == ".txt" || ext == ".old" || ext == ".new" || ext == ".bak") continue;
                        DateTime t = File.GetLastWriteTimeUtc(f);
                        // libellés traduits (ModLang) : relus au Rafraîchir, pas de relance demandée pour eux
                        if (ext == ".json" && f.IndexOf(Path.DirectorySeparatorChar + "lang" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        bool isLua = f.IndexOf(Path.DirectorySeparatorChar + "lua" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (isLua) { if (t > newestLua) newestLua = t; }
                        else if (t > newest) newest = t;
                    }
                }
                catch { }
                data[d] = newest;
                lua[d] = newestLua;
            }
            try
            {
                if (Directory.Exists(ModelsDir))
                    foreach (string f in Directory.GetFiles(ModelsDir, "*.json"))
                    {
                        if (Path.GetFileName(f).StartsWith("_")) continue; // _autosave
                        DateTime t = File.GetLastWriteTimeUtc(f), old;
                        string k = ModelKey(f);
                        if (!models.TryGetValue(k, out old) || t > old) models[k] = t;
                    }
            }
            catch { }
        }

        public static void Snapshot()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) { try { sessionAssemblies.Add(a.GetName().Name); } catch { } }
            stamps.Clear();
            foreach (string f in PluginFiles())
                try { stamps[Norm(f)] = File.GetLastWriteTimeUtc(f); } catch { }
            dataStamps.Clear(); modelStamps.Clear(); luaStamps.Clear();
            ScanData(dataStamps, modelStamps, luaStamps);
        }

        static bool Differs(Dictionary<string, DateTime> a, Dictionary<string, DateTime> b)
        {
            if (a.Count != b.Count) return true;
            foreach (var kv in a) { DateTime t; if (!b.TryGetValue(kv.Key, out t) || t != kv.Value) return true; }
            return false;
        }

        public static string Run()
        {
            var reloaded = new List<string>();
            var added = new List<string>();
            var removed = new List<string>();
            var restart = new List<string>();
            var errors = new List<string>();
            var touchedGuids = new HashSet<string>();

            // Plugins en place, par fichier.
            var byFile = new Dictionary<string, List<PluginInfo>>(StringComparer.OrdinalIgnoreCase);
            foreach (PluginInfo info in new List<PluginInfo>(Chainloader.PluginInfos.Values))
            {
                if (info == null || info.Instance == null || string.IsNullOrEmpty(info.Location)) continue;
                string loc = Norm(info.Location);
                List<PluginInfo> l;
                if (!byFile.TryGetValue(loc, out l)) byFile[loc] = l = new List<PluginInfo>();
                l.Add(info);
            }

            // 0. Données changées (images, modèles livrés, modèles de l'Atelier) : signalées seulement. Une DLL qui
            //    n'a pas changé n'est jamais rechargée : la recharger casse des mods (types en double pour le moteur).
            var forced = new HashSet<string>(retry, StringComparer.OrdinalIgnoreCase);
            retry.Clear();
            var dataReasons = new List<string>();
            var modelsDone = new List<string>();
            {
                var d = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                var m = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                var l = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                ScanData(d, m, l);
                foreach (var kv in d)
                {
                    DateTime old;
                    if (dataStamps.TryGetValue(kv.Key, out old) && old == kv.Value) continue;
                    if (dataStamps.ContainsKey(kv.Key)) dataReasons.Add(Path.GetFileName(kv.Key));
                }
                var changedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m) { DateTime old; if (!modelStamps.TryGetValue(kv.Key, out old) || old != kv.Value) changedModels.Add(kv.Key); }
                // modèles montés par les mods abonnés : relus et remontés tout de suite ; les autres attendent le redémarrage
                CastleStoryFix.Modeling.ModelsReloaded rec = CastleStoryFix.Modeling.ModelReloading.Lancer();
                foreach (string k in rec.Cles) changedModels.Remove(k);
                modelsDone.AddRange(rec.Faits);
                foreach (string e in rec.Erreurs) errors.Add(e);
                if (changedModels.Count > 0) dataReasons.Add(Txt.T("modèle(s) de l’Atelier ", "Workshop model(s) ") + string.Join(", ", new List<string>(changedModels).ToArray()));
                dataStamps.Clear(); foreach (var kv in d) dataStamps[kv.Key] = kv.Value;
                modelStamps.Clear(); foreach (var kv in m) modelStamps[kv.Key] = kv.Value;
                luaStamps.Clear(); foreach (var kv in l) luaStamps[kv.Key] = kv.Value;
            }

            // 1. DLL nouvelles : démarrées. DLL modifiées d'un mod déjà chargé : signalées (« au prochain lancement »),
            //    jamais remplacées à chaud — le moteur du jeu (Mono .NET 3.5) confond alors les deux versions des types
            //    du mod (erreurs en boucle, mémoire qui explose).
            var pendingRestart = new List<string>();
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in PluginFiles())
            {
                string f = Norm(raw);
                present.Add(f);
                DateTime mtime;
                try { mtime = File.GetLastWriteTimeUtc(f); } catch { continue; }
                DateTime old;
                if (stamps.TryGetValue(f, out old) && old == mtime && !forced.Contains(f)) continue;

                List<PluginInfo> current;
                byFile.TryGetValue(f, out current);
                if (current != null && current.Exists(i => i.Metadata.GUID == SelfGuid))
                {
                    if (!(stamps.TryGetValue(f, out old) && old == mtime)) restart.Add(Path.GetFileName(f)); // seulement si sa DLL a changé
                    stamps[f] = mtime;
                    continue;
                }
                if ((current != null && current.Count > 0) || stamps.ContainsKey(f))
                {
                    // déjà chargée (ou connue au lancement) : la nouvelle version attend le prochain lancement ;
                    // l'horodatage n'est pas mis à jour, elle est donc signalée à chaque clic jusque-là
                    string label = current != null && current.Count > 0 ? CleanName(current[0].Metadata.Name) : Path.GetFileNameWithoutExtension(f);
                    if (!pendingRestart.Contains(label)) pendingRestart.Add(label);
                    continue;
                }

                // DLL jamais chargée dans cette session : démarrée à chaud seulement si rien du même nom n'est déjà en
                // mémoire (Mono ne décharge rien : une 2e copie des mêmes types casse le mod) et si le mod n'agit que
                // chez son joueur (un mod « shared » démarré en cours de session échapperait à l'enregistrement réseau
                // et aux fabriques du jeu) ; sinon « au prochain lancement ».
                string asmName = null;
                try { asmName = AssemblyName.GetAssemblyName(f).Name; } catch { }
                string modLabel = Path.GetFileNameWithoutExtension(f);
                if (asmName == null || LoadedInSession(asmName) || !IsLocalMod(f))
                {
                    if (!pendingRestart.Contains(modLabel)) pendingRestart.Add(modLabel);
                    stamps[f] = mtime;
                    continue;
                }
                List<Type> types;
                try
                {
                    types = LoadPluginTypes(f);
                }
                catch (Exception e)
                {
                    errors.Add(Path.GetFileName(f) + " : " + e.Message);
                    ModManagerPlugin.Log.LogError("Démarrage de " + f + " impossible.\n" + e);
                    stamps[f] = mtime; // une seule tentative par version du fichier (pas d'erreur à chaque clic)
                    continue;
                }
                stamps[f] = mtime;
                foreach (Type t in types)
                {
                    string guid = GuidOf(t);
                    if (guid == SelfGuid) { restart.Add(Path.GetFileName(f)); continue; }
                    PluginInfo other;
                    if (Chainloader.PluginInfos.TryGetValue(guid, out other) && other.Instance != null)
                    {
                        // Même plugin dans un autre fichier : on garde celui qui tourne.
                        errors.Add(Path.GetFileName(f) + " : " + Txt.T("plugin déjà chargé depuis ", "plugin already loaded from ") + Path.GetFileName(other.Location));
                        continue;
                    }
                    try
                    {
                        PluginInfo info = Start(t, f);
                        added.Add(CleanName(info.Metadata.Name) + " " + info.Metadata.Version);
                    }
                    catch (Exception e)
                    {
                        errors.Add(Path.GetFileName(f) + " : " + e.Message);
                        ModManagerPlugin.Log.LogError("Démarrage de " + t.FullName + " impossible\n" + e);
                    }
                    touchedGuids.Add(guid);
                }
            }

            // 2. DLL désactivées (.dll.disabled) ou supprimées : leur mod tourne jusqu'au prochain lancement. Un arrêt à
            //    chaud laisserait des morceaux actifs (autres composants, abonnements, hooks) et rendrait impossible sa
            //    réactivation dans la session (2e copie des mêmes types) : on ne l'arrête donc jamais.
            foreach (var kv in byFile)
            {
                if (present.Contains(kv.Key)) continue;
                if (!kv.Key.StartsWith(Norm(Paths.PluginPath), StringComparison.OrdinalIgnoreCase)) continue;
                foreach (PluginInfo info in kv.Value)
                {
                    if (info.Metadata.GUID == SelfGuid || touchedGuids.Contains(info.Metadata.GUID)) continue;
                    string label = CleanName(info.Metadata.Name);
                    if (!pendingRestart.Contains(label)) pendingRestart.Add(label);
                }
            }

            // 3. Les autres relisent leur fichier de configuration (modifié à la main, par exemple).
            int reread = 0;
            foreach (PluginInfo info in new List<PluginInfo>(Chainloader.PluginInfos.Values))
            {
                if (info == null || info.Instance == null || touchedGuids.Contains(info.Metadata.GUID)) continue;
                if (!File.Exists(info.Instance.Config.ConfigFilePath)) continue; // mod sans réglages
                try { info.Instance.Config.Reload(); reread++; }
                catch (Exception e) { ModManagerPlugin.Log.LogWarning("Relecture de la configuration de " + info.Metadata.GUID + " impossible : " + e.Message); }
            }

            // 4. Chaque mod réapplique ses réglages (contrat « Refresh », voir RafraichirMods).
            string reapplied = RafraichirMods.Tous();

            // Compte rendu.
            // une seule ligne pour ce qui attend un redémarrage (fichiers, DLL, le manager lui-même)
            var lines = new List<string>();
            var later = new List<string>();
            foreach (string n in dataReasons) if (!later.Contains(n)) later.Add(n);
            foreach (string n in pendingRestart) if (!later.Contains(n)) later.Add(n);
            string me = "Mod Manager";
            if (restart.Count > 0 && !later.Contains(me)) later.Add(me);
            if (later.Count > 0) lines.Add(Txt.T("Au prochain lancement : ", "At next launch: ") + string.Join(", ", later.ToArray()));
            if (pendingRestart.Count > 0 || restart.Count > 0) ModManagerPlugin.RestartPending = true;
            if (modelsDone.Count > 0) lines.Add(Txt.T("Modèle(s) remonté(s) : ", "Model(s) rebuilt: ") + string.Join(", ", modelsDone.ToArray()));
            if (reloaded.Count > 0) lines.Add(Txt.T("Rechargé(s) : ", "Reloaded: ") + string.Join(", ", reloaded.ToArray()));
            if (added.Count > 0) lines.Add(Txt.T("Ajouté(s) : ", "Added: ") + string.Join(", ", added.ToArray()));
            if (removed.Count > 0) lines.Add(Txt.T("Retiré(s) : ", "Removed: ") + string.Join(", ", removed.ToArray()));
            lines.Add(Txt.T("Configuration relue pour ", "Configuration re-read for ") + reread + Txt.T(" mod(s).", " mod(s)."));
            if (reapplied.Length > 0) lines.Add(reapplied);
            foreach (string e in errors) lines.Add(Txt.T("Erreur : ", "Error: ") + e);
            return string.Join("\n", lines.ToArray());
        }

        static string GuidOf(Type t)
        {
            var attrs = t.GetCustomAttributes(typeof(BepInPlugin), false);
            return attrs.Length > 0 ? ((BepInPlugin)attrs[0]).GUID : null;
        }

        static string CleanName(string name)
        {
            const string prefix = "Castle Story Fix - ";
            return name != null && name.StartsWith(prefix) ? name.Substring(prefix.Length) : name;
        }

        // DLL jamais chargée dans la session : chargée depuis son fichier (Location réelle, dépendances par nom).
        static List<Type> LoadPluginTypes(string path)
        {
            Assembly asm = Assembly.LoadFile(path);
            sessionAssemblies.Add(asm.GetName().Name);
            try { ModIcons.Register(asm, Path.GetDirectoryName(path)); } catch { }   // icônes PNG du mod
            var result = new List<Type>();
            Type[] all;
            try { all = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { all = e.Types; }
            foreach (Type t in all)
                if (t != null && !t.IsAbstract && typeof(BaseUnityPlugin).IsAssignableFrom(t) && GuidOf(t) != null) result.Add(t);
            return result;
        }

        // Noms des assemblies déjà en mémoire (au lancement et depuis) : jamais rechargées.
        static readonly HashSet<string> sessionAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Réactivation d'un mod : démarrable par Rafraîchir si sa DLL n'a jamais été chargée dans cette session
        // et que le mod est « local » (pas partagé en multijoueur). Sinon : au prochain lancement.
        internal static bool CanHotStart(string dll)
        {
            try
            {
                if (dll == null || !File.Exists(dll) || stamps.ContainsKey(Norm(dll))) return false; // connue au lancement
                string name = AssemblyName.GetAssemblyName(dll).Name;
                return name != null && !LoadedInSession(name) && IsLocalMod(dll);
            }
            catch { return false; }
        }

        static bool LoadedInSession(string name)
        {
            if (sessionAssemblies.Contains(name)) return true;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { if (string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)) { sessionAssemblies.Add(name); return true; } }
                catch { }
            }
            return false;
        }

        // Mod déclaré « local » dans le manifest.json de son dossier (sans manifeste : pas démarré à chaud).
        static bool IsLocalMod(string dll)
        {
            try
            {
                string dir = Path.GetDirectoryName(dll);
                foreach (Manifest m in Manifests.ById.Values)
                    if (m.Folder != null && string.Equals(Norm(m.Folder), Norm(dir), StringComparison.OrdinalIgnoreCase))
                        return string.Equals(m.Multiplayer, "local", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            return false;
        }

        static readonly PropertyInfo instanceProp = typeof(PluginInfo).GetProperty("Instance");
        static readonly PropertyInfo locationProp = typeof(PluginInfo).GetProperty("Location");
        static readonly PropertyInfo loggerProp = typeof(BaseUnityPlugin).GetProperty("Logger", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        static void SetProp(PropertyInfo p, object target, object value)
        {
            MethodInfo setter = p != null ? p.GetSetMethod(true) : null;
            if (setter != null) setter.Invoke(target, new[] { value });
        }

        // Démarre un plugin comme le chargeur de BepInEx (même objet hôte, même fichier de configuration).
        static PluginInfo Start(Type t, string path)
        {
            string guid = GuidOf(t);
            Chainloader.PluginInfos.Remove(guid); // le constructeur crée alors une fiche neuve (nouvelle version)
            var plugin = (BaseUnityPlugin)Chainloader.ManagerObject.AddComponent(t);
            if (plugin == null) throw new Exception(Txt.T("composant non créé", "component not created"));
            PluginInfo info = plugin.Info;
            SetProp(instanceProp, info, plugin);
            SetProp(locationProp, info, path);
            Chainloader.PluginInfos[guid] = info;
            ModManagerPlugin.Log.LogInfo("Plugin démarré : " + info.Metadata.Name + " " + info.Metadata.Version);
            Deps.Restarted(path); // rechargé à chaud : la version du manifeste est celle qui tourne désormais
            return info;
        }
    }


    // ------------------------------------------------------------------ manifestes des mods
    public class Manifest
    {
        public string Id, Name, Version, Author, Description, Details, Game, Folder, Assembly, File, Multiplayer;   // Multiplayer : "local" ou "shared"
        public int Order = int.MaxValue;   // "order" (optionnel) : place dans la liste du menu MODS, croissant ; absent = après, par nom
        public bool Thunderstore;          // manifeste au format Thunderstore (version_number) : id = « Auteur-Nom », relié au plugin plus tard
        public string Website;
        public string Github;              // "github" (optionnel) : « auteur/depot », pour les mises à jour (Updates)
        public List<Dep> Requires = new List<Dep>();   // sans eux le mod ne tourne pas
        public List<Dep> Optional = new List<Dep>();   // ils ajoutent quelque chose au mod, qui tourne sans eux
        public List<Dep> Conflicts = new List<Dep>();  // à ne pas installer avec lui
    }

    static class Manifests
    {
        public static readonly Dictionary<string, Manifest> ById = new Dictionary<string, Manifest>(StringComparer.OrdinalIgnoreCase);

        public static readonly List<string> Duplicates = new List<string>(); // même id dans deux manifestes

        static string Short(string folder)
        {
            try { return Path.GetFullPath(folder).Substring(Path.GetFullPath(Paths.PluginPath).TrimEnd('\\', '/').Length).TrimStart('\\', '/'); }
            catch { return folder; }
        }

        public static void Load()
        {
            ById.Clear();
            Duplicates.Clear();
            string[] files;
            try { files = Directory.GetFiles(Paths.PluginPath, "*manifest.json", SearchOption.AllDirectories); }
            catch { files = new string[0]; }
            foreach (string f in files)
            {
                try
                {
                    JObject j = JObject.Parse(File.ReadAllText(f, System.Text.Encoding.UTF8));
                    if (j["version_number"] != null) { Manifest ts = Thunderstore.Read(j, f); if (ts != null) Add(ts); continue; }
                    var m = new Manifest
                    {
                        Id = (string)j["id"], Name = (string)j["name"], Version = (string)j["version"] ?? "",
                        Author = (string)j["author"] ?? "", Description = (string)j["description"] ?? "", Details = (string)j["details"] ?? "",
                        Game = (string)j["game"] ?? "", Assembly = (string)j["assembly"] ?? "", Multiplayer = (string)j["multiplayer"] ?? "shared",
                        Folder = Path.GetDirectoryName(f), File = f,
                    };
                    if (string.IsNullOrEmpty(m.Id)) { ModManagerPlugin.Log.LogWarning("Manifeste sans « id » ignoré : " + f); continue; }
                    try { if (j["order"] != null) m.Order = (int)j["order"]; } catch { }
                    m.Website = (string)j["website"] ?? "";
                    m.Github = (string)j["github"] ?? "";
                    Deps.Parse(j["requires"], m.Requires, f, m.Folder);
                    Deps.Parse(j["optional"], m.Optional, f, m.Folder);
                    Deps.Parse(j["conflicts"], m.Conflicts, f, m.Folder);
                    Add(m);
                }
                catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manifeste illisible (" + f + ") : " + e.Message); }
            }
            Thunderstore.Linked = false;
            ModManagerPlugin.Log.LogInfo("Manager de mods : " + ById.Count + " manifeste(s) lu(s)");
        }

        internal static void Add(Manifest m)
        {
            Deps.NoteStart(m);
            Manifest dup;
            if (ById.TryGetValue(m.Id, out dup))
            {
                Duplicates.Add(m.Id + " : " + Short(dup.Folder) + " / " + Short(m.Folder));
                ModManagerPlugin.Log.LogWarning("Manifeste en double pour " + m.Id + " : " + dup.File + " et " + m.File + " (le second est gardé)");
            }
            ById[m.Id] = m;
        }

        // Une fois tous les plugins chargés (premier passage au menu principal) : dans le log, puis en fenêtre (Deps).
        static bool reported;
        public static void Report()
        {
            if (reported) return;
            reported = true;
            Thunderstore.Link();
            foreach (var m in ById.Values)
            {
                string w = Problems(m);
                if (w.Length > 0) ModManagerPlugin.Log.LogWarning("Mod « " + m.Name + " » : " + w);
            }
        }

        // Ce qui manque ou bloque (texte court, vide si tout va bien).
        public static string Problems(Manifest m) { return Deps.Short(m); }
    }

    // ------------------------------------------------------------------ activer / désactiver un mod
    // BepInEx ne sait pas décharger un plugin : désactiver un mod renomme sa DLL en « .dll.disabled »
    // (il ne se charge plus au prochain lancement) ; le réactiver lui rend son nom.
    static class Toggles
    {
        static ConfigFile cfg;
        static readonly Dictionary<string, ConfigEntry<bool>> entries = new Dictionary<string, ConfigEntry<bool>>(StringComparer.OrdinalIgnoreCase);

        internal const string Section = "Mods actifs";

        public static void Bind(ConfigFile c)
        {
            cfg = c;
            // anciens interrupteurs en double (mods réunis dans la DLL de Siege Plus) : effacés du fichier
            try
            {
                var p = typeof(ConfigFile).GetProperty("OrphanedEntries", BindingFlags.Instance | BindingFlags.NonPublic);
                var d = p != null ? p.GetValue(c, null) as Dictionary<ConfigDefinition, string> : null;
                if (d != null)
                {
                    bool removed = false;
                    // mods réunis (Siege Plus : baliste, catapulte, balises ; Military Plus : formations ; Better IA : Task Crew Plus) : un seul interrupteur
                    foreach (string old in new[] { "castlestoryfix.baliste", "castlestoryfix.catapulte", "castlestoryfix.balises", "fr.nesis.castlestory.formations", "castlestoryfix.taskcrewplus" })
                        removed |= d.Remove(new ConfigDefinition("Mods actifs", old));
                    removed |= d.Remove(new ConfigDefinition("Diagnostic", "Mesure du Lua")); // 1.16.1 : mesure retirée
                    if (removed) c.Save();
                }
            }
            catch { }
        }

        internal static string DllOf(string id)
        {
            PluginInfo info;
            if (Chainloader.PluginInfos.TryGetValue(id, out info) && info != null && !string.IsNullOrEmpty(info.Location)) return info.Location;
            Manifest m;
            if (Manifests.ById.TryGetValue(id, out m))
            {
                string name = !string.IsNullOrEmpty(m.Assembly) ? m.Assembly : null;
                foreach (string dir in new[] { m.Folder, Path.GetDirectoryName(m.Folder) })
                {
                    if (dir == null) continue;
                    if (name != null) { string p = Path.Combine(dir, name); if (File.Exists(p) || File.Exists(p + ".disabled")) return p; }
                }
            }
            string t = ThirdParty.DllOf(id);
            if (t != null && (File.Exists(t) || File.Exists(t + ".disabled"))) return t;
            return null;
        }

        public static ConfigEntry<bool> EntryFor(string id, string title)
        {
            ConfigEntry<bool> e;
            if (entries.TryGetValue(id, out e)) return e;
            string dll = DllOf(id);
            PluginInfo running;
            bool loaded = Chainloader.PluginInfos.TryGetValue(id, out running) && running != null && running.Instance != null;
            // sans fichier connu (plugin sans emplacement) : actif s'il tourne
            bool active = dll != null ? File.Exists(dll) : loaded;
            e = cfg.Bind(Section, id, true, new ConfigDescription(Txt.T("Au prochain lancement.", "At next game start."), null, -1000));
            if (e.Value != active) e.Value = active; // reflète l'état réel des fichiers
            launchState[id] = loaded;
            e.SettingChanged += (o, a) =>
            {
                if (reverting) return;
                if (!Apply(id, e.Value))
                {
                    // fichier non renommé (DLL verrouillée, introuvable) : l'interrupteur revient à l'état réel
                    reverting = true;
                    try { e.Value = !e.Value; } finally { reverting = false; }
                }
                else Deps.OnToggled(id, e.Value);
                bool st;
                if (launchState.TryGetValue(id, out st) && st != e.Value) pending.Add(id); else pending.Remove(id);
                if (Changed != null) try { Changed(id); } catch { }
            };
            entries[id] = e;
            return e;
        }

        static bool reverting;
        static readonly Dictionary<string, bool> launchState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // en attente : l'état voulu diffère encore de ce qui tourne (un mod démarré par Rafraîchir n'attend plus rien)
        internal static bool AnyPending
        {
            get
            {
                foreach (string id in pending) { ConfigEntry<bool> e; if (entries.TryGetValue(id, out e) && e.Value != Loaded(id)) return true; }
                return false;
            }
        }

        internal static bool Loaded(string id)
        {
            PluginInfo info;
            return Chainloader.PluginInfos.TryGetValue(id, out info) && info != null && info.Instance != null;
        }

        // Moment réel d'effet d'un interrupteur (vide : rien en attente).
        internal static string Effect(string id)
        {
            ConfigEntry<bool> e;
            if (!entries.TryGetValue(id, out e)) return "";
            bool loaded = Loaded(id);
            if (e.Value == loaded) return "";
            if (e.Value && Reloader.CanHotStart(DllOf(id))) return Txt.T("Au Rafraîchir", "On Refresh");
            if (e.Value && !loaded && launchState.ContainsKey(id) && !launchState[id] && !pending.Contains(id)) return ""; // jamais démarré (dépendance…) : rien à attendre
            return Txt.T("Au prochain lancement", "At next start");
        }
        // un interrupteur a changé (liste de gauche ou page du mod) : l'autre se redessine
        internal static event Action<string> Changed;

        static bool Apply(string id, bool on)
        {
            string dll = DllOf(id);
            if (dll == null) { ModManagerPlugin.Log.LogWarning("Mod " + id + " : DLL introuvable, activation impossible"); return false; }
            try
            {
                if (on && File.Exists(dll + ".disabled"))
                {
                    if (File.Exists(dll)) File.Delete(dll + ".disabled");   // ancienne copie désactivée à côté de la DLL active
                    else File.Move(dll + ".disabled", dll);
                }
                if (!on && File.Exists(dll)) { if (File.Exists(dll + ".disabled")) File.Delete(dll + ".disabled"); File.Move(dll, dll + ".disabled"); }
                ModManagerPlugin.Log.LogInfo("Mod " + id + (on ? " activé" : " désactivé"));
                // mod sans manifeste : retenu pour rester dans la liste une fois sa DLL renommée
                if (!on && !Manifests.ById.ContainsKey(id))
                {
                    PluginInfo info;
                    string name = Chainloader.PluginInfos.TryGetValue(id, out info) && info != null ? info.Metadata.Name : Path.GetFileNameWithoutExtension(dll);
                    ThirdParty.Remember(id, name, dll);
                }
                return true;
            }
            catch (Exception ex) { ModManagerPlugin.Log.LogWarning("Mod " + id + " : changement impossible (" + ex.Message + ")"); return false; }
        }
    }

    // Mods sans manifeste désactivés depuis le menu : id, nom et DLL notés dans config\castlestoryfix.modmanager.thirdparty.txt
    // (ancien nom castlestoryfix.modmanager.tiers.txt : renommé au lancement, Importer.Migrate)
    // (sinon, DLL renommée, rien ne dit plus qu'ils existent et ils disparaîtraient de la liste).
    static class ThirdParty
    {
        internal static string FilePath { get { return Path.Combine(Paths.ConfigPath, "castlestoryfix.modmanager.thirdparty.txt"); } }
        internal static string OldFilePath { get { return Path.Combine(Paths.ConfigPath, "castlestoryfix.modmanager.tiers.txt"); } }

        internal static List<string[]> All()
        {
            var list = new List<string[]>();
            try
            {
                if (!File.Exists(FilePath)) return list;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] p = line.Split('\t');
                    if (p.Length == 3 && p[0].Length > 0 && p[2].Length > 0) list.Add(new[] { p[0], p[1], Path.Combine(Paths.PluginPath, p[2]) });
                }
            }
            catch { }
            return list;
        }

        internal static string DllOf(string id)
        {
            foreach (string[] p in All()) if (string.Equals(p[0], id, StringComparison.OrdinalIgnoreCase)) return p[2];
            return null;
        }

        internal static void Remember(string id, string name, string dll)
        {
            try
            {
                string plugins = Path.GetFullPath(Paths.PluginPath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(dll);
                if (!full.StartsWith(plugins, StringComparison.OrdinalIgnoreCase)) return;
                var lines = new List<string>();
                foreach (string[] p in All())
                    if (!string.Equals(p[0], id, StringComparison.OrdinalIgnoreCase))
                        lines.Add(p[0] + "\t" + p[1] + "\t" + Path.GetFullPath(p[2]).Substring(plugins.Length));
                lines.Add(id + "\t" + (name ?? id).Replace('\t', ' ') + "\t" + full.Substring(plugins.Length));
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Liste des mods tiers désactivés non écrite : " + e.Message); }
        }
    }

    // ------------------------------------------------------------------ fichiers Lua des mods
    // Le jeu lit ses scripts Lua par BrixScriptLoader.LoadFile. On y sert la version des mods :
    // remplacement complet (lua\<chemin>) ou ajout avant le « return » final (lua\<chemin>.append).
    static class LuaOverlay
    {
        static readonly Dictionary<string, string> replace = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<string>> append = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, KeyValuePair<string, string>> cache = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static void Patch(Harmony h)
        {
            Scan();
            try
            {
                MethodInfo m = AccessTools.Method(typeof(Brix.Lua.BrixScriptLoader), "MoonSharp.Interpreter.Loaders.IScriptLoader.LoadFile");
                // en premier : les autres mods qui retouchent les fichiers Lua en mémoire (ex. Castle Story Rework) travaillent sur
                // le résultat (remplacements et ajouts des mods du Manager), au lieu de voir leur travail écrasé par un remplacement
                h.Patch(m, postfix: new HarmonyMethod(typeof(LuaOverlay).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)) { priority = Priority.First });
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : fichiers Lua des mods inactifs (" + e.Message + ")"); }
        }

        // Mod désactivé ou supprimé : ses fichiers Lua ne sont pas servis. Un mod qui tourne encore dans cette session
        // (désactivé depuis le menu, effet au prochain lancement) garde les siens : ce qui tourne reste cohérent.
        // DLL cherchées dans tout le dossier du mod (sous-dossiers compris, hors lua\).
        static bool ModDisabled(string luaDir)
        {
            try
            {
                string modDir = Path.GetFullPath(Path.GetDirectoryName(luaDir)).TrimEnd('\\', '/');
                foreach (PluginInfo info in Chainloader.PluginInfos.Values)
                {
                    if (info == null || info.Instance == null || string.IsNullOrEmpty(info.Location)) continue;
                    string loc = Path.GetFullPath(info.Location);
                    if (loc.StartsWith(modDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
                }
                bool active = false;
                foreach (string f in Directory.GetFiles(modDir, "*.dll", SearchOption.AllDirectories))
                    if (f.IndexOf(Path.DirectorySeparatorChar + "lua" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0) { active = true; break; }
                return !active;   // aucune DLL active (désactivée, supprimée ou mod Lua seul sans DLL : ne compte pas)
            }
            catch { return false; }
        }

        internal static void Scan()
        {
            replace.Clear(); append.Clear(); cache.Clear();
            string[] dirs;
            try { dirs = Directory.GetDirectories(Paths.PluginPath, "lua", SearchOption.AllDirectories); }
            catch { dirs = new string[0]; }
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);   // ordre stable des ajouts, quel que soit le système
            int n = 0;
            foreach (string d in dirs)
            {
                if (ModDisabled(d)) continue;
                string[] files = Directory.GetFiles(d, "*", SearchOption.AllDirectories);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string f in files)
                {
                    string rel = f.Substring(d.Length).TrimStart('\\', '/').Replace('\\', '/');
                    if (rel.EndsWith(".append", StringComparison.OrdinalIgnoreCase))
                    {
                        string key = rel.Substring(0, rel.Length - 7);
                        List<string> list;
                        if (!append.TryGetValue(key, out list)) append[key] = list = new List<string>();
                        list.Add(f);
                    }
                    else
                    {
                        string prev;
                        if (replace.TryGetValue(rel, out prev))
                            ModManagerPlugin.Log.LogWarning("Manager de mods : " + rel + " remplacé par deux mods (" + Path.GetFileName(Path.GetDirectoryName(prev.Substring(0, prev.Length - rel.Length - 1))) + " et " + Path.GetFileName(Path.GetDirectoryName(d)) + ") : le second gagne");
                        replace[rel] = f;
                    }
                    n++;
                }
            }
            ModManagerPlugin.Log.LogInfo("Manager de mods : " + n + " fichier(s) Lua de mod (" + replace.Count + " remplacement(s), " + append.Count + " ajout(s))");
        }

        static string RelOf(string file)
        {
            string f = file.Replace('\\', '/');
            int i = f.IndexOf("Info/Lua/", StringComparison.OrdinalIgnoreCase);
            return i >= 0 ? f.Substring(i + 9) : null;
        }

        static void Postfix(string file, ref object __result)
        {
            try
            {
                if (file == null || (replace.Count == 0 && append.Count == 0)) return;
                string rel = RelOf(file);
                if (rel == null) return;
                string rep; List<string> adds;
                bool hasRep = replace.TryGetValue(rel, out rep), hasAdd = append.TryGetValue(rel, out adds);
                if (!hasRep && !hasAdd) return;
                string original = __result as string;
                if (original == null) return;
                KeyValuePair<string, string> c;
                if (cache.TryGetValue(rel, out c) && ReferenceEquals(c.Key, original)) { __result = c.Value; return; }
                string code = hasRep ? File.ReadAllText(rep, System.Text.Encoding.UTF8) : original;
                if (hasAdd)
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (string a in adds) sb.Append("\n-- [mod] " + Path.GetFileName(Path.GetDirectoryName(a)) + "\n").Append(File.ReadAllText(a, System.Text.Encoding.UTF8)).Append("\n");
                    code = InsertBeforeReturn(code, sb.ToString());
                }
                cache[rel] = new KeyValuePair<string, string>(original, code);
                __result = code;
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : fichier Lua " + file + " non modifié (" + e.Message + ")"); }
        }

        // Avant le dernier « return » en début de ligne (fin du fichier du jeu), sinon à la fin.
        // Compatibilité avec les autres mods qui modifient le même fichier en mémoire en cherchant des lignes d'origine
        // (ex. Castle Story Rework : ancre « ligne vide + return _t ») : le code ajouté prend les fins de ligne du fichier
        // (CRLF ou LF) et se place avant les lignes vides qui précèdent le return, qui restent donc intactes.
        static string InsertBeforeReturn(string code, string add)
        {
            string eol = code.Contains("\r\n") ? "\r\n" : "\n";
            add = add.Replace("\r\n", "\n");
            if (eol != "\n") add = add.Replace("\n", eol);
            int pos = -1, i = code.Length;
            while (i > 0)
            {
                int ls = code.LastIndexOf('\n', i - 1);
                int start = ls + 1;
                string line = code.Substring(start, i - start);
                if (line.StartsWith("return")) { pos = start; break; }
                if (ls < 0) break;
                i = ls;
            }
            if (pos < 0) return code + eol + add;
            // remonte au-dessus des lignes vides juste avant le return
            int at = pos;
            while (at > 0)
            {
                int ls = code.LastIndexOf('\n', at - 2 < 0 ? 0 : at - 2);
                int start = ls + 1;
                if (code.Substring(start, at - start).Trim().Length != 0) break;
                at = start;
                if (ls < 0) break;
            }
            // add commence et finit par une fin de ligne : à « at » (début de ligne), on garde un code bien découpé
            if (add.StartsWith(eol)) add = add.Substring(eol.Length);
            return code.Substring(0, at) + add + code.Substring(at);
        }
    }

    // ------------------------------------------------------------------ parties sans le mod qui les a créées
    // Au chargement d'une partie, le jeu plante sur un objet dont la clé de fabrique est inconnue
    // (DefaultGameObjectFactory.Spawn relance l'exception). Les outils en bois de ProgressionRework
    // (Accessories.PR_WoodenPick...) rendraient donc une partie impossible à charger sans ce mod :
    // une clé « PR_Wooden<X> » inconnue est remplacée par l'outil d'origine « <X> ».
    static class SaveFallback
    {
        public static void Patch(Harmony h)
        {
            foreach (Type t in new[] { typeof(Brix.IO.Serialization.DefaultGameObjectFactory), typeof(Brix.IO.Serialization.PooledGameObjectFactory) })
            {
                try { h.Patch(AccessTools.Method(t, "Spawn"), prefix: new HarmonyMethod(typeof(SaveFallback), "SpawnPrefix")); }
                catch (Exception e) { ModManagerPlugin.Log.LogWarning("Repli des objets de mods absents impossible sur " + t.Name + " : " + e.Message); }
            }
        }

        static void SpawnPrefix(ref object assetKey)
        {
            try
            {
                var k = assetKey as Brix.External.Factories.Factory.AssetKey;
                if (k == null || k.Name == null || !k.Name.StartsWith("PR_Wooden", StringComparison.Ordinal)) return;
                if (Brix.External.Factories.Factory.Exist(k)) return;
                var vanilla = new Brix.External.Factories.Factory.AssetKey(k.Factory, k.Name.Substring(9));
                if (!Brix.External.Factories.Factory.Exist(vanilla)) return;
                ModManagerPlugin.Log.LogWarning("Partie : " + k.Factory + "." + k.Name + " inconnu (ProgressionRework absent ?), remplacé par " + vanilla.Factory + "." + vanilla.Name);
                assetKey = vanilla;
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ importer un mod
    // Déposer un mod (fichier .zip ou dossier) dans BepInEx\mods-to-install, puis cliquer
    // « Ajouter un mod (.zip) », « Rafraîchir les mods » ou au lancement du jeu : le mod est installé dans
    // BepInEx\plugins\<dossier du mod>, puis chargé à chaud.
    //  - le dossier du mod est celui qui contient manifest.json (à la racine du zip ou dans un sous-dossier) ;
    //  - un mod déjà installé (même « id ») est mis à jour à sa place ; l'ancienne version est
    //    sauvegardée dans mods-to-install\backups ;
    //  - le zip ou dossier traité est rangé dans mods-to-install\installed ; en erreur dans errors ; un mod supprimé
    //    depuis le menu dans removed. Anciens noms (mods-a-installer, installés, sauvegardes, erreurs, supprimés) :
    //    renommés au lancement (Migrate).
    static class Importer
    {
        public static string InboxDir { get { return Path.Combine(Paths.BepInExRootPath, "mods-to-install"); } }
        static string OldInboxDir { get { return Path.Combine(Paths.BepInExRootPath, "mods-a-installer"); } }
        const string Installed = "installed", Backups = "backups", Errors = "errors", Removed = "removed", Temp = "temp";
        static readonly string[][] OldNames = {
            new[] { "installés", Installed }, new[] { "sauvegardes", Backups }, new[] { "erreurs", Errors }, new[] { "supprimés", Removed } };
        static string DoneDir { get { return Path.Combine(InboxDir, Installed); } }
        static string BackupDir { get { return Path.Combine(InboxDir, Backups); } }
        internal static string RemovedDir { get { return Path.Combine(InboxDir, Removed); } }

        // Anciens noms (Manager 1.23 et avant) : mods-a-installer et ses sous-dossiers en français, fichier tiers.txt,
        // fichiers lua\ du Manager passés à Debug Tools et Better IA. Renommés ou fusionnés une fois, au lancement.
        static void Migrate()
        {
            try
            {
                if (Directory.Exists(OldInboxDir))
                {
                    if (!Directory.Exists(InboxDir)) Directory.Move(OldInboxDir, InboxDir);
                    else MoveInto(OldInboxDir, InboxDir);
                    ModManagerPlugin.Log.LogInfo("Manager de mods : mods-a-installer renommé en mods-to-install");
                }
                if (Directory.Exists(InboxDir))
                {
                    foreach (string[] n in OldNames)
                    {
                        string o = Path.Combine(InboxDir, n[0]), d = Path.Combine(InboxDir, n[1]);
                        if (!Directory.Exists(o)) continue;
                        if (!Directory.Exists(d)) Directory.Move(o, d); else MoveInto(o, d);
                    }
                    string old = Path.Combine(InboxDir, "LISEZMOI.txt");
                    if (File.Exists(old)) File.Delete(old);   // réécrit en README.txt
                }
                if (File.Exists(ThirdParty.OldFilePath))
                {
                    if (!File.Exists(ThirdParty.FilePath)) File.Move(ThirdParty.OldFilePath, ThirdParty.FilePath);
                    else File.Delete(ThirdParty.OldFilePath);
                }
                // 1.24.0 : menu Debug passé à Debug Tools, « Ménage » à Better IA ; les anciens fichiers du Manager feraient doublon
                string me = Path.GetDirectoryName(typeof(ModManagerPlugin).Assembly.Location);
                foreach (string rel in new[] { Path.Combine("lua", "CreativeSidebar.lua"), Path.Combine(Path.Combine(Path.Combine("lua", "LUI"), "Menus"), "GameMenu.lua.append") })
                {
                    string f = Path.Combine(me, rel);
                    if (File.Exists(f)) File.Delete(f);
                }
                RemoveEmpty(Path.Combine(me, "lua"));
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : migration des anciens dossiers incomplète (" + e.Message + ")"); }
        }

        // déplace le contenu de src dans dst (nom déjà pris : suffixe _2, _3…), puis retire src s'il est vide
        static void MoveInto(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src))
            {
                string t = Free(Path.Combine(dst, Path.GetFileName(f)));
                File.Move(f, t);
            }
            foreach (string d in Directory.GetDirectories(src))
            {
                string t = Path.Combine(dst, Path.GetFileName(d));
                if (Directory.Exists(t)) MoveInto(d, t); else Directory.Move(d, t);
            }
            RemoveEmpty(src);
        }

        static string Free(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path), n = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            for (int k = 2; ; k++) { string p = Path.Combine(dir, n + "_" + k + ext); if (!File.Exists(p) && !Directory.Exists(p)) return p; }
        }

        static void RemoveEmpty(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string d in Directory.GetDirectories(dir)) RemoveEmpty(d);
                if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
            }
            catch { }
        }

        public static void EnsureInbox()
        {
            Migrate();
            try
            {
                Directory.CreateDirectory(InboxDir);
                string readme = Path.Combine(InboxDir, "README.txt");
                string text =
                        "Dépose ici un mod Castle Story (fichier .zip ou dossier contenant manifest.json),\r\n" +
                        "puis clique sur « Rafraîchir » dans le menu MODS, ou relance le jeu.\r\n"+
                        "(Plus simple : menu MODS > « Ajouter (.zip) ».)\r\n\r\n" +
                        "Attention : un mod est du code exécuté par le jeu. N'installe que des mods de sources de confiance.\r\n\r\n" +
                        "Drop a Castle Story mod here (.zip file or folder with manifest.json), then click\r\n" +
                        "\"Refresh\" in the MODS menu, or restart the game (or use \"Add (.zip)\").\r\n" +
                        "Warning: a mod is code run by the game. Only install mods from trusted sources.\r\n";
                if (!File.Exists(readme) || File.ReadAllText(readme, System.Text.Encoding.UTF8).TrimStart('\uFEFF') != text)
                    File.WriteAllText(readme, text, System.Text.Encoding.UTF8);
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Dossier d'import impossible à créer : " + e.Message); }
        }

        static IEnumerable<string> Pending()
        {
            if (!Directory.Exists(InboxDir)) yield break;
            foreach (string f in Directory.GetFiles(InboxDir, "*.zip")) yield return f;
            foreach (string d in Directory.GetDirectories(InboxDir))
            {
                string n = Path.GetFileName(d);
                if (n == Installed || n == Backups || n == Errors || n == Removed || n == Temp) continue;
                yield return d;
            }
        }

        public static bool HasPending() { foreach (string p in Pending()) return true; return false; }

        // zip posé par une mise à jour (Updates) : id du mod attendu. Un paquet qui contient plusieurs mods (modpack,
        // installateur) : c'est le dossier du manifest.json de cet id qui est installé, pas le premier trouvé.
        static readonly Dictionary<string, string> attendus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal static void Attendre(string zip, string id) { attendus[Path.GetFullPath(zip)] = id; }

        // Installe tout ce qui attend ; renvoie le compte rendu (vide si rien à faire).
        public static string Run()
        {
            var lines = new List<string>();
            foreach (string src in new List<string>(Pending()))
            {
                string name = Path.GetFileName(src);
                try
                {
                    string msg = Install(src);
                    lines.Add(Txt.T("Importé : ", "Imported: ") + msg);
                    MoveAside(src, DoneDir);
                }
                catch (Exception e)
                {
                    lines.Add(Txt.T("Import refusé (", "Import refused (") + name + ") : " + e.Message);
                    ModManagerPlugin.Log.LogWarning("Import de " + name + " impossible\n" + e);
                    MoveAside(src, Path.Combine(InboxDir, Errors));
                }
            }
            if (lines.Count > 0) lines.Add(Txt.T("Rappel : un mod est du code exécuté par le jeu, n'installe que des mods de confiance.",
                                                 "Reminder: a mod is code run by the game, only install trusted mods."));
            return string.Join("\n", lines.ToArray());
        }

        // Contenu d'un mod : chemins relatifs (séparateur « / ») -> lecture du fichier.
        static string Install(string src)
        {
            var files = new Dictionary<string, Func<byte[]>>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(src))
            {
                foreach (string f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    string path = f;
                    files[f.Substring(src.Length).TrimStart('\\', '/').Replace('\\', '/')] = () => File.ReadAllBytes(path);
                }
            }
            else
            {
                byte[] zip = File.ReadAllBytes(src);
                foreach (Zip.Entry e in Zip.Read(zip))
                {
                    Zip.Entry entry = e;
                    files[e.Name] = () => Zip.Extract(zip, entry);
                }
            }

            // Racine du mod : le dossier du manifest.json le moins profond (sinon celui des DLL). Un paquet complet
            // (Install.bat, installer\, mods\<Mod>\manifest.json) donne donc mods\<Mod>\ : le reste n'est pas copié.
            // Mise à jour d'un mod précis (Updates) : le manifest.json qui porte son id, s'il y en a un.
            string manifestPath = null, voulu;
            if (attendus.TryGetValue(Path.GetFullPath(src), out voulu))
            {
                attendus.Remove(Path.GetFullPath(src));
                foreach (string rel in files.Keys)
                {
                    if (!Path.GetFileName(rel).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        JObject mj = JObject.Parse(System.Text.Encoding.UTF8.GetString(files[rel]()).TrimStart('\uFEFF'));
                        if (string.Equals((string)mj["id"], voulu, StringComparison.OrdinalIgnoreCase)
                            && (manifestPath == null || Depth(rel) < Depth(manifestPath))) manifestPath = rel;
                    }
                    catch { }
                }
            }
            if (manifestPath == null)
                foreach (string rel in files.Keys)
                    if (Path.GetFileName(rel).Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
                        && (manifestPath == null || Depth(rel) < Depth(manifestPath))) manifestPath = rel;
            string root;
            JObject j = null;
            if (manifestPath != null)
            {
                root = manifestPath.Length > 13 ? manifestPath.Substring(0, manifestPath.Length - 13) : "";
                j = JObject.Parse(System.Text.Encoding.UTF8.GetString(files[manifestPath]()).TrimStart('﻿'));
                if (string.IsNullOrEmpty((string)j["id"]) && j["version_number"] == null) throw new Exception(Txt.T("manifest.json sans « id »", "manifest.json without \"id\""));
            }
            else
            {
                string dll = null;
                foreach (string rel in files.Keys) if (rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && (dll == null || Depth(rel) < Depth(dll))) dll = rel;
                if (dll == null) throw new Exception(Txt.T("ni manifest.json ni DLL dans le mod", "no manifest.json nor DLL in the mod"));
                int cut = dll.LastIndexOf('/');
                root = cut >= 0 ? dll.Substring(0, cut + 1) : "";
            }

            string id = j != null ? (string)j["id"] : null;
            string modName = j != null ? ((string)j["name"] ?? id) : Path.GetFileNameWithoutExtension(src);
            string version = j != null ? ((string)j["version"] ?? "") : "";
            bool ts = j != null && j["version_number"] != null;   // paquet Thunderstore : id = « Auteur-Nom »
            if (ts) { version = (string)j["version_number"] ?? ""; modName = (modName ?? "").Replace('_', ' '); }

            // Dossier cible : celui du mod déjà installé (mise à jour) ; un mod du pack (id castlestoryfix.*, ou déjà rangé
            // dans removed\<Dossier>_*) retourne dans plugins\CastleStoryFix\<Dossier> (sinon l'installateur le prendrait
            // pour un doublon) ; sinon plugins\<dossier du zip>, suffixé s'il est déjà pris par un autre mod.
            Manifest existing;
            string target;
            bool update = false;
            string folder = Safe(root.Length > 0 ? Path.GetFileName(root.TrimEnd('/')) : Path.GetFileNameWithoutExtension(src));
            if (ts) { folder = Safe(Thunderstore.IdOf(folder, modName)); existing = Thunderstore.Find(folder); }
            else if (id == null || !Manifests.ById.TryGetValue(id, out existing)) existing = null;
            if (existing != null && !string.IsNullOrEmpty(existing.Folder)) { target = existing.Folder; update = true; }
            else
            {
                string pack = Path.Combine(Paths.PluginPath, "CastleStoryFix");
                bool packMod = id != null && id.StartsWith("castlestoryfix.", StringComparison.OrdinalIgnoreCase);
                if (!packMod && Directory.Exists(pack))
                    try { packMod = Directory.GetDirectories(RemovedDir, folder + "_*").Length > 0; } catch { }
                string parent = packMod && Directory.Exists(pack) ? pack : Paths.PluginPath;
                target = Path.Combine(parent, folder);
                for (int k = 2; Directory.Exists(target) && Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length > 0; k++)
                    target = Path.Combine(parent, folder + "_" + k);
            }
            string full = Path.GetFullPath(target);
            string pluginsFull = Path.GetFullPath(Paths.PluginPath).TrimEnd('\\', '/');
            full = full.TrimEnd('\\', '/');
            if (full.Length <= pluginsFull.Length || !full.StartsWith(pluginsFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new Exception(Txt.T("dossier cible hors de BepInEx\\plugins", "target folder outside BepInEx\\plugins"));
            update = update && Directory.Exists(full) && Directory.GetFiles(full, "*", SearchOption.AllDirectories).Length > 0;

            // 1. Tous les chemins validés et tout le contenu extrait dans un dossier temporaire : rien n'est touché
            //    dans plugins tant que le mod n'est pas lisible en entier.
            var rels = new List<string>();
            foreach (string key in files.Keys)
            {
                if (!key.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                string rel = key.Substring(root.Length);
                if (rel.Length == 0 || rel.EndsWith("/")) continue;
                if (rel.Contains("..") || rel.StartsWith("/") || rel.Contains(":"))
                    throw new Exception(Txt.T("chemin interdit dans le mod : ", "forbidden path in the mod: ") + rel);
                string dest = Path.GetFullPath(Path.Combine(full, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new Exception(Txt.T("chemin interdit dans le mod : ", "forbidden path in the mod: ") + rel);
                rels.Add(rel);
            }
            if (rels.Count == 0) throw new Exception(Txt.T("mod vide", "empty mod"));
            string tmp = Path.Combine(TmpDir, DateTime.Now.Ticks.ToString());
            try
            {
                foreach (string rel in rels)
                {
                    string t = Path.Combine(tmp, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(t));
                    File.WriteAllBytes(t, files[root + rel]());
                }

                // 2. Sauvegarde de la version en place.
                string bk = null;
                if (update)
                {
                    bk = Path.Combine(BackupDir, Safe(Path.GetFileName(full)) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                    CopyDir(full, bk);
                }

                // 3. Remplacement : les fichiers du nouveau mod, et l'ancien code absent du nouveau retiré (DLL, Lua…).
                //    Les fichiers du joueur (réglages, données) restent. Un mod désactivé le reste.
                try
                {
                    var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string rel in rels)
                    {
                        string dest = Path.Combine(full, rel.Replace('/', Path.DirectorySeparatorChar));
                        if (dest.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !File.Exists(dest) && File.Exists(dest + ".disabled")) dest += ".disabled";
                        wanted.Add(Path.GetFullPath(dest));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        WriteReplacing(dest, File.ReadAllBytes(Path.Combine(tmp, rel.Replace('/', Path.DirectorySeparatorChar))));
                    }
                    if (update)
                        foreach (string f in Directory.GetFiles(full, "*", SearchOption.AllDirectories))
                            if (!wanted.Contains(Path.GetFullPath(f)) && IsCode(f)) Discard(f);
                }
                catch
                {
                    // échec en cours de route : la version d'avant revient
                    try
                    {
                        if (bk != null)
                        {
                            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (string f in Directory.GetFiles(bk, "*", SearchOption.AllDirectories))
                            {
                                string dest = Path.Combine(full, f.Substring(bk.Length).TrimStart('\\', '/'));
                                keep.Add(Path.GetFullPath(dest));
                                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                                WriteReplacing(dest, File.ReadAllBytes(f));
                            }
                            foreach (string f in Directory.GetFiles(full, "*", SearchOption.AllDirectories))
                                if (!keep.Contains(Path.GetFullPath(f))) Discard(f);
                        }
                        else if (Directory.Exists(full)) Directory.Delete(full, true);
                    }
                    catch (Exception r) { ModManagerPlugin.Log.LogError("Retour à la version précédente incomplet : " + r.Message); }
                    throw;
                }
            }
            finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { } }

            int n = rels.Count;
            string where = full.Substring(Path.GetFullPath(Paths.BepInExRootPath).Length).TrimStart('\\', '/');
            ModManagerPlugin.Log.LogInfo("Mod importé : " + modName + " " + version + " -> " + where + " (" + n + " fichier(s))" + (update ? ", ancienne version sauvegardée" : ""));
            return modName + (version.Length > 0 ? " " + version : "") + (update ? Txt.T(" (mis à jour)", " (updated)") : "") + " → " + where;
        }

        static string TmpDir { get { return Path.Combine(InboxDir, Temp); } }

        // code du mod (remplacé à la mise à jour) ; le reste (réglages, sauvegardes du joueur) est gardé
        static bool IsCode(string f)
        {
            string n = Path.GetFileName(f).ToLowerInvariant();
            foreach (string ext in new[] { ".dll", ".dll.disabled", ".pdb", ".mdb", ".lua", ".lua.append", ".exe" })
                if (n.EndsWith(ext)) return true;
            return false;
        }

        // fichier retiré du mod : mis à la corbeille du dossier d'import (une DLL chargée se déplace, elle ne s'efface pas)
        static void Discard(string f)
        {
            try { File.Delete(f); return; } catch { }
            string trash = Path.Combine(TmpDir, "x" + DateTime.Now.Ticks);
            Directory.CreateDirectory(trash);
            File.Move(f, Path.Combine(trash, Path.GetFileName(f)));
        }

        // ---- ajout par le sélecteur de fichiers (null = un zip a été mis en attente, "" = annulé, sinon message)
        public static string PickAndQueue()
        {
            string file;
            try { file = FileDialog.OpenZip(Txt.T("Choisir un mod Castle Story (.zip)", "Choose a Castle Story mod (.zip)")); }
            catch (Exception e)
            {
                ModManagerPlugin.Log.LogWarning("Sélecteur de fichiers indisponible : " + e.Message);
                EnsureInbox();
                try { Application.OpenURL(ModColumn.FileUrl(InboxDir)); } catch { }
                return Txt.T("Le sélecteur de fichiers ne s'ouvre pas ici. Le dossier d'import vient de s'ouvrir : dépose le .zip dedans puis clique sur « Rafraîchir ».",
                             "The file picker cannot open here. The import folder was opened: drop the .zip in it, then click \"Refresh\".");
            }
            if (string.IsNullOrEmpty(file)) return "";
            EnsureInbox();
            string dest = Path.Combine(InboxDir, Path.GetFileName(file));
            if (Path.GetFullPath(file).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) return null;
            try { File.Copy(file, dest, true); }
            catch (Exception e)
            {
                ModManagerPlugin.Log.LogWarning("Copie de " + file + " impossible : " + e.Message);
                return Txt.T("Copie du .zip impossible : ", "Cannot copy the .zip: ") + e.Message;
            }
            ModManagerPlugin.Log.LogInfo("Mod choisi pour import : " + file);
            return null;
        }

        // ---- suppression
        static bool IsSelf(string id) { return string.Equals(id, "castlestoryfix.modmanager", StringComparison.OrdinalIgnoreCase); }

        public static string DisplayName(string id)
        {
            Manifest m;
            if (id != null && Manifests.ById.TryGetValue(id, out m) && !string.IsNullOrEmpty(m.Name)) return ModLang.Name(m);
            PluginInfo info;
            if (id != null && Chainloader.PluginInfos.TryGetValue(id, out info) && info != null) return info.Metadata.Name;
            return id ?? "?";
        }

        public static string CannotRemove(string id)
        {
            if (string.IsNullOrEmpty(id)) return Txt.T("Choisis d'abord un mod dans la liste.", "Select a mod in the list first.");
            if (IsSelf(id)) return Txt.T("Le Mod Manager ne peut pas se supprimer lui-même (utilise le désinstalleur du modpack).",
                                         "The mod manager cannot remove itself (use the modpack uninstaller).");
            if (FilesOf(id) == null) return Txt.T("Fichiers de ce mod introuvables dans BepInEx\\plugins.", "This mod's files were not found in BepInEx\\plugins.");
            return null;
        }

        public static string Dependents(string id)
        {
            var names = new List<string>();
            foreach (Manifest m in Manifests.ById.Values)
                foreach (Dep r in m.Requires)
                    if (string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) names.Add(string.IsNullOrEmpty(m.Name) ? m.Id : ModLang.Name(m));
            return string.Join(", ", names.ToArray());
        }

        // Ce qu'il faut ranger : le dossier du mod s'il lui est propre (manifest.json), sinon sa seule DLL.
        static string FilesOf(string id)
        {
            string plugins = Path.GetFullPath(Paths.PluginPath).TrimEnd('\\', '/');
            Manifest m;
            if (Manifests.ById.TryGetValue(id, out m) && Directory.Exists(m.Folder))
            {
                string f = Path.GetFullPath(m.Folder).TrimEnd('\\', '/');
                // un dossier qui contient d'autres mods (ex. plugins\CastleStoryFix) n'est pas propre au mod
                bool shared = false;
                foreach (Manifest o in Manifests.ById.Values)
                    if (o != m && (Path.GetFullPath(o.Folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) shared = true;
                if (!shared && f.Length > plugins.Length && f.StartsWith(plugins, StringComparison.OrdinalIgnoreCase)) return f;
            }
            PluginInfo info;
            if (Chainloader.PluginInfos.TryGetValue(id, out info) && info != null && File.Exists(info.Location)) return info.Location;
            return null;
        }

        public static string Remove(string id)
        {
            string what = FilesOf(id);
            if (what == null) throw new Exception(Txt.T("fichiers introuvables", "files not found"));
            string name = DisplayName(id);
            string dir = RemovedDir;
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, Path.GetFileName(what) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            if (Directory.Exists(what)) Directory.Move(what, dest);
            else { Directory.CreateDirectory(dest); File.Move(what, Path.Combine(dest, Path.GetFileName(what))); }
            ModManagerPlugin.Log.LogInfo("Mod supprimé : " + name + " (rangé dans " + dest + ")");
            return Txt.T("Supprimé : ", "Removed: ") + name + Txt.T(" (rangé dans mods-to-install\\removed). Redémarre le jeu pour retirer aussi ce qu'il avait déjà changé dans la partie.",
                                                                     " (moved to mods-to-install\\removed). Restart the game to also undo what it already changed.");
        }

        // Écrit un fichier en remplaçant l'existant même s'il est utilisé (DLL chargée par le jeu) :
        // nouveau contenu dans .new, l'ancien renommé en .old (un renommage passe là où l'écrasement échoue),
        // puis .new renommé. Les .old restants sont effacés au prochain lancement.
        static void WriteReplacing(string dest, byte[] data)
        {
            if (!File.Exists(dest)) { File.WriteAllBytes(dest, data); return; }
            string tmp = dest + ".new", old = dest + ".old";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(old)) { try { File.Delete(old); } catch { old = dest + "." + DateTime.Now.Ticks + ".old"; } }
            File.Move(dest, old);
            File.Move(tmp, dest);
            try { File.Delete(old); } catch { } // encore utilisé : sera effacé au prochain lancement
        }

        public static void CleanOld()
        {
            try
            {
                try { if (Directory.Exists(TmpDir)) Directory.Delete(TmpDir, true); } catch { } // restes d'un import (anciennes DLL)
                // seulement les restes d'un remplacement : le fichier remplacé existe à côté
                foreach (string pat in new[] { "*.old", "*.new" })
                    foreach (string f in Directory.GetFiles(Paths.PluginPath, pat, SearchOption.AllDirectories))
                    {
                        string bas = f.Substring(0, f.Length - 4);
                        int tick = bas.LastIndexOf('.');
                        if (!File.Exists(bas) && tick > 0 && pat == "*.old") bas = bas.Substring(0, tick); // nom.<ticks>.old
                        if (File.Exists(bas)) try { File.Delete(f); } catch { }
                    }
            }
            catch { }
        }

        static int Depth(string rel) { int d = 0; foreach (char c in rel) if (c == '/') d++; return d; }

        static string Safe(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            s = s.Trim().Trim('.');
            return s.Length == 0 ? "mod" : s;
        }

        static void CopyDir(string from, string to)
        {
            foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(to, f.Substring(from.Length).TrimStart('\\', '/'));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(f, dest, true);
            }
        }

        static void MoveAside(string src, string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string dest = Path.Combine(dir, Path.GetFileName(src));
                if (File.Exists(dest) || Directory.Exists(dest))
                    dest = Path.Combine(dir, Path.GetFileNameWithoutExtension(src) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + Path.GetExtension(src));
                if (Directory.Exists(src)) Directory.Move(src, dest); else File.Move(src, dest);
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Impossible de ranger " + src + " : " + e.Message); }
        }
    }

    // Sélecteur de fichiers natif de Windows (comdlg32), modal sur la fenêtre du jeu.
    static class FileDialog
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        class OFN
        {
            public int lStructSize; public IntPtr hwndOwner, hInstance;
            public string lpstrFilter, lpstrCustomFilter; public int nMaxCustFilter, nFilterIndex;
            public IntPtr lpstrFile; public int nMaxFile;
            public string lpstrFileTitle; public int nMaxFileTitle;
            public string lpstrInitialDir, lpstrTitle; public int Flags; public short nFileOffset, nFileExtension;
            public string lpstrDefExt; public IntPtr lCustData, lpfnHook; public string lpTemplateName;
            public IntPtr pvReserved; public int dwReserved, FlagsEx;
        }

        [System.Runtime.InteropServices.DllImport("comdlg32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool GetOpenFileNameW([System.Runtime.InteropServices.In, System.Runtime.InteropServices.Out] OFN ofn);
        [System.Runtime.InteropServices.DllImport("comdlg32.dll")] static extern int CommDlgExtendedError();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetActiveWindow();

        // Chemin choisi, null si annulé ; exception si la boîte ne peut pas s'ouvrir.
        public static string OpenZip(string title)
        {
            const int size = 2048;
            IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(size * 2);
            try
            {
                for (int i = 0; i < size * 2; i++) System.Runtime.InteropServices.Marshal.WriteByte(buf, i, 0);
                var o = new OFN();
                o.lStructSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(OFN));
                o.hwndOwner = GetActiveWindow();
                o.lpstrFilter = "Mods (*.zip)\0*.zip\0\0";
                o.nFilterIndex = 1;
                o.lpstrFile = buf; o.nMaxFile = size;
                o.lpstrInitialDir = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                o.lpstrTitle = title;
                o.Flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000008; // EXPLORER | FILEMUSTEXIST | PATHMUSTEXIST | NOCHANGEDIR
                if (GetOpenFileNameW(o)) return System.Runtime.InteropServices.Marshal.PtrToStringUni(buf);
                int err = CommDlgExtendedError();
                if (err != 0) throw new Exception("erreur " + err);
                return null;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }
    }

    // Lecteur zip minimal (.NET 3.5 n'en a pas, et le DeflateStream de Mono a besoin d'une
    // bibliothèque native absente du jeu) : méthodes « stocké » (0) et « deflate » (8).
    static class Zip
    {
        public class Entry { public string Name; public int Method, Flags; public long Offset, CompSize, Size; }

        static int U16(byte[] b, long o) { return b[o] | (b[o + 1] << 8); }
        static long U32(byte[] b, long o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }

        // Noms sans drapeau UTF-8 : page de code OEM 850 (celle de l'Explorateur Windows en français).
        const string Cp850 = "\u00c7\u00fc\u00e9\u00e2\u00e4\u00e0\u00e5\u00e7\u00ea\u00eb\u00e8\u00ef\u00ee\u00ec\u00c4\u00c5\u00c9\u00e6\u00c6\u00f4\u00f6\u00f2\u00fb\u00f9\u00ff\u00d6\u00dc\u00f8\u00a3\u00d8\u00d7\u0192\u00e1\u00ed\u00f3\u00fa\u00f1\u00d1\u00aa\u00ba\u00bf\u00ae\u00ac\u00bd\u00bc\u00a1\u00ab\u00bb\u2591\u2592\u2593\u2502\u2524\u00c1\u00c2\u00c0\u00a9\u2563\u2551\u2557\u255d\u00a2\u00a5\u2510\u2514\u2534\u252c\u251c\u2500\u253c\u00e3\u00c3\u255a\u2554\u2569\u2566\u2560\u2550\u256c\u00a4\u00f0\u00d0\u00ca\u00cb\u00c8\u0131\u00cd\u00ce\u00cf\u2518\u250c\u2588\u2584\u00a6\u00cc\u2580\u00d3\u00df\u00d4\u00d2\u00f5\u00d5\u00b5\u00fe\u00de\u00da\u00db\u00d9\u00fd\u00dd\u00af\u00b4\u00ad\u00b1\u2017\u00be\u00b6\u00a7\u00f7\u00b8\u00b0\u00a8\u00b7\u00b9\u00b3\u00b2\u25a0\u00a0";
        static string Oem(byte[] b, int start, int len)
        {
            var c = new char[len];
            for (int i = 0; i < len; i++) { byte x = b[start + i]; c[i] = x < 128 ? (char)x : Cp850[x - 128]; }
            return new string(c);
        }

        public static List<Entry> Read(byte[] z)
        {
            long eocd = -1;
            for (long i = z.Length - 22; i >= Math.Max(0, z.Length - 65557); i--)
                if (U32(z, i) == 0x06054b50) { eocd = i; break; }
            if (eocd < 0) throw new Exception(Txt.T("fichier zip invalide", "invalid zip file"));
            int count = U16(z, eocd + 10);
            long p = U32(z, eocd + 16);
            var list = new List<Entry>();
            for (int k = 0; k < count; k++)
            {
                if (U32(z, p) != 0x02014b50) throw new Exception(Txt.T("répertoire zip abîmé", "corrupt zip directory"));
                int flags = U16(z, p + 8), nameLen = U16(z, p + 28), extraLen = U16(z, p + 30), commentLen = U16(z, p + 32);
                var e = new Entry
                {
                    Flags = flags, Method = U16(z, p + 10), CompSize = U32(z, p + 20), Size = U32(z, p + 24),
                    Offset = U32(z, p + 42), Name = ((flags & 0x800) != 0 ? System.Text.Encoding.UTF8.GetString(z, (int)p + 46, nameLen) : Oem(z, (int)p + 46, nameLen)).Replace('\\', '/'),
                };
                if ((flags & 1) != 0) throw new Exception(Txt.T("zip protégé par mot de passe : ", "password-protected zip: ") + e.Name);
                if (!e.Name.EndsWith("/")) list.Add(e);
                p += 46 + nameLen + extraLen + commentLen;
            }
            return list;
        }

        public static byte[] Extract(byte[] z, Entry e)
        {
            long o = e.Offset;
            if (U32(z, o) != 0x04034b50) throw new Exception(Txt.T("entrée zip abîmée : ", "corrupt zip entry: ") + e.Name);
            long data = o + 30 + U16(z, o + 26) + U16(z, o + 28);
            if (e.Method == 0) { var r = new byte[e.Size]; Array.Copy(z, data, r, 0, e.Size); return r; }
            if (e.Method == 8) return Inflate.Run(z, (int)data, (int)e.Size);
            throw new Exception(Txt.T("compression non gérée (", "unsupported compression (") + e.Method + ") : " + e.Name);
        }
    }

    // Décompression deflate (RFC 1951), d'après « puff » de Mark Adler.
    sealed class Inflate
    {
        class Huff { public short[] Count = new short[16], Symbol; public Huff(int n) { Symbol = new short[n]; } }

        static readonly short[] LBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
        static readonly short[] LExt = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly short[] DBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
        static readonly short[] DExt = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
        static readonly int[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

        byte[] input; int pos, bitBuf, bitCnt;
        byte[] output; int outPos;

        Inflate(byte[] src, int start, int size) { input = src; pos = start; output = new byte[size]; }

        public static byte[] Run(byte[] src, int start, int size)
        {
            var s = new Inflate(src, start, size);
            int last;
            do
            {
                last = s.Bits(1);
                int type = s.Bits(2);
                if (type == 0) s.Stored();
                else if (type == 1) s.Fixed();
                else if (type == 2) s.Dynamic();
                else throw new Exception("deflate : bloc invalide");
            } while (last == 0);
            if (s.outPos != size) throw new Exception("deflate : taille incorrecte");
            return s.output;
        }

        int Bits(int need)
        {
            int val = bitBuf;
            while (bitCnt < need)
            {
                if (pos >= input.Length) throw new Exception(Txt.T("zip : données tronquées", "zip: truncated data"));
                val |= input[pos++] << bitCnt;
                bitCnt += 8;
            }
            bitBuf = val >> need;
            bitCnt -= need;
            return val & ((1 << need) - 1);
        }

        void Put(byte b) { if (outPos >= output.Length) throw new Exception(Txt.T("zip : trop de données", "zip: too much data")); output[outPos++] = b; }

        void Stored()
        {
            bitBuf = 0; bitCnt = 0;
            int len = input[pos] | (input[pos + 1] << 8);
            pos += 4;
            for (int i = 0; i < len; i++) Put(input[pos++]);
        }

        int Decode(Huff h)
        {
            int code = 0, first = 0, index = 0;
            for (int len = 1; len < 16; len++)
            {
                code |= Bits(1);
                int count = h.Count[len];
                if (code - count < first) return h.Symbol[index + (code - first)];
                index += count; first += count; first <<= 1; code <<= 1;
            }
            throw new Exception("deflate : code invalide");
        }

        static void Construct(Huff h, short[] length, int offset, int n)
        {
            for (int i = 0; i < 16; i++) h.Count[i] = 0;
            for (int s = 0; s < n; s++) h.Count[length[offset + s]]++;
            var offs = new short[16];
            for (int len = 1; len < 15; len++) offs[len + 1] = (short)(offs[len] + h.Count[len]);
            for (int s = 0; s < n; s++) if (length[offset + s] != 0) h.Symbol[offs[length[offset + s]]++] = (short)s;
        }

        void Codes(Huff lencode, Huff distcode)
        {
            int sym;
            do
            {
                sym = Decode(lencode);
                if (sym < 256) Put((byte)sym);
                else if (sym > 256)
                {
                    sym -= 257;
                    if (sym >= 29) throw new Exception("deflate : longueur invalide");
                    int len = LBase[sym] + Bits(LExt[sym]);
                    int ds = Decode(distcode);
                    int dist = DBase[ds] + Bits(DExt[ds]);
                    if (dist > outPos) throw new Exception("deflate : distance invalide");
                    for (int i = 0; i < len; i++) Put(output[outPos - dist]);
                }
            } while (sym != 256);
        }

        static Huff fixedLen, fixedDist;
        void Fixed()
        {
            if (fixedLen == null)
            {
                var l = new short[320];
                int s = 0;
                for (; s < 144; s++) l[s] = 8;
                for (; s < 256; s++) l[s] = 9;
                for (; s < 280; s++) l[s] = 7;
                for (; s < 288; s++) l[s] = 8;
                var fl = new Huff(288); Construct(fl, l, 0, 288);
                for (s = 0; s < 30; s++) l[s] = 5;
                var fd = new Huff(30); Construct(fd, l, 0, 30);
                fixedLen = fl; fixedDist = fd;
            }
            Codes(fixedLen, fixedDist);
        }

        void Dynamic()
        {
            var lengths = new short[320];
            int nlen = Bits(5) + 257, ndist = Bits(5) + 1, ncode = Bits(4) + 4;
            if (nlen > 286 || ndist > 30) throw new Exception(Txt.T("zip : en-tête invalide", "zip: invalid header"));
            int index;
            for (index = 0; index < ncode; index++) lengths[Order[index]] = (short)Bits(3);
            for (; index < 19; index++) lengths[Order[index]] = 0;
            var lencode = new Huff(288); var distcode = new Huff(30);
            Construct(lencode, lengths, 0, 19);
            index = 0;
            while (index < nlen + ndist)
            {
                int sym = Decode(lencode);
                if (sym < 16) lengths[index++] = (short)sym;
                else
                {
                    short len = 0;
                    if (sym == 16) { if (index == 0) throw new Exception(Txt.T("zip : répétition invalide", "zip: invalid repeat")); len = lengths[index - 1]; sym = 3 + Bits(2); }
                    else if (sym == 17) sym = 3 + Bits(3);
                    else sym = 11 + Bits(7);
                    if (index + sym > nlen + ndist) throw new Exception("deflate : trop de longueurs");
                    while (sym-- > 0) lengths[index++] = len;
                }
            }
            Construct(lencode, lengths, 0, nlen);
            Construct(distcode, lengths, nlen, ndist);
            Codes(lencode, distcode);
        }
    }

    // ------------------------------------------------------------------ textes

    static class Txt
    {
        // langue du jeu (I2 Localization) : français si la langue courante est le français, anglais sinon.
        // Lue une fois, puis relue seulement quand le jeu change de langue (OnLocalizeEvent), jamais par image.
        // Langue pas encore connue (tout début du chargement) : français, sans mémoriser.
        // Avant la première scène (chargement des plugins) : pas lue, pour ne pas initialiser la traduction du jeu trop tôt.
        static int french = -1;       // -1 : à lire
        static bool hooked;
        internal static bool Ready;   // première scène chargée (ModManagerPlugin.OnSceneLoaded)
        static bool French
        {
            get
            {
                if (french >= 0) return french == 1;
                bool fr = FromSettings();
                if (!Ready) return fr;   // plugins loading: not memorised, the game may still change it
                try { if (!hooked) { hooked = true; I2.Loc.LocalizationManager.OnLocalizeEvent += () => french = -1; } } catch { }
                french = fr ? 1 : 0;
                return fr;
            }
        }
        // 1.29.2: the game's language is the one of its user settings (Info/UserSettings/Current.json, "localization" →
        // "language"), applied to I2 by I2Helper.InitIfNeeded only on the first translated text. Its value is the
        // __LANGUAGE_NAME of a language asset (a GUID, e.g. French = a6fd2d3f-…, Info/Languages/French/meta.json with
        // __LANGUAGE_CODE "fr-CA"), so I2's CurrentLanguage is that GUID and PlayerPrefs "I2 Language" too: testing "fr" on
        // them (1.27–1.29.1) always said English. Read here from the files the game reads, without starting I2.
        static bool FromSettings()
        {
            try
            {
                string lang = null;
                string cur = System.IO.Path.Combine("Info", System.IO.Path.Combine("UserSettings", "Current.json"));
                if (System.IO.File.Exists(cur))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(cur), "\"localization\"\\s*:\\s*\\{[^}]*\"language\"\\s*:\\s*\"([^\"]*)\"");
                    if (m.Success) lang = m.Groups[1].Value.Trim();
                }
                if (string.IsNullOrEmpty(lang))
                {
                    // no setting yet: what I2 picked (code first)
                    try { string code = I2.Loc.LocalizationManager.CurrentLanguageCode ?? ""; if (code.Length > 0) return code.StartsWith("fr", StringComparison.OrdinalIgnoreCase); } catch { }
                    return UnityEngine.Application.systemLanguage == UnityEngine.SystemLanguage.French;
                }
                if (lang.StartsWith("fr", StringComparison.OrdinalIgnoreCase)) return true;      // "French", "fr-CA"…
                if (lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return false;
                string dir = System.IO.Path.Combine("Info", "Languages");
                if (System.IO.Directory.Exists(dir))
                    foreach (string d in System.IO.Directory.GetDirectories(dir))
                    {
                        string meta = System.IO.Path.Combine(d, "meta.json");
                        if (!System.IO.File.Exists(meta)) continue;
                        string t = System.IO.File.ReadAllText(meta);
                        if (t.IndexOf(lang, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var c = System.Text.RegularExpressions.Regex.Match(t, "\"__LANGUAGE_CODE\"\\s*:\\s*\"([^\"]*)\"");
                        if (c.Success) return c.Groups[1].Value.StartsWith("fr", StringComparison.OrdinalIgnoreCase);
                        return System.IO.Path.GetFileName(d).StartsWith("fr", StringComparison.OrdinalIgnoreCase);
                    }
                return false;
            }
            catch { return false; }
        }
        public static string T(string fr, string en) { return French ? fr : en; }
        internal static bool IsFrench { get { return French; } }
        public static string Lit(string s) { return "&&" + s; } // texte affiché tel quel (pas de traduction du jeu)
        // titre d'une case : le jeu cache toute case dont le titre contient « Debug » (Container.cs, éléments de
        // débogage) — « Debug Tools » disparaissait de la liste. Les titres s'affichent en capitales : « DEBUG »
        // ne change rien à l'écran et n'est plus filtré.
        public static string LitTitre(string s) { return Lit(s == null ? s : s.Replace("Debug", "DEBUG")); }
    }

    // ------------------------------------------------------------------ construction du menu

    static class MenuInjector
    {
        public enum Result { NotReady, Done, AlreadyThere, Failed }

        const string ContentPath = "Scrollable/Content Area/ScrollRect/Viewport/Content";
        const string LeftModsName = "Left: Mods";
        const string MiddleModsName = "Middle: Mods";

        // Éléments injectés, pour pouvoir reconstruire le menu après un rafraîchissement.
        static GameObject leftModsObj, middleModsObj;
        static Container leftRef, middleRef;
        static Container.Item leftSlotRef, middleSlotRef, modsBtnRef;
        static GameObject rightModsObj;
        static Container rightRef;
        static Container.Item rightSlotRef;

        // Remplace "Left: Mods" et "Middle: Mods" par des copies neuves (nouvelle liste de mods),
        // en gardant le bouton MODS du menu principal, et rouvre le menu s'il était affiché.
        // après la vérification des mises à jour : la liste est refaite seulement si le menu MODS n'est pas affiché
        // (rien ne bouge sous les yeux du joueur ; sinon ce sera au prochain Rafraîchir)
        internal static void RebuildIfClosed()
        {
            if (leftModsObj == null || leftModsObj.activeInHierarchy || ModManagerPlugin.Busy) return;
            try { Rebuild(); } catch (Exception e) { ModManagerPlugin.Log.LogWarning("Mises à jour : liste des mods non refaite (" + e.Message + ")"); }
        }

        public static bool Rebuild()
        {
            if (leftModsObj == null || middleModsObj == null || leftRef == null || middleRef == null)
                return TryInject(default(Scene)) == Result.Done;
            bool wasOpen = leftModsObj.activeInHierarchy;
            leftRef.items.Remove(leftSlotRef);
            middleRef.items.Remove(middleSlotRef);
            leftModsObj.SetActive(false);
            middleModsObj.SetActive(false);
            if (rightRef != null && rightSlotRef != null) rightRef.items.Remove(rightSlotRef);
            if (rightModsObj != null) { rightModsObj.SetActive(false); UnityEngine.Object.DestroyImmediate(rightModsObj); }
            rightModsObj = null; rightSlotRef = null; rightRef = null;
            UnityEngine.Object.DestroyImmediate(leftModsObj);
            UnityEngine.Object.DestroyImmediate(middleModsObj);
            leftModsObj = middleModsObj = null;
            Result r = TryInject(default(Scene));
            if (r != Result.Done) return false;
            if (wasOpen && modsBtnRef != null) Container.RunActions(modsBtnRef.actionItems);
            return true;
        }

        static readonly MethodInfo memberwiseClone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        public static Result TryInject(Scene scene)
        {
            try
            {
                Transform main = FindMainMenu();
                if (main == null) return Result.NotReady;

                Transform leftT = main.Find("Main (H)/Left");
                Transform middleT = main.Find("Main (H)/Middle");
                if (leftT == null || middleT == null) return Result.NotReady;
                if (leftT.Find(LeftModsName) != null) return Result.AlreadyThere;

                Container left = leftT.GetComponent<Container>();
                Container middle = middleT.GetComponent<Container>();
                Transform leftMainT = leftT.Find("Left: Main");
                Transform leftOptionsT = leftT.Find("Left: Options");
                Transform leftSettingsT = leftT.Find("Left: Settings");
                Transform middleSettingsT = middleT.Find("Middle: Settings");
                if (left == null || middle == null || leftMainT == null || leftOptionsT == null || leftSettingsT == null || middleSettingsT == null)
                    return Result.NotReady;
                Container leftMain = leftMainT.GetComponent<Container>();
                if (leftMain == null || leftMain.items.Count == 0) return Result.NotReady;
                // On ne clone que des menus fermés (sinon leurs éléments affichés seraient copiés).
                if (leftSettingsT.gameObject.activeSelf || middleSettingsT.gameObject.activeSelf) return Result.NotReady;

                var pages = ModCatalog.Build();
                if (pages.Count == 0)
                {
                    ModManagerPlugin.Log.LogInfo("Manager de mods : aucun mod avec des réglages, bouton MODS non ajouté");
                    return Result.Failed;
                }

                Inject(main, left, middle, leftMain, leftOptionsT.GetComponent<Container>(), leftSettingsT, middleSettingsT, pages);
                var noms = new System.Text.StringBuilder();
                foreach (ModPage p in pages) noms.Append(noms.Length > 0 ? ", " : "").Append(p.Title).Append(p.Etat != 0 ? "[" + p.Etat + "]" : "");
                ModManagerPlugin.Log.LogInfo("Manager de mods : bouton MODS ajouté au menu principal (" + pages.Count + " mod(s) : " + noms + ")");
                return Result.Done;
            }
            catch (Exception e)
            {
                ModManagerPlugin.Log.LogError("Manager de mods : impossible d'ajouter le menu, le menu du jeu reste d'origine.\n" + e);
                return Result.Failed;
            }
        }

        static void Inject(Transform main, Container left, Container middle, Container leftMain, Container leftOptions,
                           Transform leftSettingsT, Transform middleSettingsT, List<ModPage> pages)
        {
            Container leftSettings = leftSettingsT.GetComponent<Container>();

            // ---- modèles pris dans les menus du jeu
            Container.Item optionsBtn = FindItem(leftMain, it => it.titleText == "##mainmenu_options" && it.original != null);
            Container.Item headerTpl = FindItem(leftSettings, it => it.titleText == "##mainmenu_options_settings" && it.original != null);
            Container.Item categoryTpl = FindItem(leftSettings, it => it.containerPopulatorOperation == LegacyBaseMenu.Operation.OptionsGeneral);
            Container.Item spacerTpl = FindItem(leftSettings, it => it.original != null && it.original.name.Contains("Spacer"));
            Container.Item refreshTpl = FindItem(leftSettings, it => it.containerPopulatorOperation == LegacyBaseMenu.Operation.Apply && it.original != null);
            Container.Item backTpl = FindItem(leftOptions, it => it.titleText == "##mainmenu_options_back" && it.menuContext == Container.MenuContext.Title);
            Container.Item leftSettingsSlot = FindItem(left, it => it.instance != null && it.instance.transform == leftSettingsT);
            Container.Item middleSettingsSlot = FindItem(middle, it => it.instance != null && it.instance.transform == middleSettingsT);

            Transform pageGeneralT = middleSettingsT.Find("Middle: Options: Settings: General");
            Transform pageAudioT = middleSettingsT.Find("Middle: Options: Settings: Audio");
            if (pageGeneralT == null || pageAudioT == null) throw new Exception("pages d'options introuvables");
            Container generalContent = pageGeneralT.Find(ContentPath).GetComponent<Container>();
            Container audioContent = pageAudioT.Find(ContentPath).GetComponent<Container>();
            Container.Item checkboxTpl = FindItem(generalContent, it => it.containerPopulatorOperation == LegacyBaseMenu.Operation.ShowWelcomeScreenAtGameStart);
            Container.Item inputTpl = FindItem(generalContent, it => it.containerPopulatorOperation == LegacyBaseMenu.Operation.MultiplayerPort);
            Container.Item sliderTpl = FindItem(audioContent, it => it.containerPopulatorOperation == LegacyBaseMenu.Operation.MasterVolume);

            if (optionsBtn == null || headerTpl == null || categoryTpl == null || spacerTpl == null || backTpl == null
                || leftSettingsSlot == null || middleSettingsSlot == null || checkboxTpl == null || inputTpl == null || sliderTpl == null)
                throw new Exception("modèle d'élément introuvable dans les menus du jeu");
            if (optionsBtn.actionItems.Count < 4) throw new Exception("actions du bouton Options inattendues");

            // Couleurs de l'onglet sélectionné, comme dans les options.
            var categoriesMenu = leftSettingsT.GetComponent<LegacyOptionCategoriesMenu>();

            // ---- colonne centrale : "Middle: Mods" (copie de "Middle: Settings", une page par mod)
            GameObject middleModsGO = UnityEngine.Object.Instantiate(middleSettingsT.gameObject);
            middleModsGO.name = MiddleModsName;
            middleModsGO.transform.SetParent(middle.transform, false);
            middleModsGO.transform.SetSiblingIndex(middleSettingsT.GetSiblingIndex() + 1); // même place que les options
            middleModsGO.SetActive(false);
            RemoveComponent<ContainerBindingsPopulator>(middleModsGO);
            Container middleMods = middleModsGO.GetComponent<Container>();
            Transform templatePage = middleModsGO.transform.Find("Middle: Options: Settings: General");
            // Les autres pages d'options copiées ne servent pas.
            var toDelete = new List<GameObject>();
            foreach (Transform child in middleModsGO.transform)
                if (child != templatePage) toDelete.Add(child.gameObject);
            foreach (GameObject go in toDelete) UnityEngine.Object.DestroyImmediate(go);
            middleMods.items = new List<Container.Item>();

            var pageContainees = new List<Containee>();
            foreach (ModPage page in pages)
            {
                GameObject pageGO = UnityEngine.Object.Instantiate(templatePage.gameObject);
                pageGO.name = "Middle: Mods: " + page.Guid;
                pageGO.transform.SetParent(middleModsGO.transform, false);
                pageGO.SetActive(false);
                Containee pageContainee = pageGO.GetComponent<Containee>();
                pageContainee.container = middleMods;
                RetitlePage(pageGO.transform, page.Title);

                Transform contentT = pageGO.transform.Find(ContentPath);
                GameObject contentGO = contentT.gameObject;
                foreach (LegacyBaseMenu m in contentGO.GetComponents<LegacyBaseMenu>()) UnityEngine.Object.DestroyImmediate(m);
                Container content = contentGO.GetComponent<Container>();
                ClearDynamicInstances(content);
                content.items = new List<Container.Item>();
                var behaviour = contentGO.AddComponent<ModPageBehaviour>();
                behaviour.Setup(content, page, checkboxTpl, sliderTpl, inputTpl);
                try { ModSheet.Creer(pageGO.transform, page); }
                catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : fiche du mod impossible (" + e.Message + ")"); }

                Container.Item slot = CloneItem(middleSettingsSlot);
                slot.instance = pageContainee;
                slot.isDynamic = false;
                slot.currentState = Containee.State.Closed;
                slot.targetState = Containee.State.None;
                slot.isDefaultInGroup = pageContainees.Count == 0;
                slot.group = Container.Item.Group.Alpha;
                slot.menuContext = Container.MenuContext.Both;
                slot.actionItems = new List<Container.Item.ActionItem>();
                middleMods.items.Add(slot);
                pageContainees.Add(pageContainee);
            }
            UnityEngine.Object.DestroyImmediate(templatePage.gameObject);

            Container.Item middleSlot = CloneItem(middleSettingsSlot);
            middleSlot.instance = middleModsGO.GetComponent<Containee>();
            middleSlot.instance.container = middle;
            middleSlot.isDynamic = false;
            middleSlot.currentState = Containee.State.Closed;
            middleSlot.targetState = Containee.State.None;
            middleSlot.actionItems = new List<Container.Item.ActionItem>();
            middle.items.Add(middleSlot);

            // ---- colonne de gauche : "Left: Mods" (copie de "Left: Settings")
            GameObject leftModsGO = UnityEngine.Object.Instantiate(leftSettingsT.gameObject);
            leftModsGO.name = LeftModsName;
            leftModsGO.transform.SetParent(left.transform, false);
            leftModsGO.transform.SetSiblingIndex(leftSettingsT.GetSiblingIndex() + 1);
            leftModsGO.SetActive(false);
            RemoveComponent<LegacyOptionActionsMenu>(leftModsGO);
            RemoveComponent<LegacyOptionCategoriesMenu>(leftModsGO);
            Container leftMods = leftModsGO.GetComponent<Container>();
            ClearDynamicInstances(leftMods);

            var bread = leftModsGO.GetComponent<BreadBarClient>();
            if (bread != null)
            {
                bread._path = Txt.Lit(Txt.T("Mods", "Mods"));
                bread.navParent = leftMain.GetComponent<BreadBarClient>();
                bread.navChildren = new List<BreadBarClient>();
                bread.buttons = new List<BreadBarClient.Btn>();
                bread.isNavRoot = false;
                bread.closingClient = null; // sinon le fil d'Ariane des options réapparaît à la fermeture
            }

            var leftItems = new List<Container.Item>();
            Container.Item header = CloneItem(headerTpl);
            header.titleText = Txt.Lit(Txt.T("Mods", "Mods"));
            header.localizeTitle = header.titleText;
            header.actionItems = new List<Container.Item.ActionItem>();
            leftItems.Add(header);

            // barre de recherche (Recherche.cs) : une case de la colonne, juste sous le titre
            int rechercheIndex = leftItems.Count;
            // même case que les boutons du bas (Ajouter / Supprimer / Rafraîchir), un champ de saisie la recouvre
            Container.Item recherche = CloneItem(refreshTpl ?? categoryTpl);
            recherche.titleText = Txt.Lit(" ");
            recherche.localizeTitle = recherche.titleText;
            recherche.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
            recherche.actionItems = new List<Container.Item.ActionItem>();
            leftItems.Add(recherche);

            var categoryIndices = new List<int>();
            for (int i = 0; i < pages.Count; i++)
            {
                Container.Item cat = CloneItem(categoryTpl);
                cat.titleText = Txt.LitTitre(pages[i].Title);
                cat.subtitleText = Txt.Lit(pages[i].Summary ?? "");
                cat.localizeTitle = cat.titleText;
                cat.localizeSubtitle = cat.subtitleText;
                cat.IsSubtitleCaps = false;
                cat.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
                cat.actionItems = new List<Container.Item.ActionItem> { Open(pageContainees[i]) };
                categoryIndices.Add(leftItems.Count);
                leftItems.Add(cat);
            }

            Container.Item spacer = CloneItem(spacerTpl);
            spacer.actionItems = new List<Container.Item.ActionItem>();
            leftItems.Add(spacer);

            int refreshIndex = -1, addIndex = -1, removeIndex = -1;
            if (refreshTpl != null)
            {
                Container.Item add = CloneItem(refreshTpl);
                add.titleText = Txt.Lit(Txt.T("Ajouter (.zip)", "Add (.zip)"));
                add.localizeTitle = add.titleText;
                add.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
                add.actionItems = new List<Container.Item.ActionItem>();
                addIndex = leftItems.Count;
                leftItems.Add(add);

                Container.Item remove = CloneItem(refreshTpl);
                remove.titleText = Txt.Lit(Txt.T("Supprimer", "Remove"));
                remove.localizeTitle = remove.titleText;
                remove.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
                remove.actionItems = new List<Container.Item.ActionItem>();
                removeIndex = leftItems.Count;
                leftItems.Add(remove);

                Container.Item refresh = CloneItem(refreshTpl);
                refresh.titleText = Txt.Lit(Txt.T("Rafraîchir", "Refresh"));
                refresh.localizeTitle = refresh.titleText;
                refresh.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
                refresh.actionItems = new List<Container.Item.ActionItem>();
                refreshIndex = leftItems.Count;
                leftItems.Add(refresh);
            }

            Container.Item back = CloneItem(backTpl);
            back.actionItems = new List<Container.Item.ActionItem>(backTpl.actionItems); // retour au menu principal
            leftItems.Add(back);
            leftMods.items = leftItems;

            // La colonne de gauche du jeu n'a pas de défilement (pile qui compresse ses boutons) : la liste
            // des mods va dans une zone qui défile ; titre en haut et boutons d'action en bas restent fixes.
            RectTransform listContent = ModList.Build(leftModsGO, rechercheIndex);
            foreach (int ci in categoryIndices) leftItems[ci].parentTrs = listContent;

            var tabs = leftModsGO.AddComponent<ModTabsBehaviour>();
            var pageGuids = new List<string>();
            foreach (ModPage pg in pages) pageGuids.Add(pg.Guid);
            tabs.Setup(leftMods, categoryIndices, categoriesMenu, refreshIndex, addIndex, removeIndex, pageGuids);
            var cles = new List<string>();
            foreach (ModPage pg in pages) cles.Add(RechercheMods.Cle((pg.Title ?? "") + " " + (pg.Author ?? "")));
            tabs.SetupRecherche(rechercheIndex, cles);
            // case « Activé / Désactivé » sous le nom de chaque mod (ModToggle.cs), dessin de la case à cocher du jeu
            var titres = new List<string>(); var problemes = new List<string>();
            // problème (état 1), ou mise à jour disponible (état 0 : seule chose qui remplit alors Summary)
            foreach (ModPage pg in pages) { titres.Add(pg.Title); problemes.Add(pg.Etat != 2 ? pg.Summary : ""); }
            tabs.SetupBascules(checkboxTpl.original, titres, problemes);

            Container.Item leftSlot = CloneItem(leftSettingsSlot);
            leftSlot.instance = leftModsGO.GetComponent<Containee>();
            leftSlot.instance.container = left;
            leftSlot.isDynamic = false;
            leftSlot.currentState = Containee.State.Closed;
            leftSlot.targetState = Containee.State.None;
            leftSlot.menuContext = Container.MenuContext.Title;
            leftSlot.actionItems = new List<Container.Item.ActionItem>();
            left.items.Add(leftSlot);

            // ---- colonne de droite : « Right: Mods » (fiche du mod sélectionné, miroir de la colonne de gauche)
            rightSlotRef = null; rightRef = null; rightModsObj = null;
            try
            {
                Transform rightT = main.Find("Main (H)/Right");
                Container right = rightT != null ? rightT.GetComponent<Container>() : null;
                Container.Item rightNothing = FindItem(right, it => it.instance != null && it.instance.name == "Right: Nothing");
                if (right != null && rightNothing != null && refreshTpl != null)
                {
                    rightSlotRef = ModColumn.Construire(leftSettingsT, right, rightNothing, headerTpl, categoryTpl, spacerTpl, refreshTpl, CloneItem);
                    rightRef = right;
                    rightModsObj = rightSlotRef.instance.gameObject;
                }
                else ModManagerPlugin.Log.LogWarning("Manager de mods : colonne de droite du menu introuvable, pas de fiche du mod");
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : fiche du mod impossible (" + e.Message + ")"); rightSlotRef = null; }

            leftModsObj = leftModsGO;
            middleModsObj = middleModsGO;
            leftRef = left;
            middleRef = middle;
            leftSlotRef = leftSlot;
            middleSlotRef = middleSlot;

            // ---- bouton "MODS" du menu principal, juste après "OPTIONS"
            bool reuse = modsBtnRef != null && leftMain.items.Contains(modsBtnRef);
            Container.Item modsBtn = reuse ? modsBtnRef : CloneItem(optionsBtn);
            modsBtn.titleText = Txt.Lit(Txt.T("Mods", "Mods"));
            modsBtn.localizeTitle = modsBtn.titleText;
            modsBtn.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
            modsBtn.menuContext = Container.MenuContext.Title;
            modsBtn.actionItems = new List<Container.Item.ActionItem>
            {
                Open(leftSlot.instance),                 // colonne de gauche : liste des mods
                optionsBtn.actionItems[1],               // fil d'Ariane
                Open(middleSlot.instance),               // colonne centrale
                rightSlotRef != null ? Open(rightSlotRef.instance) : optionsBtn.actionItems[3],   // colonne de droite : fiche du mod (sinon vide)
                Open(pageContainees[0])                  // première page ouverte
            };
            modsBtnRef = modsBtn;
            if (reuse) return; // rafraîchissement : le bouton existant ouvre désormais les nouveaux menus
            int optIdx = leftMain.items.IndexOf(optionsBtn);
            leftMain.items.Insert(optIdx + 1, modsBtn);
            if (leftMain.gameObject.activeInHierarchy) leftMain.Populate(false); // redessine le menu principal avec le nouveau bouton
        }

        // ---------- utilitaires

        static Transform cachedMain;

        // Le menu ("Canvas/Menu/Reskin_MenuMain *") peut vivre dans une scène persistante, et il existe
        // plusieurs objets "Canvas" : on le reconnaît par sa structure, quelle que soit sa scène.
        static Transform FindMainMenu()
        {
            if (cachedMain != null) return cachedMain;
            foreach (Container c in Resources.FindObjectsOfTypeAll<Container>())
            {
                if (c == null) continue;
                Transform t = c.transform;
                if (t.name != "Left" || t.parent == null || t.parent.name != "Main (H)") continue;
                Transform main = t.parent.parent;
                if (main == null || !main.name.StartsWith("Reskin_MenuMain")) continue;
                if (!t.gameObject.scene.IsValid()) continue; // modèle hors scène
                cachedMain = main;
                return main;
            }
            return null;
        }

        // Titre et fil d'Ariane de la page (textes gérés par les traducteurs du jeu).
        static void RetitlePage(Transform pageT, string title)
        {
            string modsWord = Txt.T("MODS", "MODS");
            Transform titleT = pageT.Find("Title");
            if (titleT != null)
            {
                var simple = titleT.GetComponent<LegacySimpleTextLocalizer>();
                if (simple != null) simple.TextValue = Txt.Lit(title.ToUpper());
                var tx = titleT.GetComponent<Text>();
                if (tx != null) tx.text = title.ToUpper();
            }
            Transform breadT = pageT.Find("Bread");
            if (breadT != null)
            {
                var comp = breadT.GetComponent<LegacyCompositeTextLocalizer>();
                if (comp != null)
                {
                    string[] old = comp.TextValues ?? new string[0];
                    string home = old.Length > 0 ? old[0] : Txt.Lit("HOME");
                    string sep = old.Length > 1 ? old[1] : Txt.Lit("  \u27AD  ");
                    comp.TextValues = new[] { home, sep, Txt.Lit(modsWord), sep, Txt.Lit(title.ToUpper()) };
                }
            }
        }

        static Container.Item FindItem(Container c, Predicate<Container.Item> p)
        {
            if (c == null) return null;
            foreach (Container.Item it in c.items) if (it != null && p(it)) return it;
            return null;
        }

        static Container.Item CloneItem(Container.Item src)
        {
            var it = (Container.Item)memberwiseClone.Invoke(src, null);
            it.instance = null;
            it.plugUpdateAction = null;
            return it;
        }

        static Container.Item.ActionItem Open(Containee target)
        {
            return new Container.Item.ActionItem { action = Container.Item.ActionItem.Action.Open, target = target };
        }

        static void RemoveComponent<T>(GameObject go) where T : Component
        {
            foreach (T c in go.GetComponents<T>()) UnityEngine.Object.DestroyImmediate(c);
        }

        // Les éléments "dynamiques" déjà dessinés dans le menu copié sont des copies orphelines : on les retire.
        static void ClearDynamicInstances(Container c)
        {
            foreach (Container.Item it in c.items)
                if (it.isDynamic && it.instance != null && it.instance.transform.IsChildOf(c.transform))
                    UnityEngine.Object.DestroyImmediate(it.instance.gameObject);
        }
    }

    // ------------------------------------------------------------------ onglets (colonne de gauche)

    // Zone qui défile pour la liste des mods (colonne de gauche du menu MODS).
    public class ModList : MonoBehaviour
    {
        RectTransform viewport, content;
        LayoutElement layout;
        VerticalLayoutGroup parentLayout;

        public static RectTransform Build(GameObject column, int rechercheIdx = -1)
        {
            var parentVlg = column.GetComponent<VerticalLayoutGroup>();

            var viewGO = new GameObject("CSF Mods List", typeof(RectTransform));
            var view = (RectTransform)viewGO.transform;
            view.SetParent(column.transform, false);
            viewGO.AddComponent<RectMask2D>();
            var le = viewGO.AddComponent<LayoutElement>();
            le.flexibleHeight = 0; le.minHeight = 0; le.preferredHeight = 0; le.flexibleWidth = 1;

            var contentGO = new GameObject("Content", typeof(RectTransform));
            var content = (RectTransform)contentGO.transform;
            content.SetParent(view, false);
            content.anchorMin = new Vector2(0f, 1f); content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = content.offsetMax = Vector2.zero;
            var vlg = contentGO.AddComponent<VerticalLayoutGroup>();
            // les boutons prennent toute la largeur et leur hauteur préférée (celle du jeu)
            vlg.spacing = parentVlg != null ? parentVlg.spacing : 0f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;
            contentGO.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var sr = viewGO.AddComponent<ScrollRect>();
            sr.horizontal = false; sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 40f;
            sr.inertia = false;
            sr.viewport = view; sr.content = content;

            var list = column.AddComponent<ModList>();
            list.viewport = view; list.content = content; list.layout = le; list.parentLayout = parentVlg;
            list.owner = column.GetComponent<Container>();
            list.rechercheIndex = rechercheIdx;
            return content;
        }

        Container owner;
        // le pointeur sur un élément à moitié caché fait défiler la liste pour le montrer (liste des mods) ; non pour
        // la fiche du mod, dont les cases de texte peuvent être plus hautes que la zone
        internal bool SuivrePointeur = true;
        int rechercheIndex = -1;   // la zone qui défile se place après cette case (barre de recherche), sinon après le titre

        // filtre changé : contenu remis en haut et hauteur recalculée (sinon la vue reste sur la zone vide sous des
        // résultats plus courts qu'une page, et plus rien ne défile)
        internal void RemettreEnHaut()
        {
            if (content == null) return;
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            var sr = viewport != null ? viewport.GetComponent<ScrollRect>() : null;
            if (sr != null) { sr.StopMovement(); sr.verticalNormalizedPosition = 1f; }
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, 0f);
        }

        // largeur : celle de la colonne (si la colonne ne règle pas la largeur de ses éléments) ; aussi appelée avant
        // de mesurer les textes de la zone (fiche du mod)
        internal void Largeur()
        {
            if (viewport == null) return;
            float colW = ((RectTransform)transform).rect.width;
            if (parentLayout == null || !parentLayout.childControlWidth)
            {
                if (Mathf.Abs(viewport.rect.width - colW) > 0.5f) viewport.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, colW);
            }
        }

        void LateUpdate()
        {
            if (viewport == null) return;
            KeepOrder();

            Largeur();

            if (DumpList && !dumped && Time.realtimeSinceStartup >= dumpAt) { dumped = true; Dump(); }

            // hauteur : toute la liste si elle tient, sinon la place restante dans la colonne
            float contentH = LayoutUtility.GetPreferredHeight(content);
            float others = 0f; int count = 0;
            for (int i = 0; i < transform.childCount; i++)
            {
                var c = transform.GetChild(i) as RectTransform;
                if (c == null || !c.gameObject.activeSelf) continue;
                var cle = c.GetComponent<LayoutElement>();
                if (cle != null && cle.ignoreLayout) continue;   // hors mise en page (aperçu de la fiche)
                count++;
                if (c != viewport) others += LayoutUtility.GetPreferredHeight(c);
            }
            float pad = 0f, spacing = 0f;
            if (parentLayout != null) { pad = parentLayout.padding.top + parentLayout.padding.bottom; spacing = parentLayout.spacing * Mathf.Max(0, count - 1); }
            float avail = ((RectTransform)transform).rect.height - pad - spacing - others;
            float h = Mathf.Max(60f, Mathf.Min(contentH, avail));
            if (Mathf.Abs(layout.preferredHeight - h) > 0.5f) { layout.preferredHeight = h; layout.minHeight = h; }

            // le pointeur (souris ou manette) sur un mod à moitié caché : la liste défile pour le montrer
            if (contentH > h + 1f) { if (SuivrePointeur) KeepPointerItemVisible(); }
            // tout tient dans la vue : rien ne doit rester décalé (sinon liste vide et plus de défilement)
            else if (Mathf.Abs(content.anchoredPosition.y) > 0.5f) content.anchoredPosition = new Vector2(content.anchoredPosition.x, 0f);
        }

        // Le jeu recrée les boutons à chaque ouverture et en réutilise parfois d'anciens (réserve d'objets),
        // qui gardent leur ancienne place : on remet l'ordre de la liste du menu à chaque image.
        // Colonne : titre, zone des mods, puis boutons d'action ; zone : les mods dans l'ordre.
        void KeepOrder()
        {
            if (owner == null || owner.items == null) return;
            colWanted.Clear(); listWanted.Clear();
            bool zonePlaced = false;
            for (int i = 0; i < owner.items.Count; i++)
            {
                var inst = owner.items[i].instance;
                if (inst == null) continue;
                Transform t = inst.transform;
                if (t.parent == content) listWanted.Add(t);
                else if (t.parent == transform)
                {
                    colWanted.Add(t);
                    // juste après le titre, ou après la barre de recherche
                    if (!zonePlaced && (rechercheIndex < 0 || i >= rechercheIndex)) { colWanted.Add(viewport); zonePlaced = true; }
                }
            }
            if (!zonePlaced) colWanted.Add(viewport);
            Arrange(colWanted);
            Arrange(listWanted);
        }

        static readonly List<Transform> colWanted = new List<Transform>(), listWanted = new List<Transform>();

        // Met ces éléments dans cet ordre, à la fin de leur parent : les autres enfants (fond de la
        // colonne...) restent devant, donc dessous à l'affichage. Rien n'est touché si l'ordre est bon.
        static void Arrange(List<Transform> wanted)
        {
            if (wanted.Count == 0) return;
            Transform parent = wanted[0].parent;
            int start = parent.childCount - wanted.Count;
            bool ok = start >= 0;
            for (int i = 0; ok && i < wanted.Count; i++) if (wanted[i].GetSiblingIndex() != start + i) ok = false;
            if (ok) return;
            foreach (Transform t in wanted) t.SetAsLastSibling();
        }

        const bool DumpList = false; // relevé de diagnostic dans le log (affichage réglé)
        bool dumped; float dumpAt;
        void OnEnable() { dumped = false; dumpAt = Time.realtimeSinceStartup + 1.5f; }

        // Relevé dans le log de la zone de défilement (diagnostic de l'affichage).
        void Dump()
        {
            try
            {
                var sb = new System.Text.StringBuilder("Manager de mods : liste des mods — colonne " + R((RectTransform)transform) +
                    ", zone " + R(viewport) + ", contenu " + R(content) + " pos " + content.anchoredPosition + ", " + content.childCount + " élément(s)");
                if (parentLayout != null) sb.Append(" ; colonne règle largeur=" + parentLayout.childControlWidth + " hauteur=" + parentLayout.childControlHeight);
                for (int i = 0; i < content.childCount; i++)
                {
                    var c = content.GetChild(i) as RectTransform;
                    if (c == null) continue;
                    var cg = c.GetComponent<CanvasGroup>();
                    sb.Append("\n  - " + c.name + " actif=" + c.gameObject.activeSelf + " " + R(c) + " pos " + c.anchoredPosition +
                              (cg != null ? " alpha=" + cg.alpha : "") + (c.GetComponent<Canvas>() != null ? " (Canvas)" : "") +
                              (c.GetComponent<Animator>() != null ? " (Animator)" : ""));
                }
                ModManagerPlugin.Log.LogInfo(sb.ToString());
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : relevé de la liste impossible : " + e.Message); }
        }
        static string R(RectTransform r) { return r == null ? "?" : r.rect.width.ToString("0") + "x" + r.rect.height.ToString("0"); }

        static readonly Vector3[] corners1 = new Vector3[4], corners2 = new Vector3[4];
        Vector2 lastPointer;
        RectTransform lastItem;
        float lastWheel = -10f;
        void KeepPointerItemVisible()
        {
            Canvas canvas = GetComponentInParent<Canvas>();
            Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            // position lue par le jeu (Rewired) : suit aussi le pointeur virtuel du mod Manette
            Vector2 mouse = Input.mousePosition;
            try { if (Rewired.ReInput.isReady && Rewired.ReInput.controllers.Mouse != null) mouse = Rewired.ReInput.controllers.Mouse.screenPosition; } catch { }
            // seulement si le pointeur est dans la zone visible de la liste (pas sur les boutons du dessous)
            // Seulement quand le pointeur lui-même arrive sur un autre mod (souris déplacée, flèches de la manette) :
            // la molette fait défiler la liste sans être ramenée en arrière vers le mod sous le pointeur.
            bool moved = (mouse - lastPointer).sqrMagnitude > 0.25f;
            lastPointer = mouse;
            if (Input.mouseScrollDelta.sqrMagnitude > 0f) lastWheel = Time.realtimeSinceStartup;
            if (!RectTransformUtility.RectangleContainsScreenPoint(viewport, mouse, cam)) { lastItem = null; return; }
            for (int i = 0; i < content.childCount; i++)
            {
                var item = content.GetChild(i) as RectTransform;
                if (item == null || !item.gameObject.activeInHierarchy) continue;
                if (!RectTransformUtility.RectangleContainsScreenPoint(item, mouse, cam)) continue;
                bool newItem = item != lastItem;
                lastItem = item;
                if (!moved || !newItem || Time.realtimeSinceStartup - lastWheel < 0.6f) break;
                var vc = corners1; var ic = corners2;
                viewport.GetWorldCorners(vc); item.GetWorldCorners(ic);
                float below = vc[0].y - ic[0].y;   // dépasse en bas
                float above = ic[1].y - vc[1].y;   // dépasse en haut
                float scale = content.lossyScale.y == 0f ? 1f : content.lossyScale.y;
                if (below > 0.5f) content.anchoredPosition += new Vector2(0f, below / scale);
                else if (above > 0.5f) content.anchoredPosition -= new Vector2(0f, above / scale);
                break;
            }
        }
    }

    public class ModTabsBehaviour : MonoBehaviour
    {
        Container container;
        List<int> categories;
        bool hasColors;
        Color normal, highlight, selNormal, selHighlight;
        int selected = -1;
        SignalConnection clickConn, enableConn;
        bool connected;

        int refreshIndex = -1, addIndex = -1, removeIndex = -1;
        List<string> guids;

        public void Setup(Container c, List<int> categoryIndices, LegacyOptionCategoriesMenu colorsFrom, int refreshIdx, int addIdx, int removeIdx, List<string> pageGuids)
        {
            container = c;
            refreshIndex = refreshIdx;
            addIndex = addIdx;
            removeIndex = removeIdx;
            guids = pageGuids;
            categories = categoryIndices;
            if (colorsFrom != null)
            {
                hasColors = true;
                normal = colorsFrom.DefaultNormalColor;
                highlight = colorsFrom.DefaultHighlightColor;
                selNormal = colorsFrom.SelectedNormalColor;
                selHighlight = colorsFrom.SelectedHighlightColor;
            }
            // Connexion permanente : le Container invoque OnAfterEnable avant notre propre OnEnable.
            clickConn = container.OnItemClickSignal.Connect((Action<int>)OnClick);
            enableConn = container.OnAfterEnableSignal.Connect((Action)OnAfterEnable);
            connected = true;
            Toggles.Changed += SurBascule;
        }

        void SurBascule(string id) { try { PoserBascules(); } catch { } }

        void OnEnable()
        {
            if (container == null) return;
            selected = categories.Count > 0 ? categories[0] : -1; // le bouton MODS ouvre toujours la première page
            StartCoroutine(RecolorNextFrame());
        }

        void OnDestroy()
        {
            Toggles.Changed -= SurBascule;
            if (popConnecte) { popConn.Disconnect(); popConnecte = false; }
            if (!connected) return;
            clickConn.Disconnect();
            enableConn.Disconnect();
        }

        void OnAfterEnable() { selected = categories.Count > 0 ? categories[0] : -1; Etapes(); }

        // ---- recherche (Recherche.cs) ----
        int rechercheIndex = -1;
        List<string> cles;
        string requete = "";
        SignalConnection popConn;
        bool popConnecte;

        public void SetupRecherche(int idx, List<string> clesPages)
        {
            rechercheIndex = idx;
            cles = clesPages;
            if (!popConnecte) { popConn = container.OnPopulateSignal.Connect((Action)ApresDessin); popConnecte = true; }
        }

        void ApresDessin() { Etapes(); }

        // chaque étape protégée : une erreur dans l'une n'empêche pas les autres (le signal du menu avale les erreurs)
        void Etapes()
        {
            try { Recolor(); } catch { }
            try { Compacter(); } catch { }
            try { EquiperRecherche(); } catch (Exception e) { LogUne(ref rechercheLog, "barre de recherche impossible (" + e.Message + ")"); }
            try { PoserBascules(); } catch (Exception e) { LogUne(ref basculeLog, "cases d'activation impossibles (" + e.Message + ")"); }
            try { Filtrer(); } catch { }
        }
        bool rechercheLog, rechercheOk, basculeOk;
        static void LogUne(ref bool deja, string m) { if (deja) return; deja = true; ModManagerPlugin.Log.LogWarning("Manager de mods : " + m); }

        // ---- case « Activé » de chaque mod (ModToggle.cs) ----
        Containee basculeModele;
        List<string> titresPages, problemesPages;

        public void SetupBascules(Containee modele, List<string> titres, List<string> problemes)
        {
            basculeModele = modele; titresPages = titres; problemesPages = problemes;
        }

        void PoserBascules()
        {
            if (titresPages == null || guids == null) return;
            int poses = 0, total = 0;
            for (int k = 0; k < categories.Count && k < guids.Count; k++)
            {
                Container.Item it = container.GetItem(categories[k]);
                if (it == null || it.instance == null) continue;
                total++;
                try { if (ModToggle.Poser(it, guids[k], k < titresPages.Count ? titresPages[k] : guids[k], k < problemesPages.Count ? problemesPages[k] : "")) poses++; }
                catch (Exception e) { LogUne(ref basculeLog, "case d'activation de " + guids[k] + " impossible (" + e.Message + ")"); }
            }
            if (!basculeOk && total > 0) { basculeOk = true; ModManagerPlugin.Log.LogInfo("Manager de mods : cases d'activation : " + poses + " / " + total); }
        }
        bool basculeLog;
        int dernierClic = -1;
        float dernierClicT;

        void EquiperRecherche()
        {
            if (rechercheIndex < 0) return;
            Container.Item it = container.GetItem(rechercheIndex);
            if (it == null || it.instance == null) return;
            saisie = RechercheMods.Equiper(it.instance, requete, Txt.T("Rechercher…", "Search…"), Changement);
            if (saisie != null && !rechercheOk) { rechercheOk = true; ModManagerPlugin.Log.LogInfo("Manager de mods : recherche prête"); }
        }

        ModSearchTyping saisie;
        bool filtreLog;

        void Changement(string s)
        {
            requete = s ?? "";
            int n = Filtrer();
            try { var liste = container != null ? container.GetComponent<ModList>() : null; if (liste != null) liste.RemettreEnHaut(); } catch { }
            if (!filtreLog && requete.Length > 0) { filtreLog = true; ModManagerPlugin.Log.LogInfo("Manager de mods : recherche : '" + requete + "' -> " + n + " mod(s) affiché(s)"); }
        }

        // cases qui ne correspondent pas : cachées (la liste se recompacte) ; rien à faire sans requête
        int Filtrer()
        {
            int montres = 0;
            if (cles == null || container == null) return 0;
            string q = RechercheMods.Cle(requete).Trim();
            for (int k = 0; k < categories.Count && k < cles.Count; k++)
            {
                Container.Item it = container.GetItem(categories[k]);
                if (it == null || it.instance == null) continue;
                bool montre = q.Length == 0 || cles[k].IndexOf(q, StringComparison.Ordinal) >= 0;
                if (montre) montres++;
                if (it.instance.gameObject.activeSelf != montre) it.instance.gameObject.SetActive(montre);
            }
            return montres;
        }
        void OnClick(int idx)
        {
            if (idx >= 0 && idx == rechercheIndex)
            {
                if (saisie == null) { try { EquiperRecherche(); } catch { } }
                if (saisie != null) saisie.Begin(); else LogUne(ref rechercheLog, "recherche : saisie impossible (case non prête)");
                return;
            }
            if (idx >= 0 && idx == refreshIndex) { ModManagerPlugin.RequestRefresh(); return; }
            if (idx >= 0 && idx == addIndex) { ModManagerPlugin.RequestAdd(); return; }
            if (idx >= 0 && idx == removeIndex)
            {
                int page = categories.IndexOf(selected);
                ModManagerPlugin.RequestRemove(page >= 0 && guids != null && page < guids.Count ? guids[page] : null);
                return;
            }
            if (categories.Contains(idx))
            {
                // double-clic sur un mod : activé / désactivé (le simple clic ouvre la page, comme avant)
                int k = categories.IndexOf(idx);
                float t = Time.unscaledTime;
                if (idx == dernierClic && t - dernierClicT < 0.4f && guids != null && k < guids.Count && titresPages != null)
                {
                    dernierClic = -1;
                    ModToggle.Basculer(container.GetItem(idx), container, guids[k], k < titresPages.Count ? titresPages[k] : guids[k], problemesPages != null && k < problemesPages.Count ? problemesPages[k] : "");
                }
                else { dernierClic = idx; dernierClicT = t; }
                selected = idx; Recolor();
            }
        }

        IEnumerator RecolorNextFrame() { yield return null; Etapes(); }

        // Liste compacte : un mod sans rien à signaler n'a que son nom ; la ligne du sous-titre est retirée et la
        // case perd sa hauteur (une fois par case : réglée aussi sur l'élément, que le menu réapplique).
        readonly List<int> reduites = new List<int>();
        bool hauteursLoguees;
        void Compacter()
        {
            if (container == null || titresPages != null) return;   // la ligne sous le nom porte la case « Activé »
            foreach (int i in categories)
            {
                Container.Item it = container.GetItem(i);
                if (it == null || it.instance == null || it.instance.subtitle == null) continue;
                GameObject st = it.instance.subtitle.gameObject;
                bool vide = string.IsNullOrEmpty(it.subtitleText);
                if (!vide) { if (!st.activeSelf) st.SetActive(true); continue; }
                if (!st.activeSelf) continue;
                float h = ((RectTransform)st.transform).rect.height;
                st.SetActive(false);
                if (reduites.Contains(i)) continue;
                reduites.Add(i);
                LayoutElement le = it.instance.layoutElement;
                if (!hauteursLoguees)
                {
                    hauteursLoguees = true;
                    ModManagerPlugin.Log.LogInfo("Manager de mods : liste compacte (case " + ((RectTransform)it.instance.transform).rect.height.ToString("0")
                        + ", sous-titre " + h.ToString("0") + ", hauteur min/préférée " + it.MinHeight + "/" + it.PrefHeight + ")");
                }
                if (le == null || h <= 0f) continue;
                if (it.PrefHeight > 0f) { it.PrefHeight = Mathf.Max(0f, it.PrefHeight - h); le.preferredHeight = it.PrefHeight; }
                if (it.MinHeight > 0f) { it.MinHeight = Mathf.Max(0f, it.MinHeight - h); le.minHeight = it.MinHeight; }
            }
        }

        void Recolor()
        {
            if (!hasColors || container == null) return;
            foreach (int i in categories)
            {
                Container.Item it = container.GetItem(i);
                if (it == null || it.instance == null || it.instance.button == null) continue;
                bool sel = i == selected;
                ColorBlock cb = it.instance.button.colors;
                cb.normalColor = sel ? selNormal : normal;
                cb.highlightedColor = sel ? selHighlight : highlight;
                it.instance.button.colors = cb;
            }
        }
    }

    // ------------------------------------------------------------------ page de réglages (colonne centrale)

    public class ModPageBehaviour : MonoBehaviour
    {
        Container container;
        readonly List<Setting> settings = new List<Setting>(); // même index que container.items
        SignalConnection c1, c2, c3, c4, c5;
        bool connected;

        public void Setup(Container c, ModPage page, Container.Item checkboxTpl, Container.Item sliderTpl, Container.Item inputTpl)
        {
            container = c;
            foreach (Setting s in page.Settings)
            {
                // liste de choix : même élément que la case à cocher (un clic passe au choix suivant)
                Container.Item tpl = s.Kind == Setting.Type.Bool || s.Kind == Setting.Type.Choice || s.Kind == Setting.Type.Header || s.Kind == Setting.Type.Recipe ? checkboxTpl : s.Kind == Setting.Type.Slider ? sliderTpl : inputTpl;
                var it = (Container.Item)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tpl, null);
                it.instance = null;
                it.plugUpdateAction = null;
                it.actionItems = new List<Container.Item.ActionItem>();
                it.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
                it.titleText = Txt.LitTitre(s.Kind == Setting.Type.Header ? s.HeaderTitle() : s.Title);
                it.subtitleText = Txt.Lit(s.Description);
                it.localizeTitle = it.titleText;
                it.localizeSubtitle = it.subtitleText;
                it.menuContext = Container.MenuContext.Both;
                it.inputFieldText = Txt.Lit(s.ValueText());
                container.items.Add(it);
                settings.Add(s);
                UpdateItemData(container.items.Count - 1);
                if (s.Kind == Setting.Type.Recipe) AddRecipeRows(s, checkboxTpl, sliderTpl);
            }
            // Connexion permanente : le Container dessine ses éléments et invoque OnAfterEnable
            // avant notre propre OnEnable.
            c1 = container.OnItemClickSignal.Connect((Action<int>)OnClick);
            c2 = container.OnItemScrollSignal.Connect((Action<int, float>)OnScroll);
            c3 = container.OnItemScrollEndSignal.Connect((Action<int, float>)OnScrollEnd);
            c4 = container.OnItemTextSignal.Connect((Action<int, string>)OnText);
            c5 = container.OnAfterEnableSignal.Connect((Action)RefreshAll);
            connected = true;
        }

        // Recette (étiquette « recipe: ») : sous le bouton « Modifier », une ligne par ingrédient (curseur,
        // 0 = retiré), puis « Objet à ajouter » (un clic : ingrédient suivant) et « Ajouter ». Lignes cachées
        // tant que la recette est fermée ; un ingrédient à 0 disparaît à la fermeture.
        void AddRecipeRows(Setting head, Container.Item checkboxTpl, Container.Item sliderTpl)
        {
            RecipeEditor ed = head.Recipe;
            var rows = new List<Setting>();
            for (int i = 0; i < ed.Names.Length; i++)
                rows.Add(new Setting { Kind = Setting.Type.Slider, Recipe = ed, RecipeRow = Setting.RecipeRowKind.Item, RecipeIndex = i, IsInt = true, Min = 0, Max = ed.Max, Title = RecipeEditor.Cap(ed.DisplayName(i)), Description = Txt.T("Quantité. 0 = retiré de la recette.", "Amount. 0 = removed from the recipe.") });
            rows.Add(new Setting { Kind = Setting.Type.Choice, Recipe = ed, RecipeRow = Setting.RecipeRowKind.Pick, Title = Txt.T("Objet à ajouter", "Item to add"), Description = Txt.T("Cliquer pour passer à l’objet suivant.", "Click for the next item.") });
            rows.Add(new Setting { Kind = Setting.Type.Bool, Recipe = ed, RecipeRow = Setting.RecipeRowKind.Add, Title = Txt.T("Ajouter à la recette", "Add to the recipe"), Description = Txt.T("Ajoute l’objet choisi au-dessus (quantité 1).", "Adds the item chosen above (amount 1).") });
            foreach (Setting r in rows)
            {
                r.Section = head.Section; r.SectionKey = head.SectionKey; r.Group = head.Group; r.Order = head.Order;
                r.Ancestors = head.Ancestors; r.Depth = head.Depth + 1;
                Container.Item tpl = r.Kind == Setting.Type.Slider ? sliderTpl : checkboxTpl;
                var it = (Container.Item)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tpl, null);
                it.instance = null;
                it.plugUpdateAction = null;
                it.actionItems = new List<Container.Item.ActionItem>();
                it.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
                it.titleText = Txt.LitTitre(r.Title);
                it.subtitleText = Txt.Lit(r.Description);
                it.localizeTitle = it.titleText;
                it.localizeSubtitle = it.subtitleText;
                it.menuContext = Container.MenuContext.Both;
                it.inputFieldText = "";
                container.items.Add(it);
                settings.Add(r);
                UpdateItemData(container.items.Count - 1);
            }
        }

        void OnEnable()
        {
            Toggles.Changed += SurBascule;
            if (container == null) return;
            StartCoroutine(RefreshNextFrame());
        }

        void OnDisable() { Toggles.Changed -= SurBascule; }
        void SurBascule(string id) { if (container != null && isActiveAndEnabled) StartCoroutine(RefreshNextFrame()); }

        void OnDestroy()
        {
            Toggles.Changed -= SurBascule;
            if (!connected) return;
            c1.Disconnect(); c2.Disconnect(); c3.Disconnect(); c4.Disconnect(); c5.Disconnect();
        }

        // Données de l'élément lues par le Container quand il le redessine (évite une image avec d'anciennes valeurs).
        void UpdateItemData(int idx)
        {
            Setting s = At(idx);
            Container.Item it = container.GetItem(idx);
            if (s == null || it == null) return;
            switch (s.Kind)
            {
                case Setting.Type.Bool:
                    it.toggleFlag = s.GetBool();
                    if (s.LiveDescription != null)
                    {
                        string d = s.LiveDescription();
                        it.subtitleText = Txt.Lit(d); it.localizeSubtitle = it.subtitleText;
                        if (it.instance != null && it.instance.subtitle != null) it.instance.subtitle.text = d;
                    }
                    break;
                case Setting.Type.Choice: it.toggleFlag = true; break;
                case Setting.Type.Header: it.toggleFlag = true; it.titleText = Txt.LitTitre(s.HeaderTitle()); break;
                case Setting.Type.Recipe: it.toggleFlag = true; it.subtitleText = Txt.Lit(s.Recipe.Summary()); break;
                case Setting.Type.Slider:
                    double v = s.GetNumber();
                    it.sliderValue = s.ToNormalized(v);
                    it.sliderValueTitleText = Txt.Lit(s.Format(v));
                    break;
                case Setting.Type.Text: it.inputFieldText = Txt.Lit(s.ValueText()); break;
            }
        }

        IEnumerator RefreshNextFrame() { yield return null; RefreshAll(); }

        // Le jeu réécrit « ACTIVÉ / DÉSACTIVÉ » quand il redessine un élément (Container) : pour les
        // listes de choix, on remet la valeur choisie si elle a été remplacée.
        void LateUpdate()
        {
            if (container == null) return;
            for (int i = 0; i < settings.Count; i++)
            {
                Setting s = settings[i];
                Container.Item it = container.GetItem(i);
                Containee c = it != null ? it.instance : null;
                if (c == null) continue;
                // section fermée : ses réglages sont cachés (la mise en page de la liste les saute)
                bool show = !s.Collapsed;
                if (show) Indent.Apply(c, s.Depth);
                if (show && s.RecipeRow != Setting.RecipeRowKind.None) show = s.Recipe.RowVisible(s);
                if (c.gameObject.activeSelf != show) c.gameObject.SetActive(show);
                if (!show) continue; // ligne cachée : rien à mettre à jour
                if (s.Kind == Setting.Type.Recipe)
                {
                    string bt = s.Recipe.Open ? Txt.T("FERMER", "CLOSE") : Txt.T("MODIFIER", "EDIT"), sum = s.Recipe.Summary();
                    if (c.toggleText != null && c.toggleText.text != bt) c.toggleText.text = bt;
                    if (c.subtitle != null && c.subtitle.text != sum) c.subtitle.text = sum;
                    if (c.checkmarkImage != null && c.checkmarkImage.enabled) c.checkmarkImage.enabled = false;
                    continue;
                }
                if (s.RecipeRow == Setting.RecipeRowKind.Add)
                {
                    string at = Txt.T("AJOUTER", "ADD");
                    if (c.toggleText != null && c.toggleText.text != at) c.toggleText.text = at;
                    if (c.checkmarkImage != null && c.checkmarkImage.enabled) c.checkmarkImage.enabled = false;
                    continue;
                }
                if (s.Kind == Setting.Type.Header)
                {
                    string ht = s.HeaderTitle(), tt = s.SelfOpen ? Txt.T("FERMER", "CLOSE") : Txt.T("OUVRIR", "OPEN");
                    if (c.title != null && c.title.text != ht) c.title.text = ht;
                    if (c.toggleText != null && c.toggleText.text != tt) c.toggleText.text = tt;
                    if (c.checkmarkImage != null && c.checkmarkImage.enabled) c.checkmarkImage.enabled = false;
                    continue;
                }
                if (s.Kind != Setting.Type.Choice) continue;
                string want = s.UpperValueText();
                if (c.toggleText != null && c.toggleText.text != want) c.toggleText.text = want;
                if (c.checkmarkImage != null && c.checkmarkImage.enabled) c.checkmarkImage.enabled = false;
            }
        }

        Setting At(int idx) { return idx >= 0 && idx < settings.Count ? settings[idx] : null; }

        void OnClick(int idx)
        {
            Setting s = At(idx);
            if (s == null) return;
            if (s.Kind == Setting.Type.Header) { s.ToggleSection(); UpdateItemData(idx); return; }
            if (s.Kind == Setting.Type.Recipe) { s.Recipe.Toggle(); RefreshAll(); return; }
            if (s.RecipeRow == Setting.RecipeRowKind.Pick) { s.Recipe.NextPick(); Refresh(idx); return; }
            if (s.RecipeRow == Setting.RecipeRowKind.Add) { s.Recipe.AddPick(); RefreshAll(); return; }
            if (s.Kind == Setting.Type.Choice) { s.NextChoice(); Refresh(idx); return; }
            if (s.Kind != Setting.Type.Bool) return;
            s.SetBool(!s.GetBool());
            Refresh(idx);
        }

        // Pendant le glissement : on affiche la valeur, sans l'enregistrer.
        void OnScroll(int idx, float normalized)
        {
            Setting s = At(idx);
            if (s == null || s.Kind != Setting.Type.Slider) return;
            Container.Item it = container.GetItem(idx);
            if (it == null || it.instance == null || it.instance.sliderValueTitle == null) return;
            float n = it.instance.slider != null ? it.instance.slider.value : normalized; // valeur réelle du curseur
            it.instance.sliderValueTitle.text = s.Format(s.FromNormalized(n));
        }

        // En lâchant le curseur : la valeur est appliquée et enregistrée.
        void OnScrollEnd(int idx, float normalized)
        {
            Setting s = At(idx);
            if (s == null || s.Kind != Setting.Type.Slider) return;
            s.SetNumber(s.FromNormalized(normalized));
            Refresh(idx);
        }

        void OnText(int idx, string text)
        {
            Setting s = At(idx);
            if (s == null || s.Kind != Setting.Type.Text) return;
            s.SetText(text);
            Refresh(idx);
        }

        void RefreshAll()
        {
            for (int i = 0; i < settings.Count; i++) Refresh(i);
        }

        void Refresh(int idx)
        {
            Setting s = At(idx);
            Container.Item it = container.GetItem(idx);
            if (s == null || it == null || it.instance == null) return;
            Containee c = it.instance;
            UpdateItemData(idx);
            try
            {
                switch (s.Kind)
                {
                    case Setting.Type.Recipe:
                    {
                        it.toggleFlag = true;
                        if (c.checkmarkImage != null) c.checkmarkImage.enabled = false;
                        if (c.toggleText != null) c.toggleText.text = s.Recipe.Open ? Txt.T("FERMER", "CLOSE") : Txt.T("MODIFIER", "EDIT");
                        if (c.subtitle != null) c.subtitle.text = s.Recipe.Summary();
                        break;
                    }
                    case Setting.Type.Bool:
                    {
                        if (s.RecipeRow == Setting.RecipeRowKind.Add)
                        {
                            it.toggleFlag = true;
                            if (c.checkmarkImage != null) c.checkmarkImage.enabled = false;
                            if (c.toggleText != null) c.toggleText.text = Txt.T("AJOUTER", "ADD");
                            break;
                        }
                        bool v = s.GetBool();
                        it.toggleFlag = v;
                        if (c.checkmarkImage != null) c.checkmarkImage.enabled = v;
                        if (c.toggleText != null) c.toggleText.text = I2Helper.TryGet(v ? Container.Item.StrEnabled : Container.Item.StrDisabled).ToUpper();
                        break;
                    }
                    case Setting.Type.Choice:
                    {
                        // la valeur choisie à la place de « activé / désactivé », sans coche
                        it.toggleFlag = true;
                        if (c.checkmarkImage != null) c.checkmarkImage.enabled = false;
                        if (c.toggleText != null) c.toggleText.text = s.UpperValueText(true);
                        break;
                    }
                    case Setting.Type.Slider:
                    {
                        double v = s.GetNumber();
                        float n = s.ToNormalized(v);
                        it.sliderValue = n;
                        if (c.slider != null)
                        {
                            c.slider.minValue = 0f;
                            c.slider.maxValue = 1f;
                            c.slider.wholeNumbers = false;
                            c.slider.value = n;
                        }
                        if (c.sliderValueTitle != null) c.sliderValueTitle.text = s.Format(v);
                        break;
                    }
                    case Setting.Type.Text:
                    {
                        string v = s.ValueText();
                        if (c.actualInputField != null) { c.actualInputField.text = v; }
                        if (c.inputField != null) c.inputField.text = v;
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                ModManagerPlugin.Log.LogWarning("Manager de mods : affichage de \"" + s.Title + "\" impossible (" + e.Message + ")");
            }
        }
    }

    // ------------------------------------------------------------------ catalogue des réglages

    public class ModPage
    {
        public string Guid, Title, Summary;
        public int Etat;   // 0 : prêt ; 1 : problème (dépendance, conflit, pas démarré) ; 2 : désactivé
        // fiche du mod (colonne de droite) : version, auteur, manifeste, dossier du mod
        public string Version, Author, Folder;
        public Manifest Man;
        internal ModLang.Table Lang;   // libellés traduits du mod (null : ceux du code)
        public List<Setting> Settings = new List<Setting>();
    }

    public class Setting
    {
        public enum Type { Bool, Slider, Text, Choice, Header, Recipe }
        public enum RecipeRowKind { None, Item, Pick, Add }
        public RecipeEditor Recipe;           // recette (titre « Recette » et ses lignes)
        public RecipeRowKind RecipeRow;
        public int RecipeIndex;
        public string Section, SectionKey; // section du fichier de configuration (menus déroulants)
        public int Group, Count;           // plugin du groupe ; titre de section : nombre de réglages
        static readonly HashSet<string> open = new HashSet<string>(); // sections ouvertes (gardé pendant la partie)
        // Sous-menus : « Section / Sous-section » dans le fichier de configuration. Ancestors = titres de section
        // (clés) qui doivent être ouverts pour que la ligne se voie ; Depth = décalage vers la droite.
        public List<string> Ancestors = new List<string>();
        public int Depth;
        public bool SelfOpen { get { return SectionKey != null && open.Contains(SectionKey); } }
        public bool Collapsed { get { foreach (string k in Ancestors) if (!open.Contains(k)) return true; return false; } }
        public void ToggleSection() { if (SectionKey == null) return; if (!open.Remove(SectionKey)) open.Add(SectionKey); }
        public object[] Choices; // liste de choix (AcceptableValueList)
        // 1.32.0 : texte affiché de chaque choix (lang/<code>.json, "values" du réglage) ; null : les valeurs du code.
        // N'est que de l'affichage : le .cfg garde la valeur du code (ValueText reste la valeur brute).
        public Dictionary<string, string> ValueNames;
        public string Shown(string raw)
        {
            string t;
            return raw != null && ValueNames != null && ValueNames.TryGetValue(raw, out t) ? t : raw;
        }

        // Choix suivant de la liste (après le dernier : le premier).
        public void NextChoice()
        {
            if (Recipe != null) { Recipe.NextPick(); Touched(); return; }
            if (Choices == null || Choices.Length == 0) return;
            int i = Array.IndexOf(Choices, Entry.BoxedValue);
            Entry.BoxedValue = Choices[(i + 1) % Choices.Length];
            Touched();
        }
        public Type Kind;
        public Func<string> LiveDescription; // sous-titre recalculé à chaque redessin (« Mod activé »)
        public ConfigEntryBase Entry;
        public string Title, Description, FormatString;
        public double Min, Max;
        public bool IsInt;
        public int Order;

        public bool GetBool() { return Recipe != null ? false : (bool)Entry.BoxedValue; }
        public void SetBool(bool v) { Entry.BoxedValue = v; Touched(); }

        public double GetNumber() { return Recipe != null ? Recipe.Count(RecipeIndex) : Convert.ToDouble(Entry.BoxedValue, CultureInfo.InvariantCulture); }
        public void SetNumber(double v)
        {
            Touched();
            if (Recipe != null) { Recipe.Set(RecipeIndex, (int)Math.Round(Math.Max(Min, Math.Min(Max, v)))); return; }
            v = Math.Max(Min, Math.Min(Max, v));
            if (IsInt) Entry.BoxedValue = Convert.ChangeType(Math.Round(v), Entry.SettingType, CultureInfo.InvariantCulture);
            else Entry.BoxedValue = Convert.ChangeType(RoundNice(v), Entry.SettingType, CultureInfo.InvariantCulture);
        }

        // Arrondi lisible selon l'étendue du réglage (ex. 0,01 pour 0-1, 0,1 pour 0-10, 1 pour 0-500).
        double RoundNice(double v)
        {
            double range = Max - Min;
            double step = range <= 1.5 ? 0.01 : range <= 15 ? 0.05 : range <= 150 ? 0.5 : 1;
            return Math.Round(v / step) * step;
        }

        public float ToNormalized(double v) { return Max > Min ? (float)((v - Min) / (Max - Min)) : 0f; }
        public double FromNormalized(float n)
        {
            double v = Min + Mathf.Clamp01(n) * (Max - Min);
            return IsInt ? Math.Round(v) : RoundNice(v);
        }

        // Un réglage décimal (float) passé en double garde le bruit du float : 0,6 devient 0,600000023841858. La valeur
        // est donc ramenée à ce que le float vaut vraiment (7 chiffres significatifs), et un « {0} » sans format
        // d'un réglage décimal s'affiche arrondi comme les autres (0,##), pour tous les mods.
        string niceFormat; string niceFrom;
        public string Format(double v)
        {
            if (!IsInt)
            {
                double r;
                if (Entry != null && Entry.SettingType == typeof(float) && double.TryParse(((float)v).ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out r)) v = r;
                else v = Math.Round(v, 6);
            }
            try
            {
                if (!string.IsNullOrEmpty(FormatString))
                {
                    if (IsInt) return string.Format(CultureInfo.CurrentCulture, FormatString, (long)Math.Round(v));
                    if (!ReferenceEquals(niceFrom, FormatString)) { niceFrom = FormatString; niceFormat = FormatString.Replace("{0}", "{0:0.##}"); }
                    return string.Format(CultureInfo.CurrentCulture, niceFormat, v);
                }
            }
            catch { }
            return IsInt ? ((long)Math.Round(v)).ToString() : v.ToString("0.##");
        }

        public string ValueText() { if (RecipeRow == RecipeRowKind.Pick) return Recipe.PickName(); return Entry == null || Entry.BoxedValue == null ? "" : Convert.ToString(Entry.BoxedValue, CultureInfo.InvariantCulture); }
        // 1.30.1 (audit mémoire) : titre de section gardé tant que l'état ouvert / fermé, le nombre et le titre ne changent pas
        // (relu à chaque image par la page des réglages : avant, une chaîne neuve par ligne et par image).
        string hdrVal, hdrTitle; bool hdrOpen; int hdrCount = -1;
        public string HeaderTitle()
        {
            bool o = SelfOpen;
            if (hdrVal == null || o != hdrOpen || Count != hdrCount || !ReferenceEquals(Title, hdrTitle))
            { hdrOpen = o; hdrCount = Count; hdrTitle = Title; hdrVal = (o ? "▼  " : "▶  ") + Title + "  (" + Count + ")"; }
            return hdrVal;
        }
        // ValueText().ToUpper() gardé en mémoire tant que la valeur ne change pas (relu à chaque image par la page des réglages).
        // 1.30.1 (audit mémoire) : ValueText (valeur emballée + texte neuf) n'est plus relu à chaque image, mais toutes les
        // UpperRecheckFrames images, ou tout de suite quand ce réglage change par le menu (Touched) ou que la ligne est
        // redessinée (force) ; une valeur changée ailleurs (fichier, autre écran) s'affiche donc au plus ~1/6 s plus tard.
        const int UpperRecheckFrames = 10;
        string upperSrc, upperVal; int upperFrame;
        public string UpperValueText() { return UpperValueText(false); }
        public string UpperValueText(bool force)
        {
            int f = Time.frameCount;
            if (!force && upperVal != null && f - upperFrame < UpperRecheckFrames && f >= upperFrame) return upperVal;
            upperFrame = f;
            string v = ValueText();
            // 1.32.0 : un choix affiché traduit ("values"), la comparaison reste sur la valeur brute (pas de texte neuf)
            if (upperVal == null || v != upperSrc) { upperSrc = v; upperVal = (Kind == Type.Choice ? Shown(v) : v).ToUpper(); }
            return upperVal;
        }
        void Touched() { upperVal = null; }
        public void SetText(string text)
        {
            // nombre tapé à la française (« 0,5 ») : le fichier de configuration attend « 0.5 »
            System.Type t = Entry.SettingType;
            if (text != null && (t == typeof(float) || t == typeof(double) || t == typeof(decimal))) text = text.Trim().Replace(',', '.');
            try { Entry.SetSerializedValue(text); }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : valeur refusée pour \"" + Title + "\" (" + e.Message + ")"); }
            Touched();
        }
    }

    // Décalage vers la droite d'une ligne de réglage (arborescence des menus déroulants) : le bord gauche avance de
    // Step par niveau, le bord droit reste aligné. Fait une fois par élément affiché (marqueur IndentMark).
    public class IndentMark : MonoBehaviour { public int Depth = -1; public Image Source, Copy; public float Alpha = 1f; }

    static class Indent
    {
        const float Step = 26f;

        public static void Apply(Containee c, int depth)
        {
            try
            {
                if (c == null) return;
                GameObject go = c.gameObject;
                var mark = go.GetComponent<IndentMark>();
                if (mark != null && mark.Depth == depth) { Sync(mark); return; }
                if (mark == null) { if (depth <= 0) return; mark = go.AddComponent<IndentMark>(); mark.Depth = 0; }
                float delta = (depth - mark.Depth) * Step;
                mark.Depth = depth;
                var rt = go.transform as RectTransform;
                // éléments de la ligne : mise en page de la ligne si elle en a une, sinon chaque enfant
                var lg = go.GetComponent<HorizontalOrVerticalLayoutGroup>();
                if (lg != null) { lg.padding.left = Mathf.Max(0, lg.padding.left + Mathf.RoundToInt(delta)); if (rt != null) LayoutRebuilder.MarkLayoutForRebuild(rt); }
                else
                    for (int i = 0; i < go.transform.childCount; i++)
                    {
                        var ch = go.transform.GetChild(i) as RectTransform;
                        if (ch == null || (mark.Copy != null && ch == mark.Copy.transform)) continue;
                        if (ch.anchorMax.x <= 0.001f) ch.anchoredPosition += new Vector2(delta, 0f);          // ancré à gauche
                        else if (ch.anchorMin.x <= 0.001f) ch.offsetMin += new Vector2(delta, 0f);           // étiré : bord gauche
                    }
                // fond de la ligne (image de la ligne elle-même) : remplacé par une copie raccourcie à gauche
                Image bg = go.GetComponent<Image>();
                if (bg != null && rt != null)
                {
                    if (mark.Copy == null)
                    {
                        var cg = new GameObject("CSF_Fond", typeof(RectTransform));
                        cg.transform.SetParent(go.transform, false);
                        cg.transform.SetAsFirstSibling();
                        var crt = (RectTransform)cg.transform;
                        crt.anchorMin = Vector2.zero; crt.anchorMax = Vector2.one; crt.offsetMin = Vector2.zero; crt.offsetMax = Vector2.zero;
                        var le = cg.AddComponent<LayoutElement>(); le.ignoreLayout = true;
                        mark.Copy = cg.AddComponent<Image>();
                        mark.Copy.raycastTarget = false;
                        mark.Source = bg;
                    }
                    ((RectTransform)mark.Copy.transform).offsetMin = new Vector2(depth * Step, 0f);
                }
                Sync(mark);
            }
            catch (Exception e) { ModManagerPlugin.Log.LogDebug("Manager de mods : décalage " + e.Message); }
        }

        // La copie suit le fond d'origine (survol, couleur) ; l'original reste cliquable mais invisible.
        static void Sync(IndentMark m)
        {
            if (m.Source == null || m.Copy == null) return;
            if (m.Depth <= 0)
            {
                if (m.Copy.enabled) m.Copy.enabled = false;
                if (m.Source.color.a < 0.001f) { Color k = m.Source.color; m.Source.color = new Color(k.r, k.g, k.b, m.Alpha); }
                return;
            }
            Image s = m.Source, d = m.Copy;
            if (d.sprite != s.sprite) d.sprite = s.sprite;
            if (d.type != s.type) d.type = s.type;
            if (d.material != s.material) d.material = s.material;
            Color col = s.color;
            if (col.a > 0.001f) { if (d.color != col) d.color = col; s.color = new Color(col.r, col.g, col.b, 0f); m.Alpha = col.a; }
            Color cr = s.canvasRenderer.GetColor();
            if (d.canvasRenderer.GetColor() != cr) d.canvasRenderer.SetColor(cr); // teinte de survol (CrossFadeColor), seulement si elle change
            d.enabled = m.Depth > 0 && s.enabled;
            if (m.Depth <= 0 && s.color.a < 0.001f) s.color = new Color(col.r, col.g, col.b, m.Alpha);
        }
    }

    // Recette écrite en clair dans un réglage texte : « 10 planks, 2 cogs ». L'étiquette « recipe:nom1|nom2|…|max=99 »
    // donne les ingrédients possibles (au pluriel) et la quantité maximale. Noms du catalogue partagé (Recipes, en
    // anglais ou en français) : affichés dans la langue du jeu, relus dans les deux langues, écrits en anglais.
    // Autres noms (mod tiers) : affichés et écrits tels quels, comme avant 1.29.0.
    public class RecipeEditor
    {
        public readonly ConfigEntryBase Entry;
        public readonly string[] Names;
        readonly ModRecipes.Ingredient[] cat;               // ingrédient du catalogue de chaque nom (null : nom libre)
        public readonly int Max = 99;
        public bool Open;
        readonly int[] counts;
        readonly List<int> order = new List<int>();     // ordre des ingrédients dans le texte
        readonly HashSet<int> shown = new HashSet<int>(); // lignes visibles pendant l'édition (même à 0)
        int pick = -1;
        string parsedFrom;

        public RecipeEditor(ConfigEntryBase entry, string tag)
        {
            Entry = entry;
            var names = new List<string>();
            foreach (string part in tag.Split('|'))
            {
                if (part.StartsWith("max=")) { int m; if (int.TryParse(part.Substring(4), out m) && m > 0) Max = m; continue; }
                if (part.Trim().Length > 0) names.Add(part.Trim());
            }
            Names = names.ToArray();
            cat = new ModRecipes.Ingredient[Names.Length];
            for (int i = 0; i < Names.Length; i++) cat[i] = ModRecipes.Find(Names[i]);
            counts = new int[Names.Length];
        }

        public static string Cap(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s.Substring(1); }

        static string Norm(string s) { return (s ?? "").Trim().ToLowerInvariant().Replace('’', '\''); }

        public static string Singular(string name)
        {
            int sp = name.IndexOf(' ');
            string first = sp < 0 ? name : name.Substring(0, sp);
            if (first.Length > 1 && first.EndsWith("s")) first = first.Substring(0, first.Length - 1);
            return first + (sp < 0 ? "" : name.Substring(sp));
        }

        // nom affiché (langue du jeu) / écrit dans le fichier (anglais pour le catalogue), selon la quantité
        public string DisplayName(int i) { return DisplayName(i, 2); }
        string DisplayName(int i, int n) { return cat[i] != null ? cat[i].Name(n) : (n == 1 ? Singular(Names[i]) : Names[i]); }
        string FileName(int i, int n) { return cat[i] != null ? cat[i].Name(n, false) : (n == 1 ? Singular(Names[i]) : Names[i]); }

        int Find(string name)
        {
            string n = Norm(name);
            ModRecipes.Ingredient ing = ModRecipes.Find(name);
            for (int i = 0; i < Names.Length; i++)
            {
                if (ing != null && cat[i] == ing) return i;
                if (Norm(Names[i]) == n || Norm(Singular(Names[i])) == n) return i;
            }
            return -1;
        }

        // Relu quand le texte du réglage a changé (fichier modifié à la main, autre écran).
        void Sync()
        {
            string text = Convert.ToString(Entry.BoxedValue, CultureInfo.InvariantCulture) ?? "";
            if (text == parsedFrom) return;
            parsedFrom = text;
            for (int i = 0; i < counts.Length; i++) counts[i] = 0;
            order.Clear();
            foreach (string raw in text.Split(',', ';'))
            {
                string p = raw.Trim();
                int sp = p.IndexOf(' '), n, idx;
                if (sp <= 0 || !int.TryParse(p.Substring(0, sp), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || (idx = Find(p.Substring(sp + 1))) < 0 || n <= 0) continue;
                counts[idx] = Math.Min(Max, counts[idx] + n);
                if (!order.Contains(idx)) order.Add(idx);
            }
        }

        void Save()
        {
            var parts = new List<string>();
            foreach (int i in order) if (counts[i] > 0) parts.Add(counts[i] + " " + FileName(i, counts[i]));
            string text = string.Join(", ", parts.ToArray());
            parsedFrom = text;
            try { Entry.BoxedValue = text; }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : recette non enregistrée (" + e.Message + ")"); }
        }

        public int Count(int i) { Sync(); return i >= 0 && i < counts.Length ? counts[i] : 0; }

        public void Set(int i, int n)
        {
            Sync();
            if (i < 0 || i >= counts.Length) return;
            counts[i] = Math.Max(0, Math.Min(Max, n));
            if (counts[i] > 0 && !order.Contains(i)) order.Add(i);
            shown.Add(i);
            Save();
        }

        // 1.30.1 (audit mémoire) : résumé gardé tant que le texte de la recette et la langue ne changent pas (relu à chaque
        // image par la page des réglages : avant, une liste et des chaînes neuves par image).
        string sumVal, sumFrom, sumLang;
        public string Summary()
        {
            Sync();
            string lang = Txt.T("fr", "en");
            if (sumVal != null && sumFrom == parsedFrom && ReferenceEquals(sumLang, lang)) return sumVal;
            var parts = new List<string>();
            foreach (int i in order) if (counts[i] > 0) parts.Add(counts[i] + " " + DisplayName(i, counts[i]));
            sumFrom = parsedFrom; sumLang = lang;
            return sumVal = parts.Count > 0 ? string.Join(", ", parts.ToArray()) : Txt.T("Vide : recette par défaut.", "Empty: default recipe.");
        }

        public void Toggle()
        {
            Sync();
            Open = !Open;
            shown.Clear();
            if (Open) for (int i = 0; i < counts.Length; i++) if (counts[i] > 0) shown.Add(i);
            pick = -1;
            NextPick();
        }

        bool Available(int i) { return !shown.Contains(i) && counts[i] == 0; }

        public void NextPick()
        {
            for (int k = 1; k <= Names.Length; k++)
            {
                int i = ((pick < 0 ? -1 : pick) + k + Names.Length) % Names.Length;
                if (Available(i)) { pick = i; return; }
            }
            pick = -1;
        }

        public string PickName() { if (pick >= 0 && !Available(pick)) NextPick(); return pick >= 0 ? Cap(DisplayName(pick)) : "—"; }

        public void AddPick()
        {
            if (pick < 0 || !Available(pick)) NextPick();
            if (pick < 0) return;
            Set(pick, 1);
            NextPick();
        }

        public bool RowVisible(Setting row)
        {
            if (!Open) return false;
            Sync();
            if (row.RecipeRow == Setting.RecipeRowKind.Item) return shown.Contains(row.RecipeIndex) || counts[row.RecipeIndex] > 0;
            if (pick < 0 || !Available(pick)) NextPick();
            return pick >= 0; // « Objet à ajouter » et « Ajouter » : tant qu'il reste un objet
        }
    }

    static class ModCatalog
    {
        public static List<ModPage> Build()
        {
            Thunderstore.Link();
            var pages = new List<ModPage>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Plusieurs plugins dans une même DLL (Siege Plus : bélier + baliste) = un seul mod : une page,
            // un seul interrupteur, les réglages de tous ses plugins. Le plugin principal est celui qui a un manifeste.
            var groups = new Dictionary<string, List<PluginInfo>>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var kv in Chainloader.PluginInfos)
            {
                PluginInfo info = kv.Value;
                // le Manager a sa page (version, mises à jour, réglages « Mises à jour ») ; ni interrupteur ni « Mods actifs »
                if (info == null || info.Instance == null) continue;
                string key = string.IsNullOrEmpty(info.Location) ? info.Metadata.GUID : info.Location;
                List<PluginInfo> g;
                if (!groups.TryGetValue(key, out g)) { groups[key] = g = new List<PluginInfo>(); order.Add(key); }
                g.Add(info);
            }
            foreach (string key in order)
            {
                List<PluginInfo> group = groups[key];
                PluginInfo info = group.Find(i => Manifests.ById.ContainsKey(i.Metadata.GUID)) ?? group[0];
                Manifest man;
                Manifests.ById.TryGetValue(info.Metadata.GUID, out man);
                var page = new ModPage
                {
                    Guid = info.Metadata.GUID,
                    Title = man != null && !string.IsNullOrEmpty(man.Name) ? ModLang.Name(man) : CleanName(info.Metadata.Name),
                };
                // titres en double entre plugins du groupe : précisés par le nom du plugin
                var titles = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (group.Count > 1)
                    foreach (PluginInfo pi in group) foreach (ConfigDefinition def in pi.Instance.Config.Keys) { string tk = def.Section + "|" + def.Key; int c; titles.TryGetValue(tk, out c); titles[tk] = c + 1; }
                // libellés traduits (lang/<code>.json du dossier du mod, ModLang)
                string langFolder = man != null && !string.IsNullOrEmpty(man.Folder) ? man.Folder : null;
                if (langFolder == null) try { langFolder = Path.GetDirectoryName(info.Location); } catch { }
                ModLang.Table lang = ModLang.For(langFolder);
                page.Lang = lang;
                int gi = 0;
                foreach (PluginInfo pi in (group.Count > 1 ? SortPrimaryFirst(group, info) : group))
                {
                    foreach (ConfigDefinition def in pi.Instance.Config.Keys)
                    {
                        if (pi.Metadata.GUID == SelfId && def.Section == Toggles.Section) continue;   // interrupteurs de tous les mods
                        ConfigEntryBase e = pi.Instance.Config[def];
                        Setting s = Describe(e);
                        if (s == null) continue;
                        if (lang != null)
                        {
                            string id = def.Section + "/" + def.Key, tr;
                            if (lang.Names.TryGetValue(id, out tr)) s.Title = tr;
                            if (lang.Descriptions.TryGetValue(id, out tr)) s.Description = tr;
                            if (lang.Formats.TryGetValue(id, out tr)) s.FormatString = tr;
                            Dictionary<string, string> vn;
                            if (s.Kind == Setting.Type.Choice && lang.Values.TryGetValue(id, out vn)) s.ValueNames = vn;
                        }
                        s.Description = WithDefault(s);
                        s.Section = def.Section;
                        s.Group = gi;
                        if (group.Count > 1)
                        {
                            s.Order += gi * 10000; // les réglages de chaque plugin restent groupés
                            int c;
                            if (titles.TryGetValue(def.Section + "|" + def.Key, out c) && c > 1) s.Title = s.Title + " (" + PartName(pi) + ")";
                        }
                        page.Settings.Add(s);
                    }
                    gi++;
                }
                if (page.Settings.Count == 0 && man == null) continue;
                AddInfo(page, man, info.Metadata.Version.ToString());
                if (man == null) { try { page.Folder = Path.GetDirectoryName(info.Location); } catch { } }
                page.Settings.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.Compare(a.Title, b.Title, StringComparison.Ordinal));
                // liste compacte : rien sous le nom quand tout va bien (description sur la page du mod), sinon la cause, courte
                page.Summary = "";
                if (Deps.IsDisabled(page.Guid)) { page.Etat = 2; page.Summary = Txt.T("Désactivé · relancer le jeu", "Disabled · restart the game"); }
                else if (man != null) { string w = Manifests.Problems(man); if (w.Length > 0) { page.Etat = 1; page.Summary = Court(w); } }
                if (page.Summary.Length == 0 && man != null)
                {
                    Updates.Release maj = Updates.Disponible(man);   // nouvelle version sur GitHub : discret, sous le nom
                    if (maj != null) page.Summary = Txt.T("Mise à jour ", "Update ") + maj.Version;
                }
                AddSections(page);
                pages.Add(page);
                foreach (PluginInfo pi in group) seen.Add(pi.Metadata.GUID);
            }
            // mods désactivés (DLL renommée) : seulement la case pour les réactiver
            foreach (Manifest man in Manifests.ById.Values)
            {
                if (seen.Contains(man.Id) || man.Id == "castlestoryfix.modmanager") continue;
                bool off = Deps.IsDisabled(man.Id);
                string why = off ? "" : Deps.Short(man);
                var page = new ModPage { Guid = man.Id, Title = string.IsNullOrEmpty(man.Name) ? man.Id : ModLang.Name(man), Etat = off ? 2 : 1,
                    Summary = off ? Txt.T("Désactivé", "Disabled") : Court(why.Length > 0 ? why : Txt.T("pas démarré (voir le journal)", "not started (see the log)")) };
                AddInfo(page, man, man.Version);
                pages.Add(page);
            }
            // mods tiers sans manifeste désactivés depuis le menu
            foreach (string[] t in ThirdParty.All())
            {
                if (seen.Contains(t[0]) || Manifests.ById.ContainsKey(t[0]) || pages.Exists(x => string.Equals(x.Guid, t[0], StringComparison.OrdinalIgnoreCase))) continue;
                bool off = !File.Exists(t[2]);
                if (off && !File.Exists(t[2] + ".disabled")) continue; // DLL partie
                var page = new ModPage { Guid = t[0], Title = CleanName(string.IsNullOrEmpty(t[1]) ? t[0] : t[1]), Etat = off ? 2 : 1, Summary = off ? Txt.T("Désactivé", "Disabled") : "" };
                AddInfo(page, null, "");
                try { page.Folder = Path.GetDirectoryName(t[2]); } catch { }
                pages.Add(page);
            }
            pages.Sort((a, b) =>
            {
                // en haut : les mods qui posent problème, puis les désactivés
                int ra = a.Etat == 1 ? 0 : a.Etat == 2 ? 1 : 2, rb = b.Etat == 1 ? 0 : b.Etat == 2 ? 1 : 2;
                if (ra != rb) return ra.CompareTo(rb);
                // puis « order » du manifeste (croissant ; absent = après), puis par nom
                int ia = OrderOf(a.Guid), ib = OrderOf(b.Guid);
                return ia != ib ? ia.CompareTo(ib) : string.Compare(a.Title, b.Title, StringComparison.Ordinal);
            });
            return pages;
        }

        static int OrderOf(string id)
        {
            Manifest m;
            return id != null && Manifests.ById.TryGetValue(id, out m) ? m.Order : int.MaxValue;
        }

        // Menus déroulants : les réglages sont rangés par section du fichier de configuration, chaque section
        // sous un titre qui l'ouvre ou la ferme (seulement s'il y a au moins deux sections ; « Mod activé » reste en tête).
        // « Section / Sous-section » : sous-menu dans le menu ; une même section dans plusieurs plugins du mod n'en fait
        // qu'une. Les lignes sont décalées vers la droite selon leur profondeur (Depth).
        static string[] SectionPath(string section)
        {
            var parts = new List<string>();
            foreach (string p in section.Split('/')) { string t = p.Trim(); if (t.Length > 0) parts.Add(t); }
            if (parts.Count == 0) parts.Add(section);
            return parts.ToArray();
        }

        static void AddSections(ModPage page)
        {
            var body = page.Settings.FindAll(x => x.Kind != Setting.Type.Header && x.Section != null);
            var names = new List<string>();
            foreach (Setting x in body) { string n = string.Join("/", SectionPath(x.Section)); if (!names.Contains(n)) names.Add(n); }
            if (names.Count < 2) return;
            // ordre : chaque niveau de section par le plus petit ordre de ses réglages ; dans une section : ordre puis titre
            var first = new Dictionary<string, int>();
            foreach (Setting x in body)
            {
                string[] path = SectionPath(x.Section);
                string k = "";
                for (int i = 0; i < path.Length; i++)
                {
                    k = i == 0 ? path[0] : k + "/" + path[i];
                    int o; if (!first.TryGetValue(k, out o) || x.Order < o) first[k] = x.Order;
                }
            }
            body.Sort((a, b) =>
            {
                string[] pa = SectionPath(a.Section), pb = SectionPath(b.Section);
                string ka = "", kb = "";
                for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
                {
                    ka = i == 0 ? pa[0] : ka + "/" + pa[i];
                    kb = i == 0 ? pb[0] : kb + "/" + pb[i];
                    if (ka == kb) continue;
                    int c = first[ka].CompareTo(first[kb]);
                    return c != 0 ? c : string.Compare(ka, kb, StringComparison.Ordinal);
                }
                // l'un contient l'autre : les réglages de la section avant ses sous-sections
                if (pa.Length != pb.Length) return pa.Length.CompareTo(pb.Length);
                return a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.Compare(a.Title, b.Title, StringComparison.Ordinal);
            });
            var result = page.Settings.FindAll(x => !body.Contains(x)); // « Mod activé »
            var heads = new Dictionary<string, Setting>();
            foreach (Setting x in body)
            {
                string[] path = SectionPath(x.Section);
                string k = "";
                var chain = new List<Setting>();
                for (int i = 0; i < path.Length; i++)
                {
                    k = i == 0 ? path[0] : k + "/" + path[i];
                    Setting head;
                    if (!heads.TryGetValue(k, out head))
                    {
                        head = new Setting { Kind = Setting.Type.Header, Section = k, Group = x.Group, SectionKey = page.Guid + "|" + k, Title = page.Lang != null ? page.Lang.Section(k, path[i]) : path[i], Description = "", Depth = i };
                        foreach (Setting h in chain) head.Ancestors.Add(h.SectionKey);
                        heads[k] = head;
                        result.Add(head);
                    }
                    chain.Add(head);
                }
                foreach (Setting h in chain) { h.Count++; x.Ancestors.Add(h.SectionKey); }
                Setting own = chain[chain.Count - 1];
                x.SectionKey = own.SectionKey;
                x.Depth = path.Length;
                result.Add(x);
            }
            foreach (Setting h in heads.Values)
            {
                h.Description = h.Count + Txt.T(h.Count > 1 ? " réglages" : " réglage", h.Count > 1 ? " settings" : " setting");
            }
            page.Settings = result;
        }

        static List<PluginInfo> SortPrimaryFirst(List<PluginInfo> group, PluginInfo primary)
        {
            var l = new List<PluginInfo> { primary };
            foreach (PluginInfo p in group) if (p != primary) l.Add(p);
            return l;
        }

        // Nom court d'un plugin dans un mod à plusieurs plugins : « Siege Plus (Baliste) » → « Baliste ».
        static string PartName(PluginInfo pi)
        {
            string n = CleanName(pi.Metadata.Name);
            int i = n.LastIndexOf('('), j = n.LastIndexOf(')');
            if (i >= 0 && j > i) return n.Substring(i + 1, j - i - 1);
            string g = pi.Metadata.GUID; int d = g.LastIndexOf('.');
            g = d >= 0 ? g.Substring(d + 1) : g;
            return g == "belier" ? "Bélier" : g.Length > 0 ? char.ToUpper(g[0]) + g.Substring(1) : g;
        }

        // pastille devant le nom dans la liste
        internal static string Pastille(ModPage p) { return p.Etat == 1 ? "⚠ " : p.Etat == 2 ? "✗ " : ""; }

        // cause d'un problème, sur une ligne : la première, coupée
        static string Court(string w)
        {
            int i = w.IndexOf(" ; ");
            if (i > 0) w = w.Substring(0, i);
            if (w.Length > 0) w = char.ToUpper(w[0]) + w.Substring(1);
            return w.Length > 42 ? w.Substring(0, 41) + "…" : w;
        }


        // En tête de page : « Mod activé » (l'interrupteur seul) ; version, auteur, description et dépendances vont
        // dans la fiche du mod, à droite des réglages (ModSheet).
        const string SelfId = "castlestoryfix.modmanager";

        static void AddInfo(ModPage page, Manifest man, string version)
        {
            page.Version = version;
            page.Man = man;
            if (man != null) { page.Author = man.Author; page.Folder = man.Folder; }
            if (page.Guid == SelfId) return;   // le Manager ne se désactive pas lui-même
            var toggle = Describe(Toggles.EntryFor(page.Guid, page.Title));
            if (toggle == null) return;
            toggle.Title = Txt.T("Mod activé", "Mod enabled");
            string gid = page.Guid;
            toggle.LiveDescription = () => Toggles.Effect(gid);
            toggle.Description = toggle.LiveDescription();
            toggle.Order = -1000;
            page.Settings.Insert(0, toggle);
        }

        static string CleanName(string name)
        {
            const string prefix = "Castle Story Fix - ";
            return name.StartsWith(prefix) ? name.Substring(prefix.Length) : name;
        }

        // Description d'une phrase suivie de la valeur par défaut : "… (par défaut : 50)".
        static string WithDefault(Setting s)
        {
            string d = s.Description ?? "";
            object def = s.Entry.DefaultValue;
            if (def == null) return d;
            string text;
            if (def is bool) text = (bool)def ? Txt.T("activé", "on") : Txt.T("désactivé", "off");
            else if (s.Kind == Setting.Type.Slider) text = s.Format(Convert.ToDouble(def, CultureInfo.InvariantCulture));
            else
            {
                text = Convert.ToString(def, CultureInfo.CurrentCulture);
                // 1.32.0 : choix traduit ("values", clé = valeur du code telle que ValueText l'écrit)
                if (s.Kind == Setting.Type.Choice && s.ValueNames != null)
                {
                    string raw = Convert.ToString(def, CultureInfo.InvariantCulture), tr;
                    if (raw != null && s.ValueNames.TryGetValue(raw, out tr)) text = tr;
                }
            }
            return d + (d.Length > 0 ? " " : "") + "(" + Txt.T("par défaut : ", "default: ") + text + ")";
        }

        static Setting Describe(ConfigEntryBase e)
        {
            var s = new Setting
            {
                Entry = e,
                Title = e.Definition.Key,
                Description = e.Description != null ? e.Description.Description : "",
                Order = 500
            };
            if (e.Description != null && e.Description.Tags != null)
                foreach (object tag in e.Description.Tags)
                {
                    if (tag is int) s.Order = (int)tag;
                    string st = tag as string;
                    if (st != null && st.StartsWith("format:")) s.FormatString = st.Substring(7);
                }

            System.Type t = e.SettingType;
            if (t == typeof(bool)) { s.Kind = Setting.Type.Bool; return s; }

            // liste de choix (AcceptableValueList, ou énumération) : un clic passe au choix suivant
            var acc = e.Description != null ? e.Description.AcceptableValues : null;
            if (acc != null && acc.GetType().IsGenericType && acc.GetType().GetGenericTypeDefinition() == typeof(AcceptableValueList<>))
            {
                var list = acc.GetType().GetProperty("AcceptableValues").GetValue(acc, null) as Array;
                if (list != null && list.Length > 0)
                {
                    s.Kind = Setting.Type.Choice;
                    s.Choices = new object[list.Length];
                    list.CopyTo(s.Choices, 0);
                    return s;
                }
            }
            if (t.IsEnum)
            {
                s.Kind = Setting.Type.Choice;
                Array vals = Enum.GetValues(t);
                s.Choices = new object[vals.Length];
                vals.CopyTo(s.Choices, 0);
                return s;
            }

            bool numeric = t == typeof(float) || t == typeof(double) || t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte);
            if (numeric)
            {
                s.IsInt = t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte);
                var range = e.Description != null ? e.Description.AcceptableValues : null;
                if (range != null && range.GetType().IsGenericType && range.GetType().GetGenericTypeDefinition() == typeof(AcceptableValueRange<>))
                {
                    s.Kind = Setting.Type.Slider;
                    s.Min = Convert.ToDouble(range.GetType().GetProperty("MinValue").GetValue(range, null), CultureInfo.InvariantCulture);
                    s.Max = Convert.ToDouble(range.GetType().GetProperty("MaxValue").GetValue(range, null), CultureInfo.InvariantCulture);
                    return s;
                }
                s.Kind = Setting.Type.Text;
                return s;
            }
            if (t == typeof(string))
            {
                s.Kind = Setting.Type.Text;
                if (e.Description != null && e.Description.Tags != null)
                    foreach (object tag in e.Description.Tags)
                    {
                        string st = tag as string;
                        if (st != null && st.StartsWith("recipe:")) { s.Kind = Setting.Type.Recipe; s.Recipe = new RecipeEditor(e, st.Substring(7)); }
                    }
                return s;
            }
            return null; // autres types (couleurs, touches...) : pas encore affichés
        }
    }

    // ------------------------------------------------------------------ correctif du jeu : fil des journaux
    // À chaque chargement de scène, le jeu lance un fil (CoreConfigurator) qui parcourt ses bibliothèques pour
    // préparer ses journaux. La dernière, « Brix.Common », n'existe pas sous ce nom (le fichier s'appelle
    // brix-common) : Assembly.Load lève une exception que rien n'attrape, et une exception non rattrapée dans un
    // fil peut fermer le jeu d'un coup (vu en plein chargement de partie). Même travail, erreurs rattrapées.
    static class LoggerThreadFix
    {
        public static void Patch(Harmony h)
        {
            try
            {
                MethodInfo m = AccessTools.Method(typeof(Brix.Utils.CoreConfigurator), "ForceAllBrixLoggersToInitiate");
                if (m != null) h.Patch(m, prefix: new HarmonyMethod(typeof(LoggerThreadFix), "Prefix"));
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Correctif du fil des journaux non posé (" + e.Message + ")"); }
        }

        static bool Prefix()
        {
            try
            {
                var names = AccessTools.Field(typeof(Brix.Utils.CoreConfigurator), "_usualAssemblyNames").GetValue(null) as List<string>;
                if (names == null) return false;
                foreach (string name in names.ToArray())
                {
                    Assembly asm;
                    try { asm = Assembly.Load(name); } catch { continue; }
                    if (asm == null) continue;
                    Type[] types;
                    try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types; } catch { continue; }
                    foreach (Type t in types)
                    {
                        if (t == null) continue;
                        try
                        {
                            foreach (FieldInfo fi in t.GetFields())
                                if (fi.IsStatic && fi.FieldType == typeof(Brix.Utils.Logging.BrixLogger))
                                {
                                    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle);
                                    break;
                                }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return false; // jamais d'exception hors du fil
        }
    }
}
