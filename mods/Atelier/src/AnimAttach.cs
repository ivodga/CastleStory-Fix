// Castle Story Fix - Atelier: in Animation mode, attach a piece or a group to a bricktron bone
// (it follows the bone by itself) and copy / paste the pose of objects.
//
// The attachment is stored in the animation file (attach: "piece:<id>" -> "seat:<id>/<bone>"); the
// model does not change. The keys of an attached piece are in the bone frame; when attaching and
// detaching, the existing keys are converted so that the piece stays exactly at the same place.
using System;
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        // ---------------------------------------------------------------- attachments
        Node BoneByTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return null;
            foreach (Node n in All()) if (n.Bone && n.AnimTarget == target) return n;
            return null;
        }

        Transform HomeOf(Node n) { return n.Parent != null ? n.Parent.Go.transform : root.transform; }

        Transform WantedParent(Node n)
        {
            string to;
            if (anim != null && anim.attach != null && anim.attach.TryGetValue(TargetOf(n), out to))
            {
                Node b = BoneByTarget(to);
                if (b != null && b.Go != null) return b.Go.transform;
            }
            return HomeOf(n);
        }

        // Puts each piece under the parent wanted by anim.attach, in rest pose (for its rest pose).
        void SyncAttach()
        {
            if (!animMode) return;
            var moves = new List<KeyValuePair<Node, Transform>>();
            int lost = 0;
            foreach (Node n in restPose.Keys)
            {
                if (n.Bone || n.Go == null) continue;
                string to;
                if (anim != null && anim.attach != null && anim.attach.TryGetValue(TargetOf(n), out to) && BoneByTarget(to) == null) lost++;
                Transform want = WantedParent(n);
                if (want.IsChildOf(n.Go.transform)) { lost++; continue; } // loop: touch nothing
                if (n.Go.transform.parent != want) moves.Add(new KeyValuePair<Node, Transform>(n, want));
            }
            if (lost > 0) Say(lost + ModLang.T(" accroche(s) à un os introuvable : pièce(s) laissée(s) à leur place, poses fausses tant que l'os manque.", " attachment(s) to a missing bone: piece(s) left in place, wrong poses while the bone is missing."));
            if (moves.Count == 0) return;
            foreach (Rig r in seatRigs) r.Rest();
            foreach (var kv in restPose) SetLocal(kv.Key, kv.Value);
            foreach (var mv in moves)
            {
                mv.Key.Go.transform.SetParent(mv.Value, true);
                mv.Key.Euler = Norm(mv.Key.Go.transform.localEulerAngles);
                restPose[mv.Key] = Cur(mv.Key);
            }
            lastApplyValid = false;
        }

        static void SetLocal(Node n, Pose p)
        {
            if (n.Go == null) return;
            Transform t = n.Go.transform;
            t.localPosition = p.P; t.localRotation = Quaternion.Euler(p.E); t.localScale = p.S; n.Euler = p.E;
        }

        // Attaches (bone not null) or detaches the pieces, converting their keys in all the clips.
        void SetAttach(List<Node> pieces, Node bone)
        {
            Commit();
            BeginChange();
            if (anim.attach == null) anim.attach = new Dictionary<string, string>();
            int keep = clipIdx; float keepT = animTime;
            // 1. world pose of each key, with the current attachment
            var worlds = new Dictionary<Node, List<KeyValuePair<AnimKey, Matrix4x4>>>();
            for (int ci = 0; ci < anim.clips.Count; ci++)
            {
                AnimClip c = anim.clips[ci];
                foreach (Node n in pieces)
                {
                    AnimTrack tr = c.Track(TargetOf(n), false);
                    if (tr == null) continue;
                    List<KeyValuePair<AnimKey, Matrix4x4>> l;
                    if (!worlds.TryGetValue(n, out l)) worlds[n] = l = new List<KeyValuePair<AnimKey, Matrix4x4>>();
                    foreach (AnimKey k in tr.keys)
                    {
                        clipIdx = ci; animTime = k.t; ApplyAnim();
                        l.Add(new KeyValuePair<AnimKey, Matrix4x4>(k, n.Go.transform.localToWorldMatrix));
                    }
                }
            }
            // 2. new attachment (and rest pose in the new frame)
            foreach (Node n in pieces)
            {
                if (bone != null) anim.attach[TargetOf(n)] = bone.AnimTarget;
                else anim.attach.Remove(TargetOf(n));
            }
            SyncAttach();
            // 3. each key expressed in the new parent, at its instant (the parent does not depend on the piece)
            for (int ci = 0; ci < anim.clips.Count; ci++)
            {
                foreach (var kv in worlds)
                {
                    Node n = kv.Key;
                    foreach (var e in kv.Value)
                    {
                        if (!anim.clips[ci].tracks.Exists(t => t.keys.Contains(e.Key))) continue;
                        clipIdx = ci; animTime = e.Key.t; ApplyAnim();
                        Transform par = n.Go.transform.parent;
                        Matrix4x4 local = (par != null ? par.worldToLocalMatrix : Matrix4x4.identity) * e.Value;
                        Vector3 p, s; Quaternion q;
                        Catalog.Decompose(local, out p, out q, out s);
                        e.Key.pos = ModelIO.A(p); e.Key.rot = ModelIO.A(Norm(q.eulerAngles)); e.Key.scale = ModelIO.A(s);
                    }
                }
            }
            if (anim.attach.Count == 0) anim.attach = null;
            objClipboard.Clear(); // poses copied in the old frame
            clipIdx = keep; animTime = keepT;
            animDirty = true;
            animEdits++;
            ApplyAnim();
        }

        void AttachSelection()
        {
            Node bone = null;
            var pieces = new List<Node>();
            foreach (Node n in sel)
            {
                if (n.Bone) { bone = n; continue; }
                if (n.Asset == "Test.Bricktron" || n.Locked) continue;
                pieces.Add(n);
            }
            // not a piece whose parent is also chosen (it already follows)
            pieces.RemoveAll(p => { for (Node a = p.Parent; a != null; a = a.Parent) if (pieces.Contains(a)) return true; return false; });
            if (bone == null || pieces.Count == 0) { Say(ModLang.T("Sélectionne la pièce ou le groupe, puis Ctrl+clic sur l'os (dans la liste).", "Select the piece or the group, then Ctrl+click the bone (in the list).")); return; }
            if (SeatOf(bone) != null) foreach (Node p in pieces) for (Node a = SeatOf(bone); a != null; a = a.Parent) if (a == p) { Say(ModLang.T("Impossible : le bricktron est dans ce groupe.", "Not possible: the bricktron is in this group.")); return; }
            foreach (Node p in pieces)
            {
                if (bone.Go.transform.IsChildOf(p.Go.transform)) { Say(ModLang.T("Impossible : l'os est dans « ", "Not possible: the bone is in \"") + p.Name + ModLang.T(" ».", "\".")); return; }
                if (!Uniform(bone.Go.transform.lossyScale) || (p.Go.transform.parent != null && !Uniform(p.Go.transform.parent.lossyScale)))
                { Say(ModLang.T("Impossible : échelle non uniforme (os ou groupe parent de « ", "Not possible: non-uniform scale (bone or parent group of \"") + p.Name + ModLang.T(" ») ; accroche plutôt le groupe entier, à l'échelle 1.", "\"); attach the whole group instead, at scale 1.")); return; }
            }
            SetAttach(pieces, bone);
            Say(pieces.Count + ModLang.T(" objet(s) accroché(s) à « ", " object(s) attached to \"") + bone.Name + ModLang.T(" » : ils suivent l'os. Clés converties.", "\": they follow the bone. Keys converted.")
                + (IsBanner(animModel) ? "" : ModLang.T(" Attention : le bélier et la baliste ne lisent pas encore les accroches en jeu.", " Warning: the ram and the ballista do not read attachments in game yet.")));
        }

        static bool Uniform(Vector3 v)
        {
            float a = Mathf.Abs(v.x), b = Mathf.Abs(v.y), c = Mathf.Abs(v.z), m = Mathf.Max(a, Mathf.Max(b, c));
            return m < 1e-6f || (Mathf.Abs(a - b) < m * 0.01f && Mathf.Abs(a - c) < m * 0.01f);
        }

        void DetachSelection()
        {
            var pieces = new List<Node>();
            foreach (Node n in sel) if (!n.Bone && AttachedTo(n) != null) pieces.Add(n);
            if (pieces.Count == 0) { Say(ModLang.T("Rien d'accroché dans la sélection.", "Nothing attached in the selection.")); return; }
            SetAttach(pieces, null);
            Say(pieces.Count + ModLang.T(" objet(s) décroché(s).", " object(s) detached."));
        }

        Node AttachedTo(Node n)
        {
            string to;
            return anim != null && anim.attach != null && anim.attach.TryGetValue(TargetOf(n), out to) ? BoneByTarget(to) : null;
        }

        // Properties panel rows (Animation mode).
        void AttachRows(ref float y, float x, float w, Node n)
        {
            if (n.Asset == "Test.Bricktron") return;
            if (n.Bone)
            {
                // active bone (Ctrl+click after the object): attach the selection to this bone
                bool pieces = false, attached = false;
                foreach (Node s in sel) if (!s.Bone && SeatOf(s) == null) { pieces = true; if (AttachedTo(s) != null) attached = true; }
                if (!pieces) { GUI.Label(new Rect(x, y, w, 36), ModLang.T("Pour accrocher un objet à cet os : sélectionne l'objet, puis Ctrl+clic sur l'os.", "To attach an object to this bone: select the object, then Ctrl+click the bone."), sMuted); y += 40; return; }
                if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Accrocher la sélection à cet os", "Attach the selection to this bone"), sBtnOn)) AttachSelection();
                y += 28;
                if (attached) { if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Décrocher la sélection", "Detach the selection"), sBtn)) DetachSelection(); y += 28; }
                return;
            }
            Node b = AttachedTo(n);
            if (!tcAttach.Hit(b != null ? b.Name : null, null, (b != null ? 1 : 0) | (Lang << 1), 0, 0f))
                tcAttach.Text = b != null ? ModLang.T("Accroché à l'os « ", "Attached to bone \"") + b.Name.Replace("os ", "") + ModLang.T(" »", "\"") : ModLang.T("Pas accroché à un os", "Not attached to a bone");
            GUI.Label(new Rect(x, y, w, 18), tcAttach.Text, sMutedLine);
            y += 22;
            bool hasBone = false;
            foreach (Node s in sel) if (s.Bone) { hasBone = true; break; }
            if (GUI.Button(new Rect(x, y, (w - 4) / 2, 24), ModLang.T("Accrocher à l'os", "Attach to bone"), hasBone ? sBtnOn : sBtn)) AttachSelection();
            bool ge = GUI.enabled;
            GUI.enabled = ge && b != null;
            if (GUI.Button(new Rect(x + (w + 4) / 2, y, (w - 4) / 2, 24), ModLang.T("Décrocher", "Detach"), sBtn)) DetachSelection();
            GUI.enabled = ge;
            y += 28;
            GUI.Label(new Rect(x, y, w, 36), ModLang.T("Sélectionne l'objet, Ctrl+clic sur l'os dans la liste, puis « Accrocher ».", "Select the object, Ctrl+click the bone in the list, then \"Attach\"."), sMuted);
            y += 40;
        }

        // ---------------------------------------------------------------- copy / paste the pose of objects
        readonly Dictionary<Node, Pose> objClipboard = new Dictionary<Node, Pose>();

        // Selected pieces and groups (except bricktrons and bones): their pose at the current instant.
        int CopyObjects()
        {
            objClipboard.Clear();
            foreach (Node n in sel)
            {
                if (n.Bone || n.Locked || SeatOf(n) != null || n.Go == null || !restPose.ContainsKey(n)) continue;
                objClipboard[n] = Cur(n);
            }
            return objClipboard.Count;
        }

        // Pastes the copied poses back onto the same objects, at the current instant (one key each).
        int PasteObjects()
        {
            AnimClip c = Clip;
            if (c == null || objClipboard.Count == 0) return 0;
            int count = 0;
            foreach (var kv in objClipboard)
            {
                Node n = kv.Key;
                if (n.Go == null || !restPose.ContainsKey(n)) continue;
                SetLocal(n, kv.Value);
                c.Track(TargetOf(n), true).Set(animTime, kv.Value.P, kv.Value.E, kv.Value.S);
                count++;
            }
            return count;
        }
    }
}
