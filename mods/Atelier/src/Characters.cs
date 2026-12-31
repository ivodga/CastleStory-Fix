// Castle Story Fix - Atelier: characters (bricktron, minitron, corruptron, biftron, magitron, crawler…) placed with
// their skeleton. The character piece keeps its key ("Test.Bricktron"…, recognised by the mods); its visual is
// an animatable copy (animated meshes + bones, Rig) and each bone is a settable node of the structure, child of the
// piece, in the skeleton hierarchy. Bones are not pieces of the file: the character piece keeps
// their offsets from the rest pose ("bones", by bone path) and a piece attached to a bone keeps its path
// ("bone"). The character's Animator stays off: the bones keep the modified rest pose.
using System;
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        int nextBoneId = -1; // bones: negative numbers, never written to the file

        // Character skeleton under vis; false if impossible (the former fixed visual is then placed).
        bool BuildChar(Node n, Transform vis)
        {
            GameObject tmpl = ModelAssets.Template(n.Asset);
            if (tmpl == null) return false;
            Rig r = Rig.BuildFor(tmpl, vis, L);
            if (r.Error != null || r.Root == null) return false;
            n.CharRig = r;
            try { r.InitAccessories(n.Asset); } catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: separable pieces of " + n.Asset + " ignored\n" + e); }
            n.BoneList = new List<Node>();
            var map = new Dictionary<Transform, Node>();
            foreach (Transform b in r.Skeleton())
            {
                Node par;
                if (b.parent == null || !map.TryGetValue(b.parent, out par)) par = n;
                var bn = new Node { Id = nextBoneId--, Name = BoneLabel(b.name, r.ArmatureName), Parent = par, Go = b.gameObject, Bone = true, BonePath = r.PathOf(b), Char = n, Open = false };
                bn.Euler = Norm(b.localEulerAngles);
                par.Kids.Add(bn);
                n.BoneList.Add(bn);
                map[b] = bn;
            }
            n.Open = false;
            ApplyDetached(n);
            return true;
        }

        // ---------------------------------------------------------------- readable names
        static readonly Dictionary<string, string> BoneWords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Pelvis", "Bassin" }, { "Thigh", "Cuisse" }, { "Calf", "Mollet" }, { "Foot", "Pied" }, { "Toe", "Orteil" }, { "Toe0", "Orteil" },
            { "Spine", "Dos" }, { "Spine1", "Dos 2" }, { "Spine2", "Dos 3" }, { "Neck", "Cou" }, { "Head", "Tête" },
            { "Clavicle", "Épaule" }, { "UpperArm", "Bras" }, { "Forearm", "Avant-bras" }, { "Hand", "Main" },
            { "Finger", "Doigt" }, { "Finger0", "Doigt 1" }, { "Finger1", "Doigt 2" }, { "Finger2", "Doigt 3" },
            { "Index", "Index" }, { "Thumb", "Pouce" }, { "Up", "haut" }, { "Down", "bas" }, { "In", "intérieur" }, { "Out", "extérieur" },
            { "FrontGrip", "Prise avant (objet tenu)" }
        };
        static readonly Dictionary<string, string> BoneWordsEn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Pelvis", "Pelvis" }, { "Thigh", "Thigh" }, { "Calf", "Calf" }, { "Foot", "Foot" }, { "Toe", "Toe" }, { "Toe0", "Toe" },
            { "Spine", "Back" }, { "Spine1", "Back 2" }, { "Spine2", "Back 3" }, { "Neck", "Neck" }, { "Head", "Head" },
            { "Clavicle", "Shoulder" }, { "UpperArm", "Upper arm" }, { "Forearm", "Forearm" }, { "Hand", "Hand" },
            { "Finger", "Finger" }, { "Finger0", "Finger 1" }, { "Finger1", "Finger 2" }, { "Finger2", "Finger 3" },
            { "Index", "Index" }, { "Thumb", "Thumb" }, { "Up", "up" }, { "Down", "down" }, { "In", "inside" }, { "Out", "outside" },
            { "FrontGrip", "Front grip (held object)" }
        };

        // "Bricktron L UpperArm" → "Bras gauche" / "Left Upper arm"; unknown word: kept as is.
        static string BoneLabel(string raw, string armature)
        {
            string[] w = (raw ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int i = w.Length > 1 && armature != null && string.Equals(w[0], armature, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            bool fr = ModLang.French;
            var words = fr ? BoneWords : BoneWordsEn;
            string side = null;
            var parts = new List<string>();
            for (; i < w.Length; i++)
            {
                if (w[i] == "L") { side = fr ? "gauche" : "Left"; continue; }
                if (w[i] == "R") { side = fr ? "droite" : "Right"; continue; }
                string t;
                parts.Add(words.TryGetValue(w[i], out t) ? t : w[i]);
            }
            // French: side after ("Bras gauche"); English: before ("Left Upper arm")
            if (side != null) { if (fr) parts.Add(side); else parts.Insert(0, side); }
            return parts.Count > 0 ? string.Join(" ", parts.ToArray()) : raw;
        }

        // ---------------------------------------------------------------- access
        // Character of a node: itself, or that of the bone.
        static Node CharOf(Node n)
        {
            if (n == null) return null;
            if (n.Bone) return n.Char;
            return n.CharRig != null ? n : null;
        }

        static Node FindBone(Node ch, string path)
        {
            if (ch == null || ch.BoneList == null || string.IsNullOrEmpty(path)) return null;
            for (int i = 0; i < ch.BoneList.Count; i++) if (ch.BoneList[i].BonePath == path) return ch.BoneList[i];
            return null;
        }

        // Piece stored (at any level) under a bone, stopping at top.
        static bool UnderBone(Node n, Node top)
        {
            for (Node p = n.Parent; p != null && p != top; p = p.Parent) if (p.Bone) return true;
            return false;
        }

        // First-level selection without the bones (they are not deleted, copied or grouped).
        List<Node> TopParts(string why)
        {
            List<Node> top = TopSel();
            int before = top.Count;
            top.RemoveAll(x => x.Bone);
            if (before > 0 && top.Count == 0 && why != null) Say(why);
            return top;
        }

        // ---------------------------------------------------------------- bone overrides (file)
        void ApplyBones(Node ch, Dictionary<string, BoneDto> d)
        {
            if (ch == null || d == null) return;
            if (ch.BoneList == null) { ch.LostBones = new Dictionary<string, BoneDto>(d); return; }
            foreach (var kv in d)
            {
                Node b = FindBone(ch, kv.Key);
                if (b == null)
                {
                    // bone unknown to this skeleton: kept as is for the next save
                    if (ch.LostBones == null) ch.LostBones = new Dictionary<string, BoneDto>();
                    ch.LostBones[kv.Key] = kv.Value;
                    continue;
                }
                Vector3 p0, s0; Quaternion r0;
                if (!ch.CharRig.RestOf(b.Go.transform, out p0, out r0, out s0)) continue;
                BonePose.Apply(b.Go.transform, p0, r0, s0, kv.Value);
                b.Euler = Norm(b.Go.transform.localEulerAngles);
            }
        }

        // Offsets of the bones from their rest pose (null: none).
        static Dictionary<string, BoneDto> BoneOverrides(Node ch)
        {
            Dictionary<string, BoneDto> d = null;
            if (ch.LostBones != null) d = new Dictionary<string, BoneDto>(ch.LostBones);
            if (ch.BoneList == null || ch.CharRig == null) return d;
            foreach (Node b in ch.BoneList)
            {
                Vector3 p0, s0; Quaternion r0;
                if (b.Go == null || !ch.CharRig.RestOf(b.Go.transform, out p0, out r0, out s0)) continue;
                BoneDto o = BonePose.Diff(b.Go.transform, p0, r0, s0);
                if (o == null) continue;
                if (d == null) d = new Dictionary<string, BoneDto>();
                d[b.BonePath] = o;
            }
            return d;
        }

        // Number of bones moved from their rest pose (shown every frame: no allocation, same thresholds as writing).
        static int ChangedBones(Node ch)
        {
            int c = 0;
            if (ch.BoneList == null || ch.CharRig == null) return 0;
            for (int i = 0; i < ch.BoneList.Count; i++)
            {
                Node b = ch.BoneList[i];
                Vector3 p0, s0; Quaternion r0;
                if (b.Go == null || !ch.CharRig.RestOf(b.Go.transform, out p0, out r0, out s0)) continue;
                Transform t = b.Go.transform;
                Vector3 dp = t.localPosition - p0, ls = t.localScale;
                Vector3 de = Norm((Quaternion.Inverse(r0) * t.localRotation).eulerAngles);
                bool moved = Mathf.Abs(dp.x) >= 0.00005f || Mathf.Abs(dp.y) >= 0.00005f || Mathf.Abs(dp.z) >= 0.00005f;
                bool turned = de.x != 0f || de.y != 0f || de.z != 0f;
                bool scaled = Mathf.Abs(Ratio(ls.x, s0.x) - 1f) >= 0.00005f || Mathf.Abs(Ratio(ls.y, s0.y) - 1f) >= 0.00005f || Mathf.Abs(Ratio(ls.z, s0.z) - 1f) >= 0.00005f;
                if (moved || turned || scaled) c++;
            }
            return c;
        }

        // File piece for node n (not a bone). top: head piece of a copy (pose seen from the model, without a parent).
        PartDto Dto(Node n, bool top)
        {
            Transform t = n.Go.transform;
            var p = new PartDto
            {
                id = n.Id,
                parent = top || n.Parent == null ? 0 : (n.Parent.Bone ? (n.Parent.Char != null ? n.Parent.Char.Id : 0) : n.Parent.Id),
                bone = !top && n.Parent != null && n.Parent.Bone && n.Parent.Char != null ? n.Parent.BonePath : null,
                name = n.Name,
                asset = n.Asset,
                pivot = n.Pivot,
                mirror = n.Mirror,
                hidden = n.Hidden,
                material = string.IsNullOrEmpty(n.Mat) ? null : n.Mat,
                color = string.IsNullOrEmpty(n.Col) ? null : n.Col,
                bones = n.CharRig != null || n.LostBones != null ? BoneOverrides(n) : null,
                detached = n.Detached != null && n.Detached.Count > 0 ? new List<string>(n.Detached) : null
            };
            if (top)
            {
                // pose seen from the model (the piece may be stored in a group or attached to a bone)
                Transform r = root.transform;
                p.pos = ModelIO.A(r.InverseTransformPoint(t.position));
                p.rot = ModelIO.A(Norm((Quaternion.Inverse(r.rotation) * t.rotation).eulerAngles));
                Vector3 ls = t.lossyScale, rs = r.lossyScale;
                p.scale = ModelIO.A(new Vector3(ls.x / rs.x, ls.y / rs.y, ls.z / rs.z));
            }
            else
            {
                p.pos = ModelIO.A(t.localPosition);
                p.rot = ModelIO.A(n.Euler);
                p.scale = ModelIO.A(t.localScale);
            }
            return p;
        }

        // Real parent of a read piece: the "bone" bone of the character par, if it exists (otherwise the character itself).
        Node AttachTarget(Node par, string bone, ref int lost)
        {
            if (par == null || string.IsNullOrEmpty(bone)) return par;
            Node b = FindBone(par, bone);
            if (b != null) return b;
            lost++;
            return par;
        }

        // Copy: same bone settings, same pieces attached to the bones.
        void CloneBones(Node src, Node dst)
        {
            if (src.LostBones != null) dst.LostBones = new Dictionary<string, BoneDto>(src.LostBones);
            if (src.BoneList == null) return;
            foreach (Node b in src.BoneList)
            {
                Node d = FindBone(dst, b.BonePath);
                if (d != null)
                {
                    Transform a = b.Go.transform, c = d.Go.transform;
                    c.localPosition = a.localPosition;
                    c.localRotation = a.localRotation;
                    c.localScale = a.localScale;
                    d.Euler = b.Euler;
                }
                foreach (Node k in new List<Node>(b.Kids)) if (!k.Bone) Clone(k, d ?? dst);
            }
        }

        // ---------------------------------------------------------------- back to rest
        void ResetBone(Node b, bool withChildren)
        {
            Node ch = b.Char;
            if (ch == null || ch.CharRig == null) return;
            foreach (Node k in withChildren ? Subtree(b) : new List<Node> { b })
            {
                if (!k.Bone) continue;
                Vector3 p0, s0; Quaternion r0;
                if (!ch.CharRig.RestOf(k.Go.transform, out p0, out r0, out s0)) continue;
                BonePose.Apply(k.Go.transform, p0, r0, s0, null);
                k.Euler = Norm(k.Go.transform.localEulerAngles);
            }
        }

        // ---------------------------------------------------------------- view: bone markers
        // Characters whose bones are shown: those of the selection (character piece or one of its bones).
        bool Shown(Node ch, int upTo)
        {
            for (int i = 0; i < upTo; i++) if (CharOf(sel[i]) == ch) return true;
            return false;
        }

        // Draws the bones (GL.LINES already open, material on top of everything): in Animation mode those of all the
        // animated bricktrons, otherwise those of the characters of the selection.
        void DrawBones()
        {
            if (animMode)
            {
                foreach (Node seat in seatRigOf.Keys) DrawCharBones(seat);
                return;
            }
            for (int i = 0; i < sel.Count; i++)
            {
                Node ch = CharOf(sel[i]);
                if (ch != null && !Shown(ch, i)) DrawCharBones(ch);
            }
        }

        void DrawCharBones(Node ch)
        {
            if (ch == null || ch.BoneList == null || ch.Go == null || !ch.Go.activeInHierarchy) return;
            {
                for (int j = 0; j < ch.BoneList.Count; j++)
                {
                    Node b = ch.BoneList[j];
                    if (b.Go == null) continue;
                    Transform t = b.Go.transform;
                    Vector3 p = t.position;
                    bool s = sel.Contains(b);
                    if (b.Parent != null && b.Parent.Bone && b.Parent.Go != null)
                    {
                        GL.Color(new Color(1f, 0.85f, 0.35f, s ? 0.9f : 0.45f));
                        GL.Vertex(b.Parent.Go.transform.position);
                        GL.Vertex(p);
                    }
                    float k = GizmoSize(p) * 0.05f;
                    GL.Color(s ? new Color(1f, 0.85f, 0.2f, 1f) : new Color(1f, 1f, 1f, 0.75f));
                    Vector3 r = cam.transform.right * k, u = cam.transform.up * k;
                    GL.Vertex(p - r); GL.Vertex(p + r);
                    GL.Vertex(p - u); GL.Vertex(p + u);
                }
            }
        }

        // Shown bone nearest to the screen point (9 px), null otherwise.
        Node PickBone(Vector2 mp)
        {
            Node best = null;
            float bd = 9f * ui;
            if (animMode) { foreach (Node seat in seatRigOf.Keys) PickCharBone(seat, mp, ref best, ref bd); return best; }
            for (int i = 0; i < sel.Count; i++)
            {
                Node ch = CharOf(sel[i]);
                if (ch != null && !Shown(ch, i)) PickCharBone(ch, mp, ref best, ref bd);
            }
            return best;
        }

        void PickCharBone(Node ch, Vector2 mp, ref Node best, ref float bd)
        {
            if (ch == null || ch.BoneList == null || ch.Go == null || !ch.Go.activeInHierarchy) return;
            foreach (Node b in ch.BoneList)
            {
                if (b.Go == null || (animMode && b.AnimTarget == null)) continue;
                Vector3 s = cam.WorldToScreenPoint(b.Go.transform.position);
                if (s.z <= 0) continue;
                float d = (new Vector2(s.x, s.y) - mp).magnitude;
                if (d < bd) { bd = d; best = b; }
            }
        }

        static void CharBounds(Node n, ref Bounds b, ref bool any)
        {
            if (n.CharRig == null) return;
            foreach (Renderer r in n.CharRig.Renderers)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
        }

        // ---------------------------------------------------------------- Properties panel
        // Bone (Model mode): offsets from the rest pose.
        void BoneProps(ref float y, float x, float w, Node n)
        {
            Transform t = n.Go.transform;
            Vector3 p0, s0; Quaternion r0;
            if (n.Char == null || n.Char.CharRig == null || !n.Char.CharRig.RestOf(t, out p0, out r0, out s0))
            {
                GUI.Label(new Rect(x, y, w, 20), ModLang.T("Os sans pose de repos connue.", "Bone without a known rest pose."), sMuted);
                return;
            }
            Vector3 dp = Vec3Row(ref y, x, w, ModLang.T("Décalage (par rapport au repos)", "Offset (from rest)"), "p", t.localPosition - p0, 0.005f, stepPos);
            if (dp != t.localPosition - p0) { t.localPosition = p0 + dp; }
            if (!n.RelValid || n.RelQ != t.localRotation)
            {
                n.RelEuler = Norm((Quaternion.Inverse(r0) * t.localRotation).eulerAngles);
                n.RelQ = t.localRotation;
                n.RelValid = true;
            }
            Vector3 e = Vec3Row(ref y, x, w, ModLang.T("Rotation (par rapport au repos)", "Rotation (from rest)"), "r", n.RelEuler, 0.5f, stepRot);
            if (e != n.RelEuler)
            {
                t.localRotation = r0 * Quaternion.Euler(e);
                n.RelEuler = e;
                n.RelQ = t.localRotation;
                n.Euler = Norm(t.localEulerAngles);
            }
            Vector3 ls = t.localScale;
            Vector3 f = new Vector3(Ratio(ls.x, s0.x), Ratio(ls.y, s0.y), Ratio(ls.z, s0.z));
            Vector3 nf = Vec3Row(ref y, x, w, ModLang.T("Échelle (×, suivie par les os enfants)", "Scale (×, followed by the child bones)"), "s", f, 0.01f, stepScale);
            if (nf != f) t.localScale = Vector3.Scale(s0, nf);
            y += 4;
            float bw = (w - 4) / 2;
            if (GUI.Button(new Rect(x, y, bw, 24), ModLang.T("Repos (cet os)", "Rest (this bone)"), sBtn)) { BeginChange(); ResetBone(n, false); }
            if (GUI.Button(new Rect(x + bw + 4, y, bw, 24), ModLang.T("Repos (+ enfants)", "Rest (+ children)"), sBtn)) { BeginChange(); ResetBone(n, true); }
            y += 30;
            GUI.Label(new Rect(x, y, w, 64), ModLang.T("L'échelle d'un os étire aussi ses enfants (allonger un bras : échelle de « Bras » sur son axe, poignée Échelle en Local). Pour accrocher un objet : sélectionne l'os, puis clique l'objet dans le catalogue.", "A bone's scale also stretches its children (lengthen an arm: scale of \"Upper arm\" on its axis, Scale handle in Local). To attach an object: select the bone, then click the object in the catalogue."), sMuted);
        }

        static float Ratio(float a, float b) { return Mathf.Abs(b) < 1e-6f ? 1f : a / b; }

        // Character piece: number of bones set, back to rest.
        void CharRows(ref float y, float x, float w, Node n)
        {
            int changed = ChangedBones(n);
            if (!tcChar.Hit(null, null, n.BoneList.Count, changed * 2 + Lang, 0f))
                tcChar.Text = ModLang.T("Personnage : ", "Character: ") + n.BoneList.Count + ModLang.T(" os", " bones") + (changed > 0 ? ", " + changed + ModLang.T(" réglé(s)", " set") : "") + ModLang.T(". Ouvre-le dans la structure ou clique un repère d'os dans la vue.", ". Open it in the structure or click a bone marker in the view.");
            GUI.Label(new Rect(x, y, w, 34), tcChar.Text, sMuted);
            y += 36;
            bool ge = GUI.enabled;
            GUI.enabled = ge && (changed > 0 || n.LostBones != null);
            if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Remettre tous les os au repos", "Put all the bones back to rest"), sBtn))
            {
                BeginChange();
                foreach (Node b in n.BoneList) ResetBone(b, false);
                n.LostBones = null;
            }
            GUI.enabled = ge;
            y += 30;
        }

        // ================================================================ separate pieces (Atelier 1.8.1)
        // A character with several animated meshes (the Magitron and its back crystal) may not draw the
        // secondary ones ("detached" in the file, Manager 1.11.1); each one then becomes an "Object#piece" piece
        // attached to a bone: movable, rotatable, scalable, own look, deletable. Its frame is
        // that of the piece (like any "Object#…") and it stays animated by the character's bones: animated render on a
        // copy of the mesh, bind pose of bone i = inverse(Rest_i) · Rest_A · G (A = carrying bone, G = piece
        // in the frame of A), recomputed only when G changes. At rest, it is exactly at the place of the
        // fixed piece; outside a character bone, the piece stays a fixed piece (as in 1.7.0).
        // Old files: without "detached", the body draws everything (identical); character Properties:
        // "Separate".

        readonly List<Node> skinParts = new List<Node>();          // "Object#piece" pieces of animated meshes
        static readonly List<VisualPiece> skinSrc = new List<VisualPiece>();

        void SetDetached(Node n, List<string> d)
        {
            n.Detached = d != null && d.Count > 0 ? new List<string>(d) : null;
            ApplyDetached(n);
        }

        // Body renderers: the separated pieces are not drawn.
        static void ApplyDetached(Node n)
        {
            try
            {
                Rig r = n.CharRig;
                if (r == null) return;
                for (int i = 0; i < r.Renderers.Count && i < r.RendererIds.Count; i++)
                    if (r.Renderers[i] != null) r.Renderers[i].enabled = n.Detached == null || !n.Detached.Contains(r.RendererIds[i]);
            }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: separated pieces not applied\n" + e); }
        }

        void DropSkin(Node n)
        {
            if (n.SkinMesh != null) Destroy(n.SkinMesh);
            n.SkinMesh = null; n.Skin = null; n.SkinRestInv = null; n.SkinBp = null; n.SkinAttach = null;
        }

        // Nearest character bone above the piece (null: none).
        static Node AttachBoneOf(Node n)
        {
            for (Node p = n.Parent; p != null; p = p.Parent)
                if (p.Bone) return p.Char != null && p.Char.CharRig != null && p.Go != null ? p : null;
            return null;
        }

        // Fixed visual of a placed animated mesh piece: animated if it is attached to a character bone.
        void SkinPieceBuilt(Node n)
        {
            if (!skinParts.Contains(n)) skinParts.Add(n);
            n.SkinAttach = AttachBoneOf(n);
            if (n.SkinAttach == null) return;
            try { if (!BindSkin(n, n.SkinAttach)) DropSkinKeepTarget(n); }
            catch (Exception e)
            {
                AtelierPlugin.Log.LogWarning("Workshop: " + n.Asset + " kept fixed\n" + e);
                DropSkinKeepTarget(n);
            }
        }

        void DropSkinKeepTarget(Node n) { Node a = n.SkinAttach; DropSkin(n); n.SkinAttach = a; }

        bool BindSkin(Node n, Node a)
        {
            if (n.Visuals.Count != 1 || n.Visuals[0] == null) return false;
            skinSrc.Clear();
            GameObject tmpl = ModelAssets.Resolve(n.Asset, AssetFilter.Atelier, skinSrc);
            var src = tmpl != null && skinSrc.Count == 1 ? skinSrc[0].Renderer as SkinnedMeshRenderer : null;
            skinSrc.Clear();
            if (src == null || src.sharedMesh == null) return false;
            Node ch = a.Char;
            Rig rig = ch.CharRig;
            Matrix4x4 ra;
            if (!rig.RestInRoot(a.Go.transform, out ra)) return false;
            Transform[] sb = src.bones;
            var tb = new Transform[sb.Length];
            var inv = new Matrix4x4[sb.Length];
            for (int i = 0; i < sb.Length; i++)
            {
                Transform t = a.Go.transform;
                if (sb[i] != null)
                {
                    string path = sb[i].name;
                    for (Transform x = sb[i].parent; x != null && x != tmpl.transform; x = x.parent) path = x.name + "/" + path;
                    Node b = FindBone(ch, path);
                    if (b == null || b.Go == null) return false;   // other skeleton: fixed piece
                    t = b.Go.transform;
                }
                Matrix4x4 m;
                if (!rig.RestInRoot(t, out m)) return false;
                tb[i] = t;
                inv[i] = m.inverse;
            }
            MeshFilter mf = n.Visuals[0];
            var mr = mf.GetComponent<MeshRenderer>();
            Material[] mats = mr != null ? mr.sharedMaterials : src.sharedMaterials;
            Mesh copy = Instantiate(src.sharedMesh);
            copy.name = src.sharedMesh.name;
            if (mr != null) DestroyImmediate(mr);
            var smr = mf.gameObject.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = copy;
            smr.bones = tb;
            smr.rootBone = a.Go.transform;
            smr.updateWhenOffscreen = true;
            smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            smr.receiveShadows = false;
            smr.sharedMaterials = mats;
            n.Skin = smr; n.SkinMesh = copy; n.SkinRestInv = inv; n.SkinBp = new Matrix4x4[inv.Length]; n.SkinRestA = ra;
            UpdateSkin(n, true);
            return true;
        }

        // Bind poses according to the place of the piece in the frame of the carrying bone (no allocation).
        static void UpdateSkin(Node n, bool force)
        {
            Matrix4x4 g = n.SkinAttach.Go.transform.worldToLocalMatrix * n.Skin.transform.localToWorldMatrix;
            if (!force)
            {
                bool same = true;
                for (int i = 0; i < 16; i++) if (Mathf.Abs(g[i] - n.SkinG[i]) > 1e-6f) { same = false; break; }
                if (same) return;
            }
            n.SkinG = g;
            Matrix4x4 ag = n.SkinRestA * g;
            for (int i = 0; i < n.SkinBp.Length; i++) n.SkinBp[i] = n.SkinRestInv[i] * ag;
            n.SkinMesh.bindposes = n.SkinBp;
        }

        // Each frame: deleted pieces forgotten, piece moved to another bone redone, bind poses followed.
        void SkinTick()
        {
            for (int i = skinParts.Count - 1; i >= 0; i--)
            {
                Node n = skinParts[i];
                try
                {
                    if (n == null || n.Go == null || !byId.ContainsKey(n.Id) || byId[n.Id] != n)
                    {
                        if (n != null && n.Go == null) DropSkin(n);
                        if (n == null || n.Go == null) skinParts.RemoveAt(i);
                        continue;
                    }
                    Node a = AttachBoneOf(n);
                    if (a != n.SkinAttach) { BuildVisual(n); continue; }
                    if (n.Skin != null && n.SkinAttach != null && n.SkinAttach.Go != null && n.Go.activeInHierarchy) UpdateSkin(n, false);
                }
                catch (Exception e)
                {
                    AtelierPlugin.Log.LogWarning("Workshop: animated piece " + (n != null ? n.Asset : "?") + " kept fixed\n" + e);
                    try { if (n != null) { DropSkin(n); skinParts.RemoveAt(i); } } catch { }
                }
            }
        }

        // Character added from the catalogue: its secondary pieces are separate pieces.
        void SplitNewChar(Node ch)
        {
            if (ch.CharRig == null) return;
            for (int j = 0; j < ch.CharRig.Secondary.Count; j++)
            {
                try { SeparateAccessory(ch, j); }
                catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: " + ch.CharRig.AccKeys[j] + " left on the body\n" + e); }
            }
        }

        // Secondary piece j of the character: no longer drawn by the body, separate piece attached to the bone that carries it
        // the most, at its rest place.
        Node SeparateAccessory(Node ch, int j)
        {
            Rig rig = ch.CharRig;
            int k = rig.Secondary[j];
            string id = rig.RendererIds[k], key = rig.AccKeys[j];
            CatEntry e;
            if (!Catalog.TryGet(key, out e) || !e.SkinPiece) throw new Exception("piece " + key + " not found");
            var sm = rig.Renderers[k] as SkinnedMeshRenderer;
            if (sm == null || sm.bones == null || sm.bones.Length == 0) throw new Exception("piece without bones");
            // carrying bone: the one that weighs on the most vertices (the first one otherwise)
            int best = 0;
            try
            {
                BoneWeight[] bw = sm.sharedMesh.boneWeights;
                var cnt = new int[sm.bones.Length];
                for (int i = 0; i < bw.Length; i++)
                {
                    int b = bw[i].weight0 >= bw[i].weight1 ? bw[i].boneIndex0 : bw[i].boneIndex1;
                    if (b >= 0 && b < cnt.Length) cnt[b]++;
                }
                for (int i = 1; i < cnt.Length; i++) if (cnt[i] > cnt[best]) best = i;
            }
            catch { best = 0; }
            Node a = sm.bones[best] != null ? FindBone(ch, rig.PathOf(sm.bones[best])) : null;
            if (a == null) a = ch.BoneList != null && ch.BoneList.Count > 0 ? ch.BoneList[0] : null;
            if (a == null) throw new Exception("carrying bone not found");
            Matrix4x4 ra, rm;
            if (!rig.RestInRoot(a.Go.transform, out ra) || !rig.RestInRoot(sm.transform, out rm)) throw new Exception("unknown rest pose");
            if (ch.Detached == null) ch.Detached = new List<string>();
            if (!ch.Detached.Contains(id)) ch.Detached.Add(id);
            ApplyDetached(ch);
            Node p = NewNode(rig.AccNames[j], key, a);
            Vector3 pos, sc; Quaternion rot;
            Catalog.Decompose(ra.inverse * rm, out pos, out rot, out sc);
            Transform t = p.Go.transform;
            t.localPosition = pos;
            t.localRotation = rot;
            p.Euler = Norm(t.localEulerAngles);
            t.localEulerAngles = p.Euler;
            t.localScale = new Vector3(Mathf.Abs(sc.x), sc.y, sc.z);
            if (sc.x < 0) SetMirror(p, true);
            return p;
        }

        static bool HasPiece(Node n, string key)
        {
            for (int i = 0; i < n.Kids.Count; i++)
            {
                Node k = n.Kids[i];
                if (k.Asset == key || HasPiece(k, key)) return true;
            }
            return false;
        }

        // Properties of a character: separate a secondary piece still on the body, or put back its deleted
        // piece (no allocation: labels made at setup).
        void AccRows(ref float y, float x, float w, Node n)
        {
            Rig r = n.CharRig;
            for (int j = 0; j < r.Secondary.Count; j++)
            {
                bool det = n.Detached != null && n.Detached.Contains(r.RendererIds[r.Secondary[j]]);
                if (det && HasPiece(n, r.AccKeys[j])) continue;
                if (GUI.Button(new Rect(x, y, w, 24), det ? r.AddLabels[j] : r.SepLabels[j], sBtn))
                {
                    if (RigBlocked()) return;
                    BeginChange();
                    try { Select(SeparateAccessory(n, j), false); }
                    catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: separation failed\n" + e); Say(ModLang.T("Séparation impossible (voir le journal).", "Separation failed (see the log).")); }
                }
                y += 30;
            }
        }
    }
}
