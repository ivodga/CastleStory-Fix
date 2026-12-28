// Castle Story Fix - Atelier: animated skeleton of a game character (copy of the bones, animated meshes, Animator).
// Used by the reference bricktron (back tools, Animation mode) and, since 1.8.0, by any character placed in
// the model (bricktron, minitron, corruptron…) to set its bones. The Animator stays off outside clip playback:
// nothing overwrites the bones during editing.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Brix.External.Factories;
using Brix.External.Factories.Templates;
using Brix.Game.AI;
using Newtonsoft.Json.Linq;
using UnityEngine;
using CastleStoryFix.Modeling;
using UnityEngine.Experimental.Director;

namespace CastleStoryFix.Atelier
{
    class Rig
    {
        public GameObject Root;
        public Transform Anchor;
        public Animator Anim;
        public Matrix4x4 AnchorRest; // attachment -> bricktron root, in rest pose
        public readonly List<AnimationClip> Clips = new List<AnimationClip>();
        public string ArmatureName;   // name of the skeleton root ("Bricktron", "Caster"…), start of the bone names
        // copied renderers and their original materials (Atelier look)
        public readonly List<Renderer> Renderers = new List<Renderer>();
        readonly List<Material[]> origMats = new List<Material[]>();
        // id of each copied renderer in the object (ModelAssets.PieceId, parallel to Renderers); secondary
        // animated meshes (all but the one with the most bones: the Magitron's back crystal), separable into separate pieces
        public readonly List<string> RendererIds = new List<string>();
        public readonly List<int> Secondary = new List<int>();
        public readonly List<string> AccKeys = new List<string>(), AccNames = new List<string>(), SepLabels = new List<string>(), AddLabels = new List<string>();
        readonly Dictionary<Transform, int> boneIndex = new Dictionary<Transform, int>();
        public AnimationClip Playing;
        public bool Paused;
        public string Error;
        readonly List<SkinnedMeshRenderer> skins = new List<SkinnedMeshRenderer>();
        readonly List<Transform> bones = new List<Transform>();
        readonly List<Vector3> bindPos = new List<Vector3>(), bindScale = new List<Vector3>();
        readonly List<Quaternion> bindRot = new List<Quaternion>();
        PlayableGraph graph;
        PlayableHandle handle;
        Matrix4x4 socketChain;
        Bounds quiverBounds;

        public static Rig Build(Transform parent, int layer)
        {
            var rig = new Rig();
            try
            {
                GameObject tmpl = FindBricktron();
                if (tmpl == null) throw new Exception("bricktron template not found");
                rig.Make(tmpl, parent, layer, false);
            }
            catch (Exception e)
            {
                rig.Error = e.Message;
                AtelierPlugin.Log.LogWarning("Workshop: reference bricktron failed\n" + e);
                if (rig.Root != null) UnityEngine.Object.Destroy(rig.Root);
                if (rig.bake != null) UnityEngine.Object.Destroy(rig.bake);
            }
            return rig;
        }

        static GameObject FindBricktron()
        {
            try
            {
                var key = new Factory.AssetKey("Test", "Bricktron");
                if (Factory.Exist(key)) { GameObject g = Factory.Peek(key); if (g != null && g.GetComponentInChildren<Toolbag>(true) != null) return g; }
            }
            catch { }
            GameObject best = null;
            foreach (Factory f in Factory.GetFactories())
            {
                if (f == null) continue;
                List<FactoryTemplate> list;
                try { list = f.Templates; } catch { continue; }
                foreach (FactoryTemplate t in list)
                {
                    if (t == null || t.GetComponentInChildren<Toolbag>(true) == null) continue;
                    if (t.name == "Bricktron" && f.name == "Test") return t.gameObject;
                    if (best == null && t.name.Contains("Bricktron") && !t.name.Contains("Dead")) best = t.gameObject;
                }
            }
            return best;
        }

