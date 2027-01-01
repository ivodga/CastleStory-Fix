// Castle Story Fix - Mod Manager: building in stages, shared by the mods that build blueprints from Workshop models
// (1.30.0; before, each mod had its own copy: library, Siege Plus, dock, weather vane, vegetable garden).
//
// WHAT BELONGS IN THE MOD MANAGER (keep it from becoming a catch-all):
//   only code shared by at least two mods AND tied to the Manager's role: the MODS menu, loading the mods, Workshop
//   models and the buildings made from them, languages, recipes. A gameplay mechanism of one mod stays in that mod.
//   Each addition is a separate file, isolated (every hook in try/catch: an error turns the feature off, never the
//   MODS menu nor the game), and costs nothing as long as no mod uses it.
//
// Like the game's catapult: each stage group of the model ("Base", "Chassis"...) is tied to a recipe resource; its
// parts take their real look once the blueprint has received that resource, the rest of the blueprint stays a ghost.
// A part belongs to the stage of its closest named group (itself included; a stage may contain another).
//   - Whole: the whole group appears when all of its resource is delivered;
//   - Progressive: its parts appear one by one as the resource comes in (part of rank r from
//     ceil((r + 1) × amount / parts)), in the caller's order or, by default, from the bottom (bands of a quarter block),
//     then from the back (-Z) to the front, then from left to right.
// Visible to the blueprint's owner and (1.32.1) to his allies when they receive the blueprint (Steam multiplayer mod),
// like the game shows them to same-faction teammates. The Harmony hooks are installed once, at the first Register:
// nothing is patched if no mod uses stages.
using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Brix.Game.Components;
using Brix.Game.Semantique;
using HarmonyLib;
using UnityEngine;

namespace CastleStoryFix.Modeling
{
    public enum StageMode { Whole, Progressive }

    /// <summary>One construction stage: a group of the Workshop model (name, any case) tied to a recipe resource.</summary>
    public sealed class BuildStage
    {
        public string Group;
        public Type Resource;
        public StageMode Mode;
        public BuildStage(string group, Type resource, StageMode mode = StageMode.Whole) { Group = group; Resource = resource; Mode = mode; }
    }

    /// <summary>Building in stages for blueprints made from Workshop models (see MODDING.md, "Building in stages").</summary>
    public static class BuildStages
    {
        sealed class Def
        {
            public string Prefix;
            public ManualLogSource Log;
            public Type[] Types;       // resource of each stage
            public int[] Need;         // amount of each stage resource in the recipe (int.MaxValue: not in the recipe)
            public int[] Count;        // parts with a mesh in each progressive stage (0: whole stage)
            public int[] StageOf;      // stage of each blueprint renderer (order of StateRenderer._renderers), -1 none
            public int[] Rank;         // rank of the renderer's part in its progressive stage (-1: whole)
            public int[] Threshold;    // amount of the stage resource from which the renderer is real
            public Material[][] Real;  // real materials of each renderer (null: unknown, stays a ghost)
        }

        static readonly Dictionary<string, Def> defs = new Dictionary<string, Def>();
        static bool patched;
        static int errs;
        static ManualLogSource errLog;
        static readonly System.Reflection.FieldInfo bpField = AccessTools.Field(typeof(StateRenderer), "_blueprint");
        static readonly System.Reflection.FieldInfo rendField = AccessTools.Field(typeof(StateRenderer), "_renderers");

