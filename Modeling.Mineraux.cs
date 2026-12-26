// Castle Story Fix - cristaux de fer et de soufre comme actifs de modèle.
//
// Dans le jeu, ces cristaux ne sont pas des objets : le terrain les dessine en paquets (MegaVoxelMineralPrinter),
// avec un seul maillage (Environment.MineralMesh, sans rendu) et le shader Brix/CrystalShardsWarp, qui place chaque
// éclat d'après une texture de déformation (position, variation, croissance). On reprend la même méthode que le jeu
// pour un minerai abîmé (MineralRegistry.CreateDamagedMineralGameObject) : maillage d'éclats numérotés (uv2), petite
// texture de déformation et copie du matériau du minerai. Chaque variante devient un modèle de fabrique « virtuel »,
// inactif, que ModelAssets résout comme une clé du jeu.
using System;
using System.Collections.Generic;
using Brix.External.Factories;
using UnityEngine;
using AssetKey = Brix.External.Factories.Factory.AssetKey;

namespace CastleStoryFix.Modeling
{
    public static class MineralAssets
    {
        // éclat : décalage dans la case (x, z ; y = 0 posé au sol), variation (rotation 0 à 15), croissance (0 à 15)
        struct Shard { public float X, Z; public int Var, Growth; public Shard(float x, float z, int v, int g) { X = x; Z = z; Var = v; Growth = g; } }

        class Variant
        {
            public string Name, Mat;
            public Shard[] Shards;
            public Variant(string name, string mat, params Shard[] s) { Name = name; Mat = mat; Shards = s; }
        }

        public const string FactoryName = "Environment";

        static readonly Variant[] variants =
        {
            new Variant("MineralIron", "IronMat", new Shard(0, 0, 0, 15)),
            new Variant("MineralIron_Petit", "IronMat", new Shard(0, 0, 5, 6)),
            new Variant("MineralIron_Groupe", "IronMat", new Shard(-.22f, -.15f, 3, 15), new Shard(.24f, -.08f, 9, 10), new Shard(.02f, .26f, 13, 7)),
            new Variant("MineralBrimstone", "PyriteMat", new Shard(0, 0, 0, 15)),
            new Variant("MineralBrimstone_Petit", "PyriteMat", new Shard(0, 0, 5, 6)),
            new Variant("MineralBrimstone_Groupe", "PyriteMat", new Shard(-.22f, -.15f, 3, 15), new Shard(.24f, -.08f, 9, 10), new Shard(.02f, .26f, 13, 7)),
        };

        // clés « Environment.MineralIron »… dans l'ordre des variantes
        public static IEnumerable<string> Keys()
        {
            foreach (Variant v in variants) yield return FactoryName + "." + v.Name;
        }

        static readonly Dictionary<string, GameObject> made = new Dictionary<string, GameObject>();
        static GameObject holder;

        // Modèle « virtuel » d'une clé de cristal, null si la clé n'en est pas une (ou si les actifs du jeu manquent).
        public static GameObject Template(string key)
        {
            if (string.IsNullOrEmpty(key) || !key.StartsWith(FactoryName + ".Mineral", StringComparison.Ordinal)) return null;
            GameObject g;
            if (made.TryGetValue(key, out g) && g != null) return g;
            foreach (Variant v in variants)
            {
                if (FactoryName + "." + v.Name != key) continue;
                try { g = Build(v); }
                catch (Exception e) { if (CastleStoryFix.ModManagerPlugin.Log != null) CastleStoryFix.ModManagerPlugin.Log.LogWarning("Modèles : cristal " + key + " non créé (" + e.Message + ")"); g = null; }
                if (g != null) made[key] = g;
                return g;
            }
            return null;
        }

