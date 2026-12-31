// Castle Story Fix - Atelier: animated skeleton of a game character (copy of the bones, animated meshes, Animator).
// Used by any character placed in a model (bricktron, minitron, corruptron…, since 1.8.0) to set its bones; the game's
// animations play on it in the held-object mode (1.13.0, before: the back tools). The Animator stays off outside clip
// playback: nothing overwrites the bones during editing.
using System;
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;
using UnityEngine.Experimental.Director;

namespace CastleStoryFix.Atelier
{
    class Rig
    {
        public GameObject Root;
        public Animator Anim;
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

        // Skeleton of any character (factory template tmpl), with no message in the log if all goes well.
        public static Rig BuildFor(GameObject tmpl, Transform parent, int layer)
        {
            var rig = new Rig();
            try
            {
                if (tmpl == null) throw new Exception("template not found");
                rig.Make(tmpl, parent, layer);
            }
            catch (Exception e)
            {
                rig.Error = e.Message;
                AtelierPlugin.Log.LogWarning("Workshop: skeleton of " + (tmpl != null ? tmpl.name : "?") + " failed, character placed without its bones\n" + e);
                if (rig.Root != null) UnityEngine.Object.Destroy(rig.Root);
                rig.Root = null;
            }
            return rig;
        }

        void Make(GameObject tmpl, Transform parent, int layer)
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

            // rest pose of each copied bone (after re-alignment)
            foreach (var kv in map)
            {
                boneIndex[kv.Value] = bones.Count;
                bones.Add(kv.Value);
                bindPos.Add(kv.Value.localPosition);
                bindRot.Add(kv.Value.localRotation);
                bindScale.Add(kv.Value.localScale);
            }
            ArmatureName = ArmatureRoot() != null ? ArmatureRoot().name : tmpl.name;
        }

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
            if (Root != null) UnityEngine.Object.Destroy(Root);
        }
    }
}