        // Skeleton of any character (factory template tmpl), with no message in the log if all goes well.
        public static Rig BuildFor(GameObject tmpl, Transform parent, int layer)
        {
            var rig = new Rig();
            try
            {
                if (tmpl == null) throw new Exception("template not found");
                rig.Make(tmpl, parent, layer, true);
            }
            catch (Exception e)
            {
                rig.Error = e.Message;
                AtelierPlugin.Log.LogWarning("Workshop: skeleton of " + (tmpl != null ? tmpl.name : "?") + " failed, character placed without its bones\n" + e);
                if (rig.Root != null) UnityEngine.Object.Destroy(rig.Root);
                if (rig.bake != null) UnityEngine.Object.Destroy(rig.bake);
                rig.Root = null;
            }
            return rig;
        }

        void Make(GameObject tmpl, Transform parent, int layer, bool quiet)
        {
            var map = new Dictionary<Transform, Transform>();
            Transform r = Clone(tmpl.transform, parent, map, layer);
            r.localPosition = Vector3.zero;
            r.localRotation = Quaternion.identity;
            r.localScale = Vector3.one;
            Root = r.gameObject;

            var skip = new HashSet<Renderer>();
            foreach (LODGroup lod in tmpl.GetComponentsInChildren<LODGroup>(true))
            {
                LOD[] lods = lod.GetLODs();
                for (int i = 1; i < lods.Length; i++) foreach (Renderer x in lods[i].renderers) if (x != null) skip.Add(x);
            }
            foreach (Renderer src in tmpl.GetComponentsInChildren<Renderer>(true))
            {
                if (src == null || skip.Contains(src) || !src.enabled || !ActiveUnder(src.transform, tmpl.transform)) continue;
                Transform d;
                if (!map.TryGetValue(src.transform, out d)) continue;
                var sm = src as SkinnedMeshRenderer;
                if (sm != null)
                {
                    if (sm.sharedMesh == null) continue;
                    var dm = d.gameObject.AddComponent<SkinnedMeshRenderer>();
                    dm.sharedMesh = sm.sharedMesh;
                    dm.sharedMaterials = sm.sharedMaterials;
                    Transform[] sb = sm.bones, db = new Transform[sb.Length];
                    for (int i = 0; i < sb.Length; i++) { Transform m; db[i] = sb[i] != null && map.TryGetValue(sb[i], out m) ? m : null; }
                    dm.bones = db;
                    Transform rb;
                    if (sm.rootBone != null && map.TryGetValue(sm.rootBone, out rb)) dm.rootBone = rb;
                    dm.updateWhenOffscreen = true;
                    dm.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    skins.Add(dm);
                    Renderers.Add(dm);
                    origMats.Add(dm.sharedMaterials);
                    RendererIds.Add(ModelAssets.PieceId(src.transform, tmpl.transform));
                }
                else if (src is MeshRenderer)
                {
                    MeshFilter mf = src.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    d.gameObject.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    var mr = d.gameObject.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = src.sharedMaterials;
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    Renderers.Add(mr);
                    origMats.Add(mr.sharedMaterials);
                    RendererIds.Add(ModelAssets.PieceId(src.transform, tmpl.transform));
                }
            }

            Animator sa = tmpl.GetComponentInChildren<Animator>(true);
            Transform at;
            if (sa != null && map.TryGetValue(sa.transform, out at))
            {
                Anim = at.gameObject.AddComponent<Animator>();
                Anim.avatar = sa.avatar;
                Anim.applyRootMotion = false;
                Anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                Anim.fireEvents = false;
                Anim.enabled = false; // turned on only during clip playback (Play)
                var seen = new HashSet<string>();
                if (sa.runtimeAnimatorController != null)
                    foreach (AnimationClip c in sa.runtimeAnimatorController.animationClips)
                        if (c != null && seen.Add(c.name)) Clips.Add(c);
                Clips.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            }

            // Rest pose = bind pose of the meshes (the one where they are not deformed): for most
            // characters it is already that of the factory template; the Biftron and the Crawler have a skeleton posed
            // differently, re-aligned here so that they look like the original mesh (as before 1.8.0).
            // computation done outside the model scene (root at identity): a flipped (mirror) or stretched parent
            // (group, scaled bone) would distort the rotations set in world coordinates
            Transform keepParent = r.parent;
            r.SetParent(null, false);
            try { BindPose(); }
            finally { r.SetParent(keepParent, false); }

            // Back attachment point: that of the quiver (like ProgressionRework). Optional for animation.
            if (tmpl.GetComponentInChildren<Toolbag>(true) != null)
            {
                try { MakeAnchor(tmpl, map); }
                catch (Exception e) { AnchorError = e.Message; }
            }
            else AnchorError = "no tool bag";

            // rest pose of each copied bone (after re-alignment)
            foreach (var kv in map)
            {
                boneIndex[kv.Value] = bones.Count;
                bones.Add(kv.Value);
                bindPos.Add(kv.Value.localPosition);
                bindRot.Add(kv.Value.localRotation);
                bindScale.Add(kv.Value.localScale);
            }
            if (Anchor != null) AnchorRest = Root.transform.worldToLocalMatrix * Anchor.localToWorldMatrix;
            ArmatureName = ArmatureRoot() != null ? ArmatureRoot().name : tmpl.name;
            if (quiet) return;
            AtelierPlugin.Log.LogInfo("Workshop: reference bricktron ready (" + skins.Count + " animated model(s), " + Clips.Count + " animation(s)" + (Anchor != null ? ", attachment \"" + Anchor.name + "\"" : ", no back attachment") + ")");
        }

