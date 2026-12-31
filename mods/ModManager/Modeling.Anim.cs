// Castle Story Fix - Mod Manager 1.31.0: Workshop animation files ("csf-anim"), shared by the Workshop and the mods that
// play its animations in game.
//
// Before 1.31.0 every consumer parsed the files itself (Siege Plus: five AnimPlayer copies and LadderAnim). This file
// holds the format and the ONE game-side reader; nothing runs until a mod asks for a file.
//
// Format "csf-anim":
//   { "format": "csf-anim", "version": 1|2, ["template": "<id>", "templateVersion": n,] "model": "...", "note": "...",
//     "clips": [ { "name", "length", "loop", "smooth", "tracks": [ { "target", "keys": [ { "t", "pos", "rot", "scale" } ] } ] } ],
//     ["attach": { "piece:<id>": "seat:<id>/<bone path>" }] }
//   target "piece:<id>" = a piece of the model, "seat:<id>/<bone path>" = a bone of the character placed as part <id>;
//   pos / rot (Euler degrees, Quaternion.Euler) / scale are local; "smooth" = smoothstep between keys, else linear.
//   Version 2 (1.31.0) = version 1 plus "template" / "templateVersion" (the Workshop template the file was made with).
//   Readers of version 1 ignore unknown fields, so they read version 2 files unchanged.
//
// Two levels:
//   - AnimDoc: the file as written (raw floats, every field kept): read, written, and edited by the Workshop;
//   - AnimSet: what the game plays (keys as Vector3 / Quaternion, clip lookup without accents nor case), built from an
//     AnimDoc. Same rules as the Siege Plus readers it replaces: length at least 0.02 s (1 s if missing), loop false and
//     smooth true if missing, pos / rot / scale defaulting to 0 / 0 / 1 when absent or shorter than 3, keys sorted by
//     time once (List.Sort, same comparison, same input order), tracks without a target or without keys skipped.
//     Clip lookup: first clip with that name (accents, case and spaces ignored); track lookup: first track of a target.
//     A key without "t" is skipped (the old ram reader refused the whole file instead).
//
//     A repeated track target: Track() returns the first (the old ram reader kept the last; no file has one).
//
// AnimLibrary: CSF_Modeles\<file>.anim.json (the Workshop's), otherwise the one shipped in the owning mod's folder;
// cached, the file's date checked at most every 2 s when a mod asks (no per-frame work), reread when it changed, a
// failed read tried again at the next check. Clip lookups allocate nothing once the file is read.
// Main thread only (like the game's own code): nothing here is locked.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CastleStoryFix.Modeling
{
    // ------------------------------------------------------------------ the file as written

    public sealed class AnimDocKey
    {
        public float t;
        public float[] pos, rot, scale;
    }

    public sealed class AnimDocTrack
    {
        public string target;
        public List<AnimDocKey> keys = new List<AnimDocKey>();
    }

    public sealed class AnimDocClip
    {
        public string name = "Clip";
        public float length = 1f;
        public bool loop;
        public bool smooth = true;
        public List<AnimDocTrack> tracks = new List<AnimDocTrack>();
    }

    public sealed class AnimDoc
    {
        public const string Format = "csf-anim";
        public const int CurrentVersion = 2;

        public string format = Format;
        public int version = 1;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string template;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public int templateVersion;
        public string model = "";
        public string note = "piece:<id> = model piece; seat:<id>/<bone> = bone of the bricktron placed there. pos/rot/scale local, rot in degrees.";
        public List<AnimDocClip> clips = new List<AnimDocClip>();
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, string> attach;

        // Marks the file as made with template t (version 2); written as such on the next save.
        public void Tag(AnimTemplate t)
        {
            if (t == null) return;
            template = t.Id; templateVersion = t.Version; version = CurrentVersion;
        }

        public string ToJson() { return JsonConvert.SerializeObject(this, Formatting.Indented); }

        // Reads a version 1 or 2 file. Throws on a file that is not JSON or has no "clips" array.
        public static AnimDoc Parse(string json)
        {
            JObject root = JObject.Parse(json);
            var clips = root["clips"] as JArray;
            if (clips == null) throw new Exception("no clips");
            var d = new AnimDoc
            {
                format = Str(root["format"]) ?? Format,
                version = Int(root["version"], 1),
                template = Str(root["template"]),
                templateVersion = Int(root["templateVersion"], 0),
                model = Str(root["model"]) ?? "",
                note = Str(root["note"]) ?? ""
            };
            var att = root["attach"] as JObject;
            if (att != null)
            {
                d.attach = new Dictionary<string, string>();
                foreach (var kv in att) { string v = Str(kv.Value); if (v != null) d.attach[kv.Key] = v; }
            }
            foreach (JToken ct in clips)
            {
                var co = ct as JObject; if (co == null) continue;
                var c = new AnimDocClip
                {
                    name = (string)co["name"],
                    length = co["length"] != null ? (float)co["length"] : 1f,
                    loop = co["loop"] != null && (bool)co["loop"],
                    smooth = co["smooth"] == null || (bool)co["smooth"]
                };
                var tracks = co["tracks"] as JArray;
                if (tracks != null)
                    foreach (JToken tt in tracks)
                    {
                        var to = tt as JObject; if (to == null) continue;
                        var t = new AnimDocTrack { target = (string)to["target"] };
                        var keys = to["keys"] as JArray;
                        if (keys != null)
                            foreach (JToken kt in keys)
                            {
                                var ko = kt as JObject; if (ko == null || ko["t"] == null) continue;
                                t.keys.Add(new AnimDocKey { t = (float)ko["t"], pos = Arr(ko["pos"]), rot = Arr(ko["rot"]), scale = Arr(ko["scale"]) });
                            }
                        t.keys.Sort(ByTime);
                        c.tracks.Add(t);
                    }
                d.clips.Add(c);
            }
            return d;
        }

        static readonly Comparison<AnimDocKey> ByTime = (a, b) => a.t.CompareTo(b.t);

        // header fields: the old readers never read them, so a wrong type is ignored instead of refusing the file
        static string Str(JToken t) { var v = t as JValue; return v != null && v.Type != JTokenType.Null ? Convert.ToString(v.Value, CultureInfo.InvariantCulture) : null; }
        static int Int(JToken t, int def)
        {
            var v = t as JValue;
            if (v == null) return def;
            if (v.Type == JTokenType.Integer) { long l = (long)v; return l >= int.MinValue && l <= int.MaxValue ? (int)l : def; }
            if (v.Type == JTokenType.Float) { double x = (double)v; return x >= int.MinValue && x <= int.MaxValue ? (int)x : def; }
            return def;
        }

        static float[] Arr(JToken tk)
        {
            var a = tk as JArray;
            if (a == null) return null;
            var r = new float[a.Count];
            for (int i = 0; i < r.Length; i++) r[i] = (float)a[i];
            return r;
        }
    }

    // ------------------------------------------------------------------ what the game plays

    public sealed class AnimKeyData
    {
        public float T;
        public Vector3 P, E, S;     // E: Euler angles as written; Q = Quaternion.Euler(E) when baked
        public Quaternion Q = Quaternion.identity;
    }

    public sealed class AnimTrackData
    {
        public string Target;
        public AnimKeyData[] Keys;
        public int PieceId = -1;    // "piece:<id>"
        public int SeatId = -1;     // "seat:<id>/<bone path>"
        public string BonePath;
    }

    public sealed class AnimClipData
    {
        public string Name, Key;    // Key = AnimLibrary.Norm(Name)
        public float Length = 1f;
        public bool Loop, Smooth = true;
        public bool SingleKey = true; // every track's keys within 1 ms (a pose, not a movement)
        public AnimTrackData[] Tracks; // file order (all of them, a repeated target included)

        // First track of that target (a repeated target keeps its first track; the file order is in Tracks).
        public AnimTrackData Track(string target)
        {
            for (int i = 0; i < Tracks.Length; i++) if (Tracks[i].Target == target) return Tracks[i];
            return null;
        }

        public AnimTrackData Piece(int id)
        {
            for (int i = 0; i < Tracks.Length; i++) if (Tracks[i].PieceId == id) return Tracks[i];
            return null;
        }

        // Pose at time t: the first key before it, the last after it, else between two keys (smoothstep if Smooth;
        // positions and scales lerped, rotations slerped). False when there is no key.
        public bool Sample(AnimKeyData[] k, float t, out Vector3 p, out Quaternion q, out Vector3 s)
        {
            return Sample(k, t, Smooth, out p, out q, out s);
        }

        public static bool Sample(AnimKeyData[] k, float t, bool smooth, out Vector3 p, out Quaternion q, out Vector3 s)
        {
            p = Vector3.zero; q = Quaternion.identity; s = Vector3.one;
            if (k == null || k.Length == 0) return false;
            AnimKeyData a = k[0], b = k[0];
            float u = 0f;
            if (t >= k[k.Length - 1].T) a = b = k[k.Length - 1];
            else if (t > k[0].T)
                for (int i = 0; i < k.Length - 1; i++)
                    if (t >= k[i].T && t <= k[i + 1].T)
                    {
                        a = k[i]; b = k[i + 1];
                        float len = b.T - a.T;
                        u = len > 1e-5f ? (t - a.T) / len : 0f;
                        if (smooth) u = u * u * (3f - 2f * u);
                        break;
                    }
            p = Vector3.Lerp(a.P, b.P, u);
            q = Quaternion.Slerp(a.Q, b.Q, u);
            s = Vector3.Lerp(a.S, b.S, u);
            return true;
        }

        // Clip time for a running time t: repeated over Length when looping, else held within [0, Length].
        public float Wrap(float t)
        {
            if (!Loop || !(Length > 0.01f)) return Mathf.Clamp(t, 0f, Length);
            return Mathf.Repeat(t, Length);
        }
    }

    public sealed class AnimSet
    {
        public string Path;          // file read (null when built from a document in memory)
        public AnimClipData[] Clips;
        public int KeyCount;
        // name as written, or already without accents nor case -> clip; normalised name -> first clip with it
        readonly Dictionary<string, AnimClipData> exact = new Dictionary<string, AnimClipData>(), byKey = new Dictionary<string, AnimClipData>();

        // First clip of that name (accents, case and spaces ignored); null if none. A name is normalised once, the
        // first time it is asked; its answer, found or not, is then remembered (up to LookupMemory other spellings),
        // so repeated lookups, misses included, allocate nothing.
        const int LookupMemory = 256;
        public AnimClipData Clip(string name)
        {
            AnimClipData c;
            if (name == null) name = "";
            if (exact.TryGetValue(name, out c)) return c;
            if (!byKey.TryGetValue(AnimLibrary.Norm(name), out c)) c = null;
            if (exact.Count < Clips.Length * 2 + LookupMemory) exact[name] = c;
            return c;
        }

        void Index()
        {
            foreach (AnimClipData c in Clips) if (!byKey.ContainsKey(c.Key)) byKey[c.Key] = c;
            foreach (AnimClipData c in Clips)
            {
                AnimClipData first = byKey[c.Key];
                if (!exact.ContainsKey(c.Key)) exact[c.Key] = first;
                if (c.Name != null && !exact.ContainsKey(c.Name)) exact[c.Name] = first;
            }
        }

        // bake = false keeps every Q at identity (Quaternion.Euler is the engine's: only callable inside the game);
        // tools outside the game compare E instead.
        public static AnimSet From(AnimDoc d, bool bake = true)
        {
            var set = new AnimSet { Clips = new AnimClipData[d.clips.Count] };
            for (int ci = 0; ci < d.clips.Count; ci++)
            {
                AnimDocClip dc = d.clips[ci];
                var c = new AnimClipData { Name = dc.name, Key = AnimLibrary.Norm(dc.name), Length = Mathf.Max(0.02f, dc.length), Loop = dc.loop, Smooth = dc.smooth };
                var tracks = new List<AnimTrackData>(dc.tracks.Count);
                foreach (AnimDocTrack dt in dc.tracks)
                {
                    if (string.IsNullOrEmpty(dt.target) || dt.keys.Count == 0) continue;
                    var keys = new AnimKeyData[dt.keys.Count];
                    for (int i = 0; i < keys.Length; i++)
                    {
                        AnimDocKey k = dt.keys[i];
                        var kd = new AnimKeyData { T = k.t, P = V(k.pos, Vector3.zero), E = V(k.rot, Vector3.zero), S = V(k.scale, Vector3.one) };
                        if (bake) kd.Q = Quaternion.Euler(kd.E);
                        keys[i] = kd;
                    }
                    if (keys[keys.Length - 1].T - keys[0].T > 0.001f) c.SingleKey = false;
                    var td = new AnimTrackData { Target = dt.target, Keys = keys };
                    string tg = dt.target; int id;
                    if (tg.StartsWith("piece:", StringComparison.Ordinal))
                    {
                        if (int.TryParse(tg.Substring(6), out id)) td.PieceId = id;
                    }
                    else if (tg.StartsWith("seat:", StringComparison.Ordinal))
                    {
                        int slash = tg.IndexOf('/');
                        if (slash > 5 && int.TryParse(tg.Substring(5, slash - 5), out id)) { td.SeatId = id; td.BonePath = tg.Substring(slash + 1); }
                    }
                    tracks.Add(td);
                    set.KeyCount += keys.Length;
                }
                c.Tracks = tracks.ToArray();
                set.Clips[ci] = c;
            }
            set.Index();
            return set;
        }

        static Vector3 V(float[] a, Vector3 def) { return a != null && a.Length >= 3 ? new Vector3(a[0], a[1], a[2]) : def; }
    }

    // ------------------------------------------------------------------ the game-side reader

    public static class AnimLibrary
    {
        const double CheckSeconds = 2.0;

        sealed class Entry
        {
            internal string Path;
            internal DateTime Stamp;
            internal AnimSet Set;
            internal int Version;
            internal long NextCheck;
            internal string ModFolder;       // null: not found yet (looked up again at the next check)
            internal bool Read;              // a check was done at least once
            internal bool SaidMissing;
            internal string WarnedPath;      // last unreadable file warned about (once per file date)
            internal DateTime WarnedStamp;
        }

        static readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();

        // Animations of template templateId (null: unknown template, no file, or unreadable file, said once in the log).
        // Call it when the animation is needed (a trip starts, a machine is built), not every frame.
        public static AnimSet Load(string templateId)
        {
            AnimTemplate t = AnimTemplates.ById(templateId);
            if (t == null || string.IsNullOrEmpty(t.File)) return null;
            Entry e;
            if (!entries.TryGetValue(t.Id, out e)) entries[t.Id] = e = new Entry();
            long now = Stopwatch.GetTimestamp();
            if (now < e.NextCheck) return e.Set;
            e.NextCheck = now + (long)(CheckSeconds * Stopwatch.Frequency);
            string f = null;
            DateTime st = DateTime.MinValue;
            try
            {
                if (e.ModFolder == null) e.ModFolder = FolderOf(t.Owner);
                f = PathOf(t.File, e.ModFolder);
                st = f != null ? File.GetLastWriteTimeUtc(f) : DateTime.MinValue;
                if (e.Read && f == e.Path && st == e.Stamp) return e.Set;
                AnimSet s = f != null ? Read(f) : null;
                e.Read = true; e.Path = f; e.Stamp = st; e.Set = s; e.Version++;
                Info(t, e);
            }
            catch (Exception ex)
            {
                // kept as not read: tried again at the next check; said once per file date
                if (e.Set != null) e.Version++;
                e.Set = null; e.Read = false;
                if (f != e.WarnedPath || st != e.WarnedStamp) { e.WarnedPath = f; e.WarnedStamp = st; Warn("Animations (" + t.Id + "): " + f + " not read (" + ex.Message + ")"); }
            }
            return e.Set;
        }

        // Changes each time the template's animations are read again (or disappear); 0 before the first Load.
        // Mods compare it with the value they built their own data from.
        public static int Version(string templateId)
        {
            Entry e;
            return templateId != null && entries.TryGetValue(templateId, out e) ? e.Version : 0;
        }

        // The next Load reads the file's date again at once (after the Workshop saved it, for example).
        public static void Invalidate(string templateId = null)
        {
            if (templateId == null) { foreach (var kv in entries) kv.Value.NextCheck = 0; return; }
            Entry e;
            if (entries.TryGetValue(templateId, out e)) e.NextCheck = 0;
        }

        internal static void ForgetFolder(string templateId)
        {
            Entry e;
            if (templateId != null && entries.TryGetValue(templateId, out e)) { e.ModFolder = null; e.NextCheck = 0; }
        }

        // CSF_Modeles\<file>.anim.json, otherwise <modFolder>\<file>.anim.json; null if neither exists.
        public static string PathOf(string file, string modFolder)
        {
            string name = file + ".anim.json";
            return ModelReader.InWorkshop(name) ?? (string.IsNullOrEmpty(modFolder) ? null : ModelReader.InFolder(modFolder, name));
        }

        public static AnimSet Read(string path, bool bake = true)
        {
            AnimSet s = AnimSet.From(AnimDoc.Parse(File.ReadAllText(path)), bake);
            s.Path = path;
            return s;
        }

        // Clip names compared without accents, case nor spaces ("Préparer" = "preparer").
        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            string d = s.Normalize(NormalizationForm.FormD);
            foreach (char c in d)
            {
                // ligatures have no decomposition: « manœuvre » = « manoeuvre », as the game's own lookups accept both
                if (c == '\u0153' || c == '\u0152') { sb.Append("oe"); continue; }
                if (c == '\u00E6' || c == '\u00C6') { sb.Append("ae"); continue; }
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && !char.IsWhiteSpace(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        static string FolderOf(string guid)
        {
            try
            {
                PluginInfo pi;
                if (!string.IsNullOrEmpty(guid) && Chainloader.PluginInfos.TryGetValue(guid, out pi) && pi != null && !string.IsNullOrEmpty(pi.Location))
                    return Path.GetDirectoryName(pi.Location);
            }
            catch { }
            return null;
        }

        static void Info(AnimTemplate t, Entry e)
        {
            var log = ModManagerPlugin.Log;
            if (log == null) return;
            if (e.Set == null)
            {
                if (!e.SaidMissing) log.LogInfo("Animations (" + t.Id + "): no " + t.File + ".anim.json (CSF_Modeles or the mod's folder)");
                e.SaidMissing = true;
                return;
            }
            e.SaidMissing = false;
            log.LogInfo("Animations (" + t.Id + "): " + e.Path + ", " + e.Set.Clips.Length + " clip(s), " + e.Set.KeyCount + " key(s)");
        }

        static void Warn(string m) { var log = ModManagerPlugin.Log; if (log != null) log.LogWarning(m); }
    }

    // ------------------------------------------------------------------ forward kinematics (rules, checks)

    // Rest skeleton of a character, from its root: bone paths ("Bricktron/Bricktron Pelvis/...") and their local rest
    // pose. Built by the caller from the character's transforms (Workshop rig, or a unit in game).
    public sealed class AnimSkeleton
    {
        public readonly string[] Paths;
        public readonly Vector3[] P, S;
        public readonly Quaternion[] Q;
        public readonly int[] Parent;          // index of the parent bone, -1 under the root
        public Vector3 RootP;                  // the character's place when the clip has no body track
        public Quaternion RootQ = Quaternion.identity;

        public AnimSkeleton(IList<string> paths, IList<Vector3> p, IList<Quaternion> q, IList<Vector3> s)
        {
            int n = paths.Count;
            Paths = new string[n]; P = new Vector3[n]; Q = new Quaternion[n]; S = new Vector3[n]; Parent = new int[n];
            var at = new Dictionary<string, int>(n);
            for (int i = 0; i < n; i++) { Paths[i] = paths[i]; P[i] = p[i]; Q[i] = q[i]; S[i] = s[i]; at[paths[i]] = i; }
            for (int i = 0; i < n; i++)
            {
                int slash = Paths[i].LastIndexOf('/'), j;
                Parent[i] = slash > 0 && at.TryGetValue(Paths[i].Substring(0, slash), out j) ? j : -1;
            }
            order = new int[n];
            int k = 0;
            var done = new bool[n];
            for (int pass = 0; pass < n && k < n; pass++)
                for (int i = 0; i < n; i++)
                    if (!done[i] && (Parent[i] < 0 || done[Parent[i]])) { done[i] = true; order[k++] = i; }
        }

        internal readonly int[] order;          // parents before children

        public int Index(string path) { for (int i = 0; i < Paths.Length; i++) if (Paths[i] == path) return i; return -1; }
    }

    // World places of a character's bones at time t of a clip: the body track ("piece:<part>") places the character,
    // each bone takes its track ("seat:<part>/<path>") or its rest pose. Positions only; scales applied per axis.
    public sealed class AnimFK
    {
        readonly AnimClipData clip;
        readonly AnimSkeleton sk;
        readonly AnimKeyData[] body;
        readonly AnimKeyData[][] bone;
        readonly Vector3[] wp, ws;
        readonly Quaternion[] wq;

        public AnimFK(AnimClipData clip, int partId, AnimSkeleton sk)
        {
            this.clip = clip; this.sk = sk;
            int n = sk.Paths.Length;
            wp = new Vector3[n]; ws = new Vector3[n]; wq = new Quaternion[n]; bone = new AnimKeyData[n][];
            AnimTrackData b = clip.Piece(partId);
            body = b != null ? b.Keys : null;
            for (int i = 0; i < clip.Tracks.Length; i++)
            {
                AnimTrackData t = clip.Tracks[i];
                if (t.SeatId != partId) continue;
                int j = sk.Index(t.BonePath);
                if (j >= 0 && bone[j] == null) bone[j] = t.Keys;
            }
        }

        public Vector3[] Positions { get { return wp; } }

        public void Pose(float t)
        {
            Vector3 rp = sk.RootP, rs = Vector3.one, p, s; Quaternion rq = sk.RootQ, q;
            if (body != null) AnimClipData.Sample(body, t, clip.Smooth, out rp, out rq, out rs);
            rs = Vector3.one; // the body track's scale is the piece's, not the skeleton's
            for (int k = 0; k < sk.order.Length; k++)
            {
                int i = sk.order[k];
                if (bone[i] == null || !AnimClipData.Sample(bone[i], t, clip.Smooth, out p, out q, out s)) { p = sk.P[i]; q = sk.Q[i]; s = sk.S[i]; }
                int pa = sk.Parent[i];
                Vector3 pp = pa >= 0 ? wp[pa] : rp, ps = pa >= 0 ? ws[pa] : rs;
                Quaternion pq = pa >= 0 ? wq[pa] : rq;
                wp[i] = pp + pq * Vector3.Scale(ps, p);
                wq[i] = pq * q;
                ws[i] = Vector3.Scale(ps, s);
            }
        }
    }
}
