// Castle Story Fix - Mod Manager 1.31.0: Workshop animation templates, declared by the mods that play the animations.
//
// A template says what a mod expects from a Workshop animation: the file it reads, the scene to animate in (built by
// the mod from its own game values, never hardcoded in the Workshop), the actors, the clips it plays and how the game
// chains them, the rules a good clip follows, and the poses offered as starting points. The Workshop lists the
// registered templates (its Animation mode, Atelier 1.13.0); the game side reads the files through AnimLibrary
// (Modeling.Anim.cs) by template id. Shared by several mods and tied to Workshop files: it belongs here (see the rule
// at the top of Modeling.Stages.cs). Inert until a mod registers: nothing patched, nothing run.
//
// Rules are checked only when asked (the Workshop after an edit, debounced, or its "Check" button), never per frame.
// Main thread only: the registry is not locked (mods register in Awake, the Workshop and the game read it after).
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace CastleStoryFix.Modeling
{
    public enum TemplateKind { Clips, Socket } // Socket: an object held by a bone, placed once (no timeline)

    public sealed class SceneVariant { public string Id, NameFr, NameEn; }

    // A character of the scene: Role (shown, and used by rules), PartId (its part in the scene and in the tracks:
    // "piece:<PartId>", "seat:<PartId>/<bone>"), Asset (character key, "Test.Bricktron").
    public sealed class Actor { public string Role; public int PartId; public string Asset; }

    // A clip the mod plays. Variant: only for that scene variant (null: all). LengthHint: length of a new clip.
    // Optional: the game works without it (the Required rule does not ask for it). Fallback: the clip the game plays
    // instead when this one is missing (shown in the help and in the Required rule's message).
    public sealed class ClipSpec
    {
        public string Name; public bool Loop; public float LengthHint = 1f; public string Variant; public string HelpFr, HelpEn;
        public bool Optional; public string Fallback;
    }

    // How the game chains two clips, for the Workshop's preview: To starts (backwards if ToReversed) after Blend
    // seconds of crossfade; At says when, in words of the mod ("end", "height", ...), shown only. From null: from any
    // clip (or from the standing pose) into To. The first matching entry of the list wins: list the specific From
    // before a From null. BlendFor (optional): the blend the game really uses, computed from the To clip as written
    // (e.g. a single pose is reached over its whole state); Blend is used without it, or when To is not in the file.
    public sealed class Transition
    {
        public string From, To; public float Blend; public bool ToReversed; public string At; public string Variant;
        public Func<AnimClipData, float> BlendFor;
        public float BlendInto(AnimClipData to)
        {
            if (BlendFor == null || to == null) return Blend;
            try { return BlendFor(to); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[AnimTemplates] BlendFor " + To + ": " + e.Message); return Blend; }
        }
    }

    // A pose offered as a starting point: the pose of Clip at Time, or the skeleton's rest pose when Clip is null.
    public sealed class StartPose { public string Id, NameFr, NameEn, Role, Clip; public float Time; }

    // Socket templates: an object held by a bone of the actor (Role), placed once. While it is placed, the Workshop
    // plays the actor's own game animations (its animator's clips): there is nothing to declare for that.
    // Read / Write / Auto use the owning mod's own file and format; the Workshop never writes that file itself.
    public sealed class SocketPose { public Vector3 Pos, Euler, Scale = Vector3.one; }
    // Id: what Read / Write / Auto receive. Asset: what to show (a catalogue key, or a Workshop model name; empty: a
    // marker). ScenePart: or the prop is that part of the template's scene, with its children (e.g. an object the scene
    // already shows held on the bone); -1 when not used. NameFr / NameEn: shown in the list.
    public sealed class SocketProp { public string Id, Asset, NameFr, NameEn; public int ScenePart = -1; }
    public sealed class SocketSpec
    {
        public string Role;
        public string Bone;                                          // bone path from the character's root, or bone name
        public Func<string> ResolveBone;                             // optional: the bone, known only once the game is loaded (null or "": Bone)
        public List<SocketProp> Props = new List<SocketProp>();
        public string File;                                          // file the mod writes (CSF_Modeles\<File>.json), for the picker's file state
        public Func<string, SocketPose> Read;                        // prop -> saved pose (null: none, the game places it itself)
        public Action<string, SocketPose> Write;                     // prop, pose -> saved by the mod (pose null: back to the automatic place)
        public Func<string, SocketPose> Auto;                        // optional: prop -> the place the game computes when none is saved
        public bool MirrorSecond;                                    // the game shows a 2nd copy mirrored across the actor's middle plane (x -> -x)

        // The bone to use now: ResolveBone's answer when it gives one, otherwise Bone.
        public string BoneNow()
        {
            if (ResolveBone != null)
            {
                try { string b = ResolveBone(); if (!string.IsNullOrEmpty(b)) return b; }
                catch (Exception e) { var l = ModManagerPlugin.Log; if (l != null) l.LogWarning("Socket bone not resolved (" + e.Message + ")"); }
            }
            return Bone;
        }
    }

    public enum RuleKind
    {
        Required,      // every ClipSpec of the variant exists, with its loop flag
        LoopSeam,      // Clip (looping): last key = first key on every track (Role set: that actor's bones only)
        EndsAtRest,    // Clip: Role's bones end in the skeleton's rest pose
        StartsLike,    // Clip's first key ~ Clip2's pose at At (At < 0: Clip2's last key): the game crossfades the gap
        Below,         // Clip, From..To: Role's joints matching Joints stay at y <= Limit (+ PosTolerance)
        NoPenetration, // Clip, From..To: Role's joints matching Joints stay on the side dot(p, Normal) <= Limit (+ PosTolerance)
        Custom         // Custom(context): null when fine, otherwise a RuleResult (texts, clip, time)
    }

    public sealed class Rule
    {
        public RuleKind Kind;
        public string Clip, Clip2, Role, Variant;
        public string Joints;               // last bone name contains any of these ("Hand|Finger"), any case
        public float Limit, At = -1f, From = 0f, To = -1f;  // To < 0: the clip's last key
        public Vector3 Normal = Vector3.up;
        public float AngleTolerance = 0.5f; // degrees (LoopSeam, EndsAtRest, StartsLike)
        public float PosTolerance = 0.001f; // blocks (LoopSeam, EndsAtRest, Below, NoPenetration)
        public string NameFr, NameEn;       // shown before the message (optional)
        public Func<RuleContext, RuleResult> Custom;
        // Optional: bounds known only at check time (clip lengths, measured game geometry...). Called before the check
        // with the context; returns the rule to check (typically Copy() with Limit / At / From / To set), or null to
        // skip it this time. Its own Resolve is not called again. Results still point to this rule.
        public Func<RuleContext, Rule> Resolve;

        public Rule Copy() { return (Rule)MemberwiseClone(); }
    }

    public sealed class RuleContext
    {
        public AnimTemplate Template;
        public AnimSet Set;
        public string Variant;
        public Func<string, AnimSkeleton> Skeleton; // role -> rest skeleton (null if unknown)
    }

    // A broken rule. From a Custom rule: set Fr / En (and Clip, Time if known); Rule is filled in, Clip defaults to the
    // rule's Clip, and the rule's name is put before the texts.
    public sealed class RuleResult
    {
        public Rule Rule;
        public string Clip;
        public float Time = -1f;            // where to look (-1: the whole clip)
        public string Fr, En;
    }

    public sealed class AnimTemplate
    {
        public string Id;                   // owner prefix, never shown ("siegeplus.echelle")
        public string NameFr, NameEn;
        public string Owner;                // plugin GUID of the declaring mod (its folder holds the shipped file)
        public TemplateKind Kind;
        public string File;                 // without extension: CSF_Modeles\<File>.anim.json
        public int Version = 1;             // template revision, written into the file (templateVersion)
        public string SceneModel;           // scene = this Workshop model (machines), shown locked
        public Func<string, ModelFile> BuildScene; // or built by the mod: variant id -> parts, from its game values
        public List<SceneVariant> Variants = new List<SceneVariant>();
        public List<Actor> Actors = new List<Actor>();
        public List<ClipSpec> Clips = new List<ClipSpec>();
        public List<Transition> Transitions = new List<Transition>();
        public List<Rule> Rules = new List<Rule>();
        public List<StartPose> StartPoses = new List<StartPose>();
        public SocketSpec Socket;           // Kind == Socket
        public bool AllowAttach;            // the mod reads "attach" in game (none today: the Workshop hides it)

        public Actor ActorOf(string role)
        {
            foreach (Actor a in Actors) if (a.Role == role) return a;
            return Actors.Count > 0 && string.IsNullOrEmpty(role) ? Actors[0] : null;
        }
    }

    public static class AnimTemplates
    {
        static readonly List<AnimTemplate> all = new List<AnimTemplate>();
        static readonly System.Collections.ObjectModel.ReadOnlyCollection<AnimTemplate> view = all.AsReadOnly();

        // Declares (or replaces, same Id) a template. Called by the owning mod in Awake. False if it is incomplete.
        public static bool Register(AnimTemplate t)
        {
            string why = t == null ? "null" : string.IsNullOrEmpty(t.Id) ? "no Id" : string.IsNullOrEmpty(t.Owner) ? "no Owner"
                : t.Kind == TemplateKind.Clips && string.IsNullOrEmpty(t.File) ? "no File"
                : t.Kind == TemplateKind.Socket && t.Socket == null ? "no Socket" : null;
            if (why != null) { var l = ModManagerPlugin.Log; if (l != null) l.LogWarning("Animation template refused (" + why + ")"); return false; }
            for (int i = 0; i < all.Count; i++) if (all[i].Id == t.Id) { all[i] = t; AnimLibrary.ForgetFolder(t.Id); return true; }
            all.Add(t);
            return true;
        }

        public static IList<AnimTemplate> All { get { return view; } }

        public static AnimTemplate ById(string id)
        {
            if (id != null) for (int i = 0; i < all.Count; i++) if (all[i].Id == id) return all[i];
            return null;
        }

        // Template whose file is this one ("belier", "belier.anim.json", any case); null if none.
        public static AnimTemplate ByFile(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            string f = System.IO.Path.GetFileName(file);
            if (f.EndsWith(".anim.json", StringComparison.OrdinalIgnoreCase)) f = f.Substring(0, f.Length - 10);
            else if (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) f = f.Substring(0, f.Length - 5);
            for (int i = 0; i < all.Count; i++) if (string.Equals(all[i].File, f, StringComparison.OrdinalIgnoreCase)) return all[i];
            return null;
        }
    }

    // Built-in checks of a template's rules, on demand. One result per broken rule (its worst place).
    public static class AnimRules
    {
        const float SampleRate = 30f;

        public static int Check(RuleContext ctx, List<RuleResult> into)
        {
            int n0 = into.Count;
            AnimTemplate t = ctx.Template;
            if (t == null || ctx.Set == null) return 0;
            foreach (Rule r in t.Rules)
            {
                if (r.Variant != null && r.Variant != ctx.Variant) continue;
                int before = into.Count;
                try
                {
                    Rule eff = r.Resolve != null ? r.Resolve(ctx) : r;
                    if (eff != null) One(ctx, eff, into);
                }
                catch (Exception e) { Add(into, r, r.Clip, -1f, "règle non vérifiée (" + e.Message + ")", "rule not checked (" + e.Message + ")"); }
                for (int i = before; i < into.Count; i++) into[i].Rule = r; // a resolved copy reports as its rule
            }
            return into.Count - n0;
        }

        static void One(RuleContext ctx, Rule r, List<RuleResult> into)
        {
            AnimTemplate t = ctx.Template;
            AnimSet set = ctx.Set;
            switch (r.Kind)
            {
                case RuleKind.Required:
                    foreach (ClipSpec cs in t.Clips)
                    {
                        if (cs.Variant != null && cs.Variant != ctx.Variant) continue;
                        AnimClipData c = set.Clip(cs.Name);
                        if (c == null)
                        {
                            if (cs.Optional) continue;
                            bool fb = !string.IsNullOrEmpty(cs.Fallback);
                            Add(into, r, cs.Name, -1f, "clip « " + cs.Name + " » manquant" + (fb ? " : le jeu joue « " + cs.Fallback + " » à la place" : ""),
                                "clip \"" + cs.Name + "\" missing" + (fb ? ": the game plays \"" + cs.Fallback + "\" instead" : ""));
                        }
                        else if (c.Loop != cs.Loop) Add(into, r, cs.Name, -1f, cs.Loop ? "devrait boucler" : "ne devrait pas boucler", cs.Loop ? "should loop" : "should not loop");
                    }
                    return;
                case RuleKind.Custom:
                    if (r.Custom == null) return;
                    RuleResult m = r.Custom(ctx);
                    if (m != null) Add(into, r, string.IsNullOrEmpty(m.Clip) ? r.Clip : m.Clip, m.Time, m.Fr ?? m.En ?? "", m.En ?? m.Fr ?? "");
                    return;
            }
            AnimClipData clip = set.Clip(r.Clip);
            if (clip == null) return; // Required says it
            Actor actor = t.ActorOf(r.Role);
            int part = actor != null ? actor.PartId : -1;
            bool needsActor = r.Kind != RuleKind.LoopSeam || r.Role != null;
            if (needsActor && actor == null) { Add(into, r, clip.Name, -1f, "acteur inconnu « " + r.Role + " »", "unknown actor \"" + r.Role + "\""); return; }
            switch (r.Kind)
            {
                case RuleKind.LoopSeam:
                {
                    float worst = 0f, worstP = 0f; string at = null;
                    foreach (AnimTrackData tr in clip.Tracks)
                    {
                        if (r.Role != null && tr.SeatId != part) continue;
                        AnimKeyData a = tr.Keys[0], b = tr.Keys[tr.Keys.Length - 1];
                        float ang = Quaternion.Angle(a.Q, b.Q), dp = (a.P - b.P).magnitude;
                        if ((ang > r.AngleTolerance && ang > worst) || (dp > r.PosTolerance && dp > worstP)) { worst = Mathf.Max(worst, ang); worstP = Mathf.Max(worstP, dp); at = Last(tr.Target); }
                    }
                    if (at != null) Add(into, r, clip.Name, -1f, "boucle : fin ≠ début (" + at + ", " + Fr(worst) + "°, " + Fr(worstP) + " bloc)", "loop: end ≠ start (" + at + ", " + En(worst) + "°, " + En(worstP) + " block)");
                    return;
                }
                case RuleKind.EndsAtRest:
                {
                    AnimSkeleton sk = ctx.Skeleton != null ? ctx.Skeleton(r.Role) : null;
                    if (sk == null) return;
                    float worst = 0f, worstP = 0f; string at = null;
                    foreach (AnimTrackData tr in clip.Tracks)
                    {
                        if (tr.SeatId != part) continue;
                        int i = sk.Index(tr.BonePath); if (i < 0) continue;
                        AnimKeyData k = tr.Keys[tr.Keys.Length - 1];
                        float ang = Quaternion.Angle(k.Q, sk.Q[i]), dp = (k.P - sk.P[i]).magnitude;
                        if ((ang > r.AngleTolerance && ang > worst) || (dp > r.PosTolerance && dp > worstP)) { worst = Mathf.Max(worst, ang); worstP = Mathf.Max(worstP, dp); at = Last(tr.BonePath); }
                    }
                    if (at != null) Add(into, r, clip.Name, clip.Length, "ne finit pas en pose de repos (" + at + ", " + Fr(worst) + "°)", "does not end in the rest pose (" + at + ", " + En(worst) + "°)");
                    return;
                }
                case RuleKind.StartsLike:
                {
                    AnimClipData other = set.Clip(r.Clip2);
                    if (other == null) return;
                    float when = r.At >= 0f ? r.At : LastKey(other);
                    float worst = 0f; string at = null;
                    foreach (AnimTrackData tr in clip.Tracks)
                    {
                        if (tr.SeatId != part) continue;
                        AnimTrackData o = other.Track(tr.Target);
                        if (o == null) continue;
                        Vector3 p, s; Quaternion q;
                        other.Sample(o.Keys, when, out p, out q, out s);
                        float ang = Quaternion.Angle(tr.Keys[0].Q, q);
                        if (ang > r.AngleTolerance && ang > worst) { worst = ang; at = Last(tr.BonePath); }
                    }
                    if (at == null) return;
                    float blend = BlendOf(t, r.Clip2, r.Clip, clip);
                    Add(into, r, clip.Name, 0f, "commence à " + Fr(worst) + "° de « " + other.Name + " » (" + at + ")" + (blend > 0f ? " : le fondu de " + Fr(blend) + " s comblera l'écart" : ""),
                        "starts " + En(worst) + "° away from \"" + other.Name + "\" (" + at + ")" + (blend > 0f ? ": the " + En(blend) + " s crossfade will cover it" : ""));
                    return;
                }
                case RuleKind.Below:
                case RuleKind.NoPenetration:
                {
                    AnimSkeleton sk = ctx.Skeleton != null ? ctx.Skeleton(r.Role) : null;
                    if (sk == null || !HasActorTracks(clip, part)) return; // nothing of that actor in the clip
                    float t0 = Mathf.Max(r.From, FirstKey(clip)), t1 = r.To >= 0f ? r.To : LastKey(clip);
                    if (t0 > t1) { Add(into, r, clip.Name, -1f, "intervalle invalide (" + Fr(r.From) + " s > " + Fr(t1) + " s)", "invalid range (" + En(r.From) + " s > " + En(t1) + " s)"); return; }
                    var joints = Joints(sk, r.Joints);
                    if (joints.Count == 0) return;
                    Vector3 nrm = r.Kind == RuleKind.Below ? Vector3.up : r.Normal.normalized;
                    var fk = new AnimFK(clip, part, sk);
                    int steps = Mathf.Max(1, Mathf.CeilToInt((t1 - t0) * SampleRate));
                    float worst = 0f, worstT = -1f; string at = null;
                    for (int s = 0; s <= steps; s++)
                    {
                        float tt = t0 + (t1 - t0) * s / steps;
                        fk.Pose(tt);
                        foreach (int j in joints)
                        {
                            float over = Vector3.Dot(fk.Positions[j], nrm) - r.Limit;
                            if (over > r.PosTolerance && over > worst) { worst = over; worstT = tt; at = Last(sk.Paths[j]); }
                        }
                    }
                    if (at == null) return;
                    if (r.Kind == RuleKind.Below) Add(into, r, clip.Name, worstT, at + " monte " + Fr(worst) + " bloc trop haut", at + " goes " + En(worst) + " block too high");
                    else Add(into, r, clip.Name, worstT, at + " traverse de " + Fr(worst) + " bloc", at + " goes " + En(worst) + " block through");
                    return;
                }
            }
        }

        static List<int> Joints(AnimSkeleton sk, string filter)
        {
            var r = new List<int>();
            string[] tokens = string.IsNullOrEmpty(filter) ? new string[0] : filter.Split('|');
            for (int i = 0; i < sk.Paths.Length; i++)
            {
                string last = Last(sk.Paths[i]);
                if (tokens.Length == 0) { r.Add(i); continue; }
                foreach (string tk in tokens) if (tk.Length > 0 && last.IndexOf(tk, StringComparison.OrdinalIgnoreCase) >= 0) { r.Add(i); break; }
            }
            return r;
        }

        static bool HasActorTracks(AnimClipData c, int part)
        {
            foreach (AnimTrackData t in c.Tracks) if (t.PieceId == part || t.SeatId == part) return true;
            return false;
        }

        static float FirstKey(AnimClipData c) { float m = float.MaxValue; foreach (AnimTrackData t in c.Tracks) m = Mathf.Min(m, t.Keys[0].T); return m == float.MaxValue ? 0f : m; }
        static float LastKey(AnimClipData c) { float m = 0f; foreach (AnimTrackData t in c.Tracks) m = Mathf.Max(m, t.Keys[t.Keys.Length - 1].T); return m; }

        static float BlendOf(AnimTemplate t, string from, string to, AnimClipData toClip)
        {
            string f = AnimLibrary.Norm(from), o = AnimLibrary.Norm(to);
            foreach (Transition tr in t.Transitions) if ((tr.From == null || AnimLibrary.Norm(tr.From) == f) && AnimLibrary.Norm(tr.To) == o) return tr.BlendInto(toClip);
            return 0f;
        }

        static string Last(string path) { int i = path.LastIndexOf('/'); return i >= 0 ? path.Substring(i + 1) : path; }
        static string Fr(float v) { return Num(v, true); }
        static string En(float v) { return Num(v, false); }

        // A number for a rule message, 2 decimals at most, in the language's form ("0,2" in French, "0.2" in English).
        // For the mods' Custom rules too.
        public static string Num(float v, bool french)
        {
            string s = v.ToString("0.##", CultureInfo.InvariantCulture);
            return french ? s.Replace('.', ',') : s;
        }

        static void Add(List<RuleResult> into, Rule r, string clip, float time, string fr, string en)
        {
            into.Add(new RuleResult
            {
                Rule = r, Clip = clip, Time = time,
                Fr = string.IsNullOrEmpty(r.NameFr) ? fr : r.NameFr + " : " + fr,
                En = string.IsNullOrEmpty(r.NameEn) ? en : r.NameEn + ": " + en
            });
        }
    }
}