        public string AnchorError;

        // readable names of the separable pieces
        static readonly Dictionary<string, string> AccWords = new Dictionary<string, string> { { "Caster_crystals", ModLang.T("Cristal dorsal", "Back crystal") } };

        // Secondary animated meshes and keys of their pieces ("Object#piece"); key: key of the character.
        public void InitAccessories(string key)
        {
            Secondary.Clear(); AccKeys.Clear(); AccNames.Clear(); SepLabels.Clear(); AddLabels.Clear();
            if (string.IsNullOrEmpty(key) || key.IndexOf(ModelAssets.PieceSeparator) >= 0) return;
            int main = -1, most = -1, count = 0;
            for (int i = 0; i < Renderers.Count; i++)
            {
                var sm = Renderers[i] as SkinnedMeshRenderer;
                if (sm == null) continue;
                count++;
                int nb = sm.bones != null ? sm.bones.Length : 0;
                if (nb > most) { most = nb; main = i; }
            }
            if (count < 2) return;
            var seen = new HashSet<string>();
            for (int i = 0; i < Renderers.Count; i++)
            {
                if (i == main || !(Renderers[i] is SkinnedMeshRenderer)) continue;
                string id = RendererIds[i];
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                string name;
                if (!AccWords.TryGetValue(id, out name)) name = Renderers[i].name;
                Secondary.Add(i);
                AccKeys.Add(key + ModelAssets.PieceSeparator + id);
                AccNames.Add(name);
                SepLabels.Add(ModLang.T("Séparer « ", "Separate \"") + name + ModLang.T(" » (pièce à part)", "\" (separate piece)"));
                AddLabels.Add(ModLang.T("Remettre « ", "Put back \"") + name + ModLang.T(" » (pièce à part)", "\" (separate piece)"));
            }
        }

        // Rest pose of a copied transform in the frame of the character root (product of the rest poses).
        public bool RestInRoot(Transform t, out Matrix4x4 m)
        {
            m = Matrix4x4.identity;
            if (t == null || Root == null) return false;
            for (Transform x = t; x != Root.transform; x = x.parent)
            {
                int i;
                if (x == null || !boneIndex.TryGetValue(x, out i)) return false;
                m = Matrix4x4.TRS(bindPos[i], bindRot[i], bindScale[i]) * m;
            }
            return true;
        }

        // Bones of the animated meshes posed according to the bind poses (parents first), if they differ.
        void BindPose()
        {
            foreach (SkinnedMeshRenderer dm in skins)
            {
                if (dm == null || dm.sharedMesh == null) continue;
                Matrix4x4[] bp = dm.sharedMesh.bindposes;
                Transform[] bs = dm.bones;
                if (bp == null || bs == null || bp.Length != bs.Length) continue;
                var order = new List<int>();
                for (int i = 0; i < bs.Length; i++) if (bs[i] != null) order.Add(i);
                order.Sort((a, b) => Depth(bs[a]).CompareTo(Depth(bs[b])));
                Matrix4x4 m = dm.transform.localToWorldMatrix;
                foreach (int i in order)
                {
                    Matrix4x4 w = m * bp[i].inverse;
                    Vector3 z = w.GetColumn(2), y = w.GetColumn(1);
                    if (z.sqrMagnitude < 1e-10f || y.sqrMagnitude < 1e-10f) continue;
                    Vector3 p = w.GetColumn(3);
                    Quaternion q = Quaternion.LookRotation(z, y);
                    if ((bs[i].position - p).sqrMagnitude < 1e-6f && Quaternion.Angle(bs[i].rotation, q) < 0.5f) continue;
                    bs[i].position = p;
                    bs[i].rotation = q;
                }
            }
        }