        /// <summary>
        /// Registers (or, on hot reload, replaces) the stages of a blueprint. renderers: the list given to the blueprint's
        /// StateRenderer._renderers (same order in every placed copy; renderers added after it, such as holograms, are
        /// never staged). order: rank of each part of a progressive stage (0 first; parts missing from it come last),
        /// null for the default order. Returns false if the stages could not be set up (the blueprint stays all ghost).
        /// </summary>
        public static bool Register(string blueprintKey, IList<ModelPart> parts, IList<MeshRenderer> renderers, IList<BuildStage> stages,
            IList<KeyValuePair<Type, int>> recipe, ManualLogSource log, string prefix, IDictionary<int, int> order = null)
        {
            try
            {
                if (errLog == null) errLog = log;
                int ns = stages.Count;
                var d = new Def { Prefix = prefix, Log = log, Types = new Type[ns], Need = new int[ns], Count = new int[ns] };
                for (int i = 0; i < ns; i++) d.Types[i] = stages[i].Resource;
                SetNeed(d, recipe);
                for (int i = 0; i < ns; i++)
                    if (d.Need[i] == int.MaxValue)
                        log.LogWarning(prefix + ": stage \"" + stages[i].Group + "\": " + stages[i].Resource.Name + " missing from the recipe, the stage will only appear at the end");
                var byId = new Dictionary<int, ModelPart>();
                foreach (ModelPart p in parts) byId[p.Id] = p;
                // stage of each part: its closest stage group (itself included)
                var stageOfPart = new Dictionary<int, int>();
                foreach (ModelPart p in parts)
                {
                    int s = -1;
                    ModelPart q = p;
                    for (int guard = 0; q != null && s < 0 && guard < 64; guard++)
                    {
                        string n = (q.Name ?? "").Trim();
                        for (int i = 0; i < ns; i++)
                            if (string.Equals(n, stages[i].Group, StringComparison.OrdinalIgnoreCase)) { s = i; break; }
                        if (q.Parent == 0 || q.Parent == q.Id || !byId.TryGetValue(q.Parent, out q)) q = null;
                    }
                    stageOfPart[p.Id] = s;
                }
                // progressive stages: their parts with a mesh, ranked
                var rankOf = new Dictionary<int, int>();
                for (int s = 0; s < ns; s++)
                {
                    if (stages[s].Mode != StageMode.Progressive) continue;
                    var members = new List<ModelPart>();
                    foreach (ModelPart p in parts) if (p.Asset != null && stageOfPart[p.Id] == s) members.Add(p);
                    d.Count[s] = members.Count;
                    if (order != null)
                    {
                        foreach (ModelPart p in members)
                        {
                            int r;
                            rankOf[p.Id] = order.TryGetValue(p.Id, out r) ? Mathf.Clamp(r, 0, members.Count - 1) : members.Count - 1;
                        }
                    }
                    else
                    {
                        Sort(members, byId);
                        for (int r = 0; r < members.Count; r++) rankOf[members[r].Id] = r;
                    }
                }
                int nr = renderers.Count;
                d.StageOf = new int[nr];
                d.Rank = new int[nr];
                d.Threshold = new int[nr];
                d.Real = new Material[nr][];
                var pieceCache = new Dictionary<int, List<VisualPiece>>();
                var found = new int[ns];
                int none = 0, noMat = 0;
                for (int i = 0; i < nr; i++)
                {
                    d.StageOf[i] = -1;
                    d.Rank[i] = -1;
                    MeshRenderer mr = renderers[i];
                    Transform vis = mr != null ? mr.transform.parent : null;
                    Transform node = vis != null ? vis.parent : null;
                    int id;
                    ModelPart p;
                    if (node == null || !node.name.StartsWith("Piece_") || !int.TryParse(node.name.Substring(6), out id) || !byId.TryGetValue(id, out p)) { none++; continue; }
                    int st = stageOfPart[id];
                    d.StageOf[i] = st;
                    if (st < 0) { none++; continue; }
                    found[st]++;
                    int rank;
                    if (d.Count[st] > 0 && rankOf.TryGetValue(id, out rank)) d.Rank[i] = rank;
                    // real materials: those ModelBuilder.Build puts outside a blueprint (same order of pieces under "vis")
                    List<VisualPiece> pcs;
                    if (!pieceCache.TryGetValue(id, out pcs))
                    {
                        pcs = new List<VisualPiece>();
                        if (p.Asset != null) ModelAssets.Resolve(p.Asset, AssetFilter.Game, pcs);
                        pieceCache[id] = pcs;
                    }
                    int k = 0, at = -1;
                    foreach (Transform c in vis)
                    {
                        if (c.GetComponent<MeshRenderer>() == null) continue;
                        if (c == mr.transform) { at = k; break; }
                        k++;
                    }
                    if (at >= 0 && at < pcs.Count && vis.childCount == pcs.Count)
                        d.Real[i] = ModelBuilder.Materials(pcs[at].Renderer, pcs[at].Mesh, null, PlanFill.AsIs, p.Mat, p.Col);
                    else noMat++;
                }
                SetThresholds(d);
                defs[blueprintKey] = d;
                string sum = "";
                for (int i = 0; i < ns; i++)
                    sum += (i > 0 ? ", " : "") + stages[i].Group + " (" + found[i] + " renderer(s), " + (d.Need[i] == int.MaxValue ? "?" : d.Need[i].ToString()) + " "
                        + stages[i].Resource.Name + (d.Count[i] > 0 ? ", one by one over " + d.Count[i] + " part(s)" : "") + ")";
                log.LogInfo(prefix + ": building in stages: " + sum + (none > 0 ? " ; " + none + " renderer(s) outside a stage" : "") + (noMat > 0 ? " ; " + noMat + " without a known material" : ""));
                Patch(log);
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log.LogWarning(prefix + ": building in stages unavailable (" + ex.Message + ")");
                return false;
            }
        }

