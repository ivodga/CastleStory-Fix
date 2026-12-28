// Castle Story Fix - Atelier: animations (clips, tracks, keyframes) and <model>.anim.json file.
//
// A track targets a piece of the model ("piece:<id>") or a bone of a bricktron placed in the model
// ("seat:<bricktron id>/<bone path>"). Each key gives the full local pose at an instant.
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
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

    class AnimFile
    {
        public string format = "csf-anim";
        public int version = 1;
        public string model = "";
        public string note = "piece:<id> = model piece; seat:<id>/<bone> = bone of the bricktron placed there. pos/rot/scale local, rot in degrees.";
        public List<AnimClip> clips = new List<AnimClip>();
        // pieces attached to a bone: "piece:<id>" -> "seat:<id>/<bone>" (keys in the bone frame)
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string> attach;

        // Default clips: banner bearer, otherwise those the ram can play (the names matter, accents and case ignored).
        internal static AnimFile Defaults(string model)
        {
            var f = new AnimFile { model = model };
            if (Workshop.IsBanner(model))
            {
                // banner bearer: base poses, to fill in Animation mode
                f.clips.Add(new AnimClip { name = "Repos", length = 2f, loop = true });
                f.clips.Add(new AnimClip { name = "Marche", length = 1f, loop = true });
                f.clips.Add(new AnimClip { name = "Course", length = 0.6f, loop = true });
                f.clips.Add(new AnimClip { name = "Brandir", length = 1.5f });
                f.clips.Add(new AnimClip { name = "Planter", length = 1.2f });
                f.clips.Add(new AnimClip { name = "Planté", length = 2f, loop = true });
                f.clips.Add(new AnimClip { name = "Arracher", length = 1f });
                return f;
            }
            if (Workshop.IsShong(model))
            {
                // Shong (arrow launcher): poses to fill; "Viser" while the block turns towards the target,
                // "Tirer" lasts the time of the volley, "Vide" afterwards. The gunner is the model's bricktron.
                // (Clip names are read by the game mods: kept in French.)
                f.clips.Add(new AnimClip { name = "Repos", length = 2f, loop = true });
                f.clips.Add(new AnimClip { name = "Pousser", length = 0.8f, loop = true });
                f.clips.Add(new AnimClip { name = "Reculer", length = 0.8f, loop = true });
                f.clips.Add(new AnimClip { name = "Viser", length = 1f, loop = true });
                f.clips.Add(new AnimClip { name = "Tirer", length = 1.6f });
                f.clips.Add(new AnimClip { name = "Vide", length = 2f, loop = true });
                return f;
            }
            f.clips.Add(new AnimClip { name = "Repos", length = 2f, loop = true });
            f.clips.Add(new AnimClip { name = "Pousser", length = 0.8f, loop = true });
            f.clips.Add(new AnimClip { name = "Reculer", length = 0.8f, loop = true });
            f.clips.Add(new AnimClip { name = "Préparer", length = 2.5f });
            f.clips.Add(new AnimClip { name = "Chargé", length = 1f, loop = true });
            f.clips.Add(new AnimClip { name = "Frapper", length = 0.2f });
            f.clips.Add(new AnimClip { name = "Retour", length = 0.7f });
            return f;
        }

        internal static string PathFor(string model) { return Path.Combine(ModelIO.Dir, ModelIO.Clean(model) + ".anim.json"); }
        internal string ToJson() { return JsonConvert.SerializeObject(this, Formatting.Indented); }

        internal static AnimFile FromJson(string s)
        {
            var f = JsonConvert.DeserializeObject<AnimFile>(s);
            if (f == null || f.clips == null) throw new Exception("empty file");
            foreach (AnimClip c in f.clips)
            {
                if (c.tracks == null) c.tracks = new List<AnimTrack>();
                foreach (AnimTrack t in c.tracks) { if (t.keys == null) t.keys = new List<AnimKey>(); t.keys.Sort((x, y) => x.t.CompareTo(y.t)); }
            }
            return f;
        }
    }
}
