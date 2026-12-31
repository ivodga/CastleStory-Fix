// Castle Story Fix - Atelier: the editor (3D view, catalogue, structure, properties).
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using CastleStoryFix.Modeling;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

namespace CastleStoryFix.Atelier
{
    class Node
    {
        public int Id;
        public string Name, Asset;
        public Node Parent;
        public readonly List<Node> Kids = new List<Node>();
        public bool Pivot, Hidden, Mirror, Open = true, Missing, Locked;
        public GameObject Go;
        public Transform Vis;
        public List<MeshFilter> Visuals = new List<MeshFilter>();
        public Vector3 Euler;
        public string Mat, Col;    // look: material ("gris" or key of a piece) and RRGGBB colour (empty: original)
        public string AnimTarget; // Animation mode: target track (bone of a bricktron)
        public bool Bone;
        public string PieceTarget; public int PieceTargetId; // cache of "piece:<id>" (TargetOf)
        public string TreeText, TreeTextName; public int TreeTextKey; // 1.12.1: row of the structure, made once
        public string GoName;                                           // 1.12.1: name of a bone's object, read once
        // character (Characters.cs): copied skeleton and its bones (hierarchy order); offsets read for bones
        // missing from the skeleton, kept for the next save
        public Rig CharRig;
        public List<Node> BoneList;
        public Dictionary<string, BoneDto> LostBones;
        // bone: path from the character root, character, displayed rotation (offset from rest) and its rotation
        public string BonePath;
        public Node Char;
        public Vector3 RelEuler; public Quaternion RelQ; public bool RelValid;
        // character: ids of the animated meshes the body does not draw ("detached", Atelier 1.8.1)
        public List<string> Detached;
        // "Object#piece" piece of an animated mesh attached to a bone (Characters.cs): target carrying bone, animated render,
        // copy of the mesh (own bind poses), inverses of the rest poses of its bones, rest of the carrying bone,
        // last matrix of the piece in the frame of the carrying bone
        public Node SkinAttach;
        public SkinnedMeshRenderer Skin;
        public Mesh SkinMesh;
        public Matrix4x4[] SkinRestInv, SkinBp;
        public Matrix4x4 SkinRestA, SkinG;
    }

    class CamHook : MonoBehaviour
    {
        public Workshop W;
        void OnPostRender() { if (W != null) W.DrawWorld(); }
    }

    partial class Workshop : MonoBehaviour
    {
        internal static Workshop Instance;
        const int L = 30, LThumb = 31;
        const float TopH = 34, LeftW = 272, RightW = 292, BotH = 24;

        enum Tool { Move, Rotate, Scale }
        enum Popup { None, Open, Save, Confirm }

        // ---- scene
        Camera cam, bgCam, thumbCam;
        CamHook hook;
        GameObject root, stage, lightGo;
        Material lineMat, overMat;
        Vector3 target = new Vector3(0, 0.5f, 0);
        float yaw = 145, pitch = 24, dist = 7;

        // ---- model
        readonly List<Node> roots = new List<Node>();
        readonly Dictionary<int, Node> byId = new Dictionary<int, Node>();
        readonly List<Node> sel = new List<Node>();
        int nextId = 1;
        string modelName = "", lastFile;
        bool dirty;
        // 1.12.1: entries are objects: a ModelFile (model), an AnimSnap (Animation mode) or the text of a tool pose
        // (back tools), instead of the whole model / animation file as JSON text at each change
        readonly List<object> undo = new List<object>(), redo = new List<object>();
        const int UndoMax = 100;

        // ---- tools
        Tool tool = Tool.Move;
        bool local, snap = true;
        float stepPos = 0.0625f, stepRot = 15f, stepScale = 0.0625f;

        // ---- mouse state in the view
        int hoverAxis = -1, dragAxis = -1;
        bool dragChanged, leftPending, navPan;
        int navBtn = -1;
        bool orbiting { get { return navBtn >= 0; } }
        Vector2 pressPos, lastMouse;
        Vector3 dragDir, dragCenter;
        float dragSize, dragT0, dragAngle, dragPrevScreen;
        Plane dragPlane;
        List<Node> dragNodes;
        Vector3[] dragPos, dragScale;
        Quaternion[] dragRot;

        // ---- interface
        float ui = 1f;
        Popup popup;
        string confirmText;
        Action confirmYes;
        string saveName = "", search = "", status = "", message;
        float messageUntil;
        Vector2 catScroll, treeScroll, fileScroll;
        CatEntry dragEntry;
        Vector2 dragEntryStart;
        bool dragEntryMoved;
        readonly List<CatEntry> thumbQueue = new List<CatEntry>();
        string editId, editBuf;
        bool editBegun;
        string scrubId;
        float scrubStartX, scrubStartVal;
        Node treePress, treeDrag, treeHover;
        Vector2 treePressPos;
        float autosaveAt;
        List<Canvas> hiddenCanvases = new List<Canvas>();
        EventSystem hiddenEvents;
        readonly List<Texture2D> textures = new List<Texture2D>();
        GUIStyle sWrap, sMutedRight, sMutedMid, sArrow, sEye, sRight, sCenter, sDim, sToggle, sAxis, sMutedLine, sFaint, sPanel, sBar, sHead, sBtn, sBtnOn, sField, sLabel, sMuted, sRow, sRowSel, sTile, sTileLabel, sWin, sBig;
        bool stylesReady;

        static readonly Color[] AxisCol = { new Color(0.95f, 0.33f, 0.33f), new Color(0.45f, 0.85f, 0.3f), new Color(0.3f, 0.55f, 1f), Color.white };
        static readonly Color Accent = new Color(0.24f, 0.56f, 1f);

        internal static void Open()
        {
            if (Instance != null) return;
            if (Brix.Input.CameraScript.Instance != null && Brix.Input.CameraScript.Instance.isActiveAndEnabled)
            {
                AtelierPlugin.Log.LogInfo("Workshop: to be opened from the main menu");
                return;
            }
            var go = new GameObject("CSF_Atelier");
            DontDestroyOnLoad(go);
            go.AddComponent<Workshop>();
        }

        // ================================================================== life cycle

        void Awake()
        {
            Instance = this;
            try { Catalog.Build(); }
            catch (Exception e) { AtelierPlugin.Log.LogError("Workshop: catalogue unreadable\n" + e); }

            root = new GameObject("CSF_Atelier_Modele");
            root.layer = L;
            stage = new GameObject("CSF_Atelier_Apercu");
            stage.transform.position = new Vector3(0, -1000, 0);

            bgCam = new GameObject("CSF_Atelier_Fond").AddComponent<Camera>();
            bgCam.clearFlags = CameraClearFlags.SolidColor;
            bgCam.backgroundColor = new Color(0.118f, 0.129f, 0.153f);
            bgCam.cullingMask = 0;
            bgCam.depth = 89;

            cam = new GameObject("CSF_Atelier_Camera").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.2f, 0.215f, 0.245f);
            cam.cullingMask = 1 << L;
            cam.depth = 90;
            cam.fieldOfView = 40;
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 600f;
            hook = cam.gameObject.AddComponent<CamHook>();
            hook.W = this;

            thumbCam = new GameObject("CSF_Atelier_Vignettes").AddComponent<Camera>();
            thumbCam.enabled = false;
            thumbCam.orthographic = true;
            thumbCam.clearFlags = CameraClearFlags.SolidColor;
            thumbCam.backgroundColor = new Color(0.17f, 0.19f, 0.22f);
            thumbCam.cullingMask = 1 << LThumb;

            // Lights: main one on the front side (+Z, where the camera looks from), softer back light;
            // the thumbnails have their own light, stuck to their camera (always lit from the front).
            lightGo = new GameObject("CSF_Atelier_Lumiere");
            AddLight(lightGo.transform, Quaternion.Euler(42, 205, 0), 1.15f, 1 << L);
            AddLight(lightGo.transform, Quaternion.Euler(28, 25, 0), 0.5f, 1 << L);
            AddLight(lightGo.transform, Quaternion.Euler(-60, 0, 0), 0.2f, 1 << L);
            var tl = AddLight(thumbCam.transform, Quaternion.identity, 1.1f, 1 << LThumb);
            tl.transform.localRotation = Quaternion.Euler(18, -25, 0);
            AddLight(lightGo.transform, Quaternion.Euler(30, 160, 0), 0.35f, 1 << LThumb);
            savedAmbientMode = RenderSettings.ambientMode;
            savedAmbient = RenderSettings.ambientLight;
            savedAmbientIntensity = RenderSettings.ambientIntensity;
            savedProbe = RenderSettings.ambientProbe;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.46f, 0.48f, 0.52f);
            RenderSettings.ambientIntensity = 1f;

            lineMat = MakeMat(true);
            overMat = MakeMat(false);

            foreach (Canvas c in FindObjectsOfType<Canvas>())
                if (c != null && c.isRootCanvas && c.enabled) { c.enabled = false; hiddenCanvases.Add(c); }
            if (EventSystem.current != null && EventSystem.current.enabled) { hiddenEvents = EventSystem.current; hiddenEvents.enabled = false; }

