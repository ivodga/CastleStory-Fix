// Castle Story Fix : chargeur commun des icônes de nos mods.
//
// Une seule méthode partout : chaque icône est une image PNG du dossier « icones » du mod (à côté de son DLL).
//  - Un fichier n'est lu qu'une fois par session (cache par chemin complet, partagé par tous les mods) ; les
//    demandes suivantes ne font ni accès disque ni allocation (deux recherches dans des dictionnaires).
//  - La copie des pixels en mémoire vive est libérée dès le chargement (texture non lisible) : seule la carte
//    graphique garde l'image. Aucun de nos mods ne relit les pixels de ces icônes.
//  - Avec un modèle (l'icône du jeu qu'elle remplace ou imite) : même ancrage relatif et même taille affichée
//    (échelle rapportée à la largeur) ; sans modèle : ancrage au centre, 100 pixels par unité.
//  - Fichier absent ou illisible : null, un seul avertissement par fichier (le mod garde l'icône du jeu ou son
//    repli). Ancien emplacement (racine du mod) regardé si le fichier n'est pas dans « icones ».
//  - Mode export (icônes rendues à partir d'un modèle 3D) : LoadOrExport rend l'icône comme avant si le PNG
//    manque, et l'écrit dans « icones » (une fois) ; le lancement suivant charge le fichier.
// Thread principal seulement (Unity).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace CastleStoryFix
{
    public static class ModIcons
    {
        public const string FolderName = "icones";

        // image chargée (null : absente ou illisible, mémorisé pour ne plus toucher au disque)
        sealed class Fichier
        {
            public Texture2D Tex;
            public Sprite SansModele;
            public List<KeyValuePair<Sprite, Sprite>> ParModele;
            public bool AExporter;   // absent au premier appel de LoadOrExport : le rendu sera écrit
            public Sprite Rendu;     // repli rendu (mode export)
        }

        static readonly Dictionary<string, Fichier> parChemin = new Dictionary<string, Fichier>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<Assembly, Dictionary<string, Fichier>> parMod = new Dictionary<Assembly, Dictionary<string, Fichier>>();
        static readonly Dictionary<string, Dictionary<string, Fichier>> parDossier = new Dictionary<string, Dictionary<string, Fichier>>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> exportes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static ManualLogSource log;

        static ManualLogSource Log
        {
            get { if (log == null) log = BepInEx.Logging.Logger.CreateLogSource("CSF Icônes"); return log; }
        }

        // DLL chargés depuis la mémoire (rechargement à chaud du ModManager) : dossier d'où vient le fichier.
        static readonly Dictionary<Assembly, string> dossiersConnus = new Dictionary<Assembly, string>();
        public static void Register(Assembly mod, string dossierMod)
        {
            if (mod != null && !string.IsNullOrEmpty(dossierMod)) dossiersConnus[mod] = dossierMod;
        }

        // FolderName du DLL d'un mod (null si inconnu : DLL chargé sans emplacement et non enregistré).
        public static string ModFolder(Assembly mod)
        {
            try
            {
                string connu;
                if (mod != null && dossiersConnus.TryGetValue(mod, out connu)) return connu;
                string loc = mod != null ? mod.Location : null;
                return string.IsNullOrEmpty(loc) ? null : Path.GetDirectoryName(loc);
            }
            catch { return null; }
        }

        // FilePath de l'icône : <mod>/icones/<fichier>, sinon l'ancien emplacement <mod>/<fichier> ; null si aucun.
        public static string FilePath(string dossierMod, string fichier)
        {
            if (string.IsNullOrEmpty(dossierMod) || string.IsNullOrEmpty(fichier)) return null;
            string p = Path.Combine(Path.Combine(dossierMod, FolderName), fichier);
            if (File.Exists(p)) return p;
            string ancien = Path.Combine(dossierMod, fichier);
            return File.Exists(ancien) ? ancien : null;
        }

        public static Sprite Load(Assembly mod, string fichier) { return Load(mod, fichier, null); }

        public static Sprite Load(Assembly mod, string fichier, Sprite modele)
        {
            if (mod == null || string.IsNullOrEmpty(fichier)) return null;
            Dictionary<string, Fichier> d = DuMod(mod);
            Fichier f;
            if (!d.TryGetValue(fichier, out f)) { f = Lire(ModFolder(mod), fichier, mod.GetName().Name); d[fichier] = f; }
            return SpriteDe(f, modele);
        }

        public static Sprite Load(string dossierMod, string fichier) { return Load(dossierMod, fichier, null); }

        public static Sprite Load(string dossierMod, string fichier, Sprite modele)
        {
            if (string.IsNullOrEmpty(dossierMod) || string.IsNullOrEmpty(fichier)) return null;
            Dictionary<string, Fichier> d;
            if (!parDossier.TryGetValue(dossierMod, out d)) { d = new Dictionary<string, Fichier>(StringComparer.OrdinalIgnoreCase); parDossier[dossierMod] = d; }
            Fichier f;
            if (!d.TryGetValue(fichier, out f)) { f = Lire(dossierMod, fichier, dossierMod); d[fichier] = f; }
            return SpriteDe(f, modele);
        }

        // Icône du fichier si elle existe ; sinon rendue par « rendu » (comme avant) et écrite dans « icones » pour les
        // lancements suivants (le fichier absent n'est pas un avertissement ici). Rendu fait une fois, puis gardé.
        public static Sprite LoadOrExport(Assembly mod, string fichier, Sprite modele, Func<Sprite> rendu)
        {
            if (mod == null || string.IsNullOrEmpty(fichier)) return rendu != null ? rendu() : null;
            Dictionary<string, Fichier> d = DuMod(mod);
            Fichier f;
            if (!d.TryGetValue(fichier, out f))
            {
                string dir = ModFolder(mod);
                if (dir != null && FilePath(dir, fichier) == null) f = new Fichier { AExporter = true };
                else f = Lire(dir, fichier, mod.GetName().Name);
                d[fichier] = f;
            }
            Sprite s = SpriteDe(f, modele);
            if (s != null) return s;
            if (f.Rendu == null && rendu != null)
            {
                f.Rendu = rendu();
                if (f.AExporter && f.Rendu != null) Export(ModFolder(mod), fichier, f.Rendu.texture);
            }
            return f.Rendu;
        }

        // Écrit la texture (lisible) en PNG dans <mod>/icones/<fichier>, s'il n'y en a pas déjà un ; une fois par session.
        public static bool Export(string dossierMod, string fichier, Texture2D tex)
        {
            if (string.IsNullOrEmpty(dossierMod) || string.IsNullOrEmpty(fichier) || tex == null) return false;
            string dir = Path.Combine(dossierMod, FolderName), p = Path.Combine(dir, fichier);
            if (!exportes.Add(p)) return false;
            try
            {
                if (File.Exists(p)) return false;
                byte[] png = tex.EncodeToPNG();
                if (png == null || png.Length == 0) { Log.LogWarning("Icône " + fichier + " non exportée (image illisible)"); return false; }
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(p, png);
                Log.LogInfo("Icône " + fichier + " exportée (" + tex.width + "×" + tex.height + ") : " + p + " — chargée telle quelle aux prochains lancements");
                return true;
            }
            catch (Exception e) { Log.LogWarning("Icône " + fichier + " non exportée (" + e.Message + ")"); return false; }
        }

        // ------------------------------------------------------------------ interne
        static Dictionary<string, Fichier> DuMod(Assembly mod)
        {
            Dictionary<string, Fichier> d;
            if (!parMod.TryGetValue(mod, out d)) { d = new Dictionary<string, Fichier>(StringComparer.OrdinalIgnoreCase); parMod[mod] = d; }
            return d;
        }

        static Fichier Lire(string dossierMod, string fichier, string qui)
        {
            string p = FilePath(dossierMod, fichier);
            if (p == null)
            {
                Log.LogWarning(qui + " : icône " + fichier + (dossierMod == null ? " introuvable (emplacement du mod inconnu)" : " absente de " + Path.Combine(dossierMod, FolderName)) + ", icône de repli gardée");
                return new Fichier();
            }
            Fichier f;
            if (parChemin.TryGetValue(p, out f)) return f;   // même fichier déjà lu (autre mod, autre nom de dossier)
            f = new Fichier();
            parChemin[p] = f;
            Texture2D tex = null;
            try
            {
                byte[] data = File.ReadAllBytes(p);
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                // markNonReadable : la copie en mémoire vive est libérée, seule la carte graphique garde l'image
                if (!tex.LoadImage(data, true)) throw new Exception("PNG illisible");
                tex.name = "CSF_" + Path.GetFileNameWithoutExtension(fichier);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;   // comme les atlas d'icônes du jeu
                tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
                UnityEngine.Object.DontDestroyOnLoad(tex);
                f.Tex = tex;
            }
            catch (Exception e)
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
                Log.LogWarning(qui + " : icône " + fichier + " illisible (" + e.Message + "), icône de repli gardée");
            }
            return f;
        }

        static Sprite SpriteDe(Fichier f, Sprite modele)
        {
            if (f == null || f.Tex == null) return null;
            if ((object)modele == null || modele == null)
            {
                if (f.SansModele == null) f.SansModele = Creer(f.Tex, new Vector2(0.5f, 0.5f), 100f);
                return f.SansModele;
            }
            if (f.ParModele == null) f.ParModele = new List<KeyValuePair<Sprite, Sprite>>(1);
            for (int i = 0; i < f.ParModele.Count; i++)
                if (ReferenceEquals(f.ParModele[i].Key, modele) && f.ParModele[i].Value != null) return f.ParModele[i].Value;
            Vector2 pivot = new Vector2(0.5f, 0.5f); float ppu = 100f;
            Rect r = modele.rect;
            if (r.width > 0f && r.height > 0f)
            {
                pivot = new Vector2(modele.pivot.x / r.width, modele.pivot.y / r.height);
                ppu = modele.pixelsPerUnit * f.Tex.width / r.width;   // même largeur affichée que l'icône du jeu
            }
            Sprite sp = Creer(f.Tex, pivot, ppu);
            f.ParModele.Add(new KeyValuePair<Sprite, Sprite>(modele, sp));
            return sp;
        }

        static Sprite Creer(Texture2D tex, Vector2 pivot, float ppu)
        {
            Sprite sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, ppu, 0, SpriteMeshType.FullRect);
            sp.name = tex.name;
            sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
            UnityEngine.Object.DontDestroyOnLoad(sp);
            return sp;
        }
    }
}
