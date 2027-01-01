// Castle Story Fix - Atelier (BepInEx 5 + Harmony, .NET 3.5)
//
// 3D model editor opened from the main menu (ATELIER button; 1.11.1: no more keyboard shortcut).
// Game meshes are assembled (catalogue on the left), placed, rotated and resized, then the
// model is saved as JSON in BepInEx\CSF_Modeles\ so that the mods read it back.
// Only the meshes and materials of the game models are copied: no game script is instantiated.
// 1.14.0: capture mode for screenshots (F1 or « Capture »: only the model, no interface or grid; Capture.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Brix.External.Factories;
using Brix.External.Factories.Templates;
using Brix.External.Signals;
using Brix.UI.Builder.Menu;
using Newtonsoft.Json;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    [BepInPlugin("castlestoryfix.atelier", "Castle Story Fix - Workshop", "1.14.0")]
    [BepInDependency("castlestoryfix.modmanager", "1.31.0")] // shared reader of the Atelier models (CastleStoryFix.Modeling, character bones since 1.11.0: "bone", "bones", BonePose), translated labels (ModLang, 1.27.0), animation templates and csf-anim files (AnimTemplates, AnimDoc, AnimRules: 1.31.0)
    public class AtelierPlugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<int> UiScale;

        void Awake()
        {
            Log = Logger;
            Settings.Bind(Config);
            UiScale = Settings.UiScale;
            StartCoroutine(MenuButton.Loop());
            Log.LogInfo("Workshop ready (WORKSHOP button of the main menu)");
        }

        void OnDestroy() { MenuButton.Stop(); }

        // The editor, from the menu button only (1.11.1: the Ctrl + F12 shortcut is removed, it also opened another
        // mod's bug report). Access to the editor is in its own method: if its type does not load, the error is caught
        // here once (with its cause in the log).
        static bool broken;
        internal static void TryOpen()
        {
            if (broken) return;
            try { OpenEditor(); }
            catch (Exception e) { broken = true; Log.LogError("Workshop: editor unavailable\n" + e); Diagnose(); }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void OpenEditor() { if (Workshop.Instance == null) Workshop.Open(); }

        // debug: Atelier types that do not load, and why
        internal static void Diagnose()
        {
            try { typeof(AtelierPlugin).Assembly.GetTypes(); Log.LogInfo("Workshop: all the types load"); }
            catch (System.Reflection.ReflectionTypeLoadException e)
            {
                var seen = new System.Collections.Generic.HashSet<string>();
                foreach (Exception le in e.LoaderExceptions) if (le != null && seen.Add(le.ToString())) Log.LogError("Workshop: type not loaded: " + le);
            }
            catch (Exception e) { Log.LogError("Workshop: unable to read the types: " + e); }
        }
    }

    // ------------------------------------------------------------------ main menu button

    static class MenuButton
    {
        static Container cont;
        static Container.Item btn;
        static SignalConnection conn;
        static bool connected;
        static readonly MethodInfo clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        // Search for the main menu: it walks all the game objects, so it is only done during the
        // minute after launch or a scene change (the menu only appears at those times), and no
        // longer afterwards as long as the scene does not change (in a match, for example).
        const int SearchTries = 60;
        static int searchesLeft = SearchTries;
        static void OnScene(UnityEngine.SceneManagement.Scene sc, UnityEngine.SceneManagement.LoadSceneMode mode) { searchesLeft = SearchTries; }

        internal static void Stop()
        {
            try { UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnScene; } catch { }
        }

        internal static IEnumerator Loop()
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnScene;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnScene;
            var wait = new WaitForSeconds(1f);
            while (true)
            {
                yield return wait;
                try { Tick(); }
                catch (Exception e)
                {
                    AtelierPlugin.Log.LogWarning("Workshop: menu button not added\n" + e);
                    yield break;
                }
            }
        }

        static void Tick()
        {
            if (cont != null && btn != null && cont.items.Contains(btn)) return;
            Transform main = FindMainMenu();
            if (main == null) return;
            Transform lm = main.Find("Main (H)/Left/Left: Main");
            if (lm == null) return;
            Container c = lm.GetComponent<Container>();
            if (c == null || c.items.Count == 0) return;
            int opt = -1;
            for (int i = 0; i < c.items.Count; i++)
            {
                var it = c.items[i];
                if (it != null && it.titleText == "##mainmenu_options" && it.original != null) opt = i;
            }
            if (opt < 0) return;
            int at = opt + 1;
            for (int i = 0; i < c.items.Count; i++)
            {
                var it = c.items[i];
                if (it != null && it.titleText != null && it.titleText.ToUpperInvariant() == "&&MODS") at = Math.Max(at, i + 1);
            }
            var b = (Container.Item)clone.Invoke(c.items[opt], null);
            b.instance = null;
            b.plugUpdateAction = null;
            b.titleText = "&&" + ModLang.T("Atelier", "Workshop");
            b.localizeTitle = b.titleText;
            b.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
            b.menuContext = Container.MenuContext.Title;
            b.actionItems = new List<Container.Item.ActionItem>();
            c.items.Insert(at, b);
            if (connected) conn.Disconnect();
            cont = c;
            btn = b;
            conn = c.OnItemClickSignal.Connect((Action<int>)OnClick);
            connected = true;
            if (c.gameObject.activeInHierarchy) c.Populate(false);
            AtelierPlugin.Log.LogInfo("Workshop: button added to the main menu");
        }

        static void OnClick(int idx)
        {
            if (cont != null && idx >= 0 && idx < cont.items.Count && cont.items[idx] == btn) AtelierPlugin.TryOpen();
        }

        static Transform cachedMain;
        static Transform FindMainMenu()
        {
            if (cachedMain != null) return cachedMain;
            if (searchesLeft <= 0) return null;
            searchesLeft--;
            foreach (Container c in Resources.FindObjectsOfTypeAll<Container>())
            {
                if (c == null) continue;
                Transform t = c.transform;
                if (t.name != "Left" || t.parent == null || t.parent.name != "Main (H)") continue;
                Transform main = t.parent.parent;
                if (main == null || !main.name.StartsWith("Reskin_MenuMain")) continue;
                if (!t.gameObject.scene.IsValid()) continue;
                cachedMain = main;
                return main;
            }
            return null;
        }
    }

    // ------------------------------------------------------------------ catalogue of the game meshes

    class CatPart
    {
        public Mesh Mesh;
        public Material[] Mats;
        public Vector3 Pos, Scale;
        public Quaternion Rot;
        public string Id, Name;   // id of the piece in the object (ModelAssets.PieceId) and name of its renderer
        public bool Skinned;      // piece of an animated mesh (Magitron's back crystal…)
    }

    class CatEntry
    {
        public string Key, Factory, Name;
        public readonly List<CatPart> Parts = new List<CatPart>();
        public Bounds Bounds;
        public RenderTexture Thumb;
        public bool Queued;
        public bool Skinned;   // character (animated mesh): placed with its skeleton, settable bones
        public bool SkinPiece; // "Object#piece" of an animated mesh: animated by the bones of the character that carries it
    }

    class CatGroup
    {
        public string Name;
        public readonly List<CatEntry> Items = new List<CatEntry>();
        public bool Open;
    }

    static class Catalog
    {
        internal static readonly List<CatGroup> Groups = new List<CatGroup>();
        internal static readonly Dictionary<string, CatEntry> ByKey = new Dictionary<string, CatEntry>();
        internal static int Count;

        internal static void Build()
        {
            if (Count > 0) return;
            Groups.Clear();
            ByKey.Clear();
            int factories = 0;
            foreach (Factory f in Factory.GetFactories())
            {
                if (f == null) continue;
                factories++;
                var g = new CatGroup { Name = f.name };
                List<FactoryTemplate> templates;
                try { templates = f.Templates; } catch { continue; }
                foreach (FactoryTemplate t in templates)
                {
                    if (t == null) continue;
                    try
                    {
                        CatEntry e = Make(t.transform, f.name);
                        if (e == null || ByKey.ContainsKey(e.Key)) continue;
                        g.Items.Add(e);
                        ByKey[e.Key] = e;
                    }
                    catch (Exception ex) { AtelierPlugin.Log.LogDebug("Workshop: " + f.name + "." + t.name + " ignored (" + ex.Message + ")"); }
                }
                if (g.Items.Count == 0) continue;
                g.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                Groups.Add(g);
            }
            AddMinerals();
            Groups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Count = ByKey.Count;
            AtelierPlugin.Log.LogInfo("Workshop: catalogue of " + Count + " objects (" + factories + " factories, " + Groups.Count + " categories)");
        }

        // Iron and sulfur crystals (drawn by the terrain, without a game object): virtual models of the Mod
        // Manager (MineralAssets), stored with the objects of the "Environment" factory.
        static void AddMinerals()
        {
            CatGroup g = null;
            foreach (CatGroup x in Groups) if (x.Name == MineralAssets.FactoryName) { g = x; break; }
            bool added = false;
            int n = 0;
            foreach (string key in MineralAssets.Keys())
            {
                if (ByKey.ContainsKey(key)) continue;
                GameObject t = MineralAssets.Template(key);
                if (t == null) continue;
                try
                {
                    CatEntry e = Make(t.transform, MineralAssets.FactoryName);
                    if (e == null) continue;
                    if (g == null) { g = new CatGroup { Name = MineralAssets.FactoryName }; added = true; }
                    g.Items.Add(e);
                    ByKey[e.Key] = e;
                    n++;
                }
                catch (Exception ex) { AtelierPlugin.Log.LogWarning("Workshop: crystal " + key + " ignored (" + ex.Message + ")"); }
            }
            if (g == null) return;
            g.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            if (added) Groups.Add(g);
            AtelierPlugin.Log.LogInfo("Workshop: " + n + " iron and sulfur crystals added to the catalogue");
        }

        // Visual pieces of a game object: shared resolution (Mod Manager, ModelAssets, Atelier filter:
        // first level of detail, fixed or animated meshes, without the pieces added by other mods like the
        // barrel rope of the Fire mod "CSF_Corde…": the catalogue shows the game object as it originally is).
        static readonly List<VisualPiece> pieces = new List<VisualPiece>();

        static CatEntry Make(Transform root, string factory)
        {
            var e = new CatEntry { Factory = factory, Name = root.name, Key = factory + "." + root.name };
            bool any = false;
            Bounds bb = new Bounds();
            pieces.Clear();
            ModelAssets.Pieces(root, AssetFilter.Atelier, pieces);
            foreach (VisualPiece v in pieces)
            {
                Matrix4x4 m = v.Local;
                var p = new CatPart { Mesh = v.Mesh, Mats = v.Renderer.sharedMaterials, Id = ModelAssets.PieceId(v.Renderer.transform, root), Name = v.Renderer.name };
                Decompose(m, out p.Pos, out p.Rot, out p.Scale);
                e.Parts.Add(p);
                if (v.Renderer is SkinnedMeshRenderer) { e.Skinned = true; p.Skinned = true; }
                Bounds mb = v.Mesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    Vector3 w = m.MultiplyPoint3x4(corner);
                    if (!any) { bb = new Bounds(w, Vector3.zero); any = true; }
                    else bb.Encapsulate(w);
                }
            }
            pieces.Clear();
            if (e.Parts.Count == 0) return null;
            if (e.Parts.Count > 1)
            {
                // id carried by two renderers of the object ("/" or "[k]" in a name): not resolved in game
                // (ModelAssets.Resolve), piece without an id, the object stays whole
                var seen = new HashSet<string>();
                var dup = new HashSet<string>();
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    string id = ModelAssets.PieceId(r.transform, root);
                    if (!seen.Add(id)) dup.Add(id);
                }
                if (dup.Count > 0) foreach (CatPart p in e.Parts) if (dup.Contains(p.Id)) p.Id = null;
            }
            e.Bounds = bb;
            return e;
        }

        // Entry of a key: those of the catalogue, and "Object#piece" (a single piece of a catalogue object, at its
        // original place carried by the piece: piece at identity), created on first request and kept in ByKey
        // without entering the displayed list (Groups, Count) nor the thumbnails.
        internal static bool TryGet(string key, out CatEntry e)
        {
            e = null;
            if (string.IsNullOrEmpty(key)) return false;
            if (ByKey.TryGetValue(key, out e)) return true;
            int h = key.IndexOf(ModelAssets.PieceSeparator);
            CatEntry whole;
            if (h <= 0 || !ByKey.TryGetValue(key.Substring(0, h), out whole)) return false;
            string id = key.Substring(h + 1);
            foreach (CatPart p in whole.Parts)
            {
                if (p.Id != id) continue;
                e = new CatEntry { Key = key, Factory = whole.Factory, Name = p.Name, SkinPiece = p.Skinned };
                e.Parts.Add(new CatPart { Mesh = p.Mesh, Mats = p.Mats, Pos = Vector3.zero, Rot = Quaternion.identity, Scale = Vector3.one, Id = p.Id, Name = p.Name, Skinned = p.Skinned });
                e.Bounds = p.Mesh.bounds;
                ByKey[key] = e;
                return true;
            }
            return false;
        }

        internal static void Decompose(Matrix4x4 m, out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            pos = m.GetColumn(3);
            Vector3 x = m.GetColumn(0), y = m.GetColumn(1), z = m.GetColumn(2);
            scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0) scale.x = -scale.x;
            rot = (z.sqrMagnitude > 1e-10f && y.sqrMagnitude > 1e-10f) ? Quaternion.LookRotation(z, y) : Quaternion.identity;
        }

        // Visual copy of a catalogue object (meshes + materials only).
        internal static List<MeshFilter> Spawn(CatEntry e, Transform parent, int layer)
        {
            var list = new List<MeshFilter>();
            foreach (CatPart p in e.Parts)
            {
                var g = new GameObject("~" + p.Mesh.name);
                g.layer = layer;
                g.transform.SetParent(parent, false);
                g.transform.localPosition = p.Pos;
                g.transform.localRotation = p.Rot;
                g.transform.localScale = p.Scale;
                var mf = g.AddComponent<MeshFilter>();
                mf.sharedMesh = p.Mesh;
                var mr = g.AddComponent<MeshRenderer>();
                mr.sharedMaterials = p.Mats;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                list.Add(mf);
            }
            return list;
        }
    }

    // Model file (ModelFile, PartDto, ModelIO) and look (MatLook): shared reader of the
    // Atelier models, in the Mod Manager (CastleStoryFix.Modeling).
}
