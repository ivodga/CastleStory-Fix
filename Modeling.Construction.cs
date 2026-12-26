// Castle Story Fix - construction commune des modèles de l'Atelier en jeu.
//
//  - ModelAssets : le SEUL endroit où une clé d'actif devient la liste de ses morceaux visuels (maillage + place
//    dans l'objet). Deux formes : « Fabrique.Objet » (l'objet entier) et « Fabrique.Objet#chemin » (un seul morceau,
//    voir PieceId ; sa place est portée par la pièce du modèle, le morceau est rendu avec Local = identité).
//  - ModelBuilder : montage d'un modèle sous un parent (nœuds Piece_<id>, copies des maillages, matériaux, boîte).
//    Ce qui est propre à chaque mod (pose au sol, centrage, postes, roues…) reste dans le mod, après le montage.
//  - MeshMerge : fusion des maillages qui ne bougent pas les uns par rapport aux autres.
//  - FusionMesh : maillage fusionné détruit avec son objet.
// Rien ici ne s'exécute au chargement du Manager : tout est appelé par les mods, quand ils montent leurs modèles.
using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Brix.External.Factories;
using UnityEngine;
using AssetKey = Brix.External.Factories.Factory.AssetKey;

namespace CastleStoryFix.Modeling
{
    // ------------------------------------------------------------------ actifs du jeu

    // Quels rendus d'un objet du jeu sont repris.
    public enum AssetFilter
    {
        // en jeu : rendus avec MeshFilter (maillage fixe), activés, actifs dans l'objet
        Game,
        // catalogue de l'Atelier : rendus fixes ou animés (SkinnedMeshRenderer), premier niveau de détail (LOD 0)
        // seulement, avec un maillage non vide et un premier matériau
        Atelier,
    }

    // Morceau visuel d'un objet du jeu : son rendu d'origine (matériaux), son maillage, et sa place dans l'objet.
    public struct VisualPiece
    {
        public Renderer Renderer;
        public Mesh Mesh;
        public Matrix4x4 Local;   // repère de l'objet ← repère du morceau
    }

    public static class ModelAssets
    {
        // Séparateur entre la clé de l'objet et l'identifiant d'un morceau (« Fabrique.Objet#chemin »).
        public const char PieceSeparator = '#';

        // Modèle de fabrique d'une clé (« Blocks.Stone_Brick », ou « Blocks.Stone_Brick#… » : celui de l'objet),
        // null si inconnue.
        public static GameObject Template(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            int h;
            return Split(key, out h);
        }

        // Modèle de fabrique d'une clé, et place du séparateur (-1 : objet entier). « Objet#… » : l'objet avant le
        // premier « # » s'il existe ; sinon la clé entière, comme avant (un nom d'objet du jeu contenant « # »).
        static GameObject Split(string key, out int h)
        {
            h = key.IndexOf(PieceSeparator);
            if (h > 0)
            {
                GameObject t = Peek(key.Substring(0, h));
                if (t != null) return t;
            }
            h = -1;
            return Peek(key);
        }

        static GameObject Peek(string key)
        {
            GameObject v = MineralAssets.Template(key);   // cristaux de fer et de soufre (Modeles.Mineraux.cs)
            if (v != null) return v;
            try { return Factory.Peek(new AssetKey(key)); } catch { return null; }
        }

        // Morceaux visuels d'une clé d'actif, ajoutés à into (vidée d'abord). Rend le modèle de fabrique, ou null si
        // la clé est inconnue (into reste vide). Clé « Objet#chemin » : ce seul morceau, Local = identité (la pièce
        // du modèle porte sa place) ; morceau introuvable : null, comme une clé inconnue. Le morceau est rendu quel
        // que soit le filtre (rendu fixe ou animé, actif, maillage non vide) : le même que dans l'Atelier.
        public static GameObject Resolve(string key, AssetFilter filter, List<VisualPiece> into)
        {
            into.Clear();
            if (string.IsNullOrEmpty(key)) return null;
            int h;
            GameObject tmpl = Split(key, out h);
            if (tmpl == null) return null;
            if (h < 0)
            {
                Pieces(tmpl.transform, filter, into);
                return tmpl;
            }
            try
            {
                Renderer r = FindPiece(tmpl.transform, key, key.Substring(h + 1));
                Mesh mesh = MeshOf(r);
                if (mesh == null) return null;
                into.Add(new VisualPiece { Renderer = r, Mesh = mesh, Local = Matrix4x4.identity });
                return tmpl;
            }
            catch { into.Clear(); return null; }
        }