        /// <summary>New recipe for registered stages (same stages, same parts): amounts and thresholds recomputed.</summary>
        public static void UpdateRecipe(string blueprintKey, IList<KeyValuePair<Type, int>> recipe)
        {
            try
            {
                Def d;
                if (recipe == null || blueprintKey == null || !defs.TryGetValue(blueprintKey, out d)) return;
                SetNeed(d, recipe);
                SetThresholds(d);
            }
            catch (Exception ex) { Err("recipe", ex); }
        }

        static void SetNeed(Def d, IList<KeyValuePair<Type, int>> recipe)
        {
            for (int i = 0; i < d.Types.Length; i++)
            {
                d.Need[i] = int.MaxValue;
                if (recipe != null) foreach (KeyValuePair<Type, int> r in recipe) if (r.Key == d.Types[i]) d.Need[i] = r.Value;
            }
        }

        static void SetThresholds(Def d)
        {
            for (int i = 0; i < d.StageOf.Length; i++)
            {
                int st = d.StageOf[i];
                if (st < 0) continue;
                int need = d.Need[st];
                if (need == int.MaxValue) d.Threshold[i] = int.MaxValue;
                else if (d.Rank[i] >= 0 && d.Count[st] > 0 && need > 0)
                    // part of rank r is real from ceil((r + 1) × need / parts): the last part with the last resource
                    d.Threshold[i] = Mathf.Max(1, (int)Math.Ceiling((d.Rank[i] + 1) * (double)need / d.Count[st]));
                else d.Threshold[i] = need;
            }
        }

        // Default order of a progressive stage: from the bottom (bands of a quarter block), then from the back (-Z) to the
        // front, then from left to right (model space).
        static void Sort(List<ModelPart> members, Dictionary<int, ModelPart> byId)
        {
            var pos = new Dictionary<int, Vector3>();
            foreach (ModelPart p in members) pos[p.Id] = ModelPos(p, byId);
            members.Sort((a, b) =>
            {
                Vector3 pa = pos[a.Id], pb = pos[b.Id];
                int la = Mathf.FloorToInt(pa.y / 0.25f), lb = Mathf.FloorToInt(pb.y / 0.25f);
                if (la != lb) return la.CompareTo(lb);
                if (Mathf.Abs(pa.z - pb.z) > 0.05f) return pa.z.CompareTo(pb.z);
                if (Mathf.Abs(pa.x - pb.x) > 0.05f) return pa.x.CompareTo(pb.x);
                return a.Id.CompareTo(b.Id);
            });
        }

        static Vector3 ModelPos(ModelPart p, Dictionary<int, ModelPart> byId)
        {
            Vector3 pos = p.P;
            ModelPart q = p;
            for (int guard = 0; guard < 64; guard++)
            {
                ModelPart par;
                if (q.Parent == 0 || q.Parent == q.Id || !byId.TryGetValue(q.Parent, out par)) break;
                pos = Quaternion.Euler(par.E) * Vector3.Scale(par.S, pos) + par.P;
                q = par;
            }
            return pos;
        }

