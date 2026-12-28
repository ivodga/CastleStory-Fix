// Castle Story Fix - remontage à chaud des modèles de l'Atelier (bouton de rechargement du Manager de mods).
//
// Un mod qui monte un modèle de l'Atelier le déclare une fois (HotReload.Declarer) avec :
//   - ses fichiers (Lit : CSF_Modeles\<atelier>, sinon <dossier du mod>\<fichier>) ;
//   - Relire : relit le modèle (le mod remet son état de lecture à zéro, ResetStatics aide) ;
//   - ses objets : poignées Lua (prototype, réserve, posés, retrouvés par leur LuaDriver) ou Objets ;
//   - MonterObjet / MonterPlan : ce qui pose le modèle sur un objet / un plan, appelé aussi à la création par
//     HotReload.MountObject / MonterPlan (ce que le montage ajoute sur la racine est retenu pour être retiré).
// À chaque rechargement, si l'empreinte des fichiers (chemin, présence, date) a changé : fichiers vérifiés (illisible :
// rien n'est touché), modèle relu, chaque objet démonté puis remonté, comportements du mod relancés (pièces, postes
// et servants repris du nouveau modèle), plans remontés (affichés ou cachés comme avant, matériaux de l'état reposés).
// L'emprise au sol enregistrée au lancement (cases occupées) ne change pas.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using Brix.Game.Components;
using Brix.Lua;
using UnityEngine;

namespace CastleStoryFix.Modeling
{
    public sealed class ReloadableModel
    {
        public string Name;                                 // compte rendu et journal (« Herse »)
        public ManualLogSource Log;
        public Func<bool> Reload;                          // false : modèle introuvable
        public string ObjectHandle, BlueprintHandle;           // LuaDriver.Handle des objets et des plans
        public Func<List<GameObject>> Objects;              // à la place de PoigneeObjet
        public Action<GameObject> MountObject;
        public Action<GameObject, bool> MountBlueprint;        // bool : enregistrer les étapes de construction (un seul plan)
        public Action<GameObject> Unmount;                 // ce que MonterObjet pose ailleurs que sur la racine
        public Func<GameObject, object> SaveState;            // état d'un objet gardé au remontage...
        public Action<GameObject, object> RestoreState;          // ... et rendu après la relance
        public bool Restart = true;                       // comportements du mod (même DLL que MonterObjet) relancés
        public Action After;                               // après tout le remontage (ou seul, sans objet monté)

        internal readonly List<string[]> fichiers = new List<string[]>();
        internal readonly Gabarit gObjet = new Gabarit(), gPlan = new Gabarit();
        internal string empreinte;

        // Fichier lu : CSF_Modeles\<atelier>, sinon <dossier>\<fichier> (plusieurs appels : plusieurs fichiers).
        public ReloadableModel Read(string atelier, string dossier, string fichier)
        {
            fichiers.Add(new string[2] { Path.Combine(ModelReader.WorkshopDir, atelier ?? ""), Path.Combine(dossier ?? "", fichier ?? atelier ?? "") });
            return this;
        }

        internal string Empreinte()
        {
            var all = new List<string>();
            foreach (string[] g in fichiers) all.AddRange(g);
            return ModelReloading.Fingerprint(all.ToArray());
        }

        internal string[] Noms()
        {
            var l = new List<string>();
            foreach (string[] g in fichiers) l.Add(Path.GetFileName(g[0]));
            return l.ToArray();
        }
    }

    // boîtes posées sur la racine par le montage : au-delà des BaseCols premières (même ordre dans chaque copie du
    // prototype) ; enfants posés par le montage : par nom
    internal sealed class Gabarit
    {
        internal int BaseCols = -1;
        internal bool Modele;   // le montage pose un « Modele » (retiré au remontage)
        internal readonly HashSet<string> Enfants = new HashSet<string>();
    }

    public static class HotReload
    {
        static readonly List<ReloadableModel> declares = new List<ReloadableModel>();
        static bool abonne;

        // À la création, après la première lecture du modèle.
        public static void Declare(ReloadableModel m)
        {
            m.empreinte = m.Empreinte();
            if (!declares.Contains(m)) declares.Add(m);
            if (!abonne)
            {
                abonne = true;
                ModelReloading.Reloading += Recharger;
            }
        }

        // Montage d'un objet (création du prototype) : ce que MonterObjet pose sur la racine est retenu.
        public static void MountObject(ReloadableModel m, GameObject go) { Monter(m.gObjet, go, delegate { m.MountObject(go); }); }

        public static void MountBlueprint(ReloadableModel m, GameObject go) { Monter(m.gPlan, go, delegate { m.MountBlueprint(go, true); }); }

        // Champs statiques d'un type remis à leur valeur de départ (zéro, puis constructeur statique relancé).
        public static void ResetStatics(Type t)
        {
            foreach (FieldInfo f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.IsLiteral || f.Name.IndexOf('<') >= 0) continue;
                f.SetValue(null, f.FieldType.IsValueType ? Activator.CreateInstance(f.FieldType) : null);
            }
            ConstructorInfo c = t.TypeInitializer;
            if (c != null) c.Invoke(null, null);
        }

        static void Recharger(ModelsReloaded r)
        {
            foreach (ReloadableModel m in declares)
            {
                try { Remonter(m, r); }
                catch (Exception e)
                {
                    r.Error(m.Name, e.Message);
                    if (m.Log != null) m.Log.LogError(m.Name + " : remontage à chaud impossible\n" + e);
                }
            }
        }