        static GameObject Build(Variant v)
        {
            GameObject meshGo = Factory.Peek(new AssetKey(FactoryName, "MineralMesh"));
            GameObject matGo = Factory.Peek(new AssetKey(FactoryName, v.Mat));
            LodMeshFilter lm = meshGo != null ? meshGo.GetComponent<LodMeshFilter>() : null;
            LodMaterialList ml = matGo != null ? matGo.GetComponent<LodMaterialList>() : null;
            if (lm == null || lm.lod0Mesh == null || ml == null || ml.lod0Mat == null) return null;

            if (holder == null)
            {
                holder = new GameObject("CSF_Cristaux");
                holder.SetActive(false);   // comme les modèles de fabrique du jeu : jamais affichés eux-mêmes
                UnityEngine.Object.DontDestroyOnLoad(holder);
            }
            var root = new GameObject(v.Name);
            root.transform.SetParent(holder.transform, false);
            var part = new GameObject("Cristal");
            part.transform.SetParent(root.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = Shards(lm.lod0Mesh, v);
            var mat = new Material(ml.lod0Mat) { name = ml.lod0Mat.name + " (" + v.Name + ")" };
            mat.SetTexture("_WarpTex", Warp(v));
            mat.SetVector("_TCenter", Vector3.zero);
            part.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return root;
        }

        // Maillage d'éclats : une copie du maillage par éclat, uv2 = son numéro dans la texture (32 de large), comme
        // NatureBatcher.BuildWarpableMesh. Le shader tourne et grandit chaque éclat : la boîte couvre la taille maximale.
        static Mesh Shards(Mesh src, Variant v)
        {
            Vector3[] sv = src.vertices; Vector3[] sn = src.normals; Vector4[] st = src.tangents; Vector2[] su = src.uv; int[] tri = src.triangles;
            int n = v.Shards.Length, nv = sv.Length;
            var vs = new Vector3[nv * n]; var ns = sn.Length == nv ? new Vector3[nv * n] : null; var ts = st.Length == nv ? new Vector4[nv * n] : null;
            var us = su.Length == nv ? new Vector2[nv * n] : null; var u2 = new Vector2[nv * n]; var tr = new int[tri.Length * n];
            for (int k = 0; k < n; k++)
            {
                Array.Copy(sv, 0, vs, k * nv, nv);
                if (ns != null) Array.Copy(sn, 0, ns, k * nv, nv);
                if (ts != null) Array.Copy(st, 0, ts, k * nv, nv);
                if (us != null) Array.Copy(su, 0, us, k * nv, nv);
                for (int i = 0; i < nv; i++) u2[k * nv + i] = new Vector2(k % 32, k / 32);
                for (int i = 0; i < tri.Length; i++) tr[k * tri.Length + i] = tri[i] + k * nv;
            }
            var m = new Mesh { name = "Crystal (" + v.Name + ")" };
            m.vertices = vs; if (ns != null) m.normals = ns; if (ts != null) m.tangents = ts; if (us != null) m.uv = us;
            m.uv2 = u2; m.triangles = tr;
            Bounds b = src.bounds;
            float r = Mathf.Max(b.extents.x, b.extents.z) * 1.2f;
            var bb = new Bounds(Vector3.zero, Vector3.zero);
            bool any = false;
            foreach (Shard s in v.Shards)
            {
                var sb = new Bounds(new Vector3(s.X, b.center.y * 1.2f, s.Z), new Vector3(r * 2, b.size.y * 1.2f, r * 2));
                if (!any) { bb = sb; any = true; } else bb.Encapsulate(sb);
            }
            m.bounds = bb;
            return m;
        }

        // Texture de déformation, comme MegaVoxelMineralPrinter.GetColor pour une case posée à l'origine (mvOffset =
        // la case) : rgb = (décalage + 0,5) × 15, alpha = variation | croissance << 4.
        static Texture2D Warp(Variant v)
        {
            var tex = new Texture2D(32, 32, TextureFormat.ARGB32, false, QualitySettings.activeColorSpace == ColorSpace.Linear)
            { filterMode = FilterMode.Point, anisoLevel = 0, name = "CSF_Warp_" + v.Name };
            var px = new Color32[32 * 32];
            for (int k = 0; k < v.Shards.Length && k < px.Length; k++)
            {
                Shard s = v.Shards[k];
                Vector3 o = new Vector3(s.X, 0f, s.Z);
                int x = Mathf.RoundToInt((o.x + .5f) * 15f), y = Mathf.RoundToInt((o.y + .5f) * 15f), z = Mathf.RoundToInt((o.z + .5f) * 15f);
                px[k] = new Color32((byte)x, (byte)y, (byte)z, (byte)((s.Var & 0xF) | ((s.Growth & 0xF) << 4)));
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }
    }
}
