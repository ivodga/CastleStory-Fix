// Castle Story Fix - Atelier: "Back tools", built into Animation mode.
// A bricktron of the model is chosen (or a lone bricktron if the scene is empty), the tool is attached to it
// and its place on the back is set; the game animations are replayed on that same bricktron.
// During this setting, the model animation is paused (no key is created).
using System;
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        readonly Dictionary<Node, Rig> seatRigOf = new Dictionary<Node, Rig>();
        Node toolSeat;
        bool soloAnim; // lone bricktron (empty scene): only the tools are set, no animation
        List<string> animUndo, animRedo; // animation undo / redo, set aside during the setting

        // Target bricktron: the one in the selection, otherwise the only one in the model.
        Node ToolSeatCandidate()
        {
            foreach (Node n in sel) { Node s = SeatOf(n); if (s != null && seatRigOf.ContainsKey(s)) return s; }
            Node only = null;
            foreach (Node s in seatRigOf.Keys) { if (only != null) return null; only = s; }
            return only;
        }

        void EnterTools(Node seat)
        {
            if (!animMode || rigMode) return;
            Rig r;
            if (seat == null || !seatRigOf.TryGetValue(seat, out r)) { Say(ModLang.T("Sélectionne le bricktron qui portera l'outil.", "Select the bricktron that will carry the tool.")); return; }
            if (r.Anchor == null) { Say(ModLang.T("Point d'accroche du dos introuvable sur ce bricktron.", "Back attachment point not found on this bricktron.")); return; }
            Commit();
            animPlaying = false;
            animUndo = new List<string>(undo);
            animRedo = new List<string>(redo);
            undo.Clear();
            redo.Clear();
            rig = r;
            rig.Rest(); // auto computation and setting from the rest pose, not the clip pose
            toolSeat = seat;
            rigMode = true;
            rigEdited.Clear();
            rigUnapplied = false;
            poses = ToolPoses.Load();
            anchorNode = NewNode(ModLang.T("Dos de ", "Back of ") + seat.Name, null, null);
            anchorNode.Locked = true;
            anchorNode.Go.transform.SetParent(rig.Anchor, false);
            ShowTool("Axe");
            Bounds b = rig.WorldBounds(); // back view, on this bricktron
            target = b.center;
            dist = Mathf.Max(1.2f, b.extents.magnitude * 2.6f);
            View(-30, 15);
            Say(ModLang.T("Outils du dos : place l'outil, puis « Appliquer aux outils ». L'animation du modèle est en pause.", "Back tools: place the tool, then \"Apply to the tools\". The model animation is paused."));
        }

        // Back to the animations (then then, if there is one). Asks for confirmation if the setting is not applied.
        void LeaveTools(Action then = null)
        {
            if (!rigMode) { if (then != null) then(); return; }
            if (rigUnapplied)
            {
                confirmText = ModLang.T("Les réglages des outils ne sont pas appliqués. Revenir quand même ?", "The tool settings are not applied. Go back anyway?");
                confirmYes = () => { rigUnapplied = false; LeaveTools(then); };
                popup = Popup.Confirm;
                return;
            }
            if (ghost != null) Destroy(ghost);
            ghost = null;
            if (anchorNode != null) Remove(anchorNode); // the tool leaves with its attachment
            toolNode = anchorNode = null;
            sel.Clear();
            if (rig != null) rig.Rest(); // skeleton put back in its rest pose...
            rig = null;
            toolSeat = null;
            rigMode = false;
            undo.Clear();
            redo.Clear();
            if (animUndo != null) undo.AddRange(animUndo);
            if (animRedo != null) redo.AddRange(animRedo);
            animUndo = animRedo = null;
            ApplyAnim(); // ...then in the clip pose, before any automatic key
            if (then != null) then();
            else if (soloAnim) ExitAnim();
            else Say(ModLang.T("Retour aux animations.", "Back to the animations."));
        }

        // During the setting, only the tool can be selected (nothing else must move).
        void ToolsTick()
        {
            if (!rigMode) return;
            if (toolNode == null) { sel.Clear(); return; }
            if (sel.Count != 1 || sel[0] != toolNode) { sel.Clear(); sel.Add(toolNode); }
        }

        // Default clips and help text according to the animated model.
        internal static bool IsBanner(string model)
        {
            string m = (ModelIO.Clean(model ?? "") ?? "").ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
            return m == "banner" || m == "banniere" || m == "bannière" || m == "portebanniere" || m == "portebannière" || m == "bannerbearer";
        }

        internal static bool IsShong(string model)
        {
            string m = (model ?? "").Trim().ToLowerInvariant();
            return m.StartsWith("shong") || m.StartsWith("hwacha");
        }

        string AnimHint()
        {
            if (IsBanner(animModel)) return ModLang.T("Porte-bannière : Repos, Marche, Course, Brandir, Planter, Planté, Arracher.", "Banner bearer: Repos, Marche, Course, Brandir, Planter, Planté, Arracher.");
            if (IsShong(animModel)) return ModLang.T("Le Shong joue : Repos, Pousser, Reculer, Viser, Tirer, Vide (après la rafale). Le servant est le bricktron du modèle (derrière, au milieu).", "The Shong plays: Repos, Pousser, Reculer, Viser, Tirer, Vide (after the volley). The gunner is the model's bricktron (behind, in the middle).");
            if (animModel != null && animModel.ToLowerInvariant().StartsWith("belier")) return ModLang.T("Le bélier joue : Repos, Pousser, Reculer, Préparer, Chargé, Frapper, Retour.", "The ram plays: Repos, Pousser, Reculer, Préparer, Chargé, Frapper, Retour.");
            return ModLang.T("Les noms des clips comptent pour le jeu (accents et majuscules ignorés).", "The clip names matter to the game (accents and case ignored).");
        }
    }
}