        static void Remonter(ReloadableModel m, ModelsReloaded r)
        {
            string e = m.Empreinte();
            if (e == m.empreinte) return;
            // chaque fichier : le premier présent (Atelier, sinon mod) doit se lire, sinon rien n'est touché
            foreach (string[] g in m.fichiers)
            {
                foreach (string f in g)
                {
                    if (!File.Exists(f)) continue;
                    try { ModelReader.Read(f); }
                    catch (Exception ex) { r.Error(m.Name, Path.GetFileName(f) + Txt.T(" illisible (", " unreadable (") + ex.Message + ")"); return; }
                    break;
                }
            }
            m.empreinte = e;
            if (m.Reload != null && !m.Reload()) { r.Error(m.Name, Txt.T("modèle introuvable", "model not found")); return; }
            int n = 0, nb = 0;
            if (m.MountObject != null)
            {
                Assembly mod = m.MountObject.Method.DeclaringType.Assembly;
                foreach (GameObject go in m.Objects != null ? m.Objects() : ByHandle(m.ObjectHandle))
                {
                    GameObject g = go;
                    try
                    {
                        object etat = m.SaveState != null ? m.SaveState(g) : null;
                        if (m.Unmount != null) m.Unmount(g);
                        Demonter(m.gObjet, g);
                        Monter(m.gObjet, g, delegate { m.MountObject(g); });
                        if (m.Restart) Relancer(g, mod);
                        if (m.RestoreState != null) m.RestoreState(g, etat);
                        n++;
                    }
                    catch (Exception ex) { if (m.Log != null) m.Log.LogWarning(m.Name + " : remontage d'un objet impossible\n" + ex); }
                }
            }
            if (m.MountBlueprint != null)
            {
                bool etapes = true;
                foreach (GameObject go in ByHandle(m.BlueprintHandle))
                {
                    GameObject g = go;
                    bool et = etapes;
                    etapes = false;
                    try { RemonterPlan(m.gPlan, g, delegate { m.MountBlueprint(g, et); }); nb++; }
                    catch (Exception ex) { if (m.Log != null) m.Log.LogWarning(m.Name + " : remontage d'un plan impossible\n" + ex); }
                }
            }
            if (m.After != null) m.After();
            if (m.Log != null) m.Log.LogInfo(m.Name + " : modèle remonté à chaud (" + n + " objet(s), " + nb + " plan(s))");
            r.Done(m.Name, m.Noms());
        }

        static void Monter(Gabarit g, GameObject go, Action build)
        {
            int cols = go.GetComponents<Collider>().Length;
            var avant = new HashSet<Transform>();
            foreach (Transform t in go.transform) avant.Add(t);
            build();
            if (g.BaseCols < 0) g.BaseCols = cols;
            foreach (Transform t in go.transform)
            {
                if (avant.Contains(t)) continue;
                if (t.name == "Modele") g.Modele = true;
                else g.Enfants.Add(t.name);
            }
        }

        // Retire le « Modele » et ce que le montage avait posé sur la racine.
        static void Demonter(Gabarit g, GameObject go)
        {
            var kids = new List<GameObject>();
            foreach (Transform t in go.transform)
                if ((g.Modele && t.name == "Modele") || g.Enfants.Contains(t.name)) kids.Add(t.gameObject);
            foreach (GameObject k in kids)
            {
                k.transform.SetParent(null, false);
                UnityEngine.Object.DestroyImmediate(k);
            }
            if (g.BaseCols >= 0)
            {
                Collider[] cs = go.GetComponents<Collider>();
                for (int i = cs.Length - 1; i >= g.BaseCols; i--) UnityEngine.Object.DestroyImmediate(cs[i]);
            }
        }

        static readonly FieldInfo rendField = HarmonyLib.AccessTools.Field(typeof(StateRenderer), "_renderers");

        // Plan : nouveaux rendus affichés ou cachés comme les anciens (plan caché hors mode construction), puis
        // matériaux de l'état reposés (étapes terminées comprises).
        static void RemonterPlan(Gabarit g, GameObject go, Action build)
        {
            StateRenderer sr = go.GetComponent<StateRenderer>();
            bool vis = true;
            List<MeshRenderer> old = sr != null ? rendField.GetValue(sr) as List<MeshRenderer> : null;
            if (old != null)
            {
                vis = false;
                foreach (MeshRenderer mr in old) if (mr != null && mr.enabled) { vis = true; break; }
            }
            Demonter(g, go);
            Monter(g, go, build);
            if (sr == null) return;
            List<MeshRenderer> now = rendField.GetValue(sr) as List<MeshRenderer>;
            if (now != null) foreach (MeshRenderer mr in now) if (mr != null) mr.enabled = vis;
            sr.RefreshVisual();
        }

        // Objets d'un type, d'après leur poignée Lua : prototype, réserve et objets posés.
        public static List<GameObject> ByHandle(string handle)
        {
            var l = new List<GameObject>();
            if (string.IsNullOrEmpty(handle)) return l;
            foreach (LuaDriver d in Resources.FindObjectsOfTypeAll<LuaDriver>())
                if (d != null && d.Handle == handle && !l.Contains(d.gameObject)) l.Add(d.gameObject);
            return l;
        }

        // Comportements du mod arrêtés puis relancés (comme un objet sorti de la réserve). Objet inactif : rien, il
        // les reprendra à son activation.
        static void Relancer(GameObject go, Assembly mod)
        {
            if (!go.activeInHierarchy) return;
            var on = new List<MonoBehaviour>();
            foreach (MonoBehaviour b in go.GetComponents<MonoBehaviour>())
                if (b != null && b.enabled && b.GetType().Assembly == mod) on.Add(b);
            foreach (MonoBehaviour b in on) b.enabled = false;
            foreach (MonoBehaviour b in on) b.enabled = true;
        }
    }
}
