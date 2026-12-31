// Castle Story Fix - Atelier: Animation mode, the editing itself. A clip is chosen, you move along the timeline and
// move the pieces or the character bones: each change becomes a keyframe.
// 1.13.0: what is animated comes from a template (AnimTemplateMode.cs: picker, scene, expected clips), the checks from
// AnimRules.cs, the transition preview from AnimPreview.cs. Copy / paste: three actions only, a key (Ctrl+C / Ctrl+V),
// a bone (Ctrl+Shift+C / Ctrl+Shift+V), a pose (Ctrl+Alt+C / Ctrl+Alt+V).
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        const float TimeH = 92;
        bool animMode, animPlaying, animDirty;
        AnimFile anim;
        int clipIdx;
        float animTime;
        string animModel;            // file name of the animations (template file, or the free model's name)
        Vector2 animScroll, animPanelScroll;
        float animPanelH = 600;
        // rest pose and last applied pose of each animatable piece
        readonly Dictionary<Node, Pose> restPose = new Dictionary<Node, Pose>();
        readonly Dictionary<Node, Pose> applied = new Dictionary<Node, Pose>();
        bool timeDrag, keyDragging;
        float keyDragFrom, keyDragTo;
        string newClipName = "";

        // Q: local rotation read back after applying (only used to see whether the pose was touched)
        struct Pose { public Vector3 P, E, S; public Quaternion Q; public bool HasQ; }

        // ---- "dirty" flag of ApplyAnim (AnimTick): the pose is only applied again if something may have
        // changed it (instant, clip, keys, or a piece touched since the last application)
        int animEdits;              // incremented on each possible change of the keys
        int lastApplyEdits = -1;
        AnimFile lastApplyFile;
        AnimClip lastApplyClip;
        int lastApplyClipIdx = -1;
        float lastApplyTime = float.NaN;
        bool lastApplySmooth;
        bool lastApplyValid;
        readonly Dictionary<string, AnimTrack> trackIndex = new Dictionary<string, AnimTrack>();
        readonly List<float> keyTimes = new List<float>();
        readonly List<AnimTrack> shownBuf = new List<AnimTrack>();

        AnimClip Clip { get { return anim != null && clipIdx >= 0 && clipIdx < anim.clips.Count ? anim.clips[clipIdx] : null; } }

        // "piece:<id>" cached in the node (redone if the id changes)
        static string TargetOf(Node n)
        {
            if (n.AnimTarget != null) return n.AnimTarget;
            if (n.PieceTarget == null || n.PieceTargetId != n.Id) { n.PieceTarget = "piece:" + n.Id; n.PieceTargetId = n.Id; }
            return n.PieceTarget;
        }

        bool Busy { get { return socketMode || animMode; } }

        void SaveAnim()
        {
            if (anim == null) return;
            try
            {
                anim.model = AnimFileModel();
                string path = AnimFile.PathFor(animModel);
                WriteSafe(path, anim.ToJson(animTemplate)); // a template's file becomes version 2 here, never on open
                if (animTemplate != null) { anim.template = animTemplate.Id; anim.templateVersion = animTemplate.Version; anim.version = AnimDoc.CurrentVersion; AnimLibrary.Invalidate(animTemplate.Id); }
                animDirty = false;
                Say(ModLang.T("Animations enregistrées : ", "Animations saved: ") + "BepInEx\\CSF_Modeles\\" + ModelIO.Clean(animModel) + ".anim.json" + ModLang.T(" (relues en jeu sous 2 s)", " (read back in game within 2 s)"));
            }
            catch (Exception e) { Say(ModLang.T("Enregistrement impossible : ", "Saving failed: ") + e.Message); }
        }

        // "model" written in the file: the template's scene model (or its file), else the free model's name
        string AnimFileModel()
        {
            if (animTemplate == null) return animModel;
            return !string.IsNullOrEmpty(animTemplate.SceneModel) ? animTemplate.SceneModel : animTemplate.File;
        }

        // ---------------------------------------------------------------- automatic save of the animations
        // Animation mode not saved: the whole file goes to _autosave.<file>.anim.json (same writer as "Save the
        // animations", never the animations' own file) on the autosave timer, when leaving without saving and when the
        // game closes. Written next to it then put in place, so a crash while writing leaves the previous copy whole. The
        // next time this file is animated, a copy newer than it is offered (nothing is overwritten until saved). One copy
        // per file (1.12.2); the single _autosave.anim.json of 1.12.1 is still offered when it belongs to this file. Model
        // names cannot start with "_" (Save), so these names never clash with a model's own files.
        internal const string LegacyAnimAutosaveName = "_autosave.anim.json";
        static string AnimAutosaveName(string file) { return "_autosave." + ModelIO.Clean(file ?? "") + ".anim.json"; }
        readonly Dictionary<string, DateTime> declinedAutosave = new Dictionary<string, DateTime>();

        void AutosaveAnim()
        {
            if (anim == null) return;
            try
            {
                anim.model = AnimFileModel();
                WriteSafe(Path.Combine(ModelIO.Dir, AnimAutosaveName(animModel)), anim.ToJson(animTemplate));
            }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: animation autosave failed (" + e.Message + ")"); }
        }

        static void WriteSafe(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            if (!File.Exists(path)) { File.Move(tmp, path); return; }
            try { File.Replace(tmp, path, null); }
            catch (Exception) { File.Copy(tmp, path, true); File.Delete(tmp); }
        }

        // Is this autosaved file one of the animations open now?
        bool AutosaveBelongs(AnimFile f)
        {
            if (animTemplate != null && f.template == animTemplate.Id) return true;
            string m = ModelIO.Clean(f.model ?? "");
            if (string.Equals(m, ModelIO.Clean(animModel ?? ""), StringComparison.OrdinalIgnoreCase)) return true;
            return animTemplate != null && !string.IsNullOrEmpty(animTemplate.SceneModel) && string.Equals(m, ModelIO.Clean(animTemplate.SceneModel), StringComparison.OrdinalIgnoreCase);
        }

        // A copy of these animations newer than their file: their own copy, else the single copy of 1.12.1 if it is
        // theirs; the newer of the two when both qualify. Null: nothing to offer.
        AnimFile FindAnimAutosave(string filePath, out string found, out DateTime at)
        {
            found = null; at = default(DateTime);
            AnimFile best = null;
            DateTime fileAt = File.Exists(filePath) ? File.GetLastWriteTime(filePath) : DateTime.MinValue;
            string[] names = { AnimAutosaveName(animModel), LegacyAnimAutosaveName };
            foreach (string n in names)
            {
                string ap = Path.Combine(ModelIO.Dir, n);
                if (!File.Exists(ap)) continue;
                DateTime t = File.GetLastWriteTime(ap);
                if (t <= fileAt || (best != null && t <= at)) continue;                        // saved since / older copy
                AnimFile f;
                try { f = AnimFile.Read(ap); }
                catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: animation autosave not read (" + n + ": " + e.Message + ")"); continue; }
                if (!AutosaveBelongs(f)) continue;
                best = f; found = ap; at = t;
            }
            DateTime refused;
            if (best != null && declinedAutosave.TryGetValue(found, out refused) && refused == at) return null;   // already refused this session
            return best;
        }

        void OfferAnimAutosave(string filePath)
        {
            try
            {
                string ap;
                DateTime at;
                AnimFile f = FindAnimAutosave(filePath, out ap, out at);
                if (f == null) return;
                string file = animModel;
                Ask(ModLang.T("Une sauvegarde automatique des animations « ", "An automatic save of the animations \"") + file + ModLang.T(" » (", "\" (") + at.ToString("dd/MM HH:mm")
                    + ModLang.T(") est plus récente que le fichier. La reprendre ?\n(le fichier n'est remplacé que si tu enregistres ; Ctrl+Z revient au fichier)", ") is newer than the file. Restore it?\n(the file is only replaced if you save; Ctrl+Z goes back to the file)"),
                    () =>
                    {
                        if (!animMode || anim == null || animModel != file) return;
                        BeginChange();   // undo: back to the file
                        anim = f;
                        clipIdx = 0;
                        animTime = 0;
                        animPlaying = false;
                        animDirty = true;
                        ClipsChanged();
                        SyncAttach();
                        ApplyAnim();
                        Say(ModLang.T("Animations reprises de la sauvegarde automatique (pas encore enregistrées).", "Animations restored from the automatic save (not saved yet)."));
                    }, null);
                declinedAutosave[ap] = at; // "No": not offered again this session (it is again if a newer copy is written)
            }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: animation autosave not read (" + e.Message + ")"); }
        }

        // ---------------------------------------------------------------- loop
        static Pose Cur(Node n) { Transform t = n.Go.transform; return new Pose { P = t.localPosition, E = n.Euler, S = t.localScale }; }

        static bool Same(Pose a, Pose b)
        {
            // Euler angles compared as they are (they always come from Node.Euler): the game's Quaternion.Angle
            // gives ~0.04° for two identical poses
            return (a.P - b.P).sqrMagnitude < 1e-8f && (a.S - b.S).sqrMagnitude < 1e-8f && (a.E - b.E).sqrMagnitude < 1e-6f;
        }

        // Called at the start of each frame: key for what moved, then clip pose at the current instant.
        void AnimTick()
        {
            if (!animMode || anim == null) return;
            if (previewing) { PreviewTick(); return; }
            AnimClip c = Clip;
            bool editing = dragAxis >= 0 || scrubId != null || EditingPose;
            if (!animPlaying && !editing) FlushKeys();
            if (animPlaying && c != null)
            {
                animTime += Time.unscaledDeltaTime;
                if (animTime > c.length) { if (c.loop) animTime = c.length > 0.01f ? animTime % c.length : 0; else { animTime = c.length; animPlaying = false; } }
            }
            if (!editing && NeedApply()) ApplyAnim();
            if (!editing && !animPlaying) RulesTick();
        }

        // True if ApplyAnim can change something. Otherwise, applying it again would rewrite exactly the same
        // values (same keys, same instant, pieces not touched since).
        bool NeedApply()
        {
            if (!lastApplyValid) return true;
            AnimClip c = Clip;
            if (animEdits != lastApplyEdits || !ReferenceEquals(anim, lastApplyFile) || !ReferenceEquals(c, lastApplyClip) || clipIdx != lastApplyClipIdx) return true;
            if (animTime != lastApplyTime) return true;
            if (c != null && c.smooth != lastApplySmooth) return true;
            if (applied.Count != appliedExpected) return true;
            // a piece moved (field, handle, other script...) since the last application: apply again
            foreach (var kv in applied)
            {
                Node n = kv.Key;
                if (n.Go == null) return true;
                Pose a = kv.Value;
                if (!a.HasQ) return true;
                Transform t = n.Go.transform;
                if (!Exact(t.localPosition, a.P) || !Exact(t.localScale, a.S) || !Exact(n.Euler, a.E)) return true;
                Quaternion q = t.localRotation;
                if (q.x != a.Q.x || q.y != a.Q.y || q.z != a.Q.z || q.w != a.Q.w) return true;
            }
            return false;
        }

        int appliedExpected = -1;

        static bool Exact(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }

        // Typing in progress in a Position / Rotation / Scale field (p0..s2).
        bool EditingPose
        {
            get { return editId != null && GUIUtility.keyboardControl != 0 && editId.Length == 2 && "prs".IndexOf(editId[0]) >= 0 && char.IsDigit(editId[1]); }
        }

        // Key for everything that moved since the last applied pose (automatic key).
        void FlushKeys()
        {
            AnimClip c = Clip;
            if (c == null) return;
            foreach (var kv in applied)
            {
                Node n = kv.Key;
                if (n.Go == null) continue;
                Pose now = Cur(n);
                if (Same(now, kv.Value)) continue;
                c.Track(TargetOf(n), true).Set(animTime, now.P, now.E, now.S);
                animDirty = true;
                animEdits++;
            }
        }

        // Before any timeline action: keep the change in progress, release the field.
        void Commit()
        {
            if (previewing) StopPreview();
            FlushKeys();
            GUIUtility.keyboardControl = 0;
            editId = null;
            foreach (var n in new List<Node>(applied.Keys)) applied[n] = Cur(n);
        }

        void ApplyAnim()
        {
            AnimClip c = Clip;
            applied.Clear();
            // index of the clip tracks (the first track of a target wins, like AnimClip.Track)
            trackIndex.Clear();
            if (c != null)
                for (int i = 0; i < c.tracks.Count; i++)
                {
                    AnimTrack ti = c.tracks[i];
                    if (ti.target != null && !trackIndex.ContainsKey(ti.target)) trackIndex.Add(ti.target, ti);
                }
            foreach (var kv in restPose)
            {
                Node n = kv.Key;
                if (n.Go == null) continue;
                Transform t = n.Go.transform;
                AnimTrack tr = null;
                if (c != null) trackIndex.TryGetValue(TargetOf(n), out tr);
                Pose p = kv.Value;
                if (tr != null && tr.keys.Count > 0)
                {
                    Vector3 pp, ps; Quaternion pq;
                    tr.Sample(animTime, c.smooth, out pp, out pq, out ps);
                    p = new Pose { P = pp, E = Norm(pq.eulerAngles), S = ps };
                }
                t.localPosition = p.P;
                t.localRotation = Quaternion.Euler(p.E);
                t.localScale = p.S;
                n.Euler = p.E;
                Pose cur = Cur(n);
                cur.Q = t.localRotation; cur.HasQ = true;
                applied[n] = cur;
            }
            // state of this application (NeedApply)
            lastApplyValid = true;
            lastApplyEdits = animEdits;
            lastApplyFile = anim;
            lastApplyClip = c;
            lastApplyClipIdx = clipIdx;
            lastApplyTime = animTime;
            lastApplySmooth = c != null && c.smooth;
            appliedExpected = applied.Count;
        }

        // ---------------------------------------------------------------- keys
        IEnumerable<AnimTrack> ShownTracks()
        {
            AnimClip c = Clip;
            if (c == null) yield break;
            if (sel.Count == 0) { foreach (AnimTrack t in c.tracks) yield return t; yield break; }
            foreach (Node n in sel) { AnimTrack t = c.Track(TargetOf(n), false); if (t != null) yield return t; }
        }

        // Same content and same order as ShownTracks(), without an iterator.
        void ShownTracksInto(List<AnimTrack> into)
        {
            into.Clear();
            AnimClip c = Clip;
            if (c == null) return;
            if (sel.Count == 0) { into.AddRange(c.tracks); return; }
            for (int i = 0; i < sel.Count; i++) { AnimTrack t = c.Track(TargetOf(sel[i]), false); if (t != null) into.Add(t); }
        }

        void KeySelection()
        {
            Commit();
            AnimClip c = Clip;
            if (c == null || sel.Count == 0) { Say(ModLang.T("Sélectionne une pièce ou un os.", "Select a piece or a bone.")); return; }
            BeginChange();
            foreach (Node n in sel) { if (!restPose.ContainsKey(n)) continue; Pose p = Cur(n); c.Track(TargetOf(n), true).Set(animTime, p.P, p.E, p.S); }
            animDirty = true;
            animEdits++;
            Say(ModLang.T("Clé posée à ", "Key set at ") + ModelIO.Fmt(animTime) + " s.");
        }

        void DeleteKeysHere()
        {
            Commit();
            AnimClip c = Clip;
            if (c == null) return;
            BeginChange();
            int n = 0;
            foreach (AnimTrack t in new List<AnimTrack>(ShownTracks())) { AnimKey k = t.At(animTime); if (k != null) { t.keys.Remove(k); n++; } }
            c.tracks.RemoveAll(t => t.keys.Count == 0);
            animDirty |= n > 0;
            ApplyAnim();
            Say(n > 0 ? n + ModLang.T(" clé(s) supprimée(s).", " key(s) deleted.") : ModLang.T("Pas de clé à cet instant.", "No key at this instant."));
        }

        void ClearSelectionTracks()
        {
            Commit();
            AnimClip c = Clip;
            if (c == null || sel.Count == 0) return;
            BeginChange();
            foreach (Node n in sel) c.tracks.RemoveAll(t => t.target == TargetOf(n));
            animDirty = true;
            ApplyAnim();
        }

        void JumpKey(int dir)
        {
            Commit();
            float best = dir > 0 ? float.MaxValue : float.MinValue;
            bool found = false;
            foreach (AnimTrack t in ShownTracks())
                foreach (AnimKey k in t.keys)
                    if (dir > 0 ? k.t > animTime + 0.0005f && k.t < best : k.t < animTime - 0.0005f && k.t > best) { best = k.t; found = true; }
            if (found) { animTime = best; animPlaying = false; ApplyAnim(); }
        }

        // Actor of a node: the character itself, or the character of its bone (animated characters only).
        Node SeatOf(Node n)
        {
            if (n == null) return null;
            Node s = n.Bone ? (n.Char ?? n.Parent) : n;
            return s != null && animSeats.Contains(s) ? s : null;
        }

        static string BonePath(Node bone)
        {
            string t = bone.AnimTarget;
            int i = t != null ? t.IndexOf('/') : -1;
            return i >= 0 ? t.Substring(i + 1) : null;
        }

        static bool IsAnimBone(Node n) { return n != null && n.Bone && n.AnimTarget != null; }

        // Body movement of an actor (offset from its rest place) carried over to another one, from its own place.
        void BodyTransfer(Node from, Node to, Vector3 p, Vector3 e, out Vector3 np, out Vector3 ne)
        {
            Pose rf = restPose[from], rt = restPose[to];
            np = rt.P + (p - rf.P);
            Quaternion dq = Quaternion.Euler(e) * Quaternion.Inverse(Quaternion.Euler(rf.E));
            ne = Norm((dq * Quaternion.Euler(rt.E)).eulerAngles);
        }

        // ---------------------------------------------------------------- 1. copy / paste a KEY (Ctrl+C, Ctrl+V)
        // The pose of the selected pieces and bones at the current instant; pasted back on the same pieces and bones at
        // the instant shown (one key each).
        readonly Dictionary<Node, Pose> keyClipboard = new Dictionary<Node, Pose>();

        void CopyKey()
        {
            Commit();
            keyClipboard.Clear();
            foreach (Node n in sel) if (n.Go != null && restPose.ContainsKey(n)) keyClipboard[n] = Cur(n);
            if (keyClipboard.Count == 0) { Say(ModLang.T("Sélectionne les pièces ou les os dont la clé est à copier.", "Select the pieces or bones whose key to copy.")); return; }
            Say(keyClipboard.Count + ModLang.T(" élément(s) copié(s) à ", " item(s) copied at ") + ModelIO.Fmt(animTime) + ModLang.T(" s. Ctrl+V les recolle à l'instant voulu.", " s. Ctrl+V pastes them at the wanted instant."));
        }

        void PasteKey()
        {
            AnimClip c = Clip;
            if (keyClipboard.Count == 0) { Say(ModLang.T("Rien à coller : copie d'abord une clé (Ctrl+C).", "Nothing to paste: copy a key first (Ctrl+C).")); return; }
            if (c == null) return;
            Commit();
            BeginChange();
            int count = 0;
            foreach (var kv in keyClipboard)
            {
                Node n = kv.Key;
                if (n.Go == null || !restPose.ContainsKey(n)) continue;
                SetLocal(n, kv.Value);
                c.Track(TargetOf(n), true).Set(animTime, kv.Value.P, kv.Value.E, kv.Value.S);
                count++;
            }
            animDirty = true;
            animEdits++;
            ApplyAnim();
            Say(count + ModLang.T(" clé(s) collée(s) à ", " key(s) pasted at ") + ModelIO.Fmt(animTime) + " s.");
        }

        // ---------------------------------------------------------------- 2. copy / paste ONE BONE (Ctrl+Shift+C, Ctrl+Shift+V)
        // The rotation of the selected bone at the current instant, pasted on the selected bones (of any actor) as a key
        // at the current instant. Rotation only: a bone's position and scale are its place in the skeleton.
        Vector3 boneClipRot;
        string boneClipName;

        void CopyBone()
        {
            Commit();
            Node b = null;
            int bones = 0;
            foreach (Node n in sel) if (IsAnimBone(n)) { b = n; bones++; }
            if (bones != 1) { Say(ModLang.T("Sélectionne un seul os pour copier sa rotation (Ctrl+Maj+C).", "Select a single bone to copy its rotation (Ctrl+Shift+C).")); return; }
            boneClipRot = b.Euler;
            boneClipName = b.Name;
            Say(ModLang.T("Os copié : « ", "Bone copied: \"") + b.Name + ModLang.T(" » à ", "\" at ") + ModelIO.Fmt(animTime) + ModLang.T(" s. Ctrl+Maj+V colle sa rotation sur les os sélectionnés, à l'instant voulu.", " s. Ctrl+Shift+V pastes its rotation on the selected bones, at the wanted instant."));
        }

        void PasteBone()
        {
            if (boneClipName == null) { Say(ModLang.T("Rien à coller : copie d'abord un os (Ctrl+Maj+C).", "Nothing to paste: copy a bone first (Ctrl+Shift+C).")); return; }
            var targets = new List<Node>();
            foreach (Node n in sel) if (IsAnimBone(n)) targets.Add(n);
            if (targets.Count == 0) { Say(ModLang.T("Sélectionne le ou les os qui reçoivent la rotation (Ctrl+clic pour plusieurs).", "Select the bone(s) that receive the rotation (Ctrl+click for several).")); return; }
            if (Clip == null) return;
            Commit();
            BeginChange();
            foreach (Node b in targets)
            {
                Transform t = b.Go.transform;
                t.localRotation = Quaternion.Euler(boneClipRot);
                b.Euler = boneClipRot;
                Clip.Track(TargetOf(b), true).Set(animTime, t.localPosition, boneClipRot, t.localScale);
            }
            animDirty = true;
            animEdits++;
            ApplyAnim();
            Say(ModLang.T("Rotation de « ", "Rotation of \"") + boneClipName + ModLang.T(" » collée sur ", "\" pasted on ") + targets.Count + ModLang.T(" os à ", " bone(s) at ") + ModelIO.Fmt(animTime) + " s.");
        }

        // ---------------------------------------------------------------- 3. copy / paste a POSE (Ctrl+Alt+C, Ctrl+Alt+V)
        // The whole pose of the selected actor (body place + every bone) at the current instant; pasted on the selected
        // actors (or on all of them: panel button), it becomes a key at the current instant.
        readonly Dictionary<string, Pose> poseClipboard = new Dictionary<string, Pose>();
        Node clipSeat;      // copied actor (to carry over the movement of its body)
        Pose clipBody;

        void CopyPose()
        {
            Node seat = null;
            foreach (Node n in sel) { seat = SeatOf(n); if (seat != null) break; }
            Commit();
            if (seat == null) { Say(ModLang.T("Sélectionne un acteur (ou un de ses os) pour copier sa pose.", "Select an actor (or one of its bones) to copy its pose.")); return; }
            poseClipboard.Clear();
            clipSeat = seat;
            clipBody = Cur(seat);
            if (seat.BoneList != null)
                foreach (Node b in seat.BoneList) { if (!IsAnimBone(b)) continue; string path = BonePath(b); if (path != null) poseClipboard[path] = Cur(b); }
            Say(ModLang.T("Pose copiée : « ", "Pose copied: \"") + seat.Name + ModLang.T(" » (corps + ", "\" (body + ") + poseClipboard.Count + ModLang.T(" os). Ctrl+Alt+V la recolle sur les acteurs sélectionnés, à l'instant voulu.", " bones). Ctrl+Alt+V pastes it on the selected actors, at the wanted instant."));
        }

        void PastePose(bool allActors)
        {
            if (clipSeat == null) { Say(ModLang.T("Rien à coller : copie d'abord une pose (Ctrl+Alt+C).", "Nothing to paste: copy a pose first (Ctrl+Alt+C).")); return; }
            var seats = new List<Node>();
            if (allActors) { foreach (Node s in animSeats) if (s != clipSeat) seats.Add(s); }
            else foreach (Node n in sel) { Node s = SeatOf(n); if (s != null && !seats.Contains(s)) seats.Add(s); }
            if (seats.Count == 0) { Say(allActors ? ModLang.T("Aucun autre acteur.", "No other actor.") : ModLang.T("Sélectionne le ou les acteurs qui reçoivent la pose (Ctrl+clic pour plusieurs).", "Select the actor(s) that receive the pose (Ctrl+click for several).")); return; }
            AnimClip c = Clip;
            if (c == null) return;
            Commit();
            BeginChange();
            foreach (Node seat in seats)
            {
                // body: same offset from its rest place as the copied actor
                if (restPose.ContainsKey(clipSeat) && restPose.ContainsKey(seat))
                {
                    Vector3 np, ne;
                    BodyTransfer(clipSeat, seat, clipBody.P, clipBody.E, out np, out ne);
                    Transform st = seat.Go.transform;
                    st.localPosition = np;
                    st.localRotation = Quaternion.Euler(ne);
                    seat.Euler = ne;
                    c.Track(TargetOf(seat), true).Set(animTime, np, ne, st.localScale);
                }
                if (seat.BoneList == null) continue;
                foreach (Node b in seat.BoneList)
                {
                    Pose p;
                    string path = IsAnimBone(b) ? BonePath(b) : null;
                    if (path == null || !poseClipboard.TryGetValue(path, out p)) continue;
                    SetLocal(b, p);
                    c.Track(TargetOf(b), true).Set(animTime, p.P, p.E, p.S); // the whole pose becomes a key
                }
            }
            animDirty = true;
            animEdits++;
            ApplyAnim();
            Say(ModLang.T("Pose collée sur ", "Pose pasted on ") + seats.Count + ModLang.T(" acteur(s) à ", " actor(s) at ") + ModelIO.Fmt(animTime) + " s.");
        }

        // ---------------------------------------------------------------- undo (state of the animation file)
        // 1.12.1: frozen copy sharing what did not change with the previous one (AnimFile.Frozen), instead of the
        // whole file as JSON text at each change
        AnimSnap lastAnimSnap;

        object AnimState()
        {
            if (anim == null) return null;
            var st = new AnimSnap { File = AnimFile.Frozen(anim, lastAnimSnap != null ? lastAnimSnap.File : null), ClipIdx = clipIdx, Variant = animVariant };
            lastAnimSnap = st;
            return st;
        }

        void AnimRestore(object o)
        {
            var st = (AnimSnap)o; // an Animation-mode undo entry is always an AnimSnap (AnimState); anything else is a bug
            anim = st.File.Copy();
            clipIdx = st.ClipIdx;
            clipIdx = Mathf.Clamp(clipIdx, 0, Mathf.Max(0, anim.clips.Count - 1));
            animDirty = true;
            keyClipboard.Clear(); // the attachment may have changed: copied poses no longer valid
            ClipsChanged();
            if (st.Variant != animVariant) { SetVariant(st.Variant, false); if (!animMode) return; }   // the scene of the undone clip
            SyncAttach(); // the attachment is part of the undone state
            ApplyAnim();
        }

        // ---------------------------------------------------------------- timeline
        void Timeline(Rect r)
        {
            AnimClip c = Clip;
            GUI.Box(r, GUIContent.none, sPanel);
            if (previewing) { PreviewBar(r); return; }
            if (c == null) { GUI.Label(new Rect(r.x + 10, r.y + 10, r.width - 20, 24), ModLang.T("Aucun clip : crée un clip attendu ou ajoutes-en un à gauche.", "No clip: create an expected clip or add one on the left."), sMuted); return; }
            float x = r.x + 8, y = r.y + 5, h = 22;
            if (B(ref x, y, 34, h, animPlaying ? "||" : "►", ModLang.T("Lecture / pause (Espace)", "Play / pause (Space)"))) TogglePlay();
            if (B(ref x, y, 30, h, "|◄", ModLang.T("Début", "Start"))) { Commit(); animTime = 0; animPlaying = false; ApplyAnim(); }
            if (B(ref x, y, 30, h, "◄◊", ModLang.T("Clé précédente (,)", "Previous key (,)"))) JumpKey(-1);
            if (B(ref x, y, 30, h, "◊►", ModLang.T("Clé suivante (;)", "Next key (;)"))) JumpKey(1);
            x += 6;
            float tv = FloatField(new Rect(x, y, 56, h), "animTime", animTime, false);
            if (Mathf.Abs(tv - animTime) > 1e-5f) { FlushKeys(); animTime = Mathf.Clamp(tv, 0, c.length); animPlaying = false; ApplyAnim(); }
            x += 60;
            if (!tcTimeLen.Hit(null, null, 0, 0, c.length)) tcTimeLen.Text = "/ " + F(c.length) + " s";
            GUI.Label(new Rect(x, y, 70, h), tcTimeLen.Text, sMutedMid);
            x += 74;
            if (B(ref x, y, 84, h, ModLang.T("◊ Clé (K)", "◊ Key (K)"), ModLang.T("Pose une clé pour la sélection", "Sets a key for the selection"))) KeySelection();
            if (B(ref x, y, 100, h, ModLang.T("Effacer clés ici", "Delete keys here"), ModLang.T("Suppr", "Del"))) DeleteKeysHere();
            if (!tcTimeSel.Hit(null, null, sel.Count, Lang, 0f)) tcTimeSel.Text = sel.Count == 0 ? ModLang.T("toutes les pistes", "all the tracks") : sel.Count + ModLang.T(" sélectionné(s)", " selected");
            GUI.Label(new Rect(x + 8, y, r.xMax - x - 16, h), tcTimeSel.Text, sMutedLine);

            // ruler and keys
            Rect bar = new Rect(r.x + 14, r.y + 34, r.width - 28, 52);
            GUI.Box(bar, GUIContent.none, sField);
            float barX = bar.x, barW = bar.width, cLen = c.length;
            float step = c.length <= 1.01f ? 0.1f : c.length <= 4.01f ? 0.25f : 1f;
            for (float t = 0; t <= c.length + 1e-4f; t += step)
            {
                float lx = Px(t, barX, barW, cLen);
                bool major = Mathf.Abs(t / (step * 2) - Mathf.Round(t / (step * 2))) < 0.01f;
                GUI.Box(new Rect(lx, bar.y, 1, major ? 12 : 6), GUIContent.none, sBtnOn);
                if (major) GUI.Label(new Rect(lx - 20, bar.y + 10, 40, 14), F(t), sFaint);
            }
            // warnings of this clip: a mark at their instant (AnimRules.cs)
            RuleMarks(bar, c);
            // instants of the shown keys (reused list, without a lambda)
            List<float> times = keyTimes;
            times.Clear();
            ShownTracksInto(shownBuf);
            for (int ti = 0; ti < shownBuf.Count; ti++)
            {
                List<AnimKey> ks = shownBuf[ti].keys;
                for (int ki = 0; ki < ks.Count; ki++)
                {
                    float kt0 = ks[ki].t;
                    bool seen = false;
                    for (int vi = 0; vi < times.Count; vi++) if (Mathf.Abs(times[vi] - kt0) < 0.0005f) { seen = true; break; }
                    if (!seen) times.Add(kt0);
                }
            }
            shownBuf.Clear();
            Event ev = Event.current;
            Vector2 m = ev.mousePosition;
            float hitTime = -1;
            for (int ti = 0; ti < times.Count; ti++)
            {
                float t = times[ti];
                float kt = keyDragging && Mathf.Abs(t - keyDragFrom) < 0.0005f ? keyDragTo : t;
                Rect kr = new Rect(Px(kt, barX, barW, cLen) - 6, bar.y + 28, 12, 18);
                GUI.Label(kr, "◊", Mathf.Abs(kt - animTime) < 0.0005f ? sAxis : sCenter);
                if (kr.Contains(m)) hitTime = t;
            }
            GUI.Box(new Rect(Px(animTime, barX, barW, cLen) - 1, bar.y - 2, 2, bar.height + 4), GUIContent.none, sBtnOn);

            if (!GUI.enabled) return;
            if (ev.type == EventType.MouseDown && ev.button == 0 && bar.Contains(m))
            {
                Commit();
                animPlaying = false;
                if (hitTime >= 0) { keyDragging = true; keyDragFrom = keyDragTo = hitTime; animTime = hitTime; ApplyAnim(); }
                else { timeDrag = true; animTime = Snap01((m.x - bar.x) / bar.width * c.length, ev.alt); ApplyAnim(); }
                ev.Use();
            }
            if (ev.rawType == EventType.MouseDrag)
            {
                float t = Mathf.Clamp(Snap01((m.x - bar.x) / bar.width * c.length, ev.alt), 0, c.length);
                if (timeDrag) { animTime = t; ApplyAnim(); }
                if (keyDragging) keyDragTo = t;
            }
            if (ev.rawType == EventType.MouseUp && (timeDrag || keyDragging))
            {
                if (keyDragging && Mathf.Abs(keyDragTo - keyDragFrom) > 0.0005f) MoveKeys(keyDragFrom, keyDragTo);
                timeDrag = keyDragging = false;
            }
            if (bar.Contains(m)) status = ModLang.T("Clic : se placer · glisser une clé ◊ : la déplacer · Alt : sans magnétisme (0,02 s)", "Click: move here · drag a key ◊: move it · Alt: no snapping (0.02 s)");
        }

        static float Px(float t, float barX, float barW, float len) { return barX + Mathf.Clamp01(t / Mathf.Max(0.01f, len)) * barW; }

        static float Snap01(float t, bool free) { return free ? t : Mathf.Round(t / 0.02f) * 0.02f; }

        void MoveKeys(float from, float to)
        {
            BeginChange();
            foreach (AnimTrack t in new List<AnimTrack>(ShownTracks()))
            {
                AnimKey k = t.At(from);
                if (k == null) continue;
                AnimKey clash = t.At(to);
                if (clash != null && clash != k) t.keys.Remove(clash);
                k.t = ModelIO.R(to);
                t.keys.Sort((a, b) => a.t.CompareTo(b.t));
            }
            animTime = to;
            animDirty = true;
            ApplyAnim();
        }

        void TogglePlay()
        {
            Commit();
            AnimClip c = Clip;
            if (c == null) return;
            if (!animPlaying && animTime >= c.length - 0.001f) animTime = 0;
            animPlaying = !animPlaying;
        }

        bool AnimShortcuts(bool ctrl)
        {
            if (socketMode) return SocketShortcuts(ctrl);
            if (!animMode) return false;
            if (ctrl && Input.GetKeyDown(KeyCode.S)) { SaveAnim(); return true; }
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (ctrl && Input.GetKeyDown(KeyCode.C)) { if (alt) CopyPose(); else if (shift) CopyBone(); else CopyKey(); return true; }
            if (ctrl && Input.GetKeyDown(KeyCode.V)) { if (alt) PastePose(false); else if (shift) PasteBone(); else PasteKey(); return true; }
            if (ctrl) return false;
            if (Input.GetKeyDown(KeyCode.K)) { KeySelection(); return true; }
            if (Input.GetKeyDown(KeyCode.Space)) { if (previewing) StopPreview(); else TogglePlay(); return true; }
            if (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace)) { DeleteKeysHere(); return true; }
            if (Input.GetKeyDown(KeyCode.Comma)) { JumpKey(-1); return true; }
            if (Input.GetKeyDown(KeyCode.Semicolon) || Input.GetKeyDown(KeyCode.Period)) { JumpKey(1); return true; }
            return false;
        }
    }
}