            autosaveAt = Time.realtimeSinceStartup + 120f;
            NewModel();
            Say(Catalog.Count > 0 ? ModLang.T("Atelier ouvert : ", "Workshop open: ") + Catalog.Count + ModLang.T(" objets dans le catalogue.", " objects in the catalogue.") : ModLang.T("Catalogue vide : les modèles du jeu ne sont pas chargés.", "Empty catalogue: the game models are not loaded."));
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (animMode && animDirty) AutosaveAnim(); // game closed in Animation mode: the animations are kept (1.12.1)
            RenderSettings.ambientMode = savedAmbientMode;
            RenderSettings.ambientLight = savedAmbient;
            RenderSettings.ambientIntensity = savedAmbientIntensity;
            RenderSettings.ambientProbe = savedProbe;
            if (rig != null && !seatRigs.Contains(rig)) rig.Destroy();
            // characters of the model: animation graph and computation mesh (back tools), if any
            try { foreach (Node n in All()) if (n.CharRig != null && n.CharRig != rig && !seatRigs.Contains(n.CharRig)) n.CharRig.Destroy(); }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: closing the characters\n" + e); }
            AnimCleanup();
            foreach (Canvas c in hiddenCanvases) if (c != null) c.enabled = true;
            if (hiddenEvents != null) hiddenEvents.enabled = true;
            foreach (UnityEngine.Object o in new UnityEngine.Object[] { root, stage, lightGo, cam ? cam.gameObject : null, bgCam ? bgCam.gameObject : null, thumbCam ? thumbCam.gameObject : null, lineMat, overMat })
                if (o != null) Destroy(o);
            foreach (Texture2D t in textures) if (t != null) Destroy(t);
            foreach (CatGroup g in Catalog.Groups)
                foreach (CatEntry e in g.Items)
                    if (e.Thumb != null) { e.Thumb.Release(); Destroy(e.Thumb); e.Thumb = null; e.Queued = false; }
        }

        AmbientMode savedAmbientMode;
        Color savedAmbient;
        float savedAmbientIntensity;
        SphericalHarmonicsL2 savedProbe;

        static Light AddLight(Transform parent, Quaternion rot, float intensity, int mask)
        {
            var go = new GameObject("CSF_Atelier_Lumiere");
            go.transform.SetParent(parent, false);
            go.transform.rotation = rot;
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.intensity = intensity;
            l.cullingMask = mask;
            l.shadows = LightShadows.None;
            return l;
        }

        static Material MakeMat(bool depth)
        {
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) return null;
            var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            m.SetInt("_Cull", 0);
            m.SetInt("_ZWrite", 0);
            m.SetInt("_ZTest", depth ? (int)CompareFunction.LessEqual : (int)CompareFunction.Always);
            return m;
        }

        void Close()
        {
            if (dirty) Autosave();
            Destroy(gameObject);
        }

        void Say(string m) { message = m; messageUntil = Time.realtimeSinceStartup + 5f; }

        // ================================================================== model

        Node NewNode(string name, string asset, Node parent)
        {
            var n = new Node { Id = nextId++, Name = name, Asset = asset, Parent = parent };
            n.Go = new GameObject(name);
            n.Go.layer = L;
            n.Go.transform.SetParent(parent != null ? parent.Go.transform : root.transform, false);
            (parent != null ? parent.Kids : roots).Add(n);
            byId[n.Id] = n;
            BuildVisual(n);
            return n;
        }

        void BuildVisual(Node n)
        {
            // character already built: only the look changes (rebuilding the skeleton would lose the bones and their pieces)
            if (n.CharRig != null && n.Vis != null) { ApplyLook(n); return; }
            if (n.Vis != null) Destroy(n.Vis.gameObject);
            DropSkin(n);
            n.Visuals.Clear();
            n.Missing = false;
            if (n.Asset == null) return;
            var v = new GameObject("~vis");
            v.layer = L;
            v.transform.SetParent(n.Go.transform, false);
            v.transform.localScale = new Vector3(n.Mirror ? -1 : 1, 1, 1);
            n.Vis = v.transform;
            CatEntry e;
            if (Catalog.TryGet(n.Asset, out e))
            {
                bool rigged = false;
                if (e.Skinned)
                {
                    try { rigged = BuildChar(n, v.transform); }
                    catch (Exception ex) { AtelierPlugin.Log.LogWarning("Workshop: " + n.Asset + " placed without its bones\n" + ex); }
                }
                if (!rigged) n.Visuals = Catalog.Spawn(e, v.transform, L);
                if (e.SkinPiece) SkinPieceBuilt(n);
            }
            else n.Missing = true;
            ApplyLook(n);
        }

        void ApplyLook(Node n)
        {
            if (n.CharRig != null) { n.CharRig.SetLook(n.Mat, n.Col); return; }
            if (MatLook.IsDefault(n.Mat, n.Col)) return;
            foreach (MeshFilter mf in n.Visuals)
            {
                if (mf == null) continue;
                var mr = mf.GetComponent<Renderer>(); // fixed, or animated (piece attached to a bone)
                if (mr != null) mr.sharedMaterials = MatLook.Apply(mr.sharedMaterials, n.Mat, n.Col);
            }
        }

        void SetMirror(Node n, bool m)
        {
            n.Mirror = m;
            if (n.Vis != null) n.Vis.localScale = new Vector3(m ? -1 : 1, 1, 1);
        }

        void ClearAll()
        {
            foreach (Node n in All()) if (n.CharRig != null && !seatRigs.Contains(n.CharRig)) n.CharRig.Destroy(); // graph and computation mesh
            foreach (Node n in All()) DropSkin(n);
            skinParts.Clear();
            foreach (Node n in roots) Destroy(n.Go);
            roots.Clear();
            byId.Clear();
            sel.Clear();
            nextId = 1;
        }

        void NewModel()
        {
            ClearAll();
            modelName = "";
            lastFile = null;
            dirty = false;
            undo.Clear();
            redo.Clear();
        }

        IEnumerable<Node> All()
        {
            var stack = new List<Node>();
            for (int i = roots.Count - 1; i >= 0; i--) stack.Add(roots[i]);
            while (stack.Count > 0)
            {
                Node n = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                yield return n;
                for (int i = n.Kids.Count - 1; i >= 0; i--) stack.Add(n.Kids[i]);
            }
        }

        // Same walk (and same order) as All(), into a given list: no iterator or stack allocated.
        List<Node> AllInto(List<Node> into)
        {
            into.Clear();
            for (int i = 0; i < roots.Count; i++) AddTree(roots[i], into);
            return into;
        }

        static void AddTree(Node n, List<Node> into)
        {
            into.Add(n);
            for (int i = 0; i < n.Kids.Count; i++) AddTree(n.Kids[i], into);
        }

        static int CountTree(List<Node> list)
        {
            int c = 0;
            for (int i = 0; i < list.Count; i++) { if (!list[i].Bone) c++; c += CountTree(list[i].Kids); } // bones: not pieces
            return c;
        }

        // Same content and same order as Subtree(n), into a given list.
        static List<Node> SubtreeInto(Node n, List<Node> into)
        {
            into.Clear();
            into.Add(n);
            for (int i = 0; i < into.Count; i++) into.AddRange(into[i].Kids);
            return into;
        }

        readonly List<Node> drawAll = new List<Node>(), drawSub = new List<Node>();

        ModelFile Snapshot()
        {
            var f = new ModelFile { name = modelName };
            // bones: not pieces; their settings go into the character piece, and a piece attached to a bone
            // has the character as parent, with the bone path (Characters.cs)
            foreach (Node n in All()) if (!n.Bone) f.parts.Add(Dto(n, false));
            return f;
        }

        // Open rows of the structure (pieces by number, bones by character + path): restored after a
        // rebuild (undo, redo, leaving animation) instead of going back to the default state.
        sealed class FoldState
        {
            internal readonly Dictionary<int, bool> Parts = new Dictionary<int, bool>();
            internal readonly HashSet<string> OpenBones = new HashSet<string>();
        }

        FoldState CaptureFold()
        {
            var st = new FoldState();
            foreach (Node n in All())
            {
                if (n.Bone) { if (n.Open && n.Char != null && n.BonePath != null) st.OpenBones.Add(n.Char.Id + "/" + n.BonePath); }
                else st.Parts[n.Id] = n.Open;
            }
            return st;
        }

        void ApplyFold(FoldState st)
        {
            if (st == null) return;
            foreach (Node n in All())
            {
                bool o;
                if (n.Bone) { if (n.Char != null && n.BonePath != null) n.Open = st.OpenBones.Contains(n.Char.Id + "/" + n.BonePath); }
                else if (st.Parts.TryGetValue(n.Id, out o)) n.Open = o; // new piece: default state
            }
        }

        void Restore(ModelFile f, bool keepSelection, FoldState fold = null)
        {
            var keep = new List<int>();
            var keepBones = new List<KeyValuePair<int, string>>();
            if (keepSelection)
                foreach (Node n in sel)
                {
                    if (n.Bone) { if (n.Char != null) keepBones.Add(new KeyValuePair<int, string>(n.Char.Id, n.BonePath)); }
                    else keep.Add(n.Id);
                }
            ClearAll();
            modelName = f.name ?? "";
            var map = new Dictionary<int, Node>();
            int maxId = 0;
            foreach (PartDto p in f.parts)
            {
                var n = NewNode(string.IsNullOrEmpty(p.name) ? (p.asset ?? ModLang.T("Vide", "Empty")) : p.name, string.IsNullOrEmpty(p.asset) ? null : p.asset, null);
                byId.Remove(n.Id);
                n.Id = p.id > 0 ? p.id : 100000 + map.Count;
                byId[n.Id] = n;
                map[n.Id] = n;
                maxId = Math.Max(maxId, n.Id);
                Transform t = n.Go.transform;
                t.localPosition = ModelIO.V(p.pos, Vector3.zero);
                n.Euler = ModelIO.V(p.rot, Vector3.zero);
                t.localEulerAngles = n.Euler;
                t.localScale = ModelIO.V(p.scale, Vector3.one);
                n.Pivot = p.pivot;
                SetMirror(n, p.mirror);
                n.Hidden = p.hidden;
                n.Go.SetActive(!n.Hidden);
                n.Mat = p.material; n.Col = p.color;
                if (!MatLook.IsDefault(n.Mat, n.Col)) BuildVisual(n);
                if (p.bones != null) ApplyBones(n, p.bones);
                SetDetached(n, p.detached);
            }
            int lost = 0;
            foreach (PartDto p in f.parts)
            {
                Node n, par;
                if (p.parent == 0 || !map.TryGetValue(p.id, out n) || !map.TryGetValue(p.parent, out par) || par == n) continue;
                par = AttachTarget(par, p.bone, ref lost); // attached to a bone of the parent character
                if (par == n || IsUnder(par, n)) continue;
                roots.Remove(n);
                n.Parent = par;
                par.Kids.Add(n);
                n.Go.transform.SetParent(par.Go.transform, false);
            }
            if (lost > 0) AtelierPlugin.Log.LogWarning("Workshop: " + lost + " piece(s) attached to a missing bone, placed on the character");
            nextId = maxId + 1;
            foreach (int id in keep) { Node n; if (byId.TryGetValue(id, out n)) sel.Add(n); }
            foreach (var kb in keepBones) { Node c, b; if (byId.TryGetValue(kb.Key, out c) && (b = FindBone(c, kb.Value)) != null) sel.Add(b); }
            ApplyFold(fold);
        }

        static bool IsUnder(Node n, Node ancestor)
        {
            for (Node p = n.Parent; p != null; p = p.Parent) if (p == ancestor) return true;
            return false;
        }

        // Undo: the state before each change is kept.
        void BeginChange()
        {
            if (rigMode)
            {
                if (toolNode == null) return;
                undo.Add(ToolPoses.Str(Capture(toolNode)));
                if (undo.Count > UndoMax) undo.RemoveAt(0);
                redo.Clear();
                rigEdited.Add(rigKind);
                rigUnapplied = true;
                return;
            }
            if (animMode)
            {
                animPlaying = false; // changing: playback stops to keep the change
                animEdits++;         // the keys may change: pose to apply again
                object st = AnimState();
                if (st != null) undo.Add(st);
                if (undo.Count > UndoMax) undo.RemoveAt(0);
                redo.Clear();
                animDirty = true;
                return;
            }
            undo.Add(Snapshot()); // fresh objects, never changed afterwards (Restore only reads them)
            if (undo.Count > UndoMax) undo.RemoveAt(0);
            redo.Clear();
            dirty = true;
        }

        void Undo()
        {
            if (undo.Count == 0) { Say(ModLang.T("Rien à annuler.", "Nothing to undo.")); return; }
            if (rigMode)
            {
                if (toolNode == null) return;
                rigEdited.Add(rigKind);
                rigUnapplied = true;
                redo.Add(ToolPoses.Str(Capture(toolNode)));
                ApplyPose(toolNode, ToolPoses.Parse((string)undo[undo.Count - 1]));
                undo.RemoveAt(undo.Count - 1);
                return;
            }
            if (animMode) { object st = AnimState(); if (st != null) redo.Add(st); AnimRestore(undo[undo.Count - 1]); undo.RemoveAt(undo.Count - 1); return; }
            redo.Add(Snapshot());
            var s = (ModelFile)undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            Restore(s, true, CaptureFold());
            dirty = true;
        }

        void Redo()
        {
            if (redo.Count == 0) { Say(ModLang.T("Rien à refaire.", "Nothing to redo.")); return; }
            if (rigMode)
            {
                if (toolNode == null) return;
                rigEdited.Add(rigKind);
                rigUnapplied = true;
                undo.Add(ToolPoses.Str(Capture(toolNode)));
                ApplyPose(toolNode, ToolPoses.Parse((string)redo[redo.Count - 1]));
                redo.RemoveAt(redo.Count - 1);
                return;
            }
            if (animMode) { object st = AnimState(); if (st != null) undo.Add(st); AnimRestore(redo[redo.Count - 1]); redo.RemoveAt(redo.Count - 1); return; }
            undo.Add(Snapshot());
            var s = (ModelFile)redo[redo.Count - 1];
            redo.RemoveAt(redo.Count - 1);
            Restore(s, true, CaptureFold());
            dirty = true;
        }

        Node Active { get { return sel.Count > 0 ? sel[sel.Count - 1] : null; } }

        List<Node> TopSel()
        {
            var r = new List<Node>();
            foreach (Node n in sel)
            {
                bool under = false;
                foreach (Node o in sel) if (o != n && (IsUnder(n, o) || (n.Go != null && o.Go != null && n.Go.transform.IsChildOf(o.Go.transform)))) { under = true; break; }
                if (!under) r.Add(n);
            }
            return r;
        }

        static Vector3 Norm(Vector3 e)
        {
            for (int i = 0; i < 3; i++)
            {
                float a = e[i] % 360f;
                if (a > 180f) a -= 360f;
                if (a <= -180f) a += 360f;
                if (Mathf.Abs(a) < 0.0005f) a = 0f;
                e[i] = (float)Math.Round(a, 3);
            }
            return e;
        }

        bool boxSel;

        // All the pieces whose centre is in the (screen) rectangle join the selection.
        void BoxSelect(Vector2 a, Vector2 b)
        {
            var r = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            int n0 = sel.Count;
            foreach (Node n in All())
            {
                if (n.Bone || n.Locked || n.Go == null || !n.Go.activeInHierarchy || sel.Contains(n)) continue;
                bool inside = false;
                if (n.CharRig != null)
                {
                    Bounds cb = new Bounds(); bool any = false;
                    CharBounds(n, ref cb, ref any);
                    Vector3 cs = cam.WorldToScreenPoint(cb.center);
                    inside = any && cs.z > 0 && r.Contains(new Vector2(cs.x, cs.y));
                }
                foreach (MeshFilter mf in n.Visuals)
                {
                    if (mf == null || mf.sharedMesh == null) continue;
                    Vector3 s = cam.WorldToScreenPoint(mf.transform.TransformPoint(mf.sharedMesh.bounds.center));
                    if (s.z > 0 && r.Contains(new Vector2(s.x, s.y))) { inside = true; break; }
                }
                if (!inside && n.Asset == null && n.Visuals.Count == 0)
                {
                    Vector3 s = cam.WorldToScreenPoint(n.Go.transform.position);
                    inside = s.z > 0 && r.Contains(new Vector2(s.x, s.y));
                }
                if (inside) sel.Add(n);
            }
            if (sel.Count > n0) Say((sel.Count - n0) + ModLang.T(" pièce(s) ajoutée(s) à la sélection.", " piece(s) added to the selection."));
        }

        void SelectAll()
        {
            sel.Clear();
            foreach (Node n in All()) if (!n.Bone && !n.Locked && n.Go != null && n.Go.activeInHierarchy) sel.Add(n);
            Say(sel.Count + ModLang.T(" pièce(s) sélectionnée(s).", " piece(s) selected."));
        }

        void Select(Node n, bool add)
        {
            if (n != null && n.Locked) { n = toolNode; add = false; }
            // Animation mode: only the bricktron bones are animated (the others would go back to their pose when leaving)
            if (n != null && n.Bone && animMode && n.AnimTarget == null) { Say(ModLang.T("En mode Animation, seuls les os des bricktrons s'animent.", "In Animation mode, only the bricktron bones are animated.")); return; }
            if (!add) sel.Clear();
            if (n == null) return;
            if (sel.Contains(n)) { if (add) sel.Remove(n); else sel.Add(n); }
            else sel.Add(n);
            for (Node p = n.Parent; p != null; p = p.Parent) p.Open = true;
        }

        // Object with several pieces: a group (object name) with one piece per piece ("Object#piece"), at its
        // place in the object; group placed as the whole object would have been. Kept whole: single-piece
        // objects, and those that mods recognise by their key in a model (barrel, arrow…). The characters
        // (animated mesh: bricktron, minitron, corruptron…) also keep their key, but are placed with their
        // skeleton: their bones can be set in the structure (Characters.cs).
        static readonly HashSet<string> KeepWhole = new HashSet<string>
        {
            "ObjetsDynamiques.Baril", "Test.Arrow", "Visuals.Cog", "Accessories.HeldRope"
        };

        // Siege Shield beacons (Siege Plus): recognised by their key (ObjetsDynamiques.*Pylon* / *Ward*), each
        // brought back to life in game
        static bool Beacon(string key)
        {
            return key.StartsWith("ObjetsDynamiques.", StringComparison.Ordinal)
                && (key.IndexOf("Pylon", StringComparison.OrdinalIgnoreCase) >= 0 || key.IndexOf("Ward", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static bool Splits(CatEntry e)
        {
            if (e.Parts.Count < 2 || e.Skinned || KeepWhole.Contains(e.Key) || Beacon(e.Key) || e.Key.IndexOf(ModelAssets.PieceSeparator) >= 0) return false;
            var ids = new HashSet<string>();
            foreach (CatPart p in e.Parts) if (string.IsNullOrEmpty(p.Id) || !ids.Add(p.Id)) return false;
            return true;
        }

        // Group of a split object (only "Object#…" pieces of the same object): like a piece, it does not receive the
        // objects added afterwards from the catalogue.
        static bool IsObjectGroup(Node g)
        {
            if (g.Asset != null || g.Kids.Count == 0) return false;
            string obj = null;
            foreach (Node k in g.Kids)
            {
                int h = k.Asset != null ? k.Asset.IndexOf(ModelAssets.PieceSeparator) : -1;
                if (h <= 0 || k.Kids.Count > 0) return false;
                string o = k.Asset.Substring(0, h);
                if (obj == null) obj = o;
                else if (o != obj) return false;
            }
            return true;
        }

        Node AddFromCatalog(CatEntry e, Vector3? world)
        {
            if (RigBlocked()) return null;
            BeginChange();
            Node par = Active != null && Active.Asset == null && !IsObjectGroup(Active) ? Active : null;
            bool split = false;
            try { split = Splits(e); } catch (Exception ex) { AtelierPlugin.Log.LogWarning("Workshop: " + e.Key + " added whole\n" + ex); }
            Node n = NewNode(e.Name, split ? null : e.Key, par);
            if (par != null && par.Bone)
            {
                // attached to a bone: at the bone, upright like the character
                n.Go.transform.position = par.Go.transform.position;
                n.Go.transform.rotation = par.Char != null ? par.Char.Go.transform.rotation : Quaternion.identity;
            }
            else
            {
                Vector3 p = world ?? Vector3.zero;
                p.y = Mathf.Max(p.y, 0f) - e.Bounds.min.y;
                if (snap) p = new Vector3(Snap(p.x, stepPos), p.y, Snap(p.z, stepPos));
                n.Go.transform.position = p;
            }
            n.Euler = Norm(n.Go.transform.localEulerAngles);
            if (n.CharRig != null) SplitNewChar(n);
            if (split)
            {
                try { AddPieces(e, n); }
                catch (Exception ex)
                {
                    // split failed: the whole object, as before
                    AtelierPlugin.Log.LogWarning("Workshop: " + e.Key + " added whole\n" + ex);
                    foreach (Node k in new List<Node>(n.Kids)) Remove(k);
                    n.Asset = e.Key;
                    BuildVisual(n);
                }
            }
            Select(n, false);
            return n;
        }

        // One piece per piece under g, at the place of the piece in the object: same matrix as in Catalog.Spawn
        // (T·R·S, negative x → mirrored visual, positive scale on the piece).
        void AddPieces(CatEntry e, Node g)
        {
            foreach (CatPart cp in e.Parts)
            {
                Node k = NewNode(cp.Name, e.Key + ModelAssets.PieceSeparator + cp.Id, g);
                if (k.Missing) throw new Exception("piece " + cp.Id + " not found");
                Transform t = k.Go.transform;
                t.localPosition = cp.Pos;
                t.localRotation = cp.Rot;
                k.Euler = Norm(t.localEulerAngles);
                t.localEulerAngles = k.Euler;
                bool mir = cp.Scale.x < 0;
                t.localScale = new Vector3(Mathf.Abs(cp.Scale.x), cp.Scale.y, cp.Scale.z);
                SetMirror(k, mir);
            }
        }

        void AddEmpty()
        {
            if (RigBlocked()) return;
            BeginChange();
            Node par = Active != null && Active.Asset == null ? Active : (Active != null ? Active.Parent : null);
            Node n = NewNode(ModLang.T("Repère", "Marker"), null, par);
            if (Active != null) n.Go.transform.position = Active.Go.transform.position;
            n.Euler = Norm(n.Go.transform.localEulerAngles);
            Select(n, false);
        }

        void DeleteSel()
        {
            if (RigBlocked()) return;
            if (sel.Count == 0) return;
            List<Node> top = TopParts(ModLang.T("Les os d'un personnage ne se suppriment pas (Propriétés : « Repos » pour annuler leurs réglages).", "The bones of a character are not deleted (Properties: \"Rest\" to undo their settings)."));
            if (top.Count == 0) return;
            BeginChange();
            foreach (Node n in top) Remove(n);
            sel.Clear();
        }

        void Remove(Node n)
        {
            (n.Parent != null ? n.Parent.Kids : roots).Remove(n);
            foreach (Node k in Subtree(n)) { byId.Remove(k.Id); if (k.CharRig != null) k.CharRig.Destroy(); DropSkin(k); }
            Destroy(n.Go);
        }

        List<Node> Subtree(Node n)
        {
            var r = new List<Node> { n };
            for (int i = 0; i < r.Count; i++) r.AddRange(r[i].Kids);
            return r;
        }

        Node Clone(Node src, Node parent)
        {
            Node n = NewNode(src.Name, src.Asset, parent);
            Transform a = src.Go.transform, b = n.Go.transform;
            b.localPosition = a.localPosition;
            b.localRotation = a.localRotation;
            b.localScale = a.localScale;
            n.Euler = src.Euler;
            n.Pivot = src.Pivot;
            n.Hidden = src.Hidden;
            n.Open = src.Open;
            SetMirror(n, src.Mirror);
            n.Mat = src.Mat; n.Col = src.Col;
            if (!MatLook.IsDefault(n.Mat, n.Col)) BuildVisual(n);
            n.Go.SetActive(!n.Hidden);
            SetDetached(n, src.Detached);
            foreach (Node k in new List<Node>(src.Kids)) if (!k.Bone) Clone(k, n);
            CloneBones(src, n); // character: bone settings and pieces attached to the bones
            return n;
        }

        void DuplicateSel()
        {
            if (RigBlocked()) return;
            if (sel.Count == 0) return;
            List<Node> top = TopParts(ModLang.T("Les os d'un personnage ne se dupliquent pas : duplique le personnage.", "The bones of a character are not duplicated: duplicate the character."));
            if (top.Count == 0) return;
            BeginChange();
            var made = new List<Node>();
            foreach (Node n in top) made.Add(Clone(n, n.Parent));
            sel.Clear();
            sel.AddRange(made);
            Say(made.Count + ModLang.T(" copie(s).", " copy(ies)."));
        }

        // Symmetric copy through the model X = 0 plane (left ↔ right).
        // Mirror copy through the plane of the model centre: axis 0 left ↔ right, 1 top ↔ bottom, 2 front ↔ back.
        // The format only knows the left ↔ right mirror of the piece itself: another axis amounts to that mirror
        // followed by a rotation (R' = S·R·Sx), the pieces attached below keep their local mirror.
        void MirrorSel() { MirrorSel(0); }
        void MirrorSel(int axis)
        {
            if (RigBlocked()) return;
            if (sel.Count == 0) return;
            List<Node> top = TopParts(ModLang.T("Les os d'un personnage ne se copient pas en miroir : copie le personnage entier.", "The bones of a character are not mirrored: copy the whole character."));
            if (top.Count == 0) return;
            BeginChange();
            Vector3 sa = new Vector3(axis == 0 ? -1 : 1, axis == 1 ? -1 : 1, axis == 2 ? -1 : 1);
            Matrix4x4 S = Matrix4x4.Scale(sa), Sx = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            var made = new List<Node>();
            foreach (Node src in top)
            {
                Node c = Clone(src, src.Parent);
                c.Name = SwapSide(c.Name, axis);
                c.Go.name = c.Name;
                Transform t = c.Go.transform;
                Vector3 p = t.position;
                t.position = Vector3.Scale(p, sa);
                Matrix4x4 m = S * Matrix4x4.TRS(Vector3.zero, t.rotation, Vector3.one) * Sx;
                t.rotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                c.Euler = Norm(t.localEulerAngles);
                SetMirror(c, !c.Mirror);
                foreach (Node k in Subtree(c))
                {
                    // bones and pieces attached to bones: under the flipped visual of the character, already mirrored
                    if (k == c || k.Bone || UnderBone(k, c)) continue;
                    Transform kt = k.Go.transform;
                    Vector3 lp = kt.localPosition;
                    Quaternion lq = kt.localRotation;
                    kt.localPosition = new Vector3(-lp.x, lp.y, lp.z);
                    kt.localRotation = new Quaternion(lq.x, -lq.y, -lq.z, lq.w);
                    k.Euler = Norm(kt.localEulerAngles);
                    SetMirror(k, !k.Mirror);
                    k.Name = SwapSide(k.Name, axis);
                    k.Go.name = k.Name;
                }
                made.Add(c);
            }
            sel.Clear();
            sel.AddRange(made);
            Say(axis == 0 ? ModLang.T("Copie en miroir (gauche ↔ droite).", "Mirror copy (left ↔ right).") : axis == 1 ? ModLang.T("Copie en miroir (haut ↔ bas).", "Mirror copy (top ↔ bottom).") : ModLang.T("Copie en miroir (avant ↔ arrière).", "Mirror copy (front ↔ back)."));
        }

        // Side words of a mirrored copy's name swapped: French words first (as before 1.11.0), then English ones.
        static string SwapSide(string s, int axis)
        {
            string r = SwapWords(s, axis == 0 ? "gauche" : axis == 1 ? "haut" : "avant", axis == 0 ? "droite" : axis == 1 ? "bas" : "arrière");
            return r != s ? r : SwapWords(s, axis == 0 ? "left" : axis == 1 ? "top" : "front", axis == 0 ? "right" : axis == 1 ? "bottom" : "back");
        }

        static string SwapWords(string s, string a, string b)
        {
            string A = char.ToUpper(a[0]) + a.Substring(1), B = char.ToUpper(b[0]) + b.Substring(1);
            if (s.Contains(a)) return s.Replace(a, b);
            if (s.Contains(b)) return s.Replace(b, a);
            if (s.Contains(A)) return s.Replace(A, B);
            if (s.Contains(B)) return s.Replace(B, A);
            return s;
        }

        void GroupSel()
        {
            if (RigBlocked()) return;
            var top = TopSel();
            if (top.Count == 0) return;
            if (top.Exists(x => x.Bone)) { Say(ModLang.T("Les os d'un personnage ne se regroupent pas.", "The bones of a character are not grouped.")); return; }
            BeginChange();
            Node par = Active.Parent;
            Vector3 c = Vector3.zero;
            foreach (Node n in top) c += n.Go.transform.position;
            c /= top.Count;
            Node g = NewNode(ModLang.T("Groupe", "Group"), null, par);
            g.Go.transform.position = c;
            g.Euler = Norm(g.Go.transform.localEulerAngles);
            foreach (Node n in top) Reparent(n, g);
            Select(g, false);
        }

        void Reparent(Node n, Node par)
        {
            if (n.Bone || par == n || (par != null && IsUnder(par, n)) || n.Parent == par) return;
            (n.Parent != null ? n.Parent.Kids : roots).Remove(n);
            n.Parent = par;
            (par != null ? par.Kids : roots).Add(n);
            n.Go.transform.SetParent(par != null ? par.Go.transform : root.transform, true);
            n.Euler = Norm(n.Go.transform.localEulerAngles);
        }

        static float Snap(float v, float step) { return step > 0 ? Mathf.Round(v / step) * step : v; }

        // ================================================================== Bricktron mode (tools on the back)

        bool rigMode, rigUnapplied, showGhost = true;
        Rig rig;
        string rigKind = "Axe";
        Node anchorNode, toolNode;
        GameObject ghost;
        Dictionary<string, ToolPose> poses = new Dictionary<string, ToolPose>();
        readonly HashSet<string> rigEdited = new HashSet<string>();
        string savedModel, savedName, savedFile;
        FoldState savedFold;
        bool savedDirty;
        List<object> savedUndo, savedRedo;
        Vector2 clipScroll;

        bool RigBlocked()
        {
            if (!rigMode && !animMode) return false;
            Say(rigMode ? ModLang.T("Indisponible pendant le réglage des outils du dos.", "Unavailable while setting the back tools.") : ModLang.T("Indisponible en mode Animation.", "Unavailable in Animation mode."));
            return true;
        }

        static ToolPose Capture(Node n)
        {
            Transform t = n.Go.transform;
            return new ToolPose { P = t.localPosition, E = n.Euler, S = t.localScale };
        }

        static void ApplyPose(Node n, ToolPose p)
        {
            if (n == null || p == null) return;
            Transform t = n.Go.transform;
            t.localPosition = p.P;
            n.Euler = p.E;
            t.localEulerAngles = p.E;
            t.localScale = p.S;
        }

        void ShowTool(string kind)
        {
            if (toolNode != null)
            {
                if (rigEdited.Contains(rigKind)) poses[rigKind] = Capture(toolNode);
                Remove(toolNode);
                toolNode = null;
            }
            sel.Clear();
            if (ghost != null) { Destroy(ghost); ghost = null; }
            rigKind = kind;
            undo.Clear();
            redo.Clear();
            string key = ToolPoses.Key(kind);
            CatEntry e;
            if (!Catalog.TryGet(key, out e)) { Say(ModLang.T("Outil introuvable dans le catalogue : ", "Tool not found in the catalogue: ") + key); return; }
            toolNode = NewNode(ToolPoses.Labels[Array.IndexOf(ToolPoses.Kinds, kind)], key, anchorNode);
            ToolPose p;
            if (poses.TryGetValue(kind, out p)) ApplyPose(toolNode, p);
            else ApplyPose(toolNode, AutoPose(e, kind));
            ghost = new GameObject("~ghost");
            ghost.layer = L;
            ghost.transform.SetParent(root.transform, false);
            Catalog.Spawn(e, ghost.transform, L);
            sel.Clear();
            sel.Add(toolNode);
        }

        ToolPose AutoPose(CatEntry e, string kind)
        {
            Vector3 p = Vector3.zero, sc = Vector3.one;
            Quaternion q = Quaternion.identity;
            rig.AtRest(() => rig.AutoPose(ToolPoses.Key(kind), kind, out p, out q, out sc));
            return new ToolPose { P = p, E = Norm(q.eulerAngles), S = sc };
        }

        void ResetTool()
        {
            CatEntry e;
            if (toolNode == null || !Catalog.TryGet(toolNode.Asset, out e)) return;
            BeginChange();
            rigEdited.Remove(rigKind);
            poses.Remove(rigKind);
            ApplyPose(toolNode, AutoPose(e, rigKind));
            Say(ModLang.T("Calcul automatique du jeu (appliqué au prochain « Appliquer »).", "Automatic game computation (applied at the next \"Apply\")."));
        }

        void ApplyTools()
        {
            if (toolNode != null && rigEdited.Contains(rigKind)) poses[rigKind] = Capture(toolNode);
            try
            {
                ToolPoses.Save(poses);
                rigUnapplied = false;
                Say(ModLang.T("Enregistré : les bricktrons prennent la nouvelle place dans les 2 s (outils_dos.json).", "Saved: the bricktrons take the new place within 2 s (outils_dos.json)."));
            }
            catch (Exception ex) { Say(ModLang.T("Enregistrement impossible : ", "Saving failed: ") + ex.Message); }
        }

        void RestoreSaved()
        {
            if (savedModel != null) Restore(ModelIO.FromJson(savedModel), false, savedFold);
            modelName = savedName;
            lastFile = savedFile;
            dirty = savedDirty;
            undo.Clear();
            redo.Clear();
            if (savedUndo != null) undo.AddRange(savedUndo);
            if (savedRedo != null) redo.AddRange(savedRedo);
            savedModel = null;
            savedFold = null;
        }

        void LateUpdate()
        {
            SkinTick();
            if (!rigMode || ghost == null || toolNode == null || rig == null) return;
            bool on = showGhost && (poses.ContainsKey(rigKind) || rigEdited.Contains(rigKind));
            ghost.SetActive(on);
            if (!on) return;
            // Same computation as ProgressionRework: reflection through the middle plane of the bricktron in rest
            // pose, expressed in the attachment frame (it then follows the bone).
            Transform t = toolNode.Go.transform;
            Matrix4x4 n = Rig.MirrorLocal(rig.AnchorRest, Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale));
            Vector3 gp, gs;
            Quaternion gq;
            Catalog.Decompose(rig.Anchor.localToWorldMatrix * n, out gp, out gq, out gs);
            ghost.transform.position = gp;
            ghost.transform.rotation = gq;
            ghost.transform.localScale = new Vector3(-gs.x, gs.y, gs.z);
        }

        void RigPanel(Rect r)
        {
            GUI.Box(r, GUIContent.none, sPanel);
            if (!tcRigTitle.Hit(toolSeat != null ? toolSeat.Name : null, null, (toolSeat != null ? 1 : 0) | (Lang << 1), 0, 0f))
                tcRigTitle.Text = ModLang.T("Outils du dos", "Back tools") + (toolSeat != null ? " : " + toolSeat.Name : "");
            GUI.Label(new Rect(r.x, r.y, r.width, 26), tcRigTitle.Text, sHead);
            float x = r.x + 10, y = r.y + 34, w = r.width - 20;
            GUI.Label(new Rect(x, y, w, 30), ModLang.T("Choisis l'outil, place-le, puis applique. Même place pour tous les bricktrons du jeu.", "Choose the tool, place it, then apply. Same place for all the bricktrons of the game."), sMuted);
            y += 30;
            float bw = (w - 8) / 3f;
            for (int i = 0; i < 3; i++)
            {
                string k = ToolPoses.Kinds[i];
                bool set = poses.ContainsKey(k) || rigEdited.Contains(k);
                if (!tcRigKinds[i].Hit(ToolPoses.Labels[i], null, set ? 1 : 0, 0, 0f)) tcRigKinds[i].Text = ToolPoses.Labels[i] + (set ? " •" : "");
                string label = tcRigKinds[i].Text;
                if (GUI.Button(new Rect(x + i * (bw + 4), y, bw, 26), label, rigKind == k ? sBtnOn : sBtn) && rigKind != k) ShowTool(k);
            }
            y += 30;
            GUI.Label(new Rect(x, y, w, 16), ModLang.T("• = position réglée (sinon calcul auto du jeu)", "• = position set (otherwise automatic game computation)"), sMutedLine);
            y += 24;
            if (GUI.Button(new Rect(x, y, w, 28), ModLang.T("Appliquer aux outils", "Apply to the tools"), sBtnOn)) ApplyTools();
            y += 32;
            if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Revenir au calcul auto", "Back to automatic computation"), sBtn)) ResetTool();
            y += 30;
            showGhost = GUI.Toggle(new Rect(x, y, w, 20), showGhost, ModLang.T("  Voir le 2e outil (reflet croisé)", "  Show the 2nd tool (crossed reflection)"), sToggle);
            y += 20;
            GUI.Label(new Rect(x, y, w, 16), ModLang.T("Visible quand la position est réglée.", "Visible when the position is set."), sMutedLine);
            y += 22;

            GUI.Label(new Rect(r.x, y, r.width, 24), ModLang.T("Animations du jeu", "Game animations"), sHead);
            y += 28;
            if (rig != null)
            {
                bool playing = rig.Playing != null;
                if (GUI.Button(new Rect(x, y, (w - 4) / 2, 24), ModLang.T("Pose de repos", "Rest pose"), !playing ? sBtnOn : sBtn)) rig.Rest();
                GUI.enabled = playing && GUI.enabled;
                if (GUI.Button(new Rect(x + (w + 4) / 2, y, (w - 4) / 2, 24), rig.Paused ? ModLang.T("Lecture", "Play") : "Pause", sBtn)) rig.Paused = !rig.Paused;
                GUI.enabled = popup == Popup.None;
                y += 30;
                Rect list = new Rect(r.x, y, r.width, r.yMax - y - 40);
                clipScroll = GUI.BeginScrollView(list, clipScroll, new Rect(0, 0, list.width - 16, rig.Clips.Count * 22));
                for (int i = 0; i < rig.Clips.Count; i++)
                {
                    AnimationClip c = rig.Clips[i];
                    if (GUI.Button(new Rect(4, i * 22, list.width - 24, 21), RigClipName(rig.Clips, i), rig.Playing == c ? sRowSel : sRow)) rig.Play(c);
                }
                if (rig.Clips.Count == 0) GUI.Label(new Rect(8, 4, list.width - 30, 40), ModLang.T("Aucune animation trouvée.", "No animation found."), sMuted);
                GUI.EndScrollView();
            }
            if (GUI.Button(new Rect(x, r.yMax - 34, w, 26), soloAnim ? ModLang.T("Quitter les outils du dos", "Leave the back tools") : ModLang.T("Retour aux animations", "Back to the animations"), sBtn)) LeaveTools();
        }

        // ================================================================== files

        void Save(string name)
        {
            name = ModelIO.Clean(name);
            if (name.Length == 0) { Say(ModLang.T("Donne un nom au modèle.", "Give the model a name.")); return; }
            try
            {
                modelName = name;
                string path = Path.Combine(ModelIO.Dir, name + ".json");
                File.WriteAllText(path, ModelIO.ToJson(Snapshot()));
                lastFile = name;
                dirty = false;
                popup = Popup.None;
                Say(ModLang.T("Enregistré : BepInEx\\CSF_Modeles\\", "Saved: BepInEx\\CSF_Modeles\\") + name + ".json");
                AtelierPlugin.Log.LogInfo("Workshop: model saved " + path);
            }
            catch (Exception e) { Say(ModLang.T("Enregistrement impossible : ", "Saving failed: ") + e.Message); }
        }

        void Load(string path)
        {
            try
            {
                ModelFile f = ModelIO.FromJson(File.ReadAllText(path));
                Restore(f, false);
                string n = Path.GetFileNameWithoutExtension(path);
                lastFile = n.StartsWith("_") ? null : n;
                // the name offered when saving is that of the open file (not the name written in the model):
                // it is saved over it, without creating a copy under another name
                if (lastFile != null || string.IsNullOrEmpty(modelName)) modelName = n;
                undo.Clear();
                redo.Clear();
                dirty = false;
                popup = Popup.None;
                int missing = 0;
                foreach (Node x in All()) if (x.Missing) missing++;
                Say(ModLang.T("Ouvert : ", "Opened: ") + n + (missing > 0 ? " (" + missing + ModLang.T(" objet(s) introuvable(s))", " object(s) not found)") : ""));
                Frame(true);
                if (animAfterOpen) { animAfterOpen = false; if (lastFile != null) EnterAnim(); }
            }
            catch (Exception e) { Say(ModLang.T("Fichier illisible : ", "Unreadable file: ") + e.Message); }
        }

        void Autosave()
        {
            if (dirty && !(Busy && savedModel == null))
            {
                try { File.WriteAllText(Path.Combine(ModelIO.Dir, "_autosave.json"), Busy ? savedModel : ModelIO.ToJson(Snapshot())); }
                catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: autosave failed (" + e.Message + ")"); }
            }
            if (animMode && animDirty) AutosaveAnim();
        }

        // Closing with the model not saved: its copy in _autosave is written now (the message says one is kept).
        void CloseKeepingCopy()
        {
            if (dirty) Autosave();
            Close();
        }

        void Confirm(string text, Action yes)
        {
            if (!dirty) { yes(); return; }
            confirmText = text;
            confirmYes = yes;
            popup = Popup.Confirm;
        }

        // ================================================================== 3D view: camera and mouse

        Rect ViewPixels()
        {
            float bot = BotH + (animMode && !rigMode ? TimeH : 0);
            float x = LeftW * ui, y = bot * ui;
            return new Rect(x, y, Mathf.Max(32, Screen.width - (LeftW + RightW) * ui), Mathf.Max(32, Screen.height - (TopH + bot) * ui));
        }

        void Update()
        {
            ui = AtelierPlugin.UiScale.Value > 0 ? AtelierPlugin.UiScale.Value / 100f : Mathf.Clamp(Mathf.Min(Screen.height / 1080f, Screen.width / 1720f), 0.7f, 2f);
            Rect vp = ViewPixels();
            cam.pixelRect = vp;
            cam.transform.position = target + Quaternion.Euler(pitch, yaw, 0) * new Vector3(0, 0, -dist);
            cam.transform.rotation = Quaternion.LookRotation(target - cam.transform.position);

            Vector2 mp = Input.mousePosition;
            bool inView = popup == Popup.None && vp.Contains(mp) && dragEntry == null && treeDrag == null && scrubId == null;
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            Vector2 delta = mp - lastMouse;
            lastMouse = mp;

            if (popup == Popup.None && GUIUtility.keyboardControl == 0 && !AnimShortcuts(ctrl)) Shortcuts(ctrl, shift);
            ToolsTick();
            AnimTick();

            // Wheel: zoom
            if (inView && Mathf.Abs(Input.mouseScrollDelta.y) > 0.01f)
                dist = Mathf.Clamp(dist * Mathf.Pow(0.87f, Input.mouseScrollDelta.y), 0.3f, 120f);

            // Right click: orbit; middle click (or Shift + right click): pan the view
            if (inView && navBtn < 0 && Input.GetMouseButtonDown(1)) { navBtn = 1; navPan = shift; }
            if (inView && navBtn < 0 && Input.GetMouseButtonDown(2)) { navBtn = 2; navPan = true; }
            if (navBtn >= 0 && !Input.GetMouseButton(navBtn)) navBtn = -1;
            if (navBtn >= 0 && !navPan) { yaw += delta.x * 0.3f / Mathf.Max(ui, 1f); pitch = Mathf.Clamp(pitch - delta.y * 0.3f / Mathf.Max(ui, 1f), -89f, 89f); }
            if (navBtn >= 0 && navPan)
            {
                float k = dist * 0.0016f / Mathf.Max(ui, 1f);
                target -= cam.transform.right * delta.x * k + cam.transform.up * delta.y * k;
            }

            // Left click: handle, selection, or view rotation when dragging in the void
            if (dragAxis < 0 && !orbiting) hoverAxis = inView ? HitGizmo(mp) : -1;
            if (inView && Input.GetMouseButtonDown(0))
            {
                GUIUtility.keyboardControl = 0;
                if (hoverAxis >= 0 && Active != null) StartDrag(hoverAxis, mp);
                else { leftPending = true; pressPos = mp; }
            }
            if (leftPending && Input.GetMouseButton(0) && navBtn < 0 && (mp - pressPos).magnitude > 4f)
            {
                if (ctrl) boxSel = true; // Ctrl + drag in the void: selection rectangle
                else { navBtn = 0; navPan = shift; }
                leftPending = false;
            }
            if (Input.GetMouseButtonUp(0))
            {
                if (boxSel) { BoxSelect(pressPos, mp); boxSel = false; }
                else if (leftPending && popup == Popup.None)
                {
                    Node hit = Pick(cam.ScreenPointToRay(mp));
                    if (hit != null) Select(hit, ctrl || shift);
                    else if (!ctrl && !shift) sel.Clear();
                }
                leftPending = false;
                dragAxis = -1;
            }
            if (dragAxis >= 0 && Input.GetMouseButton(0)) Drag(mp);

            // Catalogue object dropped in the view
            if (dragEntry != null)
            {
                if ((mp - dragEntryStart).magnitude > 6f) dragEntryMoved = true;
                if (Input.GetMouseButtonUp(0) || !Input.GetMouseButton(0))
                {
                    CatEntry e = dragEntry;
                    dragEntry = null;
                    if (!dragEntryMoved) AddFromCatalog(e, null);
                    else if (vp.Contains(mp)) AddFromCatalog(e, Ground(mp));
                }
            }

            ThumbWork();
            if (rigMode && rig != null) rig.Tick(dragAxis >= 0 || scrubId != null);

            // 1.12.1: the animations too (Animation mode, not saved), on the same timer
            if ((dirty || (animMode && animDirty)) && Time.realtimeSinceStartup > autosaveAt)
            {
                autosaveAt = Time.realtimeSinceStartup + 120f;
                Autosave();
            }
        }

        void Shortcuts(bool ctrl, bool shift)
        {
            if (ctrl && Input.GetKeyDown(KeyCode.Z)) { if (shift) Redo(); else Undo(); }
            else if (ctrl && Input.GetKeyDown(KeyCode.Y)) Redo();
            else if (ctrl && Input.GetKeyDown(KeyCode.S)) { if (rigMode) ApplyTools(); else if (lastFile != null) Save(lastFile); else OpenSave(); }
            else if (ctrl && Input.GetKeyDown(KeyCode.D)) DuplicateSel();
            else if (ctrl && Input.GetKeyDown(KeyCode.C)) CopySel(false);
            else if (ctrl && Input.GetKeyDown(KeyCode.X)) CopySel(true);
            else if (ctrl && Input.GetKeyDown(KeyCode.V)) PasteClip();
            else if (ctrl && Input.GetKeyDown(KeyCode.A)) SelectAll();
            else if (ctrl && Input.GetKeyDown(KeyCode.G)) GroupSel();
            else if (ctrl && Input.GetKeyDown(KeyCode.O)) { if (!Busy) popup = Popup.Open; }
            else if (ctrl) return;
            else if (Input.GetKeyDown(KeyCode.V)) tool = Tool.Move;
            else if (Input.GetKeyDown(KeyCode.R)) tool = Tool.Rotate;
            else if (Input.GetKeyDown(KeyCode.S)) tool = Tool.Scale;
            else if (Input.GetKeyDown(KeyCode.L)) local = !local;
            else if (Input.GetKeyDown(KeyCode.M)) MirrorSel(shift ? 2 : (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) ? 1 : 0);
            else if (Input.GetKeyDown(KeyCode.F)) Frame(sel.Count == 0);
            else if (Input.GetKeyDown(KeyCode.H)) ToggleHidden();
            else if (Input.GetKeyDown(KeyCode.P)) FoldToggle();
            else if (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace)) DeleteSel();
            else if (Input.GetKeyDown(KeyCode.Escape)) sel.Clear();
            else if (Input.GetKeyDown(KeyCode.Keypad1)) View(180, 0);
            else if (Input.GetKeyDown(KeyCode.Keypad3)) View(-90, 0);
            else if (Input.GetKeyDown(KeyCode.Keypad7)) View(180, 89.9f);
        }

        void ToggleHidden()
        {
            if (RigBlocked()) return;
            if (sel.Count == 0) return;
            BeginChange();
            bool h = !Active.Hidden;
            foreach (Node n in sel) { if (n.Bone) continue; n.Hidden = h; n.Go.SetActive(!h); }
        }

        void View(float y, float p) { yaw = y; pitch = p; }

        void Frame(bool all)
        {
            bool any = false;
            Bounds b = new Bounds();
            IEnumerable<Node> list = all ? All() : (IEnumerable<Node>)sel;
            foreach (Node n in list)
                foreach (Node k in Subtree(n))
                {
                    if (!k.Go.activeInHierarchy) continue;
                    Vector3 p0 = k.Go.transform.position;
                    if (!any) { b = new Bounds(p0, Vector3.zero); any = true; } else b.Encapsulate(p0);
                    foreach (MeshFilter mf in k.Visuals)
                    {
                        Renderer r = mf.GetComponent<Renderer>();
                        if (r != null) b.Encapsulate(r.bounds);
                    }
                    CharBounds(k, ref b, ref any);
                }
            if (!any) { target = new Vector3(0, 0.5f, 0); dist = 7; return; }
            target = b.center;
            float rad = Mathf.Max(b.extents.magnitude, 0.25f);
            dist = Mathf.Clamp(rad / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.15f, 0.5f, 120f);
        }

        Vector3 Ground(Vector2 mp)
        {
            Ray r = cam.ScreenPointToRay(mp);
            float t;
            var plane = new Plane(Vector3.up, Vector3.zero);
            if (plane.Raycast(r, out t) && t < 300f) return r.GetPoint(t);
            return Vector3.zero;
        }

        Node Pick(Ray ray)
        {
            // shown bone markers (selected character) first: they are inside the body
            Node bone = PickBone(Input.mousePosition);
            if (bone != null) return bone;
            float best = float.MaxValue;
            Node hit = null;
            foreach (Node n in All())
            {
                if ((n.Bone && n.Char != null) || !n.Go.activeInHierarchy) continue;
                if (n.CharRig != null)
                    foreach (Renderer cr in n.CharRig.Renderers)
                    {
                        float cd;
                        if (cr == null || !cr.enabled || !cr.bounds.IntersectRay(ray, out cd)) continue;
                        if (cd < best) { best = cd; hit = n; }
                    }
                foreach (MeshFilter mf in n.Visuals)
                {
                    if (mf == null || mf.sharedMesh == null) continue;
                    Transform t = mf.transform;
                    Vector3 o = t.InverseTransformPoint(ray.origin), d = t.worldToLocalMatrix.MultiplyVector(ray.direction);
                    if (d.sqrMagnitude < 1e-12f) continue;
                    var lr = new Ray(o, d);
                    float dl;
                    if (!mf.sharedMesh.bounds.IntersectRay(lr, out dl)) continue;
                    float dw = (t.TransformPoint(lr.GetPoint(dl)) - ray.origin).magnitude;
                    if (dw < best) { best = dw; hit = n; }
                }
                if (n.Asset == null)
                {
                    Vector3 s = cam.WorldToScreenPoint(n.Go.transform.position);
                    if (s.z > 0 && (new Vector2(s.x, s.y) - (Vector2)Input.mousePosition).magnitude < 9f * ui && s.z < best) { best = s.z; hit = n; }
                }
            }
            return hit;
        }

        // ================================================================== handles (move, rotate, scale)

        float GizmoSize(Vector3 c) { return Vector3.Distance(cam.transform.position, c) * 0.17f; }

        // Reused buffer: callers read the result right away without keeping it.
        readonly Vector3[] axesBuf = new Vector3[3];
        Vector3[] Axes(Node n)
        {
            if ((tool == Tool.Scale || local) && n != null)
            {
                Quaternion q = n.Go.transform.rotation;
                axesBuf[0] = q * Vector3.right; axesBuf[1] = q * Vector3.up; axesBuf[2] = q * Vector3.forward;
                return axesBuf;
            }
            axesBuf[0] = Vector3.right; axesBuf[1] = Vector3.up; axesBuf[2] = Vector3.forward;
            return axesBuf;
        }

        bool GizmoVisible { get { return Active != null && Active.Go.activeInHierarchy; } }

        Vector2 S(Vector3 w) { Vector3 s = cam.WorldToScreenPoint(w); return new Vector2(s.x, s.y); }

        static float SegDist(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = ab.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return (a + ab * t - p).magnitude;
        }

        void Ring(Vector3 c, Vector3 axis, float r, out Vector3 u, out Vector3 v)
        {
            u = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up).normalized * r;
            v = Vector3.Cross(axis, u).normalized * r;
        }

        int HitGizmo(Vector2 mp)
        {
            if (!GizmoVisible) return -1;
            Vector3 c = Active.Go.transform.position;
            if (cam.WorldToScreenPoint(c).z <= 0) return -1;
            float size = GizmoSize(c), tol = 9f * ui, best = tol;
            int hit = -1;
            Vector3[] ax = Axes(Active);
            if (tool == Tool.Rotate)
            {
                for (int i = 0; i < 3; i++)
                {
                    Vector3 u, v;
                    Ring(c, ax[i], size * 0.9f, out u, out v);
                    Vector2 prev = S(c + u);
                    for (int k = 1; k <= 48; k++)
                    {
                        float a = k * Mathf.PI * 2f / 48f;
                        Vector2 cur = S(c + u * Mathf.Cos(a) + v * Mathf.Sin(a));
                        float d = SegDist(mp, prev, cur);
                        if (d < best) { best = d; hit = i; }
                        prev = cur;
                    }
                }
                return hit;
            }
            Vector2 sc = S(c);
            if (tool == Tool.Scale && (mp - sc).magnitude < tol) return 3;
            for (int i = 0; i < 3; i++)
            {
                float d = SegDist(mp, sc + (S(c + ax[i] * size) - sc) * 0.2f, S(c + ax[i] * size * 1.08f));
                if (d < best) { best = d; hit = i; }
            }
            return hit;
        }

        void StartDrag(int axis, Vector2 mp)
        {
            dragAxis = axis;
            dragChanged = false;
            dragNodes = TopSel();
            int n = dragNodes.Count;
            dragPos = new Vector3[n];
            dragRot = new Quaternion[n];
            dragScale = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Transform t = dragNodes[i].Go.transform;
                dragPos[i] = t.position;
                dragRot[i] = t.rotation;
                dragScale[i] = t.localScale;
            }
            dragCenter = Active.Go.transform.position;
            dragSize = GizmoSize(dragCenter);
            dragDir = axis < 3 ? Axes(Active)[axis] : Vector3.zero;
            pressPos = mp;
            if (tool == Tool.Rotate)
            {
                Vector2 d = mp - S(dragCenter);
                dragPrevScreen = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
                dragAngle = 0;
            }
            else if (axis < 3)
            {
                Vector3 view = cam.transform.forward;
                Vector3 nrm = Vector3.Cross(dragDir, Vector3.Cross(view, dragDir));
                if (nrm.sqrMagnitude < 1e-6f) nrm = view;
                dragPlane = new Plane(nrm.normalized, dragCenter);
                dragT0 = AxisT(mp);
            }
        }

        float AxisT(Vector2 mp)
        {
            Ray r = cam.ScreenPointToRay(mp);
            float t;
            if (!dragPlane.Raycast(r, out t)) return dragT0;
            return Vector3.Dot(r.GetPoint(t) - dragCenter, dragDir);
        }

        void Drag(Vector2 mp)
        {
            bool snapping = snap && !(Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt));
            if (!dragChanged)
            {
                if ((mp - pressPos).magnitude < 2f) return;
                BeginChange();
                dragChanged = true;
            }
            if (tool == Tool.Move)
            {
                float d = AxisT(mp) - dragT0;
                if (snapping) d = Snap(d, stepPos);
                for (int i = 0; i < dragNodes.Count; i++) dragNodes[i].Go.transform.position = dragPos[i] + dragDir * d;
            }
            else if (tool == Tool.Rotate)
            {
                Vector2 v = mp - S(dragCenter);
                float a = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
                dragAngle += Mathf.DeltaAngle(dragPrevScreen, a);
                dragPrevScreen = a;
                float ang = (Vector3.Dot(dragDir, cam.transform.forward) < 0 ? -1f : 1f) * dragAngle;
                if (snapping) ang = Snap(ang, stepRot);
                Quaternion q = Quaternion.AngleAxis(ang, dragDir);
                for (int i = 0; i < dragNodes.Count; i++)
                {
                    Transform t = dragNodes[i].Go.transform;
                    t.rotation = q * dragRot[i];
                    t.position = dragCenter + q * (dragPos[i] - dragCenter);
                    dragNodes[i].Euler = Norm(t.localEulerAngles);
                }
            }
            else
            {
                float f;
                if (dragAxis == 3) f = 1f + (mp.x - pressPos.x) / (150f * ui);
                else f = 1f + (AxisT(mp) - dragT0) / Mathf.Max(dragSize, 0.001f);
                for (int i = 0; i < dragNodes.Count; i++)
                {
                    Vector3 s = dragScale[i];
                    for (int k = 0; k < 3; k++)
                    {
                        if (dragAxis != 3 && k != dragAxis) continue;
                        float v = s[k] * f;
                        if (snapping) v = Snap(v, stepScale);
                        if (Mathf.Abs(v) < 0.001f) v = 0.001f * Mathf.Sign(s[k] == 0 ? 1 : s[k]);
                        s[k] = v;
                    }
                    dragNodes[i].Go.transform.localScale = s;
                }
            }
        }

        // ================================================================== 3D drawing (grid, selection)

        internal void DrawWorld()
        {
            if (lineMat == null) return;
            lineMat.SetPass(0);
            GL.Begin(GL.LINES);
            const int ext = 10;
            for (int i = -ext * 4; i <= ext * 4; i++)
            {
                float v = i * 0.25f;
                bool major = i % 4 == 0;
                if (i == 0) continue;
                GL.Color(new Color(1, 1, 1, major ? 0.13f : 0.045f));
                GL.Vertex3(v, 0, -ext); GL.Vertex3(v, 0, ext);
                GL.Vertex3(-ext, 0, v); GL.Vertex3(ext, 0, v);
            }
            GL.Color(new Color(AxisCol[0].r, AxisCol[0].g, AxisCol[0].b, 0.6f));
            GL.Vertex3(-ext, 0, 0); GL.Vertex3(ext, 0, 0);
            GL.Color(new Color(AxisCol[2].r, AxisCol[2].g, AxisCol[2].b, 0.6f));
            GL.Vertex3(0, 0, -ext); GL.Vertex3(0, 0, ext);
            // "front" arrow (+Z)
            GL.Color(new Color(1, 1, 1, 0.35f));
            GL.Vertex3(0, 0, ext + 0.6f); GL.Vertex3(-0.35f, 0, ext + 0.1f);
            GL.Vertex3(0, 0, ext + 0.6f); GL.Vertex3(0.35f, 0, ext + 0.1f);
            GL.End();

            overMat.SetPass(0);
            GL.Begin(GL.LINES);
            foreach (Node n in AllInto(drawAll))
            {
                if (!n.Go.activeInHierarchy) continue;
                bool s = sel.Contains(n);
                if (n.Asset == null && (!n.Bone || n.Char == null)) // bones of a character: DrawBones
                {
                    Transform t = n.Go.transform;
                    float k = Mathf.Max(0.12f, GizmoSize(t.position) * 0.25f);
                    for (int i = 0; i < 3; i++)
                    {
                        Color c = AxisCol[i];
                        c.a = s ? 1f : 0.55f;
                        GL.Color(c);
                        Vector3 a = i == 0 ? t.right : i == 1 ? t.up : t.forward;
                        GL.Vertex(t.position - a * k * 0.3f);
                        GL.Vertex(t.position + a * k);
                    }
                }
                if (n.Missing)
                {
                    GL.Color(new Color(1f, 0.3f, 0.3f, 0.9f));
                    Box(n.Go.transform.localToWorldMatrix, new Bounds(Vector3.zero, Vector3.one * 0.5f));
                }
            }
            foreach (Node n in sel)
            {
                if (n == null || n.Go == null || !n.Go.activeInHierarchy) continue;
                foreach (Node k in SubtreeInto(n, drawSub))
                {
                    if (!k.Go.activeInHierarchy) continue;
                    GL.Color(k == n ? new Color(Accent.r, Accent.g, Accent.b, 0.95f) : new Color(Accent.r, Accent.g, Accent.b, 0.4f));
                    foreach (MeshFilter mf in k.Visuals)
                        if (mf != null && mf.sharedMesh != null) Box(mf.transform.localToWorldMatrix, mf.sharedMesh.bounds);
                    if (k.CharRig != null)
                        foreach (Renderer cr in k.CharRig.Renderers)
                            if (cr != null && cr.enabled) Box(Matrix4x4.identity, cr.bounds);
                }
            }
            DrawBones();
            GL.End();
            drawAll.Clear(); drawSub.Clear(); // no references kept between two frames
        }

        static readonly Vector3[] boxCorners = new Vector3[8];
        static readonly int[] boxEdges = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };

        static void Box(Matrix4x4 m, Bounds b)
        {
            Vector3[] c = boxCorners; // shared buffers (called only from DrawWorld)
            for (int i = 0; i < 8; i++)
                c[i] = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
            int[] e = boxEdges;
            for (int i = 0; i < e.Length; i += 2) { GL.Vertex(c[e[i]]); GL.Vertex(c[e[i + 1]]); }
        }

        // Handles drawn over the view (screen coordinates, y upwards).
        void DrawGizmo()
        {
            if (!GizmoVisible || overMat == null || orbiting) return;
            Vector3 c = Active.Go.transform.position;
            if (cam.WorldToScreenPoint(c).z <= 0) return;
            float size = GizmoSize(c), w = 2.5f * ui;
            Vector3[] ax = Axes(Active);
            GL.PushMatrix();
            overMat.SetPass(0);
            GL.LoadPixelMatrix(0, Screen.width, 0, Screen.height);
            int shown = dragAxis >= 0 ? dragAxis : -1;
            Vector2 sc = S(c);
            if (tool == Tool.Rotate)
            {
                Vector3 view = cam.transform.forward;
                for (int i = 0; i < 3; i++)
                {
                    if (shown >= 0 && shown != i) continue;
                    Color col = (hoverAxis == i || shown == i) ? new Color(1f, 0.85f, 0.2f) : AxisCol[i];
                    Vector3 u, v;
                    Ring(c, ax[i], size * 0.9f, out u, out v);
                    Vector3 prevW = c + u;
                    for (int k = 1; k <= 64; k++)
                    {
                        float a = k * Mathf.PI * 2f / 64f;
                        Vector3 curW = c + u * Mathf.Cos(a) + v * Mathf.Sin(a);
                        bool back = Vector3.Dot((prevW + curW) * 0.5f - c, view) > 0.0001f;
                        Color cc = col;
                        cc.a = back ? 0.25f : 1f;
                        Line(S(prevW), S(curW), w, cc);
                        prevW = curW;
                    }
                }
            }
            else
            {
                for (int i = 0; i < 3; i++)
                {
                    if (shown >= 0 && shown != i && shown != 3) continue;
                    Color col = (hoverAxis == i || shown == i) ? new Color(1f, 0.85f, 0.2f) : AxisCol[i];
                    Vector2 a = sc + (S(c + ax[i] * size) - sc) * 0.2f, b = S(c + ax[i] * size);
                    Line(a, b, w, col);
                    Vector2 dir = (b - a).sqrMagnitude > 1e-4f ? (b - a).normalized : Vector2.up;
                    Vector2 perp = new Vector2(-dir.y, dir.x);
                    float h = 7f * ui;
                    GL.Begin(GL.TRIANGLES);
                    GL.Color(col);
                    if (tool == Tool.Move)
                    {
                        GL.Vertex3(b.x + dir.x * h * 2, b.y + dir.y * h * 2, 0);
                        GL.Vertex3(b.x + perp.x * h, b.y + perp.y * h, 0);
                        GL.Vertex3(b.x - perp.x * h, b.y - perp.y * h, 0);
                    }
                    else Quad(b + dir * h, h, col);
                    GL.End();
                }
                if (tool == Tool.Scale)
                {
                    GL.Begin(GL.TRIANGLES);
                    Quad(sc, 6f * ui, hoverAxis == 3 || shown == 3 ? new Color(1f, 0.85f, 0.2f) : new Color(0.9f, 0.9f, 0.9f));
                    GL.End();
                }
            }
            GL.PopMatrix();
        }

        static void Line(Vector2 a, Vector2 b, float w, Color c)
        {
            Vector2 d = b - a;
            if (d.sqrMagnitude < 1e-6f) return;
            Vector2 p = new Vector2(-d.y, d.x).normalized * w * 0.5f;
            GL.Begin(GL.TRIANGLES);
            GL.Color(c);
            GL.Vertex3(a.x + p.x, a.y + p.y, 0); GL.Vertex3(b.x + p.x, b.y + p.y, 0); GL.Vertex3(b.x - p.x, b.y - p.y, 0);
            GL.Vertex3(a.x + p.x, a.y + p.y, 0); GL.Vertex3(b.x - p.x, b.y - p.y, 0); GL.Vertex3(a.x - p.x, a.y - p.y, 0);
            GL.End();
        }

        static void Quad(Vector2 c, float h, Color col)
        {
            GL.Color(col);
            GL.Vertex3(c.x - h, c.y - h, 0); GL.Vertex3(c.x + h, c.y - h, 0); GL.Vertex3(c.x + h, c.y + h, 0);
            GL.Vertex3(c.x - h, c.y - h, 0); GL.Vertex3(c.x + h, c.y + h, 0); GL.Vertex3(c.x - h, c.y + h, 0);
        }

        // ================================================================== catalogue thumbnails

        void ThumbWork()
        {
            for (int n = 0; n < 4 && thumbQueue.Count > 0; n++)
            {
                CatEntry e = thumbQueue[0];
                thumbQueue.RemoveAt(0);
                try { RenderThumb(e); }
                catch (Exception ex) { AtelierPlugin.Log.LogDebug("Workshop: vignette " + e.Key + " (" + ex.Message + ")"); }
            }
        }

        void RenderThumb(CatEntry e)
        {
            if (e.Thumb == null)
            {
                e.Thumb = new RenderTexture(96, 96, 16, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.DontSave };
                e.Thumb.Create();
            }
            var g = new GameObject("~thumb");
            g.transform.SetParent(stage.transform, false);
            Catalog.Spawn(e, g.transform, LThumb);
            Bounds b = e.Bounds;
            Vector3 c = stage.transform.position + b.center;
            float r = Mathf.Max(b.extents.magnitude, 0.02f);
            thumbCam.transform.position = c + new Vector3(0.75f, 0.6f, 0.95f).normalized * r * 4f;
            thumbCam.transform.LookAt(c);
            thumbCam.orthographicSize = r * 1.02f;
            thumbCam.nearClipPlane = r * 0.5f;
            thumbCam.farClipPlane = r * 8f;
            thumbCam.targetTexture = e.Thumb;
            thumbCam.Render();
            thumbCam.targetTexture = null;
            DestroyImmediate(g);
        }

        // ================================================================== interface (IMGUI)

        Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.DontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            textures.Add(t);
            return t;
        }

        static Color Hex(int rgb) { return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f); }

        void Styles()
        {
            if (stylesReady) return;
            stylesReady = true;
            Color text = Hex(0xdfe3ea), muted = Hex(0x8d95a3);
            sPanel = new GUIStyle { normal = { background = Tex(Hex(0x282c34)) } };
            sBar = new GUIStyle { normal = { background = Tex(Hex(0x1e2127)) } };
            sHead = new GUIStyle { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 6, 0, 0), normal = { background = Tex(Hex(0x22262d)), textColor = text } };
            sBtn = new GUIStyle
            {
                fontSize = 12, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(8, 8, 2, 2),
                normal = { background = Tex(Hex(0x353b45)), textColor = text },
                hover = { background = Tex(Hex(0x414856)), textColor = Color.white },
                active = { background = Tex(Accent), textColor = Color.white }
            };
            sBtnOn = new GUIStyle(sBtn) { normal = { background = Tex(Accent), textColor = Color.white }, hover = { background = Tex(Accent * 1.1f), textColor = Color.white } };
            sField = new GUIStyle
            {
                fontSize = 12, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(6, 4, 2, 2), clipping = TextClipping.Clip,
                normal = { background = Tex(Hex(0x1b1e23)), textColor = text },
                focused = { background = Tex(Hex(0x14171b)), textColor = Color.white },
                hover = { background = Tex(Hex(0x202329)), textColor = text }
            };
            sLabel = new GUIStyle { fontSize = 12, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, normal = { textColor = text } };
            sMuted = new GUIStyle(sLabel) { fontSize = 11, normal = { textColor = muted }, wordWrap = true, alignment = TextAnchor.UpperLeft };
            sBig = new GUIStyle(sLabel) { fontSize = 13, wordWrap = true, alignment = TextAnchor.MiddleCenter, normal = { textColor = muted } };
            sRow = new GUIStyle(sLabel) { padding = new RectOffset(4, 4, 0, 0), hover = { background = Tex(Hex(0x323844)), textColor = Color.white } };
            sRowSel = new GUIStyle(sRow) { normal = { background = Tex(new Color(Accent.r * 0.55f, Accent.g * 0.55f, Accent.b * 0.6f)), textColor = Color.white } };
            sTile = new GUIStyle { normal = { background = Tex(Hex(0x2c3139)) }, hover = { background = Tex(Hex(0x39404b)) } };
            sTileLabel = new GUIStyle { fontSize = 10, alignment = TextAnchor.UpperCenter, clipping = TextClipping.Clip, wordWrap = false, normal = { textColor = text } };
            sMutedMid = new GUIStyle(sMuted) { alignment = TextAnchor.MiddleLeft, wordWrap = false };
            sWrap = new GUIStyle(sLabel) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            sMutedRight = new GUIStyle(sMuted) { alignment = TextAnchor.MiddleRight, wordWrap = false };
            sMutedLine = new GUIStyle(sMuted) { alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            sArrow = new GUIStyle(sLabel) { fontSize = 9, alignment = TextAnchor.MiddleCenter };
            sEye = new GUIStyle(sLabel) { alignment = TextAnchor.MiddleCenter };
            sRight = new GUIStyle(sLabel) { alignment = TextAnchor.MiddleRight };
            sCenter = new GUIStyle(sLabel) { alignment = TextAnchor.MiddleCenter };
            sFaint = new GUIStyle(sCenter) { normal = { textColor = new Color(1, 1, 1, 0.45f) } };
            sDim = new GUIStyle { normal = { background = Tex(new Color(0, 0, 0, 0.45f)) } };
            sToggle = new GUIStyle(GUI.skin.toggle) { fontSize = 12, normal = { textColor = text }, onNormal = { textColor = text }, hover = { textColor = Color.white }, onHover = { textColor = Color.white } };
            sAxis = new GUIStyle(sLabel) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, normal = { background = Tex(Hex(0x1b1e23)) } };
            sWin = new GUIStyle { normal = { background = Tex(Hex(0x2b3038)) }, border = new RectOffset(1, 1, 1, 1) };
        }

        void OnGUI()
        {
            GUI.depth = -1000;
            Styles();
            if (Event.current.type == EventType.Repaint) DrawGizmo();
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(ui, ui, 1));
            float W = Screen.width / ui, H = Screen.height / ui;

            if (popup != Popup.None) GUI.enabled = false;
            ViewLabels(W, H);
            Toolbar(W);
            if (rigMode) RigPanel(new Rect(0, TopH, LeftW, H - TopH - BotH));
            else if (animMode) { AnimPanel(new Rect(0, TopH, LeftW, H - TopH - BotH)); Timeline(new Rect(LeftW, H - BotH - TimeH, W - LeftW - RightW, TimeH)); }
            else CatalogPanel(new Rect(0, TopH, LeftW, H - TopH - BotH));
            RightPanel(new Rect(W - RightW, TopH, RightW, H - TopH - BotH));
            StatusBar(W, H);
            GUI.enabled = true;
            if (boxSel)
            {
                if (sBoxSel == null) sBoxSel = new GUIStyle { normal = { background = Tex(new Color(Accent.r, Accent.g, Accent.b, 0.18f)) } };
                Vector2 a = pressPos, b = Input.mousePosition;
                var rr = Rect.MinMaxRect(Mathf.Min(a.x, b.x) / ui, (Screen.height - Mathf.Max(a.y, b.y)) / ui, Mathf.Max(a.x, b.x) / ui, (Screen.height - Mathf.Min(a.y, b.y)) / ui);
                GUI.Box(rr, GUIContent.none, sBoxSel);
            }

            if (popup != Popup.None)
            {
                GUI.Box(new Rect(0, 0, W, H), GUIContent.none, sDim);
                if (popup == Popup.Open) OpenWindow(W, H);
                else if (popup == Popup.Save) SaveWindow(W, H);
                else if (popup == Popup.Confirm) ConfirmWindow(W, H);
            }

            if (dragEntry != null && dragEntryMoved)
            {
                Vector2 m = Event.current.mousePosition;
                if (!tcDrag.Hit(dragEntry.Name, null, 0, 0, 0f)) tcDrag.Text = "+ " + dragEntry.Name;
                GUI.Label(new Rect(m.x + 14, m.y + 4, 260, 20), tcDrag.Text, sLabel);
            }
            if (Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) && GUIUtility.keyboardControl != 0 && popup == Popup.None)
            {
                GUI.FocusControl(null);
                GUIUtility.keyboardControl = 0;
                Event.current.Use();
            }
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape && GUIUtility.keyboardControl != 0)
            {
                GUI.FocusControl(null);
                GUIUtility.keyboardControl = 0;
                Event.current.Use();
            }
            ScrubEvents();
        }

        void ViewLabels(float W, float H)
        {
            Vector3 s = cam.WorldToScreenPoint(new Vector3(0, 0, 11f));
            if (s.z > 0)
            {
                var r = new Rect(s.x / ui - 30, (Screen.height - s.y) / ui - 10, 60, 20);
                if (r.x > LeftW && r.xMax < W - RightW && r.y > TopH && r.yMax < H - BotH)
                    GUI.Label(r, ModLang.T("Avant", "Front"), sFaint);
            }
            if (roots.Count == 0)
                GUI.Label(new Rect(LeftW + 20, H * 0.5f - 30, W - LeftW - RightW - 40, 60),
                    ModLang.T("Glisse un objet du catalogue ici, ou clique dessus.\nClic droit : tourner la vue · Molette : zoom · Clic molette : déplacer la vue", "Drag an object from the catalogue here, or click it.\nRight click: orbit the view · Wheel: zoom · Middle click: pan the view"), sBig);
        }

        void Toolbar(float W)
        {
            GUI.Box(new Rect(0, 0, W, TopH), GUIContent.none, sBar);
            float x = 6, y = 5, h = 24;
            bool ge = GUI.enabled;
            GUI.enabled = ge && !Busy;
            if (B(ref x, y, 64, h, ModLang.T("Nouveau", "New"))) Confirm(ModLang.T("Le modèle n'est pas enregistré. Tout effacer ?", "The model is not saved. Clear everything?"), NewModel);
            if (B(ref x, y, 60, h, ModLang.T("Ouvrir", "Open"))) popup = Popup.Open;
            if (B(ref x, y, 82, h, ModLang.T("Enregistrer", "Save"))) OpenSave();
            GUI.enabled = ge;
            x += 10;
            if (B(ref x, y, 62, h, ModLang.T("Annuler", "Undo"), "Ctrl+Z")) Undo();
            if (B(ref x, y, 62, h, ModLang.T("Refaire", "Redo"), "Ctrl+Y")) Redo();
            x += 10;
            if (B(ref x, y, 76, h, ModLang.T("Déplacer", "Move"), null, tool == Tool.Move)) tool = Tool.Move;
            if (B(ref x, y, 66, h, ModLang.T("Tourner", "Rotate"), null, tool == Tool.Rotate)) tool = Tool.Rotate;
            if (B(ref x, y, 64, h, ModLang.T("Échelle", "Scale"), null, tool == Tool.Scale)) tool = Tool.Scale;
            if (B(ref x, y, 64, h, local ? "Local" : "Global")) local = !local;
            x += 10;
            if (B(ref x, y, 92, h, ModLang.T("Magnétisme", "Snapping"), null, snap)) snap = !snap;
            GUI.Label(new Rect(x, y, 20, h), ModLang.T("pas", "step"), sMutedMid); x += 24;
            stepPos = Mathf.Max(0, FloatField(new Rect(x, y, 52, h), "stepPos", stepPos, false)); x += 56;
            GUI.Label(new Rect(x, y, 14, h), "°", sMutedMid); x += 12;
            stepRot = Mathf.Max(0, FloatField(new Rect(x, y, 40, h), "stepRot", stepRot, false)); x += 50;
            if (B(ref x, y, 76, h, ModLang.T("Dupliquer", "Duplicate"), "Ctrl+D")) DuplicateSel();
            if (B(ref x, y, 62, h, ModLang.T("Miroir", "Mirror"), ModLang.T("Copie symétrique gauche ↔ droite (M)", "Mirror copy left ↔ right (M)"))) MirrorSel(0);
            if (B(ref x, y, 34, h, ModLang.T("A/R", "F/B"), ModLang.T("Copie symétrique avant ↔ arrière (Maj+M)", "Mirror copy front ↔ back (Shift+M)"))) MirrorSel(2);
            if (B(ref x, y, 34, h, ModLang.T("H/B", "T/B"), ModLang.T("Copie symétrique haut ↔ bas (Alt+M)", "Mirror copy top ↔ bottom (Alt+M)"))) MirrorSel(1);
            if (B(ref x, y, 76, h, ModLang.T("Supprimer", "Delete"), ModLang.T("Suppr", "Del"))) DeleteSel();
            x += 10;
            if (B(ref x, y, 46, h, ModLang.T("Face", "Front"))) View(180, 0);
            if (B(ref x, y, 44, h, ModLang.T("Côté", "Side"))) View(-90, 0);
            if (B(ref x, y, 54, h, ModLang.T("Dessus", "Top"))) View(180, 89.9f);
            if (B(ref x, y, 58, h, ModLang.T("Cadrer", "Frame"), "F")) Frame(sel.Count == 0);
            x += 10;
            if (B(ref x, y, 66, h, ModLang.T("Animer", "Animate"), ModLang.T("Animer le modèle (pièces et bricktrons) et régler les outils du dos", "Animate the model (pieces and bricktrons) and set the back tools"), animMode)) { if (animMode) ExitAnim(); else EnterAnim(); }
            GUI.enabled = ge;

            float rx = W - 6 - 64;
            if (GUI.Button(new Rect(rx, y, 64, h), ModLang.T("Fermer", "Close"), sBtn)) { if (animMode) ExitAnim(true); else Confirm(ModLang.T("Le modèle n'est pas enregistré. Quitter quand même ?\n(une copie est gardée dans _autosave)", "The model is not saved. Quit anyway?\n(a copy is kept in _autosave)"), CloseKeepingCopy); }
            int tk = (rigMode ? 1 : 0) | (animMode ? 2 : 0) | (rigUnapplied ? 4 : 0) | (animDirty ? 8 : 0) | (dirty ? 16 : 0) | (Lang << 5);
            if (!tcTitle.Hit(animModel, modelName, tk, 0, 0f))
                tcTitle.Text = rigMode ? ModLang.T("Outils du dos", "Back tools") + (rigUnapplied ? " •" : "") : animMode ? ModLang.T("Animer : ", "Animate: ") + animModel + (animDirty ? " •" : "") : (string.IsNullOrEmpty(modelName) ? ModLang.T("sans nom", "unnamed") : modelName) + (dirty ? " •" : "");
            string title = tcTitle.Text;
            GUI.Label(new Rect(Mathf.Max(x + 8, rx - 220), y, Mathf.Min(212, rx - x - 12), h), title, sRight);
        }

        GUIStyle sBoxSel;

        bool B(ref float x, float y, float w, float h, string label, string tip = null, bool on = false)
        {
            Rect r = new Rect(x, y, w, h);
            x += w + 3;
            if (tip != null && r.Contains(Event.current.mousePosition)) status = tip;
            return GUI.Button(r, label, on ? sBtnOn : sBtn);
        }

        void OpenSave()
        {
            saveName = string.IsNullOrEmpty(modelName) ? "" : modelName;
            popup = Popup.Save;
        }

        // ---- catalogue
        List<KeyValuePair<CatGroup, List<CatEntry>>> catFiltered;
        List<string[]> catHeads;
        string catFilterQ, catQ, catQSrc;
        int catFilterCount, catFilterGroups;

        void CatalogPanel(Rect r)
        {
            GUI.Box(r, GUIContent.none, sPanel);
            if (!tcCatTitle.Hit(null, null, Catalog.Count, 0, 0f)) tcCatTitle.Text = "Catalogue  (" + Catalog.Count + ")";
            GUI.Label(new Rect(r.x, r.y, r.width, 26), tcCatTitle.Text, sHead);
            GUI.SetNextControlName("search");
            search = GUI.TextField(new Rect(r.x + 8, r.y + 32, r.width - 16, 24), search ?? "", sField);
            if (string.IsNullOrEmpty(search) && Focused() != "search")
                GUI.Label(new Rect(r.x + 14, r.y + 32, r.width - 24, 24), ModLang.T("Rechercher…", "Search…"), sMutedMid);

            Rect view = new Rect(r.x, r.y + 62, r.width, r.height - 62);
            if (Catalog.Count == 0)
            {
                GUI.Label(new Rect(view.x + 12, view.y + 10, view.width - 24, 120),
                    ModLang.T("Aucun modèle du jeu n'est chargé.\nLance une partie puis reviens au menu principal, et rouvre l'atelier.", "No game model is loaded.\nStart a match, go back to the main menu, and open the Workshop again."), sMuted);
                return;
            }
            // search text cleaned only when it changes (ToLowerInvariant makes a new string at each call)
            if (catQ == null || !ReferenceEquals(catQSrc, search)) { catQSrc = search; catQ = (search ?? "").Trim().ToLowerInvariant(); }
            string q = catQ;
            float inner = view.width - 16, pad = 6;
            int cols = 3;
            float tw = (inner - pad * (cols + 1)) / cols, th = tw + 16;

            // content height
            float total = 0;
            // filter result kept as long as the search (and the catalogue) do not change
            if (catFiltered == null || catFilterQ != q || catFilterCount != Catalog.Count || catFilterGroups != Catalog.Groups.Count)
            {
                var built = new List<KeyValuePair<CatGroup, List<CatEntry>>>();
                foreach (CatGroup g in Catalog.Groups)
                {
                    List<CatEntry> items = g.Items;
                    if (q.Length > 0)
                    {
                        items = new List<CatEntry>();
                        foreach (CatEntry e in g.Items)
                            if (e.Name.ToLowerInvariant().Contains(q) || g.Name.ToLowerInvariant().Contains(q)) items.Add(e);
                        if (items.Count == 0) continue;
                    }
                    built.Add(new KeyValuePair<CatGroup, List<CatEntry>>(g, items));
                }
                // group headers (open / closed) made with the list
                var heads = new List<string[]>(built.Count);
                foreach (var kv in built)
                {
                    string tail = kv.Key.Name + "  (" + kv.Value.Count + ")";
                    heads.Add(new[] { "▼  " + tail, "►  " + tail });
                }
                // kept only once complete (an exception leaves the cache as it is)
                catFiltered = built; catHeads = heads; catFilterQ = q; catFilterCount = Catalog.Count; catFilterGroups = Catalog.Groups.Count;
            }
            List<KeyValuePair<CatGroup, List<CatEntry>>> filtered = catFiltered;
            for (int fi = 0; fi < filtered.Count; fi++)
            {
                CatGroup g = filtered[fi].Key;
                List<CatEntry> items = filtered[fi].Value;
                total += 24;
                if (g.Open || q.Length > 0) total += Mathf.Ceil(items.Count / (float)cols) * (th + pad) + pad;
            }

            catScroll = GUI.BeginScrollView(view, catScroll, new Rect(0, 0, inner, total));
            float y = 0;
            Vector2 m = Event.current.mousePosition;
            for (int fi = 0; fi < filtered.Count; fi++)
            {
                var kv = filtered[fi];
                CatGroup g = kv.Key;
                bool open = g.Open || q.Length > 0;
                Rect hr = new Rect(0, y, inner, 22);
                if (GUI.Button(hr, catHeads[fi][open ? 0 : 1], sRow)) g.Open = !g.Open;
                y += 24;
                if (!open) continue;
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    CatEntry e = kv.Value[i];
                    Rect tr = new Rect(pad + (i % cols) * (tw + pad), y + pad + (i / cols) * (th + pad), tw, th);
                    if (tr.yMax < catScroll.y || tr.y > catScroll.y + view.height) continue;
                    if ((e.Thumb == null || !e.Thumb.IsCreated()) && !e.Queued) { e.Queued = true; thumbQueue.Add(e); }
                    if (e.Thumb != null && !e.Thumb.IsCreated()) e.Queued = false;
                    GUI.Box(tr, GUIContent.none, sTile);
                    if (e.Thumb != null && e.Thumb.IsCreated()) GUI.DrawTexture(new Rect(tr.x + 3, tr.y + 3, tw - 6, tw - 6), e.Thumb, ScaleMode.ScaleToFit);
                    GUI.Label(new Rect(tr.x + 2, tr.y + tw - 2, tw - 4, 16), e.Name, sTileLabel);
                    if (tr.Contains(m))
                    {
                        if (!tcCatTip.Hit(e.Key, null, (pickMat ? 1 : 0) | (Lang << 1), 0, 0f))
                            tcCatTip.Text = pickMat ? e.Key + ModLang.T("  —  clic : reprendre son matériau pour la sélection", "  —  click: take its material for the selection") : e.Key + ModLang.T("  —  clic : ajouter · glisser dans la vue : placer", "  —  click: add · drag into the view: place");
                        status = tcCatTip.Text;
                        if (pickMat && Event.current.type == EventType.MouseDown && Event.current.button == 0 && GUI.enabled)
                        {
                            pickMat = false;
                            SetLook(e.Key, true, null, false);
                            Say(ModLang.T("Matériau de ", "Material of ") + e.Name + ModLang.T(" appliqué", " applied"));
                            Event.current.Use();
                        }
                        else if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && GUI.enabled)
                        {
                            GUIUtility.keyboardControl = 0;
                            dragEntry = e;
                            dragEntryStart = Input.mousePosition;
                            dragEntryMoved = false;
                            Event.current.Use();
                        }
                    }
                }
                y += Mathf.Ceil(kv.Value.Count / (float)cols) * (th + pad) + pad;
            }
            GUI.EndScrollView();
        }

        // ---- structure + properties
        void RightPanel(Rect r)
        {
            GUI.Box(r, GUIContent.none, sPanel);
            float treeH = Mathf.Floor(r.height * 0.5f);
            GUI.Label(new Rect(r.x, r.y, r.width, 26), "Structure", sHead);
            float bx = r.x + r.width - 6;
            if (!Busy)
            {
                bx -= 54; if (GUI.Button(new Rect(bx, r.y + 3, 52, 20), ModLang.T("Grouper", "Group"), sBtn)) GroupSel();
                bx -= 54; if (GUI.Button(new Rect(bx, r.y + 3, 52, 20), ModLang.T("+ Vide", "+ Empty"), sBtn)) AddEmpty();
            }
            Tree(new Rect(r.x, r.y + 28, r.width, treeH - 28));
            Props(new Rect(r.x, r.y + treeH, r.width, r.height - treeH));
        }

        readonly List<KeyValuePair<Node, int>> treeRows = new List<KeyValuePair<Node, int>>(), treeStack = new List<KeyValuePair<Node, int>>();

        // P: fold / unfold the structure. Nothing selected: fold everything (if a group is still open), otherwise unfold
        // everything. A selection: only its parent groups (and itself if it is a group) stay open; P
        // again in this state: unfold everything. The selected row stays visible.
        readonly HashSet<Node> foldKeep = new HashSet<Node>();
        bool foldReveal;

        void FoldToggle()
        {
            foldKeep.Clear();
            foreach (Node n in sel)
            {
                if (n == null) continue;
                if (n.Kids.Count > 0) foldKeep.Add(n);
                for (Node p = n.Parent; p != null; p = p.Parent) foldKeep.Add(p);
            }
            bool anyOpen = false, focused = true;
            foreach (Node n in All())
            {
                if (n.Kids.Count == 0) continue;
                if (n.Open) anyOpen = true;
                if (n.Open != foldKeep.Contains(n)) focused = false;
            }
            bool all = sel.Count == 0 ? !anyOpen : focused;   // true: unfold everything
            foreach (Node n in All())
                if (n.Kids.Count > 0) n.Open = sel.Count == 0 ? all : (all || foldKeep.Contains(n));
            foldReveal = sel.Count > 0;
            Say(sel.Count == 0 ? (all ? ModLang.T("Structure dépliée.", "Structure unfolded.") : ModLang.T("Structure pliée.", "Structure folded.")) : (all ? ModLang.T("Structure dépliée.", "Structure unfolded.") : ModLang.T("Structure pliée autour de la sélection.", "Structure folded around the selection.")));
        }

        void Tree(Rect r)
        {
            List<KeyValuePair<Node, int>> rows = treeRows, stack = treeStack; // reused lists
            rows.Clear(); stack.Clear();
            for (int i = roots.Count - 1; i >= 0; i--) stack.Add(new KeyValuePair<Node, int>(roots[i], 0));
            while (stack.Count > 0)
            {
                var kv = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                rows.Add(kv);
                if (kv.Key.Open)
                    for (int i = kv.Key.Kids.Count - 1; i >= 0; i--) stack.Add(new KeyValuePair<Node, int>(kv.Key.Kids[i], kv.Value + 1));
            }
            const float rh = 21;
            float inner = r.width - 16;
            if (foldReveal && Event.current.type == EventType.Layout)
            {
                foldReveal = false;
                for (int i = 0; i < rows.Count; i++)
                    if (sel.Contains(rows[i].Key))
                    {
                        float y = i * rh, vh = r.height - rh;
                        if (y < treeScroll.y || y > treeScroll.y + vh) treeScroll.y = Mathf.Max(0f, y - r.height * 0.3f);
                        break;
                    }
            }
            treeScroll = GUI.BeginScrollView(r, treeScroll, new Rect(0, 0, inner, Mathf.Max(rows.Count * rh + 30, r.height - 4)));
            Event ev = Event.current;
            Vector2 m = ev.mousePosition;
            treeHover = null;
            bool overRows = false;
            for (int i = 0; i < rows.Count; i++)
            {
                Node n = rows[i].Key;
                int depth = rows[i].Value;
                Rect row = new Rect(0, i * rh, inner, rh - 1);
                if (row.yMax < treeScroll.y || row.y > treeScroll.y + r.height) { if (row.Contains(m)) { treeHover = n; overRows = true; } continue; }
                bool isSel = sel.Contains(n);
                bool dropHere = treeDrag != null && row.Contains(m) && treeDrag != n;
                GUI.Box(row, GUIContent.none, isSel ? sRowSel : (dropHere ? sRowSel : sRow));
                float ix = 4 + depth * 14;
                if (n.Kids.Count > 0 && GUI.Button(new Rect(ix, row.y, 16, rh), n.Open ? "▼" : "►", sArrow)) n.Open = !n.Open;
                ix += 16;
                int lk = (n.Bone ? 1 : 0) | (n.Asset == null ? 2 : 0) | (n.Missing ? 4 : 0) | (Lang << 3);
                if (n.TreeText == null || n.TreeTextKey != lk || !ReferenceEquals(n.TreeTextName, n.Name))
                {
                    string icon = n.Bone ? "• " : n.Asset == null ? "◊ " : "";
                    string tag = n.Missing ? ModLang.T("  [introuvable]", "  [not found]") : "";
                    n.TreeText = icon + n.Name + tag; n.TreeTextKey = lk; n.TreeTextName = n.Name;
                }
                Color keep = GUI.contentColor;
                GUI.contentColor = n.Hidden ? new Color(0.55f, 0.58f, 0.63f) : (n.Missing ? new Color(1f, 0.5f, 0.5f) : Color.white);
                GUI.Label(new Rect(ix, row.y, row.width - ix - 26, rh), n.TreeText, sLabel);
                Rect eye = new Rect(row.xMax - 22, row.y, 20, rh);
                bool eyeClick = !n.Bone && GUI.Button(eye, n.Hidden ? "○" : "●", sEye); // bone: always visible
                GUI.contentColor = keep;
                if (eyeClick && !Busy)
                {
                    BeginChange();
                    n.Hidden = !n.Hidden;
                    n.Go.SetActive(!n.Hidden);
                }
                if (row.Contains(m))
                {
                    treeHover = n;
                    overRows = true;
                    if (ev.type == EventType.MouseDown && ev.button == 0 && GUI.enabled)
                    {
                        GUIUtility.keyboardControl = 0;
                        if (ev.clickCount == 2) { Select(n, false); Frame(false); }
                        treePress = n;
                        treePressPos = m;
                        ev.Use();
                    }
                }
            }
            if (ev.type == EventType.MouseDrag && treePress != null && !treePress.Bone && treeDrag == null && !Busy && (m - treePressPos).magnitude > 5f)
            {
                treeDrag = treePress;
                if (!sel.Contains(treeDrag)) Select(treeDrag, false);
            }
            if (ev.rawType == EventType.MouseUp && ev.button == 0)
            {
                if (treeDrag != null)
                {
                    bool inside = new Rect(0, treeScroll.y, inner, r.height).Contains(m);
                    Node targetNode = overRows ? treeHover : null;
                    if (inside && (targetNode == null || !sel.Contains(targetNode)))
                    {
                        var top = TopSel();
                        bool ok = true;
                        foreach (Node n in top) if (targetNode != null && IsUnder(targetNode, n)) ok = false;
                        if (ok)
                        {
                            BeginChange();
                            foreach (Node n in top) Reparent(n, targetNode);
                            if (targetNode != null) targetNode.Open = true;
                        }
                    }
                }
                else if (treePress != null && treePress == treeHover)
                {
                    bool ctrl = ev.control || ev.command;
                    Select(treePress, ctrl);
                }
                treePress = null;
                treeDrag = null;
            }
            if (rows.Count == 0) GUI.Label(new Rect(10, 8, inner - 20, 40), ModLang.T("Aucun objet.", "No object."), sMuted);
            else if (treeDrag != null) status = ModLang.T("Lâche sur un objet pour le mettre dedans (sur un os : accroché à l'os), ou dans le vide pour le sortir.", "Drop on an object to put it inside (on a bone: attached to the bone), or in the void to take it out.");
            GUI.EndScrollView();
        }

        void Props(Rect r)
        {
            GUI.Label(new Rect(r.x, r.y, r.width, 26), ModLang.T("Propriétés", "Properties"), sHead);
            float x = r.x + 10, y = r.y + 34, w = r.width - 20;
            Node n = Active;
            if (n == null)
            {
                GUI.Label(new Rect(x, y, w, 120),
                    ModLang.T("Rien de sélectionné.\n\nV déplacer · R tourner · S échelle\nAlt pendant un glissé : sans magnétisme\nCtrl+D dupliquer · M miroir · Ctrl+G grouper\nCtrl+C / Ctrl+X / Ctrl+V copier, couper, coller (aussi d’un modèle à l’autre)\nH masquer · F cadrer · Suppr supprimer · P plier les groupes", "Nothing selected.\n\nV move · R rotate · S scale\nAlt while dragging: no snapping\nCtrl+D duplicate · M mirror · Ctrl+G group\nCtrl+C / Ctrl+X / Ctrl+V copy, cut, paste (also from one model to another)\nH hide · F frame · Del delete · P fold the groups"), sMuted);
                return;
            }
            if (sel.Count > 1)
            {
                if (!tcMulti.Hit(null, null, sel.Count, Lang, 0f)) tcMulti.Text = sel.Count + ModLang.T(" objets sélectionnés (dernier affiché)", " objects selected (last one shown)");
                GUI.Label(new Rect(x, y, w, 18), tcMulti.Text, sMuted); y += 20;
            }

            GUI.Label(new Rect(x, y, 58, 22), ModLang.T("Nom", "Name"), sLabel);
            if (Busy || n.Bone) GUI.Label(new Rect(x + 60, y, w - 60, 22), n.Name, sLabel);
            else
            {
                string nm = TextField(new Rect(x + 60, y, w - 60, 22), "name", n.Name);
                if (nm != n.Name) { n.Name = nm; n.Go.name = nm; }
            }
            y += 28;
            GUI.Label(new Rect(x, y, 58, 20), n.Bone ? ModLang.T("Os", "Bone") : ModLang.T("Objet", "Object"), sLabel);
            // a bone's object name never changes: read once (GameObject.name makes a new string at each call)
            GUI.Label(new Rect(x + 60, y, w - 60, 20), n.Bone ? (n.GoName ?? (n.GoName = n.Go.name)) : n.Asset ?? ModLang.T("Vide (repère ou groupe)", "Empty (marker or group)"), sMutedLine);
            y += 28;
            if (n.Bone && !Busy) { BoneProps(ref y, x, w, n); return; }

            Transform t = n.Go.transform;
            Vector3 p = Vec3Row(ref y, x, w, "Position", "p", t.localPosition, 0.01f, stepPos);
            if (p != t.localPosition) t.localPosition = p;
            Vector3 e = Vec3Row(ref y, x, w, "Rotation", "r", n.Euler, 0.5f, stepRot);
            if (e != n.Euler) { n.Euler = e; t.localEulerAngles = e; }
            Vector3 s = Vec3Row(ref y, x, w, ModLang.T("Échelle", "Scale"), "s", t.localScale, 0.01f, stepScale);
            if (s != t.localScale) t.localScale = s;
            y += 6;
            if (rigMode)
            {
                GUI.Label(new Rect(x, y, w, 60), ModLang.T("Position dans le repère du dos du bricktron.\nMême place pour l'outil en bois et en fer.", "Position in the frame of the bricktron back.\nSame place for the wooden and the iron tool."), sMuted);
                return;
            }
            if (animMode)
            {
                GUI.Label(new Rect(x, y, w, 44), ModLang.T("Chaque changement devient une clé à l'instant de la ligne de temps.\nLa pose de repos du modèle ne change pas.", "Each change becomes a key at the timeline instant.\nThe rest pose of the model does not change."), sMuted);
                y += 48;
                AttachRows(ref y, x, w, n);
                return;
            }

            // (the old "Articulation" box is replaced by Animation mode; the flag is still read from files)
            bool hid = GUI.Toggle(new Rect(x, y, w, 20), n.Hidden, ModLang.T("  Masqué", "  Hidden"), sToggle);
            if (hid != n.Hidden) { BeginChange(); n.Hidden = hid; n.Go.SetActive(!hid); }
            y += 24;
            if (n.Mirror) { GUI.Label(new Rect(x, y, w, 18), ModLang.T("Copie miroir (mesh retourné)", "Mirror copy (flipped mesh)"), sMuted); y += 20; }
            if (n.CharRig != null && n.BoneList != null) { CharRows(ref y, x, w, n); AccRows(ref y, x, w, n); }
            if (n.Asset != null) LookRows(ref y, x, w, n);
        }

        // ---- look: material and colour, applied to the whole selection (kept in the model file)
        bool pickMat;
        static readonly string[] Swatches = { "D9D9D9", "9A9A9E", "5E5E62", "2B2B2E", "F2EEE4", "C9A43A", "8C3B2E", "3E5C8C", "4F7A3A", "7A5634" };

        void SetLook(string mat, bool setMat, string col, bool setCol)
        {
            BeginChange();
            foreach (Node k in sel)
            {
                if (k.Asset == null) continue;
                if (setMat) k.Mat = string.IsNullOrEmpty(mat) ? null : mat;
                if (setCol) k.Col = string.IsNullOrEmpty(col) ? null : col;
                BuildVisual(k);
            }
            dirty = true;
        }

        void LookRows(ref float y, float x, float w, Node n)
        {
            y += 4;
            if (!tcMat.Hit(n.Mat, null, Lang, 0, 0f))
                tcMat.Text = ModLang.T("Matériau : ", "Material: ") + (string.IsNullOrEmpty(n.Mat) ? ModLang.T("d'origine", "original") : n.Mat.Equals("gris", StringComparison.OrdinalIgnoreCase) ? ModLang.T("gris", "grey") : n.Mat);
            GUI.Label(new Rect(x, y, w, 18), tcMat.Text, sLabel);
            y += 22;
            float lw = (w - 6) / 3f, bx = x;
            if (B(ref bx, y, lw, 22, ModLang.T("Origine", "Original"), ModLang.T("Matériau d'origine de la pièce", "Original material of the piece"))) SetLook(null, true, null, false);
            if (B(ref bx, y, lw, 22, ModLang.T("Gris", "Grey"), ModLang.T("Matériau d'origine passé en niveaux de gris", "Original material turned to greyscale"))) SetLook("gris", true, null, false);
            if (B(ref bx, y, lw, 22, pickMat ? ModLang.T("Clique une pièce…", "Click a piece…") : ModLang.T("Du catalogue", "From catalogue"), ModLang.T("Puis clique une pièce du catalogue : son matériau est repris", "Then click a catalogue piece: its material is taken"), pickMat)) pickMat = !pickMat;
            y += 28;
            GUI.Label(new Rect(x, y, 70, 22), ModLang.T("Couleur", "Colour"), sLabel);
            string col = TextField(new Rect(x + 70, y, w - 70 - 70, 22), "col", n.Col ?? "");
            if (col != (n.Col ?? ""))
            {
                string h = col.Trim().TrimStart('#').ToUpperInvariant();
                Color c;
                if (h.Length == 0) SetLook(null, false, null, true);
                else if (h.Length == 6 && MatLook.TryColor(h, out c)) SetLook(null, false, h, true);
            }
            float xx = x + w - 66;
            if (B(ref xx, y, 66, 22, ModLang.T("Aucune", "None"), ModLang.T("Pas de couleur ajoutée", "No added colour"))) SetLook(null, false, null, true);
            y += 26;
            float sw = (w - (Swatches.Length - 1) * 3) / Swatches.Length;
            for (int i = 0; i < Swatches.Length; i++)
            {
                Color c = SwatchColor(i);
                Rect rr = new Rect(x + i * (sw + 3), y, sw, 18);
                Color old = GUI.color; GUI.color = c;
                if (GUI.Button(rr, GUIContent.none, sTile)) SetLook(null, false, Swatches[i], true);
                GUI.color = old;
                if (rr.Contains(Event.current.mousePosition)) status = SwatchTip(i);
            }
            y += 24;
            ColorBars(ref y, x, w, n);
        }

        // ---- colour bars: hue (rainbow), then shade of that hue (from black to white);
        //      dragging shows the colour, releasing applies it (a single undo step)
        Texture2D hueTex, shadeTex;
        float barHue = -1f, shadeHue = -2f;
        int barDrag;              // 0 nothing, 1 hue, 2 shade
        float barShade = 0.5f;
        string barPreview, barSynced;

        static Color Shade(float hue, float t)
        {
            Color c = Color.HSVToRGB(hue, 1f, 1f);
            return t < 0.5f ? Color.Lerp(Color.black, c, t * 2f) : Color.Lerp(c, Color.white, (t - 0.5f) * 2f);
        }

        Texture2D BarTex(Func<float, Color> f)
        {
            var t = new Texture2D(128, 1, TextureFormat.RGB24, false) { hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp };
            for (int i = 0; i < 128; i++) t.SetPixel(i, 0, f(i / 127f));
            t.Apply();
            textures.Add(t);
            return t;
        }

        void ColorBars(ref float y, float x, float w, Node n)
        {
            try
            {
                // markers re-aligned to the piece colour when it changes (other selection, swatches, undo)
                if (barDrag == 0 && (barHue < 0f || (n.Col ?? "") != barSynced))
                {
                    barSynced = n.Col ?? "";
                    Color cur;
                    float hh = barHue < 0f ? 0f : barHue, ss = 1f, vv = 1f;
                    if (MatLook.TryColor(n.Col, out cur))
                    {
                        Color.RGBToHSV(cur, out hh, out ss, out vv);
                        barShade = vv < 0.999f ? vv * 0.5f : 0.5f + (1f - ss) * 0.5f;   // inverse of Shade()
                    }
                    barHue = hh;
                }
                if (hueTex == null) hueTex = BarTex(t => Color.HSVToRGB(t, 1f, 1f));
                if (shadeTex == null || shadeHue != barHue)
                {
                    if (shadeTex != null) { textures.Remove(shadeTex); DestroyImmediate(shadeTex); }
                    float hue = barHue;
                    shadeTex = BarTex(t => Shade(hue, t));
                    shadeHue = barHue;
                }
                Rect hr = new Rect(x, y, w, 14), sr = new Rect(x, y + 18, w - 26, 14), pr = new Rect(x + w - 22, y + 18, 22, 14);
                GUI.DrawTexture(hr, hueTex, ScaleMode.StretchToFill);
                GUI.DrawTexture(sr, shadeTex, ScaleMode.StretchToFill);
                Color pc;
                if (!PreviewColor(barPreview ?? n.Col, out pc)) pc = new Color(1f, 1f, 1f, 0.15f);
                Color old = GUI.color; GUI.color = pc; GUI.DrawTexture(pr, Texture2D.whiteTexture); GUI.color = old;
                // markers
                float hx = hr.x + barHue * hr.width, sx = sr.x + barShade * sr.width;
                GUI.DrawTexture(new Rect(hx - 1, hr.y - 2, 2, hr.height + 4), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(sx - 1, sr.y - 2, 2, sr.height + 4), Texture2D.whiteTexture);

                Event ev = Event.current;
                Vector2 mp = ev.mousePosition;
                if (hr.Contains(mp)) status = ModLang.T("Teinte : clique ou glisse, puis choisis la nuance en dessous", "Hue: click or drag, then choose the shade below");
                else if (sr.Contains(mp)) status = ModLang.T("Nuance : du noir (gauche) au blanc (droite)", "Shade: from black (left) to white (right)");
                bool down = false;
                if (GUI.enabled && ev.type == EventType.MouseDown && ev.button == 0)
                {
                    if (hr.Contains(mp)) barDrag = 1; else if (sr.Contains(mp)) barDrag = 2;
                    down = barDrag != 0;
                }
                if (barDrag != 0 && (down || ev.type == EventType.MouseDrag || ev.rawType == EventType.MouseUp))
                {
                    if (barDrag == 1) barHue = Mathf.Clamp01((mp.x - hr.x) / hr.width);
                    else barShade = Mathf.Clamp01((mp.x - sr.x) / sr.width);
                    // step of 1/64: avoids making a tinted texture per pixel crossed
                    float q = Mathf.Round(barShade * 64f) / 64f, hq = Mathf.Round(barHue * 64f) / 64f;
                    barPreview = ColorUtility.ToHtmlStringRGB(Shade(hq, q));
                    if (ev.rawType == EventType.MouseUp)
                    {
                        string c = barPreview;
                        barDrag = 0; barPreview = null;
                        SetLook(null, false, c, true);
                    }
                    if (ev.type != EventType.Layout && ev.type != EventType.Repaint) ev.Use();
                }
                y += 38;
            }
            catch (Exception e) { barDrag = 0; barPreview = null; Debug.LogWarning("[Workshop] colour bars: " + e.Message); y += 38; }
        }

        Vector3 Vec3Row(ref float y, float x, float w, string label, string id, Vector3 v, float speed, float step)
        {
            GUI.Label(new Rect(x, y, w, 18), label, sLabel);
            y += 20;
            float cw = (w - 3 * 16 - 8) / 3f;
            string[] ids = FieldIds(id);
            for (int i = 0; i < 3; i++)
            {
                float cx = x + i * (cw + 16 + 4);
                Rect lab = new Rect(cx, y, 16, 22);
                Color kc = GUI.contentColor;
                GUI.contentColor = AxisCol[i];
                GUI.Box(lab, AxisLetters[i], sAxis);
                GUI.contentColor = kc;
                string fid = ids[i];
                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && lab.Contains(Event.current.mousePosition) && GUI.enabled)
                {
                    scrubId = fid;
                    scrubStartX = Event.current.mousePosition.x;
                    scrubStartVal = v[i];
                    scrubValue = v[i];
                    scrubSpeed = speed;
                    scrubStep = step;
                    scrubBegun = false;
                    GUIUtility.keyboardControl = 0;
                    Event.current.Use();
                }
                if (lab.Contains(Event.current.mousePosition)) status = ModLang.T("Glisse sur la lettre pour changer la valeur.", "Drag on the letter to change the value.");
                if (scrubId == fid) v[i] = scrubValue;
                v[i] = FloatField(new Rect(cx + 16, y, cw, 22), fid, v[i], true);
            }
            y += 28;
            return v;
        }

        float scrubSpeed, scrubStep, scrubValue;
        bool scrubBegun;

        void ScrubEvents()
        {
            if (scrubId == null) return;
            Event ev = Event.current;
            if (ev.rawType == EventType.MouseDrag || ev.rawType == EventType.MouseMove)
            {
                float dx = ev.mousePosition.x - scrubStartX;
                if (!scrubBegun && Mathf.Abs(dx) > 1) { BeginChange(); scrubBegun = true; }
                if (!scrubBegun) return;
                float v = scrubStartVal + dx * scrubSpeed;
                bool snapping = snap && !ev.alt;
                if (snapping) v = Snap(v, scrubStep);
                scrubValue = v;
            }
            if (ev.rawType == EventType.MouseUp) scrubId = null;
        }

        float FloatField(Rect r, string id, float v, bool undoable)
        {
            GUI.SetNextControlName(id);
            bool focused = Focused() == id;
            string shown = focused && editId == id ? editBuf : F(v);
            string s = GUI.TextField(r, shown, sField);
            if (Focused() == id)
            {
                if (editId != id) { editId = id; editBuf = shown; editBegun = false; }
                if (s != editBuf)
                {
                    editBuf = s;
                    float pv;
                    if (ModelIO.Parse(s, out pv))
                    {
                        if (undoable && !editBegun) { BeginChange(); editBegun = true; }
                        return pv;
                    }
                }
            }
            return v;
        }

        string TextField(Rect r, string id, string v)
        {
            GUI.SetNextControlName(id);
            string s = GUI.TextField(r, v ?? "", sField);
            if (s != v)
            {
                if (editId != id || !editBegun) { BeginChange(); editId = id; editBegun = true; }
            }
            else if (editId == id && Focused() != id) editBegun = false;
            return s;
        }

        string statusText;
        int statusParts;
        float statusStep;

        void StatusBar(float W, float H)
        {
            GUI.Box(new Rect(0, H - BotH, W, BotH), GUIContent.none, sBar);
            int parts = CountTree(roots); // same total as the walk of All(), without allocation
            string left = message != null && Time.realtimeSinceStartup < messageUntil ? message : status;
            GUI.Label(new Rect(10, H - BotH, W - 260, BotH), left, sMutedLine);
            // text rebuilt only if the number of pieces or the step changes
            if (statusText == null || parts != statusParts || stepPos != statusStep)
            {
                statusParts = parts; statusStep = stepPos;
                statusText = parts + ModLang.T(" pièce(s) · pas ", " piece(s) · step ") + ModelIO.Fmt(stepPos) + ModLang.T(" · 1 = un bloc", " · 1 = one block");
            }
            GUI.Label(new Rect(W - 250, H - BotH, 240, BotH), statusText, sMutedRight);
            if (Event.current.type == EventType.Repaint) status = "";
        }

        // ---- windows
        Rect Center(float W, float H, float w, float h)
        {
            Rect r = new Rect((W - w) * 0.5f, (H - h) * 0.5f, w, h);
            GUI.Box(r, GUIContent.none, sWin);
            GUI.Label(new Rect(r.x, r.y, r.width, 28), "", sHead);
            return r;
        }

        string[] openFiles;
        Dictionary<string, DateTime> openTimes;
        int openFilesFrame = -10;
        string[] openLabels;
        float openFilesNext;

        void OpenWindow(float W, float H)
        {
            Rect r = Center(W, H, 460, 420);
            GUI.Label(new Rect(r.x, r.y, r.width, 28), ModLang.T("Ouvrir un modèle", "Open a model"), sHead);
            // list read once per frame (instead of every OnGUI event), dates read only once
            // per file; same sort (same comparison, same dates)
            // 1.12.1: read when the window opens, then once a second (before: every frame), labels made with it
            if (openFiles == null || Time.frameCount > openFilesFrame + 1 || Time.realtimeSinceStartup >= openFilesNext)
            {
                string[] fl;
                try { fl = Directory.GetFiles(ModelIO.Dir, "*.json"); }
                catch { fl = new string[0]; }
                var times = new Dictionary<string, DateTime>();
                foreach (string f in fl) times[f] = File.GetLastWriteTime(f);
                Array.Sort(fl, (a, b) => times[b].CompareTo(times[a]));
                var labels = new string[fl.Length];
                for (int i = 0; i < fl.Length; i++)
                {
                    string n = Path.GetFileNameWithoutExtension(fl[i]);
                    labels[i] = (n == "_autosave" ? ModLang.T("Sauvegarde auto", "Autosave") : n) + "    " + times[fl[i]].ToString("dd/MM HH:mm");
                }
                openFiles = fl; openTimes = times; openLabels = labels; openFilesNext = Time.realtimeSinceStartup + 1f;
            }
            openFilesFrame = Time.frameCount;
            string[] files = openFiles;
            Rect list = new Rect(r.x + 10, r.y + 38, r.width - 20, r.height - 90);
            fileScroll = GUI.BeginScrollView(list, fileScroll, new Rect(0, 0, list.width - 16, files.Length * 26));
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                if (GUI.Button(new Rect(0, i * 26, list.width - 16, 24), openLabels[i], sRow))
                {
                    string path = f;
                    popup = Popup.None;
                    Confirm(ModLang.T("Le modèle n'est pas enregistré. Ouvrir quand même ?", "The model is not saved. Open anyway?"), () => Load(path));
                }
            }
            if (files.Length == 0) GUI.Label(new Rect(4, 4, list.width - 24, 40), ModLang.T("Aucun modèle dans BepInEx\\CSF_Modeles.", "No model in BepInEx\\CSF_Modeles."), sMuted);
            GUI.EndScrollView();
            if (GUI.Button(new Rect(r.x + 10, r.yMax - 40, 150, 28), ModLang.T("Ouvrir le dossier", "Open the folder"), sBtn)) Application.OpenURL("file:///" + ModelIO.Dir.Replace('\\', '/'));
            if (GUI.Button(new Rect(r.xMax - 110, r.yMax - 40, 100, 28), ModLang.T("Annuler", "Cancel"), sBtn)) { popup = Popup.None; animAfterOpen = false; }
        }

        void SaveWindow(float W, float H)
        {
            Rect r = Center(W, H, 420, 150);
            GUI.Label(new Rect(r.x, r.y, r.width, 28), ModLang.T("Enregistrer le modèle", "Save the model"), sHead);
            GUI.Label(new Rect(r.x + 12, r.y + 40, 50, 26), ModLang.T("Nom", "Name"), sLabel);
            GUI.SetNextControlName("saveName");
            saveName = GUI.TextField(new Rect(r.x + 60, r.y + 40, r.width - 72, 26), saveName ?? "", sField);
            if (Focused() != "saveName" && GUIUtility.keyboardControl == 0) GUI.FocusControl("saveName");
            if (!tcSavePath.Hit(saveName, null, Lang, 0, 0f)) tcSavePath.Text = ModLang.T("Dans BepInEx\\CSF_Modeles\\", "In BepInEx\\CSF_Modeles\\") + ModelIO.Clean(saveName) + ".json";
            GUI.Label(new Rect(r.x + 12, r.y + 70, r.width - 24, 20), tcSavePath.Text, sMuted);
            bool enter = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
            if (GUI.Button(new Rect(r.xMax - 220, r.yMax - 40, 100, 28), ModLang.T("Enregistrer", "Save"), sBtnOn) || enter)
            {
                string name = ModelIO.Clean(saveName);
                string path = Path.Combine(ModelIO.Dir, name + ".json");
                if (name.Length > 0 && File.Exists(path) && name != lastFile)
                {
                    confirmText = ModLang.T("« ", "\"") + name + ModLang.T(" » existe déjà. Le remplacer ?", "\" already exists. Replace it?");
                    confirmYes = () => Save(name);
                    popup = Popup.Confirm;
                }
                else Save(name);
                if (enter) Event.current.Use();
            }
            if (GUI.Button(new Rect(r.xMax - 110, r.yMax - 40, 100, 28), ModLang.T("Annuler", "Cancel"), sBtn)) popup = Popup.None;
        }

        void ConfirmWindow(float W, float H)
        {
            Rect r = Center(W, H, 420, 150);
            GUI.Label(new Rect(r.x, r.y, r.width, 28), ModLang.T("Confirmer", "Confirm"), sHead);
            GUI.Label(new Rect(r.x + 14, r.y + 36, r.width - 28, 60), confirmText, sWrap);
            if (GUI.Button(new Rect(r.xMax - 220, r.yMax - 40, 100, 28), ModLang.T("Oui", "Yes"), sBtnOn))
            {
                popup = Popup.None;
                Action a = confirmYes;
                confirmYes = null;
                if (a != null) a();
            }
            if (GUI.Button(new Rect(r.xMax - 110, r.yMax - 40, 100, 28), ModLang.T("Non", "No"), sBtn)) { popup = Popup.None; confirmYes = null; }
        }
    }

}
