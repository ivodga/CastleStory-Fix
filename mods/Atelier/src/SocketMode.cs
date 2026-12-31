// Castle Story Fix - Atelier 1.13.0: « objet tenu » templates (Kind = Socket): an object held by a bone of an actor,
// placed once (no timeline) while the game's own animations play on the actor.
//
// Replaces the back tools that were hidden inside Animation mode (1.4 to 1.12): the mod that reads the place declares
// the actor, the bone, the objects (Props) and reads / writes its own file (SocketSpec.Read / Write; Auto: the place the
// game computes when none is saved). An object is shown from its Asset (a catalogue key, a Workshop model, none: a
// marker), or is a part of the template's scene with its children (ScenePart, e.g. the ladder held in the scene). The
// place is the object's pose in the frame of the bone. Edits are written only by « Enregistrer »; « Revenir au calcul
// auto » saves "no place" (Write null). An object with no saved place and no Auto (the game computes it on a live
// unit, like the back tools) is hidden and said to be automatic until it is placed by hand. MirrorSecond: the second
// copy the game shows, mirrored across the actor's middle plane.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        bool socketMode, socketUnsaved;
        AnimTemplate socketTemplate;
        Node socketActor, socketBone, anchorNode, propNode;
        bool propFromScene;          // propNode is a part of the template's scene (ScenePart): kept when another is shown
        bool propHiddenAuto;         // no saved place and no Auto: hidden, the game places it itself
        string socketProp;           // id of the object shown

        // Not-yet-saved change of an object's place: a place set by hand, or back to the game's automatic place.
        sealed class PropEdit { internal bool Auto; internal SocketPose Pose; }
        readonly Dictionary<string, PropEdit> propEdits = new Dictionary<string, PropEdit>();

        GameObject ghost;            // MirrorSecond: the mirrored second copy
        bool showGhost = true;
        Matrix4x4 ghostAnchorRest;   // the bone in the actor's root frame, rest pose
        Rig socketRig;
        Vector2 socketClipScroll;
        readonly List<TextCache> tcProps = new List<TextCache>();
        readonly TextCache tcSocketTitle = new TextCache();

        // undo entry of the object's place (Hidden: it was at the game's automatic place; Edit: its unsaved change)
        sealed class SocketSnap { internal string Prop; internal Vector3 P, E, S; internal bool Hidden; internal PropEdit Edit; }

        void EnterSocket(AnimTemplate t)
        {
            SocketSpec spec = t.Socket;
            if (spec == null || spec.Props.Count == 0) { Say(ModLang.T("Template sans objet à placer.", "Template without an object to place.")); return; }
            Actor actor = t.ActorOf(spec.Role);
            ModelFile scene = null;
            if (t.BuildScene != null || !string.IsNullOrEmpty(t.SceneModel))
            {
                string why;
                scene = TemplateScene(t, DefaultVariant(t), out why);
                if (scene == null) { Say(ModLang.T("Template « ", "Template \"") + TemplateName(t) + ModLang.T(" » : scène introuvable (", "\": scene not found (") + why + ")"); return; }
            }
            if (scene == null)
            {
                // no scene: the actor alone, at the centre (its character key comes from the template)
                if (actor == null || string.IsNullOrEmpty(actor.Asset)) { Say(ModLang.T("Template « ", "Template \"") + TemplateName(t) + ModLang.T(" » : ni scène ni personnage déclaré", "\": no scene and no character declared")); return; }
                scene = new ModelFile { name = t.Id };
                scene.parts.Add(new PartDto { id = actor.PartId > 0 ? actor.PartId : 1, name = actor.Role, asset = actor.Asset, pos = new float[3], rot = new float[3], scale = new[] { 1f, 1f, 1f } });
            }
            Commit0();
            StashModel();
            socketMode = true;
            socketTemplate = t;
            try
            {
                restRestPose = true;
                try { Restore(scene, false); }
                finally { restRestPose = false; }
                socketActor = null;
                foreach (Node n in All()) if (!n.Bone && n.CharRig != null && (actor == null || n.Id == actor.PartId)) { socketActor = n; break; }
                string boneName = spec.BoneNow();
                socketBone = socketActor != null ? SocketBoneOf(socketActor, boneName) : null;
                if (socketBone == null)
                {
                    Say(ModLang.T("Os « ", "Bone \"") + boneName + ModLang.T(" » introuvable sur l'acteur : rien à placer.", "\" not found on the actor: nothing to place."));
                    LeaveSocketNow();
                    return;
                }
                foreach (Node n in All()) n.Locked = true;
                socketRig = socketActor.CharRig;
                anchorNode = NewNode(socketBone.Name, null, null);
                anchorNode.Locked = true;
                anchorNode.Go.transform.SetParent(socketBone.Go.transform, false);
                propEdits.Clear(); socketUnsaved = false;
                ShowProp(spec.Props[0]);
                Bounds b = socketRig.WorldBounds();
                target = b.center;
                dist = Mathf.Max(1.2f, b.extents.magnitude * 2.6f);
                View(-30, 15);
                Say(ModLang.T("Objet tenu : place l'objet, puis « Enregistrer ». Les animations du jeu peuvent tourner pendant le réglage.", "Held object: place the object, then \"Save\". The game animations can play while you set it."));
            }
            catch (Exception e)
            {
                // never left half-built: back to the model as it was
                AtelierPlugin.Log.LogError("Workshop: held-object mode not opened\n" + e);
                Say(ModLang.T("Objet tenu impossible : ", "Held object not possible: ") + e.Message);
                if (socketMode) LeaveSocketNow();
            }
        }

        // The bone by its path from the character root, or by its own name.
        static Node SocketBoneOf(Node actor, string bone)
        {
            if (actor.BoneList == null || string.IsNullOrEmpty(bone)) return null;
            foreach (Node b in actor.BoneList) if (b.BonePath == bone) return b;
            foreach (Node b in actor.BoneList) if (b.Go != null && b.BonePath != null && (b.BonePath.EndsWith("/" + bone, StringComparison.Ordinal) || b.Go.name == bone)) return b;
            return null;
        }

        void ShowProp(SocketProp prop)
        {
            if (propNode != null)
            {
                KeepShownEdit();
                if (propFromScene) { propNode.Locked = true; propNode.Go.SetActive(!propNode.Hidden); }   // part of the scene: stays
                else Remove(propNode);
                propNode = null;
            }
            if (ghost != null) { Destroy(ghost); ghost = null; }
            sel.Clear();
            socketProp = prop.Id;
            propFromScene = false;
            propHiddenAuto = false;
            Node part;
            CatEntry e;
            string asset = prop.Asset;
            if (prop.ScenePart >= 0 && byId.TryGetValue(prop.ScenePart, out part) && !part.Bone)
            {
                // a part of the template's scene, with its children: put in the bone's frame (same place), movable now
                Reparent(part, anchorNode);
                part.Locked = false;
                propNode = part;
                propFromScene = true;
            }
            else if (!string.IsNullOrEmpty(asset) && Catalog.TryGet(asset, out e))
            {
                propNode = NewNode(PropName(prop), e.Key, anchorNode);
                if (socketTemplate.Socket.MirrorSecond)
                {
                    ghost = new GameObject("~ghost");
                    ghost.layer = L;
                    ghost.transform.SetParent(root.transform, false);
                    Catalog.Spawn(e, ghost.transform, L);
                }
            }
            else
            {
                if (prop.ScenePart >= 0) AtelierPlugin.Log.LogWarning("Workshop: scene part " + prop.ScenePart + " of " + prop.Id + " not found");
                propNode = NewNode(PropName(prop), null, anchorNode);
                string mp = string.IsNullOrEmpty(asset) ? null : ModelReader.Find(asset + ".json", OwnerFolder(socketTemplate), asset + ".json");
                if (mp != null)
                {
                    try { AddModelUnder(ModelIO.FromJson(File.ReadAllText(mp)), propNode); }
                    catch (Exception ex) { AtelierPlugin.Log.LogWarning("Workshop: model of " + asset + " not shown (" + ex.Message + ")"); }
                }
            }
            PropEdit ed;
            if (propEdits.TryGetValue(prop.Id, out ed)) { if (ed.Auto) ShowAuto(); else { SetPropPose(ed.Pose); SetPropHidden(false); } }
            else ShowSaved();
            if (ghost != null && !socketRig.RestInRoot(socketBone.Go.transform, out ghostAnchorRest)) { Destroy(ghost); ghost = null; }
            undo.Clear();
            redo.Clear();
            if (!propHiddenAuto) sel.Add(propNode);
        }

        static string PropName(SocketProp p) { return ModLang.T(p.NameFr ?? p.NameEn ?? p.Id, p.NameEn ?? p.NameFr ?? p.Id); }

        // The saved place of the object shown; none saved: the automatic place.
        void ShowSaved()
        {
            SocketPose p = null;
            try { p = socketTemplate.Socket.Read != null ? socketTemplate.Socket.Read(socketProp) : null; }
            catch (Exception ex) { AtelierPlugin.Log.LogWarning("Workshop: place of " + socketProp + " not read (" + ex.Message + ")"); }
            if (p != null) { SetPropPose(p); SetPropHidden(false); }
            else ShowAuto();
        }

        // The place the game computes (Auto); without Auto the game places it on a live unit: hidden, said automatic.
        void ShowAuto()
        {
            SocketPose p = null;
            try { p = socketTemplate.Socket.Auto != null ? socketTemplate.Socket.Auto(socketProp) : null; }
            catch (Exception ex) { AtelierPlugin.Log.LogWarning("Workshop: automatic place of " + socketProp + " not computed (" + ex.Message + ")"); }
            if (p != null) { SetPropPose(p); SetPropHidden(false); }
            else SetPropHidden(true);
        }

        void SetPropHidden(bool h)
        {
            propHiddenAuto = h;
            if (propNode != null) propNode.Go.SetActive(!h);
            if (ghost != null && h) ghost.SetActive(false);
        }

        // « Placer à la main »: an automatic place the Workshop cannot show becomes a place set from the bone.
        void PlaceByHand()
        {
            if (propNode == null || !propHiddenAuto) return;
            PushSocketUndo();
            SetPropPose(new SocketPose());
            SetPropHidden(false);
            propEdits[socketProp] = new PropEdit { Pose = PoseOfProp() };
            socketUnsaved = true;
            sel.Clear();
            sel.Add(propNode);
        }

        // The pieces of a model shown under a node (an object of a held-object template), locked.
        void AddModelUnder(ModelFile f, Node under)
        {
            var map = new Dictionary<int, Node>();
            foreach (PartDto p in f.parts)
            {
                Node n = NewNode(string.IsNullOrEmpty(p.name) ? (p.asset ?? "") : p.name, string.IsNullOrEmpty(p.asset) ? null : p.asset, under);
                n.Locked = true;
                Transform t = n.Go.transform;
                t.localPosition = ModelIO.V(p.pos, Vector3.zero);
                n.Euler = ModelIO.V(p.rot, Vector3.zero);
                t.localEulerAngles = n.Euler;
                t.localScale = ModelIO.V(p.scale, Vector3.one);
                SetMirror(n, p.mirror);
                n.Mat = p.material; n.Col = p.color;
                if (!MatLook.IsDefault(n.Mat, n.Col)) BuildVisual(n);
                if (p.hidden) { n.Hidden = true; n.Go.SetActive(false); }
                if (p.id > 0) map[p.id] = n;
            }
            foreach (PartDto p in f.parts)
            {
                Node n, par;
                if (p.parent == 0 || !map.TryGetValue(p.id, out n) || !map.TryGetValue(p.parent, out par) || par == n || IsUnder(par, n)) continue;
                under.Kids.Remove(n);
                n.Parent = par;
                par.Kids.Add(n);
                n.Go.transform.SetParent(par.Go.transform, false);
            }
        }

        SocketPose PoseOfProp()
        {
            Transform t = propNode.Go.transform;
            return new SocketPose { Pos = t.localPosition, Euler = propNode.Euler, Scale = t.localScale };
        }

        void SetPropPose(SocketPose p)
        {
            Transform t = propNode.Go.transform;
            t.localPosition = p.Pos;
            propNode.Euler = p.Euler;
            t.localEulerAngles = p.Euler;
            t.localScale = p.Scale;
        }

        // The edit of the object shown, with its place as it is now (a place set by hand follows the object).
        void KeepShownEdit()
        {
            PropEdit ed;
            if (propNode != null && propEdits.TryGetValue(socketProp, out ed) && !ed.Auto) ed.Pose = PoseOfProp();
        }

        // MirrorSecond, each frame of the mode (matrices only, no allocation): the object reflected through the actor's
        // middle plane (x = 0 of its root, rest pose), in the bone's frame so that it follows the bone like the game's.
        void GhostTick()
        {
            if (ghost == null || propNode == null || socketBone == null) return;
            bool on = showGhost && !propHiddenAuto;
            ghost.SetActive(on);
            if (!on) return;
            Transform t = propNode.Go.transform;
            Matrix4x4 r = Matrix4x4.Scale(new Vector3(-1f, 1f, 1f));
            Matrix4x4 n = ghostAnchorRest.inverse * r * ghostAnchorRest * Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * r;
            Vector3 gp, gs; Quaternion gq;
            Catalog.Decompose(socketBone.Go.transform.localToWorldMatrix * n, out gp, out gq, out gs);
            ghost.transform.position = gp;
            ghost.transform.rotation = gq;
            ghost.transform.localScale = new Vector3(-gs.x, gs.y, gs.z);
        }

        // Each frame of the mode: only the object can be selected (nothing else must move); hidden: nothing.
        void SocketTick()
        {
            if (!socketMode) return;
            if (propNode == null || propHiddenAuto) { if (sel.Count > 0) sel.Clear(); return; }
            if (sel.Count != 1 || sel[0] != propNode) { sel.Clear(); sel.Add(propNode); }
        }

        void SaveSocket()
        {
            if (!socketMode || socketTemplate.Socket.Write == null) { Say(ModLang.T("Ce template ne sait pas enregistrer.", "This template cannot save.")); return; }
            KeepShownEdit();
            int n = 0;
            try
            {
                foreach (var kv in propEdits) { socketTemplate.Socket.Write(kv.Key, kv.Value.Auto ? null : kv.Value.Pose); n++; }   // null: back to the automatic place
                propEdits.Clear();
                socketUnsaved = false;
                Say(n > 0 ? ModLang.T("Enregistré : ", "Saved: ") + n + ModLang.T(" place(s) d'objet ; le jeu les relit sous 2 s.", " object place(s); the game reads them back within 2 s.") : ModLang.T("Rien à enregistrer.", "Nothing to save."));
            }
            catch (Exception e) { Say(ModLang.T("Enregistrement impossible : ", "Saving failed: ") + e.Message); }
        }

        // Back to the saved place of the object shown (its edits are dropped; undoable).
        void RevertProp()
        {
            if (propNode == null) return;
            PushSocketUndo();
            propEdits.Remove(socketProp);
            ShowSaved();
            socketUnsaved = propEdits.Count > 0;
        }

        // « Revenir au calcul auto »: shows the place the game computes; saving writes "no place" for this object.
        void AutoProp()
        {
            if (propNode == null) return;
            PushSocketUndo();
            propEdits[socketProp] = new PropEdit { Auto = true };
            ShowAuto();
            socketUnsaved = true;
        }

        // BeginChange (gizmo, fields) in this mode: the place is now set by hand.
        void SocketBeginChange()
        {
            if (propNode == null) return;
            PushSocketUndo();
            PropEdit ed;
            if (!propEdits.TryGetValue(socketProp, out ed) || ed.Auto) propEdits[socketProp] = new PropEdit { Pose = PoseOfProp() };
            socketUnsaved = true;
        }

        void PushSocketUndo()
        {
            undo.Add(SocketState());
            if (undo.Count > UndoMax) undo.RemoveAt(0);
            redo.Clear();
        }

        SocketSnap SocketState()
        {
            Transform t = propNode.Go.transform;
            PropEdit ed, copy = null;
            if (propEdits.TryGetValue(socketProp, out ed)) copy = new PropEdit { Auto = ed.Auto, Pose = ed.Auto ? null : PoseOfProp() };
            return new SocketSnap { Prop = socketProp, P = t.localPosition, E = propNode.Euler, S = t.localScale, Hidden = propHiddenAuto, Edit = copy };
        }

        // Undo / redo of the object's place: from swaps with to (each object shown has its own stacks: ShowProp).
        void SocketSwap(List<object> from, List<object> to)
        {
            if (propNode == null || from.Count == 0) return;
            var s = (SocketSnap)from[from.Count - 1];   // a held-object undo entry is always a SocketSnap
            from.RemoveAt(from.Count - 1);
            if (s.Prop != socketProp) return;
            to.Add(SocketState());
            Transform t = propNode.Go.transform;
            t.localPosition = s.P; propNode.Euler = s.E; t.localEulerAngles = s.E; t.localScale = s.S;
            SetPropHidden(s.Hidden);
            if (s.Edit == null) propEdits.Remove(socketProp);
            else propEdits[socketProp] = new PropEdit { Auto = s.Edit.Auto, Pose = s.Edit.Pose };
            socketUnsaved = propEdits.Count > 0;
        }

        void ExitSocket(Action then = null)
        {
            if (socketUnsaved)
            {
                Ask(ModLang.T("Les places d'objet ne sont pas enregistrées. Quitter quand même ?", "The object places are not saved. Leave anyway?"),
                    () => { socketUnsaved = false; ExitSocket(then); }, null);
                return;
            }
            LeaveSocketNow();
            if (then != null) then();
        }

        void LeaveSocketNow()
        {
            try
            {
                if (socketRig != null) socketRig.Rest();
                if (ghost != null) Destroy(ghost);
            }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: leaving the held-object mode\n" + e); }
            finally
            {
                ghost = null;
                socketRig = null;
                socketActor = socketBone = anchorNode = propNode = null;
                propFromScene = propHiddenAuto = false;
                socketProp = null;
                socketTemplate = null;
                socketMode = false;
                propEdits.Clear(); socketUnsaved = false;
                UnstashModel();
            }
        }

        bool SocketShortcuts(bool ctrl)
        {
            if (ctrl && Input.GetKeyDown(KeyCode.S)) { SaveSocket(); return true; }
            return false;
        }

        void SocketPanel(Rect r)
        {
            GUI.Box(r, GUIContent.none, sPanel);
            if (!tcSocketTitle.Hit(socketTemplate.Id, null, (socketUnsaved ? 1 : 0) | (Lang << 1), 0, 0f))
                tcSocketTitle.Text = TemplateName(socketTemplate) + (socketUnsaved ? " •" : "");
            GUI.Label(new Rect(r.x, r.y, r.width, 26), tcSocketTitle.Text, sHead);
            float x = r.x + 10, y = r.y + 34, w = r.width - 20;
            GUI.Label(new Rect(x, y, w, 30), ModLang.T("Choisis l'objet, place-le sur l'os, puis enregistre.", "Choose the object, place it on the bone, then save."), sMuted);
            y += 32;
            List<SocketProp> props = socketTemplate.Socket.Props;
            for (int i = 0; i < props.Count; i++)
            {
                SocketProp sp = props[i];
                while (tcProps.Count <= i) tcProps.Add(new TextCache());
                PropEdit ed;
                int st = !propEdits.TryGetValue(sp.Id, out ed) ? 0 : ed.Auto ? 2 : 1;
                if (!tcProps[i].Hit(sp.Id, null, st, Lang, 0f)) tcProps[i].Text = PropName(sp) + (st == 1 ? " •" : st == 2 ? ModLang.T(" • auto", " • auto") : "");
                if (GUI.Button(new Rect(x, y, w, 24), tcProps[i].Text, sp.Id == socketProp ? sBtnOn : sBtn) && sp.Id != socketProp) ShowProp(sp);
                y += 26;
            }
            GUI.Label(new Rect(x, y, w, 16), ModLang.T("• = place modifiée, pas encore enregistrée", "• = place changed, not saved yet"), sMutedLine);
            y += 22;
            if (propHiddenAuto)
            {
                GUI.Label(new Rect(x, y, w, 34), ModLang.T("Place automatique (calculée par le jeu).", "Automatic place (computed by the game)."), sMuted);
                y += 36;
                if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Placer à la main", "Place by hand"), sBtn)) PlaceByHand();
                y += 30;
            }
            if (GUI.Button(new Rect(x, y, w, 28), ModLang.T("Enregistrer", "Save"), sBtnOn)) SaveSocket();
            y += 32;
            if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Revenir à la place enregistrée", "Back to the saved place"), sBtn)) RevertProp();
            y += 28;
            if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Revenir au calcul auto", "Back to automatic computation"), sBtn)) AutoProp();
            y += 28;
            if (socketTemplate.Socket.MirrorSecond && ghost != null)
            {
                showGhost = GUI.Toggle(new Rect(x, y, w, 20), showGhost, ModLang.T("  Voir le 2e objet (reflet croisé)", "  Show the 2nd object (crossed reflection)"), sToggle);
                y += 24;
            }
            y += 4;

            GUI.Label(new Rect(r.x, y, r.width, 24), ModLang.T("Animations du jeu", "Game animations"), sHead);
            y += 28;
            if (socketRig != null)
            {
                bool playing = socketRig.Playing != null;
                if (GUI.Button(new Rect(x, y, (w - 4) / 2, 24), ModLang.T("Pose de repos", "Rest pose"), !playing ? sBtnOn : sBtn)) socketRig.Rest();
                bool ge = GUI.enabled;
                GUI.enabled = playing && ge;
                if (GUI.Button(new Rect(x + (w + 4) / 2, y, (w - 4) / 2, 24), socketRig.Paused ? ModLang.T("Lecture", "Play") : "Pause", sBtn)) socketRig.Paused = !socketRig.Paused;
                GUI.enabled = ge;
                y += 30;
                Rect list = new Rect(r.x, y, r.width, r.yMax - y - 40);
                socketClipScroll = GUI.BeginScrollView(list, socketClipScroll, new Rect(0, 0, list.width - 16, socketRig.Clips.Count * 22));
                for (int i = 0; i < socketRig.Clips.Count; i++)
                {
                    AnimationClip c = socketRig.Clips[i];
                    if (GUI.Button(new Rect(4, i * 22, list.width - 24, 21), RigClipName(socketRig.Clips, i), socketRig.Playing == c ? sRowSel : sRow)) socketRig.Play(c);
                }
                if (socketRig.Clips.Count == 0) GUI.Label(new Rect(8, 4, list.width - 30, 40), ModLang.T("Aucune animation trouvée.", "No animation found."), sMuted);
                GUI.EndScrollView();
            }
            if (GUI.Button(new Rect(x, r.yMax - 34, w, 26), ModLang.T("Quitter", "Leave"), sBtn)) ExitSocket();
        }
    }
}
