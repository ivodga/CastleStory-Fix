// Castle Story Fix - Atelier: animations (clips, tracks, keyframes) and <file>.anim.json file.
//
// A track targets a piece of the scene ("piece:<id>") or a bone of a character placed in it
// ("seat:<character id>/<bone path>"). Each key gives the full local pose at an instant.
// 1.13.0: the file is read and written by the Mod Manager's AnimDoc (csf-anim version 1 and 2); a file made with a
// template is written as version 2 (template id) only when it is saved; nothing is written when it is opened.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    class AnimKey
    {
        public float t;
        public float[] pos, rot, scale;
    }

    class AnimTrack
    {
        public string target;
        public List<AnimKey> keys = new List<AnimKey>();

        // Pose at instant t (before the 1st key: 1st key; after the last one: last key).
        public void Sample(float t, bool smooth, out Vector3 p, out Quaternion q, out Vector3 s)
        {
            p = Vector3.zero; q = Quaternion.identity; s = Vector3.one;
            if (keys.Count == 0) return;
            AnimKey a = keys[0], b = keys[0];
            float u = 0;
            if (t <= keys[0].t) a = b = keys[0];
            else if (t >= keys[keys.Count - 1].t) a = b = keys[keys.Count - 1];
            else
                for (int i = 0; i < keys.Count - 1; i++)
                    if (t >= keys[i].t && t <= keys[i + 1].t)
                    {
                        a = keys[i]; b = keys[i + 1];
                        float len = b.t - a.t;
                        u = len > 1e-5f ? (t - a.t) / len : 0f;
                        if (smooth) u = u * u * (3f - 2f * u);
                        break;
                    }
            p = Vector3.Lerp(ModelIO.V(a.pos, Vector3.zero), ModelIO.V(b.pos, Vector3.zero), u);
            q = Quaternion.Slerp(Quaternion.Euler(ModelIO.V(a.rot, Vector3.zero)), Quaternion.Euler(ModelIO.V(b.rot, Vector3.zero)), u);
            s = Vector3.Lerp(ModelIO.V(a.scale, Vector3.one), ModelIO.V(b.scale, Vector3.one), u);
        }

        public AnimKey At(float t) { foreach (AnimKey k in keys) if (Mathf.Abs(k.t - t) < 0.0005f) return k; return null; }

        public void Set(float t, Vector3 p, Vector3 euler, Vector3 s)
        {
            AnimKey k = At(t);
            if (k == null) { k = new AnimKey { t = ModelIO.R(t) }; keys.Add(k); keys.Sort((x, y) => x.t.CompareTo(y.t)); }
            k.pos = ModelIO.A(p); k.rot = ModelIO.A(euler); k.scale = ModelIO.A(s);
        }
    }

    class AnimClip
    {
        public string name = "Clip";
        public float length = 1f;
        public bool loop;
        public bool smooth = true;
        public List<AnimTrack> tracks = new List<AnimTrack>();

        public AnimTrack Track(string target, bool create)
        {
            foreach (AnimTrack t in tracks) if (t.target == target) return t;
            if (!create) return null;
            var n = new AnimTrack { target = target };
            tracks.Add(n);
            return n;
        }
    }

    // Undo state of Animation mode (1.12.1): frozen copy of the file (never changed) and the clip shown.
    sealed class AnimSnap
    {
        internal AnimFile File;
        internal int ClipIdx;
        internal string Variant;     // scene variant shown (1.13.0)
    }

    class AnimFile
    {
        public string format = AnimDoc.Format;
        public int version = 1;
        public string template;      // csf-anim version 2 (Mod Manager 1.31.0): template the file was made with
        public int templateVersion;
        public string model = "";
        public string note = "piece:<id> = model piece; seat:<id>/<bone> = bone of the bricktron placed there. pos/rot/scale local, rot in degrees.";
        public List<AnimClip> clips = new List<AnimClip>();
        // pieces attached to a bone: "piece:<id>" -> "seat:<id>/<bone>" (keys in the bone frame)
        public Dictionary<string, string> attach;

        internal static string PathFor(string model) { return Path.Combine(ModelIO.Dir, ModelIO.Clean(model) + ".anim.json"); }

        // ---- 1.12.1: undo state of Animation mode as objects instead of the whole file as JSON text at each change
        // (hundreds of KB of text per change fragmented the game's memory over a long session). A frozen copy is never
        // changed after it is made, so it shares with the previous frozen copy every clip, track and key that did not
        // change; Copy() gives a fresh copy to edit. Same content as the old JSON round trip (floats kept exactly).
        internal static AnimFile Frozen(AnimFile live, AnimFile prev)
        {
            var f = new AnimFile { format = live.format, version = live.version, template = live.template, templateVersion = live.templateVersion, model = live.model, note = live.note };
            f.attach = live.attach == null ? null : prev != null && prev.attach != null && SameMap(live.attach, prev.attach) ? prev.attach : new Dictionary<string, string>(live.attach);
            f.clips = new List<AnimClip>(live.clips.Count);
            for (int i = 0; i < live.clips.Count; i++)
            {
                AnimClip c = live.clips[i], p = null;
                if (prev != null)
                {
                    if (i < prev.clips.Count && prev.clips[i].name == c.name) p = prev.clips[i];
                    else for (int j = 0; j < prev.clips.Count; j++) if (prev.clips[j].name == c.name) { p = prev.clips[j]; break; }
                }
                f.clips.Add(FrozenClip(c, p));
            }
            return f;
        }

        // Fresh copy to edit (nothing shared with this one).
        internal AnimFile Copy()
        {
            var f = new AnimFile { format = format, version = version, template = template, templateVersion = templateVersion, model = model, note = note, attach = attach == null ? null : new Dictionary<string, string>(attach) };
            f.clips = new List<AnimClip>(clips.Count);
            foreach (AnimClip c in clips)
            {
                var nc = new AnimClip { name = c.name, length = c.length, loop = c.loop, smooth = c.smooth, tracks = new List<AnimTrack>(c.tracks.Count) };
                foreach (AnimTrack t in c.tracks)
                {
                    var nt = new AnimTrack { target = t.target, keys = new List<AnimKey>(t.keys.Count) };
                    foreach (AnimKey k in t.keys) nt.keys.Add(CopyKey(k));
                    nt.keys.Sort(ByTime); // as FromJson did when the state was read back from text
                    nc.tracks.Add(nt);
                }
                f.clips.Add(nc);
            }
            return f;
        }

        static AnimClip FrozenClip(AnimClip c, AnimClip p)
        {
            if (p != null && SameClip(c, p)) return p;
            var nc = new AnimClip { name = c.name, length = c.length, loop = c.loop, smooth = c.smooth, tracks = new List<AnimTrack>(c.tracks.Count) };
            for (int i = 0; i < c.tracks.Count; i++)
            {
                AnimTrack t = c.tracks[i], pt = null;
                if (p != null)
                {
                    if (i < p.tracks.Count && p.tracks[i].target == t.target) pt = p.tracks[i];
                    else for (int j = 0; j < p.tracks.Count; j++) if (p.tracks[j].target == t.target) { pt = p.tracks[j]; break; }
                }
                nc.tracks.Add(FrozenTrack(t, pt));
            }
            return nc;
        }

        static AnimTrack FrozenTrack(AnimTrack t, AnimTrack p)
        {
            if (p != null && SameTrack(t, p)) return p;
            var nt = new AnimTrack { target = t.target, keys = new List<AnimKey>(t.keys.Count) };
            int j = 0; // both lists are sorted by time: unchanged keys of the previous copy found in one pass
            for (int i = 0; i < t.keys.Count; i++)
            {
                AnimKey k = t.keys[i], pk = null;
                if (p != null)
                {
                    while (j < p.keys.Count && p.keys[j].t < k.t) j++;
                    if (j < p.keys.Count && SameKey(k, p.keys[j])) pk = p.keys[j];
                }
                nt.keys.Add(pk ?? CopyKey(k));
            }
            return nt;
        }

        static readonly Comparison<AnimKey> ByTime = (x, y) => x.t.CompareTo(y.t);

        static AnimKey CopyKey(AnimKey k) { return new AnimKey { t = k.t, pos = CopyArr(k.pos), rot = CopyArr(k.rot), scale = CopyArr(k.scale) }; }
        static float[] CopyArr(float[] a) { return a == null ? null : (float[])a.Clone(); }

        static bool SameClip(AnimClip a, AnimClip b)
        {
            if (a.name != b.name || !SameF(a.length, b.length) || a.loop != b.loop || a.smooth != b.smooth || a.tracks.Count != b.tracks.Count) return false;
            for (int i = 0; i < a.tracks.Count; i++) if (!SameTrack(a.tracks[i], b.tracks[i])) return false;
            return true;
        }

        static bool SameTrack(AnimTrack a, AnimTrack b)
        {
            if (a.target != b.target || a.keys.Count != b.keys.Count) return false;
            for (int i = 0; i < a.keys.Count; i++) if (!SameKey(a.keys[i], b.keys[i])) return false;
            return true;
        }

        static bool SameKey(AnimKey a, AnimKey b) { return SameF(a.t, b.t) && SameArr(a.pos, b.pos) && SameArr(a.rot, b.rot) && SameArr(a.scale, b.scale); }

        static bool SameArr(float[] a, float[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!SameF(a[i], b[i])) return false;
            return true;
        }

        // exact (0 and -0 differ, like the text written by the JSON); NaN never equal: copied
        static bool SameF(float a, float b) { return a == b && (a != 0f || 1f / a == 1f / b); }

        static bool SameMap(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a) { string v; if (!b.TryGetValue(kv.Key, out v) || v != kv.Value) return false; }
            return true;
        }
        // ---- 1.13.0: read and written through the Mod Manager's csf-anim format (AnimDoc, the one parser of the files);
        // the editor keeps its own classes (keys edited in place, frozen copies for undo). Every field is carried over.
        internal static AnimFile FromDoc(AnimDoc d)
        {
            var f = new AnimFile { format = d.format ?? AnimDoc.Format, version = d.version, template = d.template, templateVersion = d.templateVersion, model = d.model ?? "", note = d.note ?? "" };
            if (d.attach != null) f.attach = new Dictionary<string, string>(d.attach);
            foreach (AnimDocClip dc in d.clips)
            {
                var c = new AnimClip { name = dc.name ?? "Clip", length = dc.length, loop = dc.loop, smooth = dc.smooth, tracks = new List<AnimTrack>(dc.tracks.Count) };
                foreach (AnimDocTrack dt in dc.tracks)
                {
                    var t = new AnimTrack { target = dt.target, keys = new List<AnimKey>(dt.keys.Count) };
                    foreach (AnimDocKey k in dt.keys) t.keys.Add(new AnimKey { t = k.t, pos = CopyArr(k.pos), rot = CopyArr(k.rot), scale = CopyArr(k.scale) });
                    c.tracks.Add(t); // AnimDoc.Parse sorted the keys by time
                }
                f.clips.Add(c);
            }
            return f;
        }

        internal AnimDoc ToDoc()
        {
            var d = new AnimDoc { format = format ?? AnimDoc.Format, version = version, template = template, templateVersion = templateVersion, model = model ?? "", note = note ?? "" };
            if (attach != null) d.attach = new Dictionary<string, string>(attach);
            foreach (AnimClip c in clips)
            {
                var dc = new AnimDocClip { name = c.name, length = c.length, loop = c.loop, smooth = c.smooth, tracks = new List<AnimDocTrack>(c.tracks.Count) };
                foreach (AnimTrack t in c.tracks)
                {
                    var dt = new AnimDocTrack { target = t.target, keys = new List<AnimDocKey>(t.keys.Count) };
                    foreach (AnimKey k in t.keys) dt.keys.Add(new AnimDocKey { t = k.t, pos = CopyArr(k.pos), rot = CopyArr(k.rot), scale = CopyArr(k.scale) });
                    dc.tracks.Add(dt);
                }
                d.clips.Add(dc);
            }
            return d;
        }

        internal static AnimFile Read(string path) { return FromDoc(AnimDoc.Parse(File.ReadAllText(path))); }

        // tagged: made with template t (version 2, written only when the user saves under a template)
        internal string ToJson(AnimTemplate t = null)
        {
            AnimDoc d = ToDoc();
            if (t != null) d.Tag(t);
            return d.ToJson();
        }
    }
}