        static int Depth(Transform t) { int d = 0; for (Transform p = t.parent; p != null; p = p.parent) d++; return d; }

        // Skeleton root: the child of the character root that carries the bones of the animated meshes.
        Transform ArmatureRoot()
        {
            if (Root == null) return null;
            foreach (SkinnedMeshRenderer s in skins)
            {
                if (s == null) continue;
                Transform b = s.rootBone;
                if (b == null) foreach (Transform x in s.bones) if (x != null) { b = x; break; }
                for (Transform t = b; t != null; t = t.parent) if (t.parent == Root.transform) return t;
            }
            return null;
        }

        // Settable bones, in hierarchy order (parents first): everything under the skeleton root
        // (mesh bones, and those that link them or carry an object, like the neck or "FrontGrip"), without the
        // skeleton root itself (the scale of the whole character is set on its piece).
        public List<Transform> Skeleton()
        {
            var list = new List<Transform>();
            var used = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer s in skins) if (s != null) foreach (Transform b in s.bones) if (b != null) used.Add(b);
            var arm = new List<Transform>();
            foreach (Transform b in used)
                for (Transform t = b; t != null && Root != null; t = t.parent)
                    if (t.parent == Root.transform) { if (!arm.Contains(t)) arm.Add(t); break; }
            arm.Sort((a, b) => a.GetSiblingIndex().CompareTo(b.GetSiblingIndex()));
            var stack = new List<Transform>();
            foreach (Transform a in arm)
            {
                if (used.Contains(a)) list.Add(a);
                for (int i = a.childCount - 1; i >= 0; i--) stack.Add(a.GetChild(i));
                while (stack.Count > 0)
                {
                    Transform t = stack[stack.Count - 1];
                    stack.RemoveAt(stack.Count - 1);
                    list.Add(t);
                    for (int i = t.childCount - 1; i >= 0; i--) stack.Add(t.GetChild(i));
                }
            }
            return list;
        }

        // Rest pose of a copied bone (frame of its parent).
        public bool RestOf(Transform t, out Vector3 p, out Quaternion r, out Vector3 s)
        {
            int i;
            if (t != null && boneIndex.TryGetValue(t, out i)) { p = bindPos[i]; r = bindRot[i]; s = bindScale[i]; return true; }
            p = Vector3.zero; r = Quaternion.identity; s = Vector3.one;
            return false;
        }

        // Atelier look (material, colour) on the copied renderers; by default: original materials.
        public void SetLook(string mat, string col)
        {
            bool def = MatLook.IsDefault(mat, col);
            for (int i = 0; i < Renderers.Count; i++)
                if (Renderers[i] != null) Renderers[i].sharedMaterials = def ? origMats[i] : MatLook.Apply(origMats[i], mat, col);
        }

        void MakeAnchor(GameObject tmpl, Dictionary<Transform, Transform> map)
        {
            GameObject q = Factory.Exist(Accessories.Quiver) ? Factory.Peek(Accessories.Quiver) : null;
            Grip g = q != null ? q.GetComponentInChildren<Grip>(true) : null;
            if (g == null) throw new Exception("reference quiver not found");
            Toolbag tb = tmpl.GetComponentInChildren<Toolbag>(true);
            Toolbag.ToolLimbPair pair = tb.GetToolLimbPair(g.PropSlot);
            GripSocket socket = pair != null ? pair.Limb : null;
            if (socket == null) throw new Exception("back attachment point not found");
            Transform anchorSrc = socket.transform.parent != null ? socket.transform.parent : socket.transform;
            if (!map.TryGetValue(anchorSrc, out Anchor)) throw new Exception("back bone not found");
            Matrix4x4 gripToRoot = q.transform.worldToLocalMatrix * g.transform.localToWorldMatrix;
            Matrix4x4 refRootInSocket = g.gripMatrix.inverse * gripToRoot.inverse;
            Matrix4x4 socketLocal = anchorSrc == socket.transform ? Matrix4x4.identity : Matrix4x4.TRS(socket.transform.localPosition, socket.transform.localRotation, Vector3.one);
            socketChain = socketLocal * socket.socketMatrix * refRootInSocket;
            quiverBounds = LocalBounds(q.transform);
        }