        // Identifiant stable d'un morceau (rendu sous root) : chemin des noms depuis root, séparés par « / », avec
        // « [k] » après un nom porté aussi par k frères placés avant lui ; « . » pour root lui-même. Il ne dépend
        // ni du filtre ni de l'ordre d'une liste filtrée, seulement de la hiérarchie du modèle de fabrique. Un
        // identifiant porté par deux rendus de l'objet (« / » ou « [k] » dans un nom) n'est pas résolu.
        public static string PieceId(Transform t, Transform root)
        {
            if (t == root) return ".";
            var segs = new List<string>();
            for (Transform c = t; c != null && c != root; c = c.parent)
            {
                Transform par = c.parent;
                int k = 0;
                if (par != null)
                    for (int i = 0; i < par.childCount; i++)
                    {
                        Transform s = par.GetChild(i);
                        if (s == c) break;
                        if (s.name == c.name) k++;
                    }
                segs.Add(k > 0 ? c.name + "[" + k + "]" : c.name);
            }
            segs.Reverse();
            return string.Join("/", segs.ToArray());
        }

        // morceaux déjà trouvés, par clé complète (les modèles de fabrique restent chargés toute la partie)
        static readonly Dictionary<string, Renderer> found = new Dictionary<string, Renderer>();

        static Renderer FindPiece(Transform root, string key, string id)
        {
            Renderer r;
            if (!found.TryGetValue(key, out r) || r == null || !r.transform.IsChildOf(root))
            {
                found.Remove(key);
                r = null;
                foreach (Renderer c in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (c == null || PieceId(c.transform, root) != id) continue;
                    if (r != null) return null;   // deux rendus du même identifiant (« / » ou « [k] » dans un nom) : ambigu
                    r = c;
                }
                if (r == null) return null;
                found[key] = r;
            }
            return r.enabled && ActiveUnder(r.transform, root) && !AddedByMod(r.transform, root) ? r : null;
        }

        // maillage d'un rendu fixe ou animé, null s'il est absent ou vide
        static Mesh MeshOf(Renderer r)
        {
            if (r == null) return null;
            Mesh mesh = null;
            if (r is SkinnedMeshRenderer) mesh = ((SkinnedMeshRenderer)r).sharedMesh;
            else
            {
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf != null) mesh = mf.sharedMesh;
            }
            return mesh != null && mesh.vertexCount > 0 ? mesh : null;
        }