        static void Patch(ManualLogSource log)
        {
            if (patched) return;
            patched = true;
            var h = new Harmony("castlestoryfix.modmanager.buildstages");
            h.Patch(AccessTools.Method(typeof(StateRenderer), "UpdateRenderersMaterial"), postfix: new HarmonyMethod(typeof(BuildStages), "MaterialPostfix"));
            h.Patch(AccessTools.Method(typeof(StateRenderer), "Show"), postfix: new HarmonyMethod(typeof(BuildStages), "MaterialPostfix"));
            // blueprint content changed (resource delivered or removed): the game says so after counting it
            // (Recepteur.AddTo then ProcessInventoryChanged); the materials are then set again
            h.Patch(AccessTools.Method(typeof(Recepteur), "ProcessInventoryChanged"), postfix: new HarmonyMethod(typeof(BuildStages), "InventoryPostfix"));
        }

        // GameComponent.AssetKey throws while the key is not ready: such a blueprint is not ours.
        static Def Of(Blueprint bp)
        {
            if (bp == null) return null;
            string name;
            try { name = bp.AssetKey.Name; } catch { return null; }
            Def d;
            return name != null && defs.TryGetValue(name, out d) ? d : null;
        }

        // Blueprint resources changed: the game sets the blueprint materials again (ghosts), the postfix below then
        // restores the real parts.
        static void InventoryPostfix(Recepteur __instance)
        {
            try
            {
                if (defs.Count == 0 || __instance == null) return;
                Blueprint bp = __instance.GetComponent<Blueprint>();
                if (Of(bp) == null) return;
                StateRenderer sr = bp.GetComponent<StateRenderer>();
                if (sr != null) sr.RefreshVisual();
            }
            catch (Exception ex) { Err("resources", ex); }
        }

        // After each time the game sets the blueprint materials (state change, taken from the pool) and each show / hide
        // (outside the building mode the game hides blueprints): the real parts get their materials back and stay
        // visible, like the built parts of the game's catapult; the rest of the blueprint follows the game.
        static void MaterialPostfix(StateRenderer __instance)
        {
            try
            {
                if (defs.Count == 0) return;
                Blueprint bp = bpField.GetValue(__instance) as Blueprint;
                Def d = Of(bp);
                if (d == null) return;
                // 1.32.1: the owner's and his allies' (Steam multiplayer: allies receive the blueprints, like the game's
                // same-faction teammates); enemies never receive them
                if (bp.faction == null || !(bp.faction.IsOwnedByMe || bp.faction.IsAlliedToMe)) return;
                Recepteur rec = bp.GetComponent<Recepteur>();
                if (rec == null || rec.ContentDescription == null) return;
                List<MeshRenderer> rs = rendField.GetValue(__instance) as List<MeshRenderer>;
                if (rs == null) return;
                if (have.Length < d.Types.Length) have = new int[d.Types.Length];
                bool any = false;
                for (int s = 0; s < d.Types.Length; s++) { have[s] = rec.ContentDescription.Value(d.Types[s]); if (have[s] > 0 || d.Need[s] == 0) any = true; }
                if (!any) return;
                int n = Math.Min(rs.Count, d.StageOf.Length);
                for (int i = 0; i < n; i++)
                {
                    int s = d.StageOf[i];
                    if (s < 0 || d.Real[i] == null || rs[i] == null || have[s] < d.Threshold[i]) continue;
                    rs[i].sharedMaterials = d.Real[i];
                    rs[i].enabled = true;
                }
            }
            catch (Exception ex) { Err("materials", ex); }
        }

        static int[] have = new int[8];   // amounts of the stage resources, reused (main thread only)

        static void Err(string where, Exception ex)
        {
            if (errs++ < 5 && errLog != null) errLog.LogWarning("Building in stages: error (" + where + "): " + ex);
        }
    }
}