        static Transform Clone(Transform src, Transform parent, Dictionary<Transform, Transform> map, int layer)
        {
            var go = new GameObject(src.name);
            go.layer = layer;
            Transform t = go.transform;
            t.SetParent(parent, false);
            t.localPosition = src.localPosition;
            t.localRotation = src.localRotation;
            t.localScale = src.localScale;
            map[src] = t;
            foreach (Transform c in src) Clone(c, t, map, layer);
            return t;
        }

        static bool ActiveUnder(Transform t, Transform root)
        {
            for (Transform p = t; p != null && p != root; p = p.parent) if (!p.gameObject.activeSelf) return false;
            return true;
        }

        static Bounds LocalBounds(Transform root)
        {
            bool any = false;
            Bounds b = new Bounds();
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    Vector3 corner = mb.center + Vector3.Scale(mb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    Vector3 p = root.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            return b;
        }

        // Animatable bones (those of the animated models), in hierarchy order.
        public List<Transform> SkinBones()
        {
            var set = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer s in skins) if (s != null) foreach (Transform b in s.bones) if (b != null) set.Add(b);
            var list = new List<Transform>();
            if (Root == null) return list;
            var stack = new List<Transform> { Root.transform };
            while (stack.Count > 0)
            {
                Transform t = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                if (set.Contains(t)) list.Add(t);
                for (int i = t.childCount - 1; i >= 0; i--) stack.Add(t.GetChild(i));
            }
            return list;
        }

        // Path of a bone from the bricktron root (the same as in the game).
        public string PathOf(Transform t)
        {
            string p = t.name;
            for (Transform x = t.parent; x != null && Root != null && x != Root.transform; x = x.parent) p = x.name + "/" + p;
            return p;
        }

        public Bounds WorldBounds()
        {
            Bounds b = new Bounds(Root.transform.position + Vector3.up, Vector3.one);
            bool any = false;
            foreach (SkinnedMeshRenderer s in skins)
            {
                if (s == null) continue;
                if (!any) { b = s.bounds; any = true; } else b.Encapsulate(s.bounds);
            }
            return b;
        }

        // ---- animations
        public void Play(AnimationClip c)
        {
            StopGraph();
            ResetPose();
            if (Anim == null || c == null) { Playing = null; return; }
            Anim.enabled = true;
            handle = AnimationPlayableUtilities.PlayClip(Anim, c, out graph);
            Playing = c;
            Paused = false;
        }

        public void Rest() { StopGraph(); Playing = null; ResetPose(); }

        // Runs a in rest pose, then resumes the animation where it was.
        public void AtRest(Action a)
        {
            AnimationClip c = Playing;
            bool paused = Paused;
            double time = c != null && handle.IsValid() ? handle.time : 0.0;
            if (c != null) Rest();
            try { a(); }
            finally
            {
                if (c != null)
                {
                    Play(c);
                    if (handle.IsValid()) handle.time = time;
                    Paused = paused;
                }
            }
        }

        // Reflection through the bricktron X = 0 plane (rest pose), expressed in the attachment frame.
        // Returns the matrix without flipping: the X scale still has to be made negative.
        public static Matrix4x4 MirrorLocal(Matrix4x4 anchorRest, Matrix4x4 local)
        {
            Matrix4x4 r = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            return anchorRest.inverse * r * anchorRest * local * r;
        }

        void StopGraph()
        {
            if (graph.IsValid()) graph.Destroy();
            graph = new PlayableGraph();
            if (Anim != null) Anim.enabled = false;
        }

        public void Tick(bool hold)
        {
            if (Playing == null || !graph.IsValid() || !handle.IsValid()) return;
            handle.speed = Paused || hold ? 0.0 : 1.0;
            float len = Playing.length;
            if (len > 0.01f && handle.time > len) handle.time = handle.time % len;
        }

