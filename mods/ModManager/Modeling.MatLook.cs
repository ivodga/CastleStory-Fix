// Apparence d'une pièce de modèle (fichiers CSF_Modeles de l'Atelier) : matériau et couleur choisis dans
// l'Atelier, lus pareil par tous les mods qui utilisent ces modèles (copie unique, dans le Manager de mods :
// un seul cache de matériaux pour tous les mods).
//  - "material" : vide = matériau d'origine ; "gris" = celui d'origine passé en niveaux de gris ;
//    sinon la clé d'une pièce du jeu (ex. "Test.Minitron", "Blocks.Stone_Brick") dont on reprend le matériau.
//  - "color" : couleur RRVVBB appliquée par-dessus (vide = aucune).
using System;
using System.Collections.Generic;
using Brix.External.Factories;
using UnityEngine;
using AssetKey = Brix.External.Factories.Factory.AssetKey;

namespace CastleStoryFix.Modeling
{
    public static class MatLook
    {
        static readonly Dictionary<string, Material> cache = new Dictionary<string, Material>();
        static readonly Dictionary<string, Material> sources = new Dictionary<string, Material>();
        static readonly Dictionary<int, Texture2D> greyTex = new Dictionary<int, Texture2D>();

        public static bool IsDefault(string material, string color) { return string.IsNullOrEmpty(material) && string.IsNullOrEmpty(color); }