        // Morceaux visuels d'un objet (dans l'ordre de GetComponentsInChildren), ajoutés à into.
        public static void Pieces(Transform root, AssetFilter filter, List<VisualPiece> into)
        {
            HashSet<Renderer> skip = null;
            if (filter == AssetFilter.Atelier)
            {
                skip = new HashSet<Renderer>();
                foreach (LODGroup lod in root.GetComponentsInChildren<LODGroup>(true))
                {
                    LOD[] lods = lod.GetLODs();
                    for (int i = 1; i < lods.Length; i++)
                        foreach (Renderer r in lods[i].renderers) if (r != null) skip.Add(r);
                }
            }
            Matrix4x4 inv = root.worldToLocalMatrix;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = null;
                if (filter == AssetFilter.Game)
                {
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null || !r.enabled) continue;
                    mesh = mf.sharedMesh;
                }
                else
                {
                    if (r == null || skip.Contains(r) || !r.enabled) continue;
                    if (r is MeshRenderer)
                    {
                        MeshFilter mf = r.GetComponent<MeshFilter>();
                        if (mf != null) mesh = mf.sharedMesh;
                    }
                    else if (r is SkinnedMeshRenderer) mesh = ((SkinnedMeshRenderer)r).sharedMesh;
                    if (mesh == null || mesh.vertexCount == 0) continue;
                    Material[] mats = r.sharedMaterials;
                    if (mats == null || mats.Length == 0 || mats[0] == null) continue;
                }
                if (!ActiveUnder(r.transform, root) || AddedByMod(r.transform, root)) continue;
                into.Add(new VisualPiece { Renderer = r, Mesh = mesh, Local = inv * r.transform.localToWorldMatrix });
            }
        }

        // Pièces ajoutées aux objets du jeu par d'autres mods (la corde des barils du mod Incendies : « CSF_Corde… ») :
        // un modèle montre l'objet du jeu tel qu'il est d'origine.
        public static bool AddedByMod(Transform t, Transform root)
        {
            for (Transform p = t; p != null && p != root; p = p.parent)
                if (p.name.StartsWith("CSF_Corde", StringComparison.Ordinal)) return true;
            return false;
        }

        // Actif dans l'objet (le modèle de fabrique lui-même est toujours inactif : on ne le compte pas).
        public static bool ActiveUnder(Transform t, Transform root)
        {
            for (Transform p = t; p != null && p != root; p = p.parent)
                if (!p.gameObject.activeSelf) return false;
            return true;
        }
    }

    // ------------------------------------------------------------------ montage

    // Matériaux imposés (plan fantôme) : comment ils remplacent ceux de chaque morceau.
    public enum PlanFill
    {
        // le tableau tel quel
        AsIs,
        // un matériau par sous-maillage (le dernier répété s'il en manque)
        PerSubMesh,
    }

    // Réglages d'un montage (un objet par mod, réutilisé : aucune allocation par montage).
    public sealed class BuildSettings
    {
        public ManualLogSource Log;           // journal du mod
        public string Prefix = "";            // début des messages (« Vent », « Bélier »…)
        // boîte : sommets des maillages (à défaut les coins de leur boîte), sinon coins des boîtes seulement
        public bool VertexBounds;
        public PlanFill Plan = PlanFill.AsIs;
        // Visuel monté par le mod lui-même sous « vis » (vrai = fait ; la boîte prend alors les coins des maillages
        // qu'il contient, et ses rendus ne sont pas rendus dans la liste).
        public Func<ModelPart, Transform, int, bool> CustomVisual;
        // Chaque point pris dans la boîte (repère du parent), avec sa pièce, dans l'ordre.
        public Action<ModelPart, Vector3> OnPoint;
    }

    // Résultat d'un montage.
    public sealed class BuildResult
    {
        public readonly Dictionary<int, Transform> Nodes = new Dictionary<int, Transform>();   // id → Piece_<id>
        public readonly List<Renderer> Renderers = new List<Renderer>();
        public Bounds Box;     // boîte du modèle (repère du parent)
        public bool HasBox;    // au moins un maillage
    }

    public static class ModelBuilder
    {
        // Monte les pièces sous parent : un nœud « Piece_<id> » par pièce (hiérarchie, position, rotation, échelle de
        // l'Atelier), et sous chaque nœud qui a un actif, un nœud « vis » (miroir en x) portant une copie de ses
        // maillages. plan non nul : tous les matériaux remplacés (plan fantôme) ; sinon l'apparence de l'Atelier.
        public static BuildResult Build(IList<ModelPart> parts, HashSet<int> topLevel, Transform parent, int layer, Material[] plan, BuildSettings s)
        {
            var res = new BuildResult();
            Dictionary<int, Transform> nodes = res.Nodes;
            for (int i = 0; i < parts.Count; i++)
            {
                ModelPart p = parts[i];
                var node = new GameObject("Piece_" + p.Id);
                node.layer = layer;
                node.transform.SetParent(parent, false);
                nodes[p.Id] = node.transform;
            }
            for (int i = 0; i < parts.Count; i++)
            {
                ModelPart p = parts[i];
                Transform n = nodes[p.Id], par;
                if (!topLevel.Contains(p.Id) && nodes.TryGetValue(p.Parent, out par)) n.SetParent(par, false);
                n.localPosition = p.P;
                n.localRotation = Quaternion.Euler(p.E);
                n.localScale = p.S;
            }
            var pieces = new List<VisualPiece>();
            for (int i = 0; i < parts.Count; i++)
            {
                ModelPart p = parts[i];
                if (p.Asset == null) continue;
                GameObject tmpl = ModelAssets.Resolve(p.Asset, AssetFilter.Game, pieces);
                if (tmpl == null) { if (s.Log != null) s.Log.LogWarning(s.Prefix + " : pièce introuvable " + p.Asset); continue; }
                var vis = new GameObject("vis");
                vis.layer = layer;
                vis.transform.SetParent(nodes[p.Id], false);
                vis.transform.localScale = new Vector3(p.Mirror ? -1 : 1, 1, 1);
                if (s.CustomVisual != null && s.CustomVisual(p, vis.transform, layer))
                {
                    foreach (MeshFilter mf in vis.GetComponentsInChildren<MeshFilter>(true))
                        if (mf.sharedMesh != null) Corners(res, s, p, parent, mf.transform, mf.sharedMesh.bounds);
                    continue;
                }
                for (int k = 0; k < pieces.Count; k++)
                {
                    VisualPiece v = pieces[k];
                    MeshRenderer mr = CopyPiece(v, vis.transform, layer, v.Renderer.name);
                    mr.sharedMaterials = Materials(v.Renderer, v.Mesh, plan, s.Plan, p.Mat, p.Col);
                    res.Renderers.Add(mr);
                    Transform g = mr.transform;
                    if (s.VertexBounds)
                    {
                        Vector3[] verts;
                        try { verts = v.Mesh.vertices; } catch { verts = null; }
                        if (verts != null && verts.Length != 0)
                        {
                            for (int j = 0; j < verts.Length; j++) Add(res, s, p, parent.InverseTransformPoint(g.TransformPoint(verts[j])));
                            continue;
                        }
                    }
                    Corners(res, s, p, parent, g, v.Mesh.bounds);
                }
            }
            return res;
        }

        static void Corners(BuildResult res, BuildSettings s, ModelPart p, Transform parent, Transform t, Bounds b)
        {
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                Add(res, s, p, parent.InverseTransformPoint(t.TransformPoint(corner)));
            }
        }

        static void Add(BuildResult res, BuildSettings s, ModelPart p, Vector3 w)
        {
            if (!res.HasBox) { res.Box = new Bounds(w, Vector3.zero); res.HasBox = true; }
            else res.Box.Encapsulate(w);
            if (s.OnPoint != null) s.OnPoint(p, w);
        }

        // Copie d'un morceau visuel sous « under » : objet « name » avec le même maillage, à la même place que dans
        // l'objet du jeu (matériaux à poser ensuite).
        public static MeshRenderer CopyPiece(VisualPiece v, Transform under, int layer, string name)
        {
            var g = new GameObject(name);
            g.layer = layer;
            g.transform.SetParent(under, false);
            Matrix4x4 m = v.Local;
            g.transform.localPosition = m.GetColumn(3);
            g.transform.localRotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
            Vector3 sc = new Vector3(((Vector3)m.GetColumn(0)).magnitude, ((Vector3)m.GetColumn(1)).magnitude, ((Vector3)m.GetColumn(2)).magnitude);
            // morceau en miroir dans l'objet du jeu (repère indirect) : x négatif, comme Catalog.Decompose de l'Atelier
            // (la rotation LookRotation(z, y) est directe : le miroir passe par l'échelle)
            if (Vector3.Dot(Vector3.Cross(m.GetColumn(0), m.GetColumn(1)), m.GetColumn(2)) < 0) sc.x = -sc.x;
            g.transform.localScale = sc;
            g.AddComponent<MeshFilter>().sharedMesh = v.Mesh;
            return g.AddComponent<MeshRenderer>();
        }

        // Matériaux d'une copie : ceux du plan (plan non nul), sinon ceux d'origine avec l'apparence de l'Atelier.
        public static Material[] Materials(Renderer src, Mesh mesh, Material[] plan, PlanFill fill, string mat, string col)
        {
            if (plan == null) return MatLook.Apply(src.sharedMaterials, mat, col);
            if (fill == PlanFill.PerSubMesh)
            {
                var arr = new Material[Mathf.Max(1, mesh.subMeshCount)];
                for (int i = 0; i < arr.Length; i++) arr[i] = plan[Mathf.Min(i, plan.Length - 1)];
                return arr;
            }
            var copy = new Material[plan.Length];
            for (int i = 0; i < copy.Length; i++) copy[i] = plan[i];
            return copy;
        }

        // Nœuds Piece_<id> sous root (montés par Build), par numéro de pièce.
        public static Dictionary<int, Transform> Index(Transform root)
        {
            var d = new Dictionary<int, Transform>();
            if (root == null) return d;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                int id;
                if (t.name.StartsWith("Piece_") && int.TryParse(t.name.Substring(6), out id)) d[id] = t;
            }
            return d;
        }

        // Déplace tous les enfants directs de parent (le modèle monté).
        public static void ShiftChildren(Transform parent, Vector3 d)
        {
            foreach (Transform c in parent) c.localPosition += d;
        }
    }

    // ------------------------------------------------------------------ fusion des maillages

    public sealed class MergeSettings
    {
        // Groupes : pièces qui bougent à part ; ce qu'elles portent est fusionné sous elles. La racine est toujours un
        // groupe. Vide : tout est fusionné sous la racine.
        public readonly HashSet<Transform> Groups = new HashSet<Transform>();
        // Sous-arbres jamais fusionnés (gardés tels quels).
        public readonly HashSet<Transform> Excluded = new HashSet<Transform>();
        // Morceaux sous un Animator gardés tels quels (visuel animé d'un objet du jeu).
        public bool KeepAnimated;
        // Groupe fusionné seulement s'il a au moins ce nombre de morceaux.
        public int MinPieces = 1;
        // Groupe gardé tel quel (facultatif).
        public Predicate<Transform> KeepGroup;
        // Nom des maillages créés : MeshName, suivi du nom du matériau si NameWithMaterial.
        public string MeshName = "CSF_Fusion";
        public bool NameWithMaterial = true;
        // Maillages créés détruits avec leur objet (FusionMesh).
        public bool OwnMeshes;

        public void AddGroup(Dictionary<int, Transform> index, int id)
        {
            Transform t;
            if (id != 0 && index.TryGetValue(id, out t) && t != null) Groups.Add(t);
        }

        public void AddExcluded(Dictionary<int, Transform> index, int id)
        {
            Transform t;
            if (index.TryGetValue(id, out t)) Excluded.Add(t);
        }
    }

    public struct MergeStats
    {
        public int Merged;       // morceaux fusionnés (détruits)
        public int Made;         // maillages créés
        public int Kept;         // morceaux gardés à part
        public int GroupsUsed;   // groupes fusionnés
    }

    public static class MeshMerge
    {
        // Les morceaux (MeshRenderer) sous root sont réunis par groupe et par matériau en maillages « Fusion_<n> »
        // posés sous leur groupe (60 000 sommets au plus chacun). Gardés à part : maillages illisibles ou avec moins
        // de matériaux que de sous-maillages, sous-arbres exclus, visuels animés (KeepAnimated), miroirs (faces à
        // l'envers une fois fusionnées), groupes trop petits ou refusés.
        public static MergeStats Merge(Transform root, int layer, MergeSettings s)
        {
            var st = new MergeStats();
            var byGroup = new Dictionary<Transform, Dictionary<Material, List<CombineInstance>>>();
            var merged = new Dictionary<Transform, List<GameObject>>();
            foreach (MeshRenderer mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter mf = mr.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                Material[] sm = mr.sharedMaterials;
                if (mesh == null || !mesh.isReadable || sm.Length < mesh.subMeshCount) { st.Kept++; continue; }
                if (s.Excluded.Count > 0 && Under(mr.transform, root, s.Excluded)) { st.Kept++; continue; }
                if (s.KeepAnimated && UnderAnimator(mr.transform, root)) { st.Kept++; continue; }
                Transform g = mr.transform;
                while (g != root && g != null && !s.Groups.Contains(g)) g = g.parent;
                if (g == null) { st.Kept++; continue; }
                Matrix4x4 m = g.worldToLocalMatrix * mr.transform.localToWorldMatrix;
                if (m.determinant < 0f) { st.Kept++; continue; }
                Dictionary<Material, List<CombineInstance>> mats;
                if (!byGroup.TryGetValue(g, out mats))
                {
                    mats = new Dictionary<Material, List<CombineInstance>>();
                    byGroup[g] = mats;
                    merged[g] = new List<GameObject>();
                }
                for (int j = 0; j < mesh.subMeshCount; j++)
                {
                    if (sm[j] == null) continue;
                    List<CombineInstance> list;
                    if (!mats.TryGetValue(sm[j], out list)) { list = new List<CombineInstance>(); mats[sm[j]] = list; }
                    list.Add(new CombineInstance { mesh = mesh, subMeshIndex = j, transform = m });
                }
                merged[g].Add(mr.gameObject);
            }
            var part = new List<CombineInstance>();
            foreach (KeyValuePair<Transform, Dictionary<Material, List<CombineInstance>>> kv in byGroup)
            {
                List<GameObject> gos = merged[kv.Key];
                if (gos.Count < s.MinPieces || (s.KeepGroup != null && s.KeepGroup(kv.Key))) { st.Kept += gos.Count; continue; }
                st.GroupsUsed++;
                foreach (KeyValuePair<Material, List<CombineInstance>> km in kv.Value)
                {
                    part.Clear();
                    int verts = 0;
                    for (int k = 0; k <= km.Value.Count; k++)
                    {
                        bool last = k == km.Value.Count;
                        if (part.Count > 0 && (last || verts + km.Value[k].mesh.vertexCount > 60000))
                        {
                            var fused = new Mesh { name = s.NameWithMaterial ? s.MeshName + km.Key.name : s.MeshName };
                            fused.CombineMeshes(part.ToArray(), true, true);
                            fused.RecalculateBounds();
                            var go = new GameObject("Fusion_" + st.Made);
                            go.layer = layer;
                            go.transform.SetParent(kv.Key, false);
                            go.AddComponent<MeshFilter>().sharedMesh = fused;
                            go.AddComponent<MeshRenderer>().sharedMaterial = km.Key;
                            if (s.OwnMeshes) go.AddComponent<FusionMesh>().Mesh = fused;
                            st.Made++;
                            part.Clear();
                            verts = 0;
                        }
                        if (!last) { part.Add(km.Value[k]); verts += km.Value[k].mesh.vertexCount; }
                    }
                }
                st.Merged += gos.Count;
                foreach (GameObject go2 in gos) UnityEngine.Object.DestroyImmediate(go2);
            }
            return st;
        }

        static bool Under(Transform t, Transform root, HashSet<Transform> set)
        {
            for (Transform p = t; p != null && p != root; p = p.parent) if (set.Contains(p)) return true;
            return false;
        }

        // parents remontés un à un : le modèle est souvent inactif, GetComponentInParent ne les verrait pas
        static bool UnderAnimator(Transform t, Transform root)
        {
            for (Transform p = t; p != null && p != root; p = p.parent) if (p.GetComponent<Animator>() != null) return true;
            return false;
        }
    }

    // Maillage créé par la fusion des pièces fixes (MeshMerge, OwnMeshes) : détruit avec son objet (modèle vide,
    // épave, objet rendu au jeu), sinon il resterait en mémoire.
    public class FusionMesh : MonoBehaviour
    {
        // NON sérialisé (comme l'ancien champ « internal » des copies) : les copies d'un modèle de fabrique faites par
        // le jeu (Instantiate) partagent son maillage sans le posséder ; seul l'objet qui l'a créé le détruit
        [NonSerialized] public Mesh Mesh;

        void OnDestroy()
        {
            if (Mesh != null)
            {
                UnityEngine.Object.Destroy(Mesh);
                Mesh = null;
            }
        }
    }
}