        void ResetPose()
        {
            for (int i = 0; i < bones.Count; i++)
            {
                if (bones[i] == null) continue;
                bones[i].localPosition = bindPos[i];
                bones[i].localRotation = bindRot[i];
                bones[i].localScale = bindScale[i];
            }
            if (Root != null) { Root.transform.localPosition = Vector3.zero; Root.transform.localRotation = Quaternion.identity; Root.transform.localScale = Vector3.one; }
        }

        public void Destroy()
        {
            StopGraph();
            if (bake != null) UnityEngine.Object.Destroy(bake);
            bake = null;
            if (Root != null) UnityEngine.Object.Destroy(Root);
        }

        // ---- position computed by ProgressionRework (without setting), in the attachment frame.
        // Repeats its computation: aligned with the quiver, then across the back, stuck to the surface.
        public void AutoPose(string key, string kind, out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            GameObject tmpl = Factory.Peek(new Factory.AssetKey(key));
            Bounds tb2 = LocalBounds(tmpl.transform);
            Vector3 qs = quiverBounds.size, tsz = tb2.size;
            int qL = Longest(qs), qT = Thinnest(qs), tL = Longest(tsz), tT = Thinnest(tsz);
            Quaternion r = Quaternion.identity;
            if (qL != qT && tL != tT) r = Quaternion.LookRotation(Axis(qT), Axis(qL)) * Quaternion.Inverse(Quaternion.LookRotation(Axis(tT), Axis(tL)));
            Vector3 p = quiverBounds.center - r * tb2.center;
            Matrix4x4 m = socketChain * Matrix4x4.TRS(p, r, Vector3.one);
            Vector3 p0;
            Quaternion r0;
            Catalog.Decompose(m, out p0, out r0, out scale);
            Matrix4x4 w = Anchor.localToWorldMatrix * m;
            float s = ((Vector3)w.GetColumn(0)).magnitude;

            Transform body = Root.transform;
            Vector3 quiverCenter = w.MultiplyPoint3x4(tb2.center);
            Vector3 back = -Vector3.ProjectOnPlane(body.forward, Vector3.up).normalized;
            Vector3 center = body.position;
            center.y = quiverCenter.y;
            Vector3 longDir = Quaternion.AngleAxis(20f, back) * Vector3.up;
            if (kind == "Pick") longDir = -longDir;
            Quaternion along = Quaternion.LookRotation(back, longDir);
            if (kind == "Axe") along = Quaternion.AngleAxis(-15f, Vector3.Cross(Vector3.up, back).normalized) * along;
            Quaternion wr = along * Quaternion.Inverse(Quaternion.LookRotation(Axis(tT), Axis(tL)));
            float thick = tsz[tT] * s, len = tsz[tL] * s;
            float quiverDepth = Vector3.Dot(quiverCenter - center, back);
            float surface = BackSurface(center, back, quiverDepth);
            Vector3 target = quiverCenter + back * (surface + thick * 0.5f - quiverDepth);
            if (kind == "Axe" || kind == "Pick") target += Vector3.up * len * 0.15f;
            Vector3 wp = target - wr * (tb2.center * s);
            pos = Anchor.InverseTransformPoint(wp);
            rot = Quaternion.Inverse(Anchor.rotation) * wr;
        }