        public static Material[] Apply(Material[] src, string material, string color)
        {
            if (src == null || IsDefault(material, color)) return src;
            var dst = new Material[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = One(src[i], material, color);
            return dst;
        }

        public static Material One(Material src, string material, string color)
        {
            if (IsDefault(material, color)) return src;
            string key = (src != null ? src.GetInstanceID().ToString() : "-") + "|" + (material ?? "") + "|" + (color ?? "");
            Material m;
            if (cache.TryGetValue(key, out m) && m != null) return m;
            Material basis = src;
            if (!string.IsNullOrEmpty(material))
            {
                if (material.Equals("gris", StringComparison.OrdinalIgnoreCase)) basis = Grey(src);
                else { Material s = Source(material); if (s != null) basis = s; }
            }
            Color c;
            if (basis != null && TryColor(color, out c))
            {
                basis = new Material(basis) { name = basis.name + " (" + color + ")" };
                // la plupart des matériaux du jeu (Shader Forge) n'ont pas de _Color : on teinte leur texture
                bool tinted = false;
                foreach (string prop in TexProps)
                {
                    if (!basis.HasProperty(prop)) continue;
                    var t = basis.GetTexture(prop) as Texture2D;
                    if (t == null) continue;
                    Texture2D tt = TintTexture(t, c);
                    if (tt != null) { basis.SetTexture(prop, tt); tinted = true; }
                }
                if (basis.HasProperty("_Color"))
                    basis.color = tinted ? new Color(1f, 1f, 1f, basis.color.a) : new Color(c.r, c.g, c.b, basis.color.a);
            }
            cache[key] = basis;
            return basis;
        }

        public static bool TryColor(string hex, out Color c)
        {
            c = Color.white;
            if (string.IsNullOrEmpty(hex)) return false;
            string h = hex.Trim().TrimStart('#');
            return h.Length == 6 && ColorUtility.TryParseHtmlString("#" + h, out c);
        }

        // matériau principal d'une pièce du jeu (premier rendu de son modèle)
        public static Material Source(string assetKey)
        {
            Material m;
            if (sources.TryGetValue(assetKey, out m)) return m;
            m = null;
            try
            {
                GameObject t = Factory.Peek(new AssetKey(assetKey));
                if (t != null)
                {
                    Renderer r = t.GetComponentInChildren<SkinnedMeshRenderer>(true);
                    if (r == null) r = t.GetComponentInChildren<MeshRenderer>(true);
                    if (r != null) m = r.sharedMaterial;
                }
            }
            catch { m = null; }
            sources[assetKey] = m;
            return m;
        }

        static Material Grey(Material src)
        {
            if (src == null) return null;
            var m = new Material(src) { name = src.name + " (gris)" };
            foreach (string prop in new[] { "_MainTex", "_Diffuse", "_Albedo", "_BaseMap" })
            {
                if (!m.HasProperty(prop)) continue;
                var t = m.GetTexture(prop) as Texture2D;
                if (t == null) continue;
                Texture2D g = GreyTexture(t);
                if (g != null) m.SetTexture(prop, g);
            }
            foreach (string prop in new[] { "_Color", "_FalloffColor" })
                if (m.HasProperty(prop)) { Color c = m.GetColor(prop); float l = 0.3f * c.r + 0.59f * c.g + 0.11f * c.b; m.SetColor(prop, new Color(l, l, l, c.a)); }
            foreach (string prop in new[] { "_EmissionColor", "_GlowColor" })
                if (m.HasProperty(prop)) m.SetColor(prop, Color.black);
            return m;
        }

        static readonly string[] TexProps = { "_MainTex", "_Diffuse", "_Albedo", "_BaseMap" };
        static readonly Dictionary<string, Texture2D> tintTex = new Dictionary<string, Texture2D>();

        // copie réduite (256 px au plus) à la couleur choisie : la couleur moyenne devient celle demandée,
        // les nuances (clair/sombre) de la texture sont gardées ; non lisible ensuite
        static Texture2D TintTexture(Texture2D tex, Color col)
        {
            string key = tex.GetInstanceID() + "|" + ColorUtility.ToHtmlStringRGB(col);
            Texture2D done;
            if (tintTex.TryGetValue(key, out done) && done != null) return done;
            int w = tex.width, h = tex.height;
            bool point = tex.filterMode == FilterMode.Point;   // palette : pas de réduction ni de mipmaps
            if (!point) while (w > 256 || h > 256) { w = Mathf.Max(1, w / 2); h = Mathf.Max(1, h / 2); }
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            RenderTexture prev = RenderTexture.active;
            Texture2D t = null;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                t = new Texture2D(w, h, TextureFormat.ARGB32, !point);
                t.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                Color32[] px = t.GetPixels32();
                var lum = new float[px.Length];
                double sum = 0, wsum = 0;
                for (int i = 0; i < px.Length; i++) { lum[i] = (0.3f * px[i].r + 0.59f * px[i].g + 0.11f * px[i].b) / 255f; sum += lum[i] * px[i].a; wsum += px[i].a; }
                float avg = Mathf.Max(1f / 255f, (float)(wsum > 0 ? sum / wsum : 0.5));
                for (int i = 0; i < px.Length; i++)
                {
                    float f = lum[i] / avg;
                    px[i] = new Color32((byte)(Mathf.Clamp01(col.r * f) * 255f), (byte)(Mathf.Clamp01(col.g * f) * 255f), (byte)(Mathf.Clamp01(col.b * f) * 255f), px[i].a);
                }
                t.SetPixels32(px);
                t.wrapMode = tex.wrapMode;
                t.filterMode = tex.filterMode;
                t.anisoLevel = tex.anisoLevel;
                t.name = tex.name + " (" + ColorUtility.ToHtmlStringRGB(col) + ")";
                t.Apply(!point, true);
                UnityEngine.Object.DontDestroyOnLoad(t);
                tintTex[key] = t;
                return t;
            }
            catch { if (t != null) UnityEngine.Object.Destroy(t); return null; }
            finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
        }

        // copie réduite (256 px au plus) en niveaux de gris, non lisible ensuite
        static Texture2D GreyTexture(Texture2D tex)
        {
            Texture2D done;
            if (greyTex.TryGetValue(tex.GetInstanceID(), out done) && done != null) return done;
            int w = tex.width, h = tex.height;
            while (w > 256 || h > 256) { w = Mathf.Max(1, w / 2); h = Mathf.Max(1, h / 2); }
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            RenderTexture prev = RenderTexture.active;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var t = new Texture2D(w, h, TextureFormat.ARGB32, true);
                t.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                Color32[] px = t.GetPixels32();
                for (int i = 0; i < px.Length; i++)
                {
                    Color32 c = px[i];
                    byte l = (byte)((77 * c.r + 151 * c.g + 28 * c.b) >> 8);
                    px[i] = new Color32(l, l, l, c.a);
                }
                t.SetPixels32(px);
                t.wrapMode = tex.wrapMode;
                t.name = tex.name + " (gris)";
                t.Apply(true, true);
                UnityEngine.Object.DontDestroyOnLoad(t);
                greyTex[tex.GetInstanceID()] = t;
                return t;
            }
            catch { return null; }
            finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
        }
    }
}
