// Castle Story Fix - Atelier: Animation mode. A clip is chosen, you move along the timeline and
// move the pieces or the bricktron bones: each change becomes a keyframe.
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
        bool animMode, animPlaying, animDirty, animAfterOpen;
        AnimFile anim;
        int clipIdx;
        float animTime;
        string animModel;
        Vector2 animScroll;
        readonly List<Rig> seatRigs = new List<Rig>();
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

        bool Busy { get { return rigMode || animMode; } }

        // ---------------------------------------------------------------- enter / leave
        void EnterAnim()
        {
            if (rigMode || animMode) return;
            animModel = !string.IsNullOrEmpty(lastFile) ? lastFile : null;
            bool solo = roots.Count == 0; // empty scene: a lone bricktron, just for the back tools
            soloAnim = solo;
            if (solo) animModel = "bricktron";
            else if (animModel == null)
            {
                // no saved model open: offer to open one, then Animation mode starts
                animAfterOpen = true;
                popup = Popup.Open;
                Say(ModLang.T("Le modèle doit être enregistré : choisis le fichier à animer.", "The model must be saved: choose the file to animate."));
                return;
            }
            savedModel = ModelIO.ToJson(Snapshot());
            savedFold = CaptureFold();
            savedDirty = dirty;
            savedName = modelName;
            savedFile = lastFile;
            savedUndo = new List<object>(undo);
            savedRedo = new List<object>(redo);
            undo.Clear();
            redo.Clear();
            sel.Clear();
            if (solo) NewNode("Bricktron", "Test.Bricktron", null);

            // reference bricktrons: a real skeleton in their place, bones added to the structure
            var seats = new List<Node>();
            foreach (Node n in All()) if (n.Asset == "Test.Bricktron") seats.Add(n);
            int bones = 0;
            foreach (Node seat in seats)
            {
                // bricktron placed with its skeleton (1.8.0): its bones (settings included) become the tracks
                if (seat.CharRig != null && seat.BoneList != null)
                {
                    seatRigOf[seat] = seat.CharRig;
                    foreach (Node bn in seat.BoneList) { bn.AnimTarget = "seat:" + seat.Id + "/" + bn.BonePath; bones++; }
                    continue;
                }
                Rig r = Rig.Build(seat.Go.transform, L);
                if (r.Error != null) continue;
                seatRigs.Add(r);
                seatRigOf[seat] = r;
                if (seat.Vis != null) seat.Vis.gameObject.SetActive(false);
                seat.Open = false;
                foreach (Transform b in r.SkinBones())
                {
                    var bn = new Node { Id = nextId++, Name = ModLang.T("os ", "bone ") + b.name, Parent = seat, Go = b.gameObject, Bone = true };
                    bn.AnimTarget = "seat:" + seat.Id + "/" + r.PathOf(b);
                    bn.Euler = Norm(b.localEulerAngles);
                    bn.Open = false;
                    seat.Kids.Add(bn);
                    byId[bn.Id] = bn;
                    bones++;
                }
            }
            restPose.Clear();
            applied.Clear();
            foreach (Node n in All()) if (!n.Bone || n.AnimTarget != null) restPose[n] = Cur(n); // bones of the other characters: not animated

            string path = AnimFile.PathFor(animModel);
            try { anim = File.Exists(path) ? AnimFile.FromJson(File.ReadAllText(path)) : AnimFile.Defaults(animModel); }
            catch (Exception e) { anim = AnimFile.Defaults(animModel); Say(ModLang.T("Animations illisibles, nouvelles animations : ", "Animations unreadable, new animations: ") + e.Message); }
            clipIdx = 0;
            animTime = 0;
            animPlaying = false;
            animDirty = false;
            animMode = true;
            lastAnimSnap = null;
            SyncAttach();
            ApplyAnim();
            if (solo && seats.Count == 1 && seatRigOf.ContainsKey(seats[0])) { EnterTools(seats[0]); return; }
            Say(ModLang.French
                ? "Mode Animation : " + anim.clips.Count + " clip(s)" + (seats.Count > 0 ? ", " + seats.Count + " bricktron(s) animable(s) (" + bones + " os)" : "") + ". Chaque changement crée une clé."
                : "Animation mode: " + anim.clips.Count + " clip(s)" + (seats.Count > 0 ? ", " + seats.Count + " animatable bricktron(s) (" + bones + " bones)" : "") + ". Each change creates a key.");
            if (!solo) OfferAnimAutosave(path);
        }

        void ExitAnim(bool thenClose = false)
        {
            if (rigMode) { LeaveTools(() => ExitAnim(thenClose)); return; }
            if (animDirty)
            {
                confirmText = ModLang.T("Les animations ne sont pas enregistrées. Quitter quand même ?\n(une copie est gardée dans _autosave.anim.json, proposée à la prochaine ouverture du mode Animation sur ce modèle)", "The animations are not saved. Quit anyway?\n(a copy is kept in _autosave.anim.json, offered the next time Animation mode opens on this model)");
                confirmYes = () => { AutosaveAnim(); animDirty = false; ExitAnim(thenClose); };
                popup = Popup.Confirm;
                return;
            }
            AnimCleanup();
            restPose.Clear();
            applied.Clear();
            lastApplyValid = false;
            animMode = false;
            animPlaying = false;
            anim = null;
            lastAnimSnap = null;
            ClearAll();
            RestoreSaved();
            if (thenClose) Confirm(ModLang.T("Le modèle n'est pas enregistré. Quitter quand même ?\n(une copie du modèle est gardée dans _autosave)", "The model is not saved. Quit anyway?\n(a copy of the model is kept in _autosave)"), CloseKeepingCopy);
        }

        void AnimCleanup() { foreach (Rig r in seatRigs) r.Destroy(); seatRigs.Clear(); seatRigOf.Clear(); }

        void SaveAnim()
        {
            if (anim == null) return;
            try
            {
                anim.model = animModel;
                File.WriteAllText(AnimFile.PathFor(animModel), anim.ToJson());
                animDirty = false;
                Say(ModLang.T("Animations enregistrées : ", "Animations saved: ") + "BepInEx\\CSF_Modeles\\" + ModelIO.Clean(animModel) + ".anim.json" + ModLang.T(" (relues en jeu sous 2 s)", " (read back in game within 2 s)"));
            }
            catch (Exception e) { Say(ModLang.T("Enregistrement impossible : ", "Saving failed: ") + e.Message); }
        }

        // ---------------------------------------------------------------- 1.12.1: automatic save of the animations
        // Animation mode not saved: the whole file goes to _autosave.anim.json (same writer as "Save the animations",
        // never the model's own file) on the autosave timer, when leaving without saving and when the game closes.
        // Written next to it then put in place, so a crash while writing leaves the previous copy whole. The next time
        // Animation mode opens on that model, a copy newer than its file is offered (nothing is overwritten until saved).
        internal const string AnimAutosaveName = "_autosave.anim.json";
        DateTime declinedAutosave;

        void AutosaveAnim()
        {
            if (anim == null) return;
            try
            {
                anim.model = animModel;
                WriteSafe(Path.Combine(ModelIO.Dir, AnimAutosaveName), anim.ToJson());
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

        void OfferAnimAutosave(string filePath)
        {
            try
            {
                string ap = Path.Combine(ModelIO.Dir, AnimAutosaveName);
                if (popup != Popup.None || !File.Exists(ap)) return;
                DateTime at = File.GetLastWriteTime(ap);
                if (at == declinedAutosave) return;                                          // already refused this session
                if (File.Exists(filePath) && File.GetLastWriteTime(filePath) >= at) return;   // saved since
                AnimFile f = AnimFile.FromJson(File.ReadAllText(ap));
                if (!string.Equals(ModelIO.Clean(f.model ?? ""), ModelIO.Clean(animModel ?? ""), StringComparison.OrdinalIgnoreCase)) return;
                string model = animModel;
                confirmText = ModLang.T("Une sauvegarde automatique des animations de « ", "An automatic save of the animations of \"") + model + ModLang.T(" » (", "\" (") + at.ToString("dd/MM HH:mm")
                    + ModLang.T(") est plus récente que le fichier. La reprendre ?\n(le fichier n'est remplacé que si tu enregistres ; Ctrl+Z revient au fichier)", ") is newer than the file. Restore it?\n(the file is only replaced if you save; Ctrl+Z goes back to the file)");
                confirmYes = () =>
                {
                    if (!animMode || anim == null || animModel != model) return;
                    BeginChange();   // undo: back to the file
                    anim = f;
                    clipIdx = 0;
                    animTime = 0;
                    animPlaying = false;
                    animDirty = true;
                    objClipboard.Clear();
                    SyncAttach();
                    ApplyAnim();
                    Say(ModLang.T("Animations reprises de la sauvegarde automatique (pas encore enregistrées).", "Animations restored from the automatic save (not saved yet)."));
                };
                declinedAutosave = at; // "No": not offered again this session (it is again if a newer copy is written)
                popup = Popup.Confirm;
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
            if (!animMode || anim == null || rigMode) return; // tool setting: animation paused
            AnimClip c = Clip;
            bool editing = dragAxis >= 0 || scrubId != null || EditingPose;
            if (!animPlaying && !editing) FlushKeys();
            if (animPlaying && c != null)
            {
                animTime += Time.unscaledDeltaTime;
                if (animTime > c.length) { if (c.loop) animTime = c.length > 0.01f ? animTime % c.length : 0; else { animTime = c.length; animPlaying = false; } }
            }
            if (!editing && NeedApply()) ApplyAnim();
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
            foreach (Node n in sel) { Pose p = Cur(n); c.Track(TargetOf(n), true).Set(animTime, p.P, p.E, p.S); }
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

        // Copies the bones of the selected bricktron to all the other bricktrons of the model (current clip).
        void CopySeatPose()
        {
            Commit();
            AnimClip c = Clip;
            Node seat = null;
            foreach (Node n in sel) { Node s = SeatOf(n); if (s != null) { seat = s; break; } }
            if (c == null || seat == null) { Say(ModLang.T("Sélectionne un bricktron (ou un de ses os).", "Select a bricktron (or one of its bones).")); return; }
            BeginChange();
            string from = "seat:" + seat.Id + "/";
            var src = c.tracks.FindAll(t => t.target.StartsWith(from));
            int count = 0;
            foreach (Node other in All())
            {
                if (other == seat || other.Asset != "Test.Bricktron") continue;
                string to = "seat:" + other.Id + "/";
                c.tracks.RemoveAll(t => t.target.StartsWith(to));
                foreach (AnimTrack t in src)
                {
                    var copy = new AnimTrack { target = to + t.target.Substring(from.Length) };
                    foreach (AnimKey k in t.keys) copy.keys.Add(new AnimKey { t = k.t, pos = (float[])k.pos.Clone(), rot = (float[])k.rot.Clone(), scale = (float[])k.scale.Clone() });
                    c.tracks.Add(copy);
                }
                animEdits++;
                // body: same movement, from its own place
                c.tracks.RemoveAll(t => t.target == TargetOf(other));
                AnimTrack body = c.Track(TargetOf(seat), false);
                if (body != null && restPose.ContainsKey(seat) && restPose.ContainsKey(other))
                {
                    AnimTrack nb = c.Track(TargetOf(other), true);
                    foreach (AnimKey k in body.keys)
                    {
                        Vector3 np, ne;
                        BodyTransfer(seat, other, ModelIO.V(k.pos, Vector3.zero), ModelIO.V(k.rot, Vector3.zero), out np, out ne);
                        nb.Set(k.t, np, ne, ModelIO.V(k.scale, Vector3.one));
                    }
                }
                count++;
            }
            animDirty = true;
            ApplyAnim();
            Say(ModLang.T("Pose copiée vers ", "Pose copied to ") + count + ModLang.T(" autre(s) bricktron(s).", " other bricktron(s)."));
        }

        // Body movement of a bricktron (offset from its rest place) carried over to another one, from its own place.
        void BodyTransfer(Node from, Node to, Vector3 p, Vector3 e, out Vector3 np, out Vector3 ne)
        {
            Pose rf = restPose[from], rt = restPose[to];
            np = rt.P + (p - rf.P);
            Quaternion dq = Quaternion.Euler(e) * Quaternion.Inverse(Quaternion.Euler(rf.E));
            ne = Norm((dq * Quaternion.Euler(rt.E)).eulerAngles);
        }

        // ---------------------------------------------------------------- copy / paste a pose (Ctrl+C, Ctrl+V)
        // The pose of the bones of the selected bricktron, at the current instant; pasted on the selected
        // bricktrons, it becomes a key at the current instant (in the displayed clip).
        readonly Dictionary<string, Pose> poseClipboard = new Dictionary<string, Pose>();
        Node clipSeat;      // copied bricktron (to carry over the movement of its body)
        Pose clipBody;

        static Node SeatOf(Node n)
        {
            if (n == null) return null;
            Node s = n.Bone ? (n.Char ?? n.Parent) : n;
            return s != null && s.Asset == "Test.Bricktron" ? s : null;
        }

        // Animated bones of a bricktron: its skeleton (1.8.0), or the bones added flat (bricktron without a skeleton).
        static List<Node> SeatBones(Node seat) { return seat.BoneList ?? seat.Kids; }

        static string BonePath(Node bone)
        {
            string t = bone.AnimTarget;
            int i = t != null ? t.IndexOf('/') : -1;
            return i >= 0 ? t.Substring(i + 1) : null;
        }

        void CopyPose()
        {
            Node seat = null;
            foreach (Node n in sel) { seat = SeatOf(n); if (seat != null) break; }
            Commit();
            int objs = CopyObjects();
            if (seat == null && objs == 0) { Say(ModLang.T("Sélectionne un bricktron, une pièce ou un groupe pour copier sa pose.", "Select a bricktron, a piece or a group to copy its pose.")); return; }
            poseClipboard.Clear();
            clipSeat = seat;
            if (seat != null)
            {
                clipBody = Cur(seat);
                foreach (Node b in SeatBones(seat)) { if (!b.Bone) continue; string path = BonePath(b); if (path != null) poseClipboard[path] = Cur(b); }
            }
            Say(ModLang.French
                ? "Pose copiée" + (seat != null ? " : bricktron (corps + " + poseClipboard.Count + " os)" : "") + (objs > 0 ? (seat != null ? " et " : " : ") + objs + " objet(s)" : "") + ". Ctrl+V la recolle à l'instant voulu" + (seat != null ? " (bricktrons sélectionnés)" : "") + "."
                : "Pose copied" + (seat != null ? ": bricktron (body + " + poseClipboard.Count + " bones)" : "") + (objs > 0 ? (seat != null ? " and " : ": ") + objs + " object(s)" : "") + ". Ctrl+V pastes it at the wanted instant" + (seat != null ? " (selected bricktrons)" : "") + ".");
        }

        void PastePose()
        {
            if (poseClipboard.Count == 0 && objClipboard.Count == 0) { Say(ModLang.T("Rien à coller : copie d'abord une pose (Ctrl+C).", "Nothing to paste: copy a pose first (Ctrl+C).")); return; }
            var seats = new List<Node>();
            foreach (Node n in sel) { Node s = SeatOf(n); if (s != null && !seats.Contains(s)) seats.Add(s); }
            if (poseClipboard.Count == 0) seats.Clear();
            if (seats.Count == 0 && objClipboard.Count == 0) { Say(ModLang.T("Sélectionne le ou les bricktrons qui reçoivent la pose (Ctrl+clic pour plusieurs).", "Select the bricktron(s) that receive the pose (Ctrl+click for several).")); return; }
            if (Clip == null) return;
            Commit();
            BeginChange();
            int objs = PasteObjects();
            foreach (Node seat in seats)
            {
                // body: same offset from its rest place as the copied bricktron
                if (clipSeat != null && restPose.ContainsKey(clipSeat) && restPose.ContainsKey(seat))
                {
                    Vector3 np, ne;
                    BodyTransfer(clipSeat, seat, clipBody.P, clipBody.E, out np, out ne);
                    Transform st = seat.Go.transform;
                    st.localPosition = np;
                    st.localRotation = Quaternion.Euler(ne);
                    seat.Euler = ne;
                    Clip.Track(TargetOf(seat), true).Set(animTime, np, ne, st.localScale);
                }
                foreach (Node b in SeatBones(seat))
                {
                    Pose p;
                    string path = b.Bone ? BonePath(b) : null;
                    if (path == null || !poseClipboard.TryGetValue(path, out p)) continue;
                    Transform t = b.Go.transform;
                    t.localPosition = p.P;
                    t.localRotation = Quaternion.Euler(p.E);
                    t.localScale = p.S;
                    b.Euler = p.E;
                    Clip.Track(TargetOf(b), true).Set(animTime, p.P, p.E, p.S); // the whole pose becomes a key
                }
            }
            animDirty = true;
            animEdits++;
            ApplyAnim();
            Say(ModLang.French
                ? "Pose collée" + (seats.Count > 0 ? " sur " + seats.Count + " bricktron(s)" : "") + (objs > 0 ? (seats.Count > 0 ? " et " : " sur ") + objs + " objet(s)" : "") + " à " + ModelIO.Fmt(animTime) + " s."
                : "Pose pasted" + (seats.Count > 0 ? " on " + seats.Count + " bricktron(s)" : "") + (objs > 0 ? (seats.Count > 0 ? " and " : " on ") + objs + " object(s)" : "") + " at " + ModelIO.Fmt(animTime) + " s.");
        }

        // ---------------------------------------------------------------- 1.12.0: copy / paste ONE bone (Ctrl+Shift+C, Ctrl+Shift+V)
        // The rotation of the selected bone at the current instant (its key there, or its pose between two keys),
        // pasted on the selected bones (of any bricktron of the model) as a key at the current instant. Rotation
        // only: a bone's position and scale are its place in the skeleton (each bone keeps its own). Ctrl+C / Ctrl+V
        // (whole pose) are unchanged.
        Vector3 boneClipRot;
        string boneClipName;

        static bool IsAnimBone(Node n) { return n != null && n.Bone && n.AnimTarget != null; }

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

        // ---------------------------------------------------------------- undo (state of the animation file)
        // 1.12.1: frozen copy sharing what did not change with the previous one (AnimFile.Frozen), instead of the
        // whole file as JSON text at each change
        AnimSnap lastAnimSnap;

        object AnimState()
        {
            if (anim == null) return null;
            var st = new AnimSnap { File = AnimFile.Frozen(anim, lastAnimSnap != null ? lastAnimSnap.File : null), ClipIdx = clipIdx };
            lastAnimSnap = st;
            return st;
        }

        void AnimRestore(object o)
        {
            var st = o as AnimSnap;
            if (st == null) return;
            anim = st.File.Copy();
            clipIdx = st.ClipIdx;
            clipIdx = Mathf.Clamp(clipIdx, 0, Mathf.Max(0, anim.clips.Count - 1));
            animDirty = true;
            objClipboard.Clear(); // the attachment may have changed: copied poses no longer valid
            SyncAttach(); // the attachment is part of the undone state
            ApplyAnim();
        }

        // ---------------------------------------------------------------- left panel
        void AnimPanel(Rect r)
        {
            GUI.Box(r, GUIContent.none, sPanel);
            GUI.Label(new Rect(r.x, r.y, r.width, 26), "Animations", sHead);
            float x = r.x + 10, y = r.y + 32, w = r.width - 20;
            if (!tcHint.Hit(animModel, null, Lang, 0, 0f)) tcHint.Text = AnimHint();
            GUI.Label(new Rect(x, y, w, 30), tcHint.Text, sMuted);
            y += 34;
            Node toolCand = ToolSeatCandidate();
            bool ge0 = GUI.enabled;
            GUI.enabled = ge0 && toolCand != null;
            if (!tcToolBtn.Hit(toolCand != null ? toolCand.Name : null, null, (seatRigOf.Count == 0 ? 1 : 0) | (toolCand != null ? 2 : 0) | (Lang << 2), 0, 0f))
                tcToolBtn.Text = seatRigOf.Count == 0 ? ModLang.T("Outils du dos (aucun bricktron)", "Back tools (no bricktron)") : toolCand != null ? ModLang.T("Outils du dos : ", "Back tools: ") + toolCand.Name : ModLang.T("Outils du dos (sélectionne un bricktron)", "Back tools (select a bricktron)");
            if (GUI.Button(new Rect(x, y, w, 24), tcToolBtn.Text, sBtn)) EnterTools(toolCand);
            GUI.enabled = ge0;
            y += 30;
            float listH = Mathf.Min(anim.clips.Count * 23 + 4, 190);
            Rect list = new Rect(r.x, y, r.width, listH);
            animScroll = GUI.BeginScrollView(list, animScroll, new Rect(0, 0, list.width - 16, anim.clips.Count * 23));
            for (int i = 0; i < anim.clips.Count; i++)
            {
                AnimClip c = anim.clips[i];
                int keys = 0;
                foreach (AnimTrack t in c.tracks) keys += t.keys.Count;
                TextCache row = ClipRowCache(i);
                if (!row.Hit(c.name, null, keys, (c.loop ? 1 : 0) | (Lang << 1), c.length))
                    row.Text = c.name + "   " + F(c.length) + " s" + (c.loop ? ModLang.T(" (boucle)", " (loop)") : "") + (keys > 0 ? "   •" + keys : "");
                if (GUI.Button(new Rect(4, i * 23, list.width - 24, 22), row.Text, i == clipIdx ? sRowSel : sRow) && i != clipIdx)
                { Commit(); clipIdx = i; animTime = 0; animPlaying = false; ApplyAnim(); }
            }
            GUI.EndScrollView();
            y += listH + 6;
            GUI.SetNextControlName("newClip");
            newClipName = GUI.TextField(new Rect(x, y, w - 76, 24), newClipName ?? "", sField);
            if (string.IsNullOrEmpty(newClipName) && Focused() != "newClip") GUI.Label(new Rect(x + 6, y, w - 86, 24), ModLang.T("Nouveau clip…", "New clip…"), sMutedMid);
            if (GUI.Button(new Rect(x + w - 72, y, 72, 24), ModLang.T("+ Ajouter", "+ Add"), sBtn) && newClipName.Trim().Length > 0)
            {
                string wanted = newClipName.Trim();
                if (anim.clips.Exists(k => SameName(k.name, wanted))) { Say(ModLang.T("Un clip porte déjà ce nom (accents et majuscules ignorés).", "A clip already has this name (accents and case ignored).")); return; }
                Commit();
                BeginChange();
                anim.clips.Add(new AnimClip { name = newClipName.Trim() });
                clipIdx = anim.clips.Count - 1;
                newClipName = "";
                animDirty = true;
                ApplyAnim();
            }
            y += 32;

            AnimClip cur = Clip;
            if (cur != null)
            {
                GUI.Label(new Rect(r.x, y, r.width, 24), "Clip", sHead);
                y += 28;
                GUI.Label(new Rect(x, y, 58, 22), ModLang.T("Nom", "Name"), sLabel);
                string nm = TextField(new Rect(x + 60, y, w - 60, 22), "clipName", cur.name);
                if (nm != cur.name) { cur.name = nm; animDirty = true; }
                y += 28;
                GUI.Label(new Rect(x, y, 58, 22), ModLang.T("Durée", "Length"), sLabel);
                float len = FloatField(new Rect(x + 60, y, 70, 22), "clipLen", cur.length, true);
                if (Mathf.Abs(len - cur.length) > 1e-5f) { cur.length = Mathf.Clamp(len, 0.05f, 60f); animTime = Mathf.Min(animTime, cur.length); animDirty = true; }
                GUI.Label(new Rect(x + 134, y, 20, 22), "s", sMutedMid);
                y += 28;
                bool loop = GUI.Toggle(new Rect(x, y, w, 20), cur.loop, ModLang.T("  En boucle", "  Loop"), sToggle);
                if (loop != cur.loop) { BeginChange(); cur.loop = loop; animDirty = true; }
                y += 22;
                bool sm = GUI.Toggle(new Rect(x, y, w, 20), cur.smooth, ModLang.T("  Mouvement adouci entre les clés", "  Smoothed movement between keys"), sToggle);
                if (sm != cur.smooth) { Commit(); BeginChange(); cur.smooth = sm; animDirty = true; ApplyAnim(); }
                y += 28;
                if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Copier la pose du bricktron vers les autres", "Copy the bricktron pose to the others"), sBtn)) CopySeatPose();
                y += 28;
                if (GUI.Button(new Rect(x, y, (w - 4) / 2, 24), ModLang.T("Effacer la sélection", "Clear the selection"), sBtn)) ClearSelectionTracks();
                if (GUI.Button(new Rect(x + (w + 4) / 2, y, (w - 4) / 2, 24), ModLang.T("Supprimer le clip", "Delete the clip"), sBtn)) AskDeleteClip(cur);
                y += 32;
            }
            GUI.Label(new Rect(x, y, w, 100), ModLang.T("K : clé · Espace : lecture · Suppr : effacer les clés ici · , et ; : clé précédente / suivante · Ctrl+C / Ctrl+V : copier / coller une pose (bricktron, pièces) · Ctrl+Maj+C / Ctrl+Maj+V : copier la rotation d'un os, la coller sur d'autres", "K: key · Space: play · Del: delete the keys here · , and ;: previous / next key · Ctrl+C / Ctrl+V: copy / paste a pose (bricktron, pieces) · Ctrl+Shift+C / Ctrl+Shift+V: copy a bone's rotation, paste it on others"), sMuted);
            if (GUI.Button(new Rect(x, r.yMax - 64, w, 28), ModLang.T("Enregistrer les animations", "Save the animations"), sBtnOn)) SaveAnim();
            if (GUI.Button(new Rect(x, r.yMax - 32, w, 26), ModLang.T("Quitter le mode Animation", "Leave Animation mode"), sBtn)) ExitAnim();
        }

        // in its own method: the closure is made only on the click (made at each drawing when it was in AnimPanel)
        void AskDeleteClip(AnimClip cur)
        {
            confirmText = ModLang.T("Supprimer le clip « ", "Delete the clip \"") + cur.name + ModLang.T(" » ?", "\"?");
            confirmYes = () => { BeginChange(); anim.clips.Remove(cur); clipIdx = Mathf.Clamp(clipIdx, 0, Mathf.Max(0, anim.clips.Count - 1)); animDirty = true; ApplyAnim(); };
            popup = Popup.Confirm;
        }

        // ---------------------------------------------------------------- timeline
        void Timeline(Rect r)
        {
            AnimClip c = Clip;
            GUI.Box(r, GUIContent.none, sPanel);
            if (c == null) { GUI.Label(new Rect(r.x + 10, r.y + 10, r.width - 20, 24), ModLang.T("Aucun clip.", "No clip."), sMuted); return; }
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

        static bool SameName(string a, string b)
        {
            Func<string, string> n = x =>
            {
                var sb = new System.Text.StringBuilder();
                foreach (char ch in (x ?? "").Normalize(System.Text.NormalizationForm.FormD))
                    if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark && !char.IsWhiteSpace(ch)) sb.Append(char.ToLowerInvariant(ch));
                return sb.ToString();
            };
            return n(a) == n(b);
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
            if (!animMode || rigMode) return false;
            if (ctrl && Input.GetKeyDown(KeyCode.S)) { SaveAnim(); return true; }
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (ctrl && shift && Input.GetKeyDown(KeyCode.C)) { CopyBone(); return true; }   // 1.12.0: one bone
            if (ctrl && shift && Input.GetKeyDown(KeyCode.V)) { PasteBone(); return true; }
            if (ctrl && Input.GetKeyDown(KeyCode.C)) { CopyPose(); return true; }
            if (ctrl && Input.GetKeyDown(KeyCode.V)) { PastePose(); return true; }
            if (ctrl) return false;
            if (Input.GetKeyDown(KeyCode.K)) { KeySelection(); return true; }
            if (Input.GetKeyDown(KeyCode.Space)) { TogglePlay(); return true; }
            if (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace)) { DeleteKeysHere(); return true; }
            if (Input.GetKeyDown(KeyCode.Comma)) { JumpKey(-1); return true; }
            if (Input.GetKeyDown(KeyCode.Semicolon) || Input.GetKeyDown(KeyCode.Period)) { JumpKey(1); return true; }
            return false;
        }
    }
}