        Mesh bake; // created only for the automatic computation of the back tools (BackSurface)
        readonly List<Vector3> vbuf = new List<Vector3>();
        float BackSurface(Vector3 center, Vector3 back, float fallback)
        {
            if (skins.Count == 0) return fallback;
            var pts = new List<Vector3>();
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (SkinnedMeshRenderer r in skins)
            {
                if (r == null) continue;
                if (bake == null) bake = new Mesh();
                r.BakeMesh(bake);
                bake.GetVertices(vbuf);
                Matrix4x4 m = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                for (int i = 0; i < vbuf.Count; i++)
                {
                    Vector3 v = m.MultiplyPoint3x4(vbuf[i]);
                    pts.Add(v);
                    if (v.y < minY) minY = v.y;
                    if (v.y > maxY) maxY = v.y;
                }
            }
            if (pts.Count == 0) return fallback;
            float band = Mathf.Max(0.01f, (maxY - minY) * 0.12f), lateral = band;
            Vector3 side = Vector3.Cross(Vector3.up, back).normalized;
            float best = float.MinValue;
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    Vector3 v = pts[i];
                    if (Mathf.Abs(v.y - center.y) > band || Mathf.Abs(Vector3.Dot(v - center, side)) > lateral) continue;
                    float d = Vector3.Dot(v - center, back);
                    if (d > best) best = d;
                }
            }
            return best > float.MinValue && best < fallback ? best : fallback;
        }

        static Vector3 Axis(int i) { return i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward; }
        static int Longest(Vector3 v) { int i = 0; for (int k = 1; k < 3; k++) if (v[k] > v[i]) i = k; return i; }
        static int Thinnest(Vector3 v) { int i = 0; for (int k = 1; k < 3; k++) if (v[k] < v[i]) i = k; return i; }
    }

    // File read by ProgressionRework: BepInEx\CSF_Modeles\outils_dos.json (name, format and keys kept)
    class ToolPose { public Vector3 P, E, S = Vector3.one; }

    static class ToolPoses
    {
        internal static readonly string[] Kinds = { "Axe", "Pick", "Hammer" };
        static readonly string[] LabelsFr = { "Hache", "Pioche", "Marteau" }, LabelsEn = { "Axe", "Pickaxe", "Hammer" };
        internal static string[] Labels { get { return ModLang.French ? LabelsFr : LabelsEn; } }
        internal static string Key(string kind)
        {
            return kind == "Axe" ? Accessories.Axe.ToString() : kind == "Pick" ? Accessories.Pick.ToString() : Accessories.Hammer.ToString();
        }

        static string FilePath { get { return System.IO.Path.Combine(ModelIO.Dir, "outils_dos.json"); } }

        internal static Dictionary<string, ToolPose> Load()
        {
            var d = new Dictionary<string, ToolPose>();
            try
            {
                if (!File.Exists(FilePath)) return d;
                JObject root = JObject.Parse(File.ReadAllText(FilePath));
                JObject tools = root["tools"] as JObject;
                if (tools == null) return d;
                foreach (var prop in tools.Properties())
                {
                    JObject o = prop.Value as JObject;
                    if (o == null) continue;
                    d[prop.Name] = new ToolPose { P = V(o["pos"], Vector3.zero), E = V(o["rot"], Vector3.zero), S = V(o["scale"], Vector3.one) };
                }
            }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: outils_dos.json unreadable (" + e.Message + ")"); }
            return d;
        }

        internal static void Save(Dictionary<string, ToolPose> d)
        {
            var tools = new JObject();
            foreach (string k in Kinds)
            {
                ToolPose p;
                if (!d.TryGetValue(k, out p)) continue;
                tools[k] = new JObject { { "pos", A(p.P) }, { "rot", A(p.E) }, { "scale", A(p.S) } };
            }
            var root = new JObject
            {
                { "format", "csf-outils-dos" },
                { "version", 1 },
                { "note", "Back attachment point frame. Missing tool: automatic computation." },
                { "tools", tools }
            };
            File.WriteAllText(FilePath, root.ToString());
        }

        static JArray A(Vector3 v) { return new JArray(ModelIO.R(v.x), ModelIO.R(v.y), ModelIO.R(v.z)); }

        static Vector3 V(JToken t, Vector3 def)
        {
            JArray a = t as JArray;
            if (a == null || a.Count < 3) return def;
            return new Vector3((float)a[0], (float)a[1], (float)a[2]);
        }

        internal static string Str(ToolPose p)
        {
            var c = CultureInfo.InvariantCulture;
            return string.Join(";", Array.ConvertAll(new[] { p.P.x, p.P.y, p.P.z, p.E.x, p.E.y, p.E.z, p.S.x, p.S.y, p.S.z }, f => f.ToString("R", c)));
        }

        internal static ToolPose Parse(string s)
        {
            string[] a = s.Split(';');
            var f = new float[9];
            for (int i = 0; i < 9; i++) f[i] = float.Parse(a[i], CultureInfo.InvariantCulture);
            return new ToolPose { P = new Vector3(f[0], f[1], f[2]), E = new Vector3(f[3], f[4], f[5]), S = new Vector3(f[6], f[7], f[8]) };
        }
    }
}
