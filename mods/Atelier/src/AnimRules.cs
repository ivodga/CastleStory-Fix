// Castle Story Fix - Atelier 1.13.0: checks of a template's rules (Mod Manager AnimRules), shown as warnings.
//
// Run only when something may have changed: 0.3 s after the last edit (keys, clips, variant), never while playing or
// dragging, or with the « Vérifier » button; never per frame (each check reads the whole animation file). A warning
// gives its clip and instant: clicking it shows them; the timeline marks the warnings of the clip shown.
using System;
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        const float RulesDelay = 0.3f;
        readonly List<RuleResult> rules = new List<RuleResult>();
        string[] ruleLines;          // texts of the warnings (language ruleLang), made with the check
        int ruleLang = -1, rulesEdits = -1;
        bool rulesDue, rulesPending, rulesRan;
        float rulesAt;
        readonly Dictionary<Node, AnimSkeleton> skeletons = new Dictionary<Node, AnimSkeleton>();

        bool HasRules { get { return animTemplate != null && animTemplate.Rules.Count > 0; } }

        // AnimTick, outside playback and dragging: a few comparisons, the check itself once the edits have stopped.
        void RulesTick()
        {
            if (!HasRules) return;
            if (animEdits != rulesEdits || rulesDue)
            {
                rulesEdits = animEdits;
                rulesDue = false;
                rulesPending = true;
                rulesAt = Time.realtimeSinceStartup + RulesDelay;
            }
            if (rulesPending && Time.realtimeSinceStartup >= rulesAt) RunRules();
        }

        void RunRules()
        {
            rulesPending = false;
            rules.Clear();
            ruleLines = null;
            if (!HasRules || anim == null) return;
            try
            {
                var ctx = new RuleContext { Template = animTemplate, Set = AnimSet.From(anim.ToDoc()), Variant = animVariant, Skeleton = SkeletonOf };
                AnimRules.Check(ctx, rules);
            }
            catch (Exception e)
            {
                AtelierPlugin.Log.LogWarning("Workshop: template rules not checked (" + e.Message + ")");
                rules.Add(new RuleResult { Time = -1f, Fr = "vérification impossible (" + e.Message + ")", En = "check not possible (" + e.Message + ")" });
            }
            rulesRan = true;
        }

        // Rest skeleton of an actor (role of the template): its bones and the transforms that link them to the
        // character root, rest pose from its rig; placed at the actor's rest place in the scene. Kept per scene.
        AnimSkeleton SkeletonOf(string role)
        {
            Actor a = animTemplate != null ? animTemplate.ActorOf(role) : null;
            Node seat = null;
            if (a != null) { foreach (Node s in animSeats) if (s.Id == a.PartId) { seat = s; break; } }
            else if (animSeats.Count > 0 && string.IsNullOrEmpty(role)) seat = animSeats[0];
            if (seat == null || seat.CharRig == null || seat.CharRig.Root == null || seat.BoneList == null) return null;
            AnimSkeleton sk;
            if (skeletons.TryGetValue(seat, out sk)) return sk;
            Rig rig = seat.CharRig;
            Transform top = rig.Root.transform;
            var seen = new HashSet<Transform>();
            var paths = new List<string>(); var ps = new List<Vector3>(); var qs = new List<Quaternion>(); var ss = new List<Vector3>();
            foreach (Node b in seat.BoneList)
                for (Transform t = b.Go != null ? b.Go.transform : null; t != null && t != top; t = t.parent)
                {
                    if (!seen.Add(t)) break;
                    Vector3 p, s; Quaternion q;
                    if (!rig.RestOf(t, out p, out q, out s)) continue;
                    paths.Add(rig.PathOf(t)); ps.Add(p); qs.Add(q); ss.Add(s);
                }
            sk = new AnimSkeleton(paths, ps, qs, ss);
            Pose rest;
            if (restPose.TryGetValue(seat, out rest)) { sk.RootP = rest.P; sk.RootQ = Quaternion.Euler(rest.E); }
            skeletons[seat] = sk;
            return sk;
        }

        // ---- panel rows
        void RulesRows(ref float y, float x, float w, float fullW)
        {
            if (!HasRules) return;
            GUI.Label(new Rect(0, y, fullW, 24), ModLang.T("Vérifications", "Checks"), sHead);
            if (GUI.Button(new Rect(fullW - 84, y + 2, 78, 20), ModLang.T("Vérifier", "Check"), sBtn)) { Commit(); RunRules(); }
            y += 28;
            if (rulesPending) { GUI.Label(new Rect(x, y, w, 18), ModLang.T("…", "…"), sMutedLine); y += 22; return; }
            if (!rulesRan) return;
            if (rules.Count == 0) { GUI.Label(new Rect(x, y, w, 18), ModLang.T("Tout est bon.", "Everything is fine."), sMutedLine); y += 22; return; }
            if (ruleLines == null || ruleLang != Lang)
            {
                ruleLang = Lang;
                ruleLines = new string[rules.Count];
                for (int i = 0; i < rules.Count; i++)
                {
                    RuleResult rr = rules[i];
                    string where = (rr.Clip ?? "") + (rr.Time >= 0f ? " (" + ModelIO.Fmt(rr.Time) + " s)" : "");
                    ruleLines[i] = "⚠ " + (where.Length > 0 ? where + " : " : "") + (ModLang.French ? rr.Fr : rr.En);
                }
            }
            for (int i = 0; i < rules.Count; i++)
            {
                if (GUI.Button(new Rect(x, y, w, 36), ruleLines[i], sRowWrap)) ShowRule(rules[i]);
                y += 38;
            }
        }

        // A warning clicked: its clip, at its instant (every result carries one, Custom rules included; -1: the whole clip).
        void ShowRule(RuleResult r)
        {
            int ci = r.Clip != null ? FindClip(r.Clip) : -1;
            if (ci < 0) return;
            SelectClip(ci);
            if (r.Time >= 0f && Clip != null) { Commit(); animTime = Mathf.Clamp(r.Time, 0f, Clip.length); animPlaying = false; ApplyAnim(); }
        }

        // Timeline: a mark at the instant of each warning of the clip shown (no allocation).
        void RuleMarks(Rect bar, AnimClip c)
        {
            if (rules.Count == 0) return;
            for (int i = 0; i < rules.Count; i++)
            {
                RuleResult rr = rules[i];
                if (rr.Time < 0f || !string.Equals(rr.Clip, c.name)) continue;
                GUI.Box(new Rect(Px(rr.Time, bar.x, bar.width, c.length) - 2, bar.y + 14, 4, 12), GUIContent.none, sWarn);
            }
        }
    }
}
