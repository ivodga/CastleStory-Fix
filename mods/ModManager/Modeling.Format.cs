// Castle Story Fix - lecteur commun des modèles de l'Atelier (format « csf-modele »).
//
// Un seul code pour tous les mods qui lisent les fichiers JSON de l'Atelier (BepInEx\CSF_Modeles\) : l'Atelier
// (écriture et relecture complètes du format), et les mods qui montent ces modèles en jeu (Vent, Siege Plus,
// Incendies, Potager, Grimpeur). Ce fichier : le format et la lecture (aucun objet Unity créé ici).
// Construction des modèles en jeu : Modeles.Construction.cs ; apparence (matériau, couleur) : Modeles.MatLook.cs.
//
// Format : { "format": "csf-modele", "version": 1, "name": "...", "parts": [ { "id", "parent", "name", "asset",
// "pos", "rot", "scale", "pivot", "mirror", "hidden", "material", "color", "bone", "bones" }, ... ] }
// Y = haut, +Z = avant, 1 = un bloc ; rot = angles d'Euler en degrés (Quaternion.Euler) ; parent 0 = racine.
// Personnages (Manager 1.11.0) : « bones » sur la pièce d'un personnage (bricktron, corruptron…) = surcharges de ses
// os, par chemin d'os depuis la racine du personnage, relatives à la pose de repos (BonePose) ; « bone » sur une pièce
// dont le parent est un personnage = chemin de l'os qui la porte (pos, rot, scale dans le repère de cet os).
// Les deux champs sont facultatifs : absents, le fichier est celui des versions précédentes.
// Manager 1.11.1 : « detached » (facultatif) sur la pièce d'un personnage = identifiants (ModelAssets.PieceId) de ses
// maillages animés que le corps ne dessine pas (ex. « Caster_crystals », le cristal dorsal du Magitron). Le morceau
// peut alors être une pièce à part « Objet#identifiant » accrochée à un os (« bone ») : son repère est celui du
// morceau (Local = identité, comme tout « Objet#… ») et il reste animé par les os du personnage. Pour le rendre :
// SkinnedMeshRenderer du maillage d'origine, os = ceux du personnage (mêmes chemins), et pose de liaison de l'os i =
// inverse(Repos_i) · Repos_A · G, où Repos_x = matrice de l'os x en pose de repos dans le repère de la racine du
// personnage, A = os porteur (« bone ») et G = matrice de la pièce (et de son miroir) dans le repère de A. Pas de
// pièce : le morceau n'est simplement pas dessiné. Champ absent : le corps dessine tout, comme avant.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CastleStoryFix.Modeling
{
    // ------------------------------------------------------------------ fichier complet (Atelier)

    // Fichier de modèle tel que l'Atelier l'enregistre et le relit (toutes les données d'édition).
    public class ModelFile
    {
        public string format = "csf-modele";
        public int version = 1;
        public string name = "";
        public string note = "Y = haut, +Z = avant, 1 = un bloc. rot = angles d'Euler en degrés (Quaternion.Euler).";
        public List<PartDto> parts = new List<PartDto>();
    }

    // Une pièce du fichier, telle qu'écrite par l'Atelier.
    public class PartDto
    {
        public int id;
        public int parent;
        public string name;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string asset;
        public float[] pos, rot, scale;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool pivot;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool mirror;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool hidden;
        // apparence (facultatif) : matériau ("gris" ou clé d'une pièce du jeu) et couleur RRVVBB
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string material;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string color;
        // personnages (facultatif) : os qui porte la pièce (chemin, dans le personnage parent) et surcharges des os
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string bone;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, BoneDto> bones;
        // personnage (facultatif, Manager 1.11.1) : maillages animés que le corps ne dessine pas (voir en tête)
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public List<string> detached;
    }

    // Surcharge d'un os, relative à sa pose de base (voir BonePose) : pos = décalage ajouté à la position locale,
    // rot = rotation locale ajoutée après celle de base (angles d'Euler en degrés), scale = facteur de l'échelle locale.
    // Champ absent : rien de changé pour lui.
    public class BoneDto
    {
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float[] pos;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float[] rot;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public float[] scale;
    }

    // Calcul des surcharges d'os : le même pour l'Atelier (pose de repos) et pour un mod qui les applique à un
    // personnage animé (pose de base = celle que l'Animator vient d'écrire, voir le rapport de l'Atelier 1.8.0).
    public static class BonePose
    {
        // Pose locale de l'os = pose de base modifiée par o (o nul : pose de base).
        public static void Apply(Transform t, Vector3 p0, Quaternion r0, Vector3 s0, BoneDto o)
        {
            if (t == null) return;
            if (o == null) { t.localPosition = p0; t.localRotation = r0; t.localScale = s0; return; }
            t.localPosition = p0 + V(o.pos, Vector3.zero);
            t.localRotation = o.rot != null ? r0 * Quaternion.Euler(V(o.rot, Vector3.zero)) : r0;
            t.localScale = Vector3.Scale(s0, V(o.scale, Vector3.one));
        }

        // Surcharge qui mène de la pose de base à la pose actuelle de l'os ; null si l'os est à sa pose de base.
        public static BoneDto Diff(Transform t, Vector3 p0, Quaternion r0, Vector3 s0)
        {
            Vector3 dp = t.localPosition - p0;
            Quaternion dq = Quaternion.Inverse(r0) * t.localRotation;
            Vector3 ls = t.localScale;
            Vector3 f = new Vector3(Ratio(ls.x, s0.x), Ratio(ls.y, s0.y), Ratio(ls.z, s0.z));
            var o = new BoneDto();
            bool any = false;
            // valeurs arrondies comme dans le fichier (4 décimales) : un écart qui s'arrondit à rien ne compte pas
            if (dp.sqrMagnitude > 1e-9f)
            {
                o.pos = ModelIO.A(dp);
                if (Zero(o.pos, 0f)) o.pos = null; else any = true;
            }
            o.rot = ModelIO.A(Angles(dq.eulerAngles));
            if (Zero(o.rot, 0f)) o.rot = null; else any = true;
            if ((f - Vector3.one).sqrMagnitude > 1e-9f)
            {
                o.scale = ModelIO.A(f);
                if (Zero(o.scale, 1f)) o.scale = null; else any = true;
            }
            return any ? o : null;
        }

        static float Ratio(float a, float b) { return Mathf.Abs(b) < 1e-6f ? 1f : a / b; }

        static bool Zero(float[] a, float v) { return a == null || (a[0] == v && a[1] == v && a[2] == v); }

        // angles ramenés dans ]-180, 180]
        static Vector3 Angles(Vector3 e)
        {
            for (int i = 0; i < 3; i++)
            {
                float a = e[i] % 360f;
                if (a > 180f) a -= 360f;
                if (a <= -180f) a += 360f;
                e[i] = a;
            }
            return e;
        }

        static Vector3 V(float[] a, Vector3 def) { return ModelIO.V(a, def); }
    }

    // Écriture et relecture du fichier complet, et écriture des nombres (4 décimales, point décimal).
    public static class ModelIO
    {
        // Dossier des modèles de l'Atelier (créé s'il manque : l'Atelier y enregistre).
        public static string Dir
        {
            get
            {
                string d = ModelReader.WorkshopDir;
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string ToJson(ModelFile f) { return JsonConvert.SerializeObject(f, Formatting.Indented); }

        public static ModelFile FromJson(string s)
        {
            var f = JsonConvert.DeserializeObject<ModelFile>(s);
            if (f == null || f.parts == null) throw new Exception("fichier vide");
            return f;
        }

        // Nom de fichier sans caractères interdits.
        public static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim();
        }

        public static float R(float v) { return (float)Math.Round(v, 4); }
        public static float[] A(Vector3 v) { return new[] { R(v.x), R(v.y), R(v.z) }; }
        public static Vector3 V(float[] a, Vector3 def)
        {
            if (a == null || a.Length < 3) return def;
            return new Vector3(a[0], a[1], a[2]);
        }

        public static string Fmt(float v)
        {
            v = R(v);
            if (Math.Abs(v) < 0.00005f) v = 0f;
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        public static bool Parse(string s, out float v)
        {
            return float.TryParse((s ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }
    }

    // ------------------------------------------------------------------ lecture en jeu

    // Pièce lue d'un modèle, pour le monter en jeu. P, E, S : position, angles d'Euler (degrés), échelle, dans le
    // repère du parent (de la racine pour une pièce de premier niveau).
    public class ModelPart
    {
        public int Id, Parent;
        public string Name, Asset, Mat, Col;
        public Vector3 P, E, S;
        public bool Mirror;
        // personnages (null si absents) : os qui porte la pièce (chemin dans le personnage parent), surcharges des os
        public string Bone;
        public Dictionary<string, BoneDto> Bones;
        // personnage (null si absent, Manager 1.11.1) : identifiants des maillages animés que le corps ne dessine pas
        public List<string> Detached;
        // rotation calculée une fois (Quaternion.Euler(E)) par les mods qui la demandent souvent ; HasQ = false
        // pour la recalculer après avoir changé E
        public Quaternion Q;
        public bool HasQ;
    }

    public static class ModelReader
    {
        // BepInEx\CSF_Modeles (sans le créer).
        public static string WorkshopDir { get { return Path.Combine(Paths.BepInExRootPath, "CSF_Modeles"); } }

        // Fichier de l'Atelier (BepInEx\CSF_Modeles\<file>) s'il existe, sinon null.
        public static string InWorkshop(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            try
            {
                string f = Path.Combine(WorkshopDir, file);
                return File.Exists(f) ? f : null;
            }
            catch { return null; }
        }

        // Fichier livré avec un mod (<folder>\<file>) s'il existe, sinon null.
        public static string InFolder(string folder, string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            try
            {
                string f = Path.Combine(folder ?? "", file);
                return File.Exists(f) ? f : null;
            }
            catch { return null; }
        }

        // Recherche habituelle : d'abord celui de l'Atelier (CSF_Modeles\<atelierFile>), sinon celui du mod
        // (<modFolder>\<modFile>) ; null si aucun.
        public static string Find(string atelierFile, string modFolder, string modFile)
        {
            return InWorkshop(atelierFile) ?? InFolder(modFolder, modFile);
        }

        public static List<ModelPart> Read(string path) { return Parse(File.ReadAllText(path)); }

        // Toutes les pièces du fichier, dans son ordre (pièces sans actif comprises : groupes).
        public static List<ModelPart> Parse(string json)
        {
            JObject root = JObject.Parse(json);
            var parts = new List<ModelPart>();
            foreach (JObject o in (JArray)root["parts"])
            {
                parts.Add(new ModelPart
                {
                    Id = (int)o["id"],
                    Parent = o["parent"] != null ? (int)o["parent"] : 0,
                    Name = (string)o["name"],
                    Asset = (string)o["asset"],
                    P = V(o["pos"], Vector3.zero),
                    E = V(o["rot"], Vector3.zero),
                    S = V(o["scale"], Vector3.one),
                    Mirror = o["mirror"] != null && (bool)o["mirror"],
                    Mat = (string)o["material"],
                    Col = (string)o["color"],
                    Bone = BoneOf(o["bone"]),
                    Bones = BonesOf(o["bones"]),
                    Detached = DetachedOf(o["detached"])
                });
            }
            return parts;
        }

        // champs des personnages (Manager 1.11.0) : mal formés, ils sont ignorés comme s'ils manquaient (les mods qui
        // lisent le modèle sans s'en servir le lisent comme avant)
        static string BoneOf(JToken t)
        {
            JValue v = t as JValue;
            return v != null && v.Type == JTokenType.String ? (string)v : null;
        }

        static Dictionary<string, BoneDto> BonesOf(JToken t)
        {
            if (!(t is JObject)) return null;
            try { return t.ToObject<Dictionary<string, BoneDto>>(); }
            catch { return null; }
        }

        // « detached » (Manager 1.11.1) : liste de chaînes ; mal formé ou vide, ignoré
        static List<string> DetachedOf(JToken t)
        {
            JArray a = t as JArray;
            if (a == null) return null;
            List<string> l = null;
            foreach (JToken x in a)
            {
                JValue v = x as JValue;
                if (v == null || v.Type != JTokenType.String || string.IsNullOrEmpty((string)v)) continue;
                if (l == null) l = new List<string>();
                l.Add((string)v);
            }
            return l;
        }

        static Vector3 V(JToken t, Vector3 def)
        {
            JArray a = t as JArray;
            return a == null || a.Count < 3 ? def : new Vector3((float)a[0], (float)a[1], (float)a[2]);
        }

        // Pièces de premier niveau : sans parent, parent absent du modèle, ou parent elle-même.
        public static void TopLevel(IList<ModelPart> parts, HashSet<int> into)
        {
            var ids = new HashSet<int>();
            for (int i = 0; i < parts.Count; i++) ids.Add(parts[i].Id);
            for (int i = 0; i < parts.Count; i++)
            {
                ModelPart p = parts[i];
                if (p.Parent == 0 || p.Parent == p.Id || !ids.Contains(p.Parent)) into.Add(p.Id);
            }
        }
    }
    // Rechargement à chaud (bouton du Manager de mods) : les mods qui montent un modèle de l'Atelier s'abonnent à
    // ModelReloading.Reloading. À chaque rechargement, chacun compare l'empreinte de ses fichiers (Empreinte :
    // chemin, présence et date) à celle de sa dernière lecture ; si elle a changé, il relit le modèle, remonte ses
    // objets (prototypes, objets en réserve et posés) et le signale par Fait (ou Erreur).
    public sealed class ModelsReloaded
    {
        internal readonly List<string> Faits = new List<string>();
        internal readonly List<string> Erreurs = new List<string>();
        internal readonly HashSet<string> Cles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // libelle : ce qui a été remonté (« Herse ») ; fichiers : ceux relus (retirés de « au prochain redémarrage »)
        public void Done(string libelle, params string[] fichiers)
        {
            if (!Faits.Contains(libelle)) Faits.Add(libelle);
            if (fichiers != null) foreach (string f in fichiers) if (!string.IsNullOrEmpty(f)) Cles.Add(ModelReloading.Key(f));
        }

        public void Error(string libelle, string message) { Erreurs.Add(libelle + " : " + message); }
    }

    public static class ModelReloading
    {
        public static event Action<ModelsReloaded> Reloading;

        // Nom d'un modèle d'après son fichier (balista2.json, balista2.anim.json -> « balista2 »).
        public static string Key(string fichier)
        {
            string n = Path.GetFileName(fichier ?? "");
            int i = n.IndexOf('.');
            return (i > 0 ? n.Substring(0, i) : n).ToLowerInvariant();
        }

        // Chemins complets des fichiers candidats : présence et date de chacun.
        public static string Fingerprint(params string[] chemins)
        {
            var sb = new System.Text.StringBuilder();
            foreach (string c in chemins)
            {
                sb.Append(c).Append('|');
                try { sb.Append(File.Exists(c) ? File.GetLastWriteTimeUtc(c).Ticks.ToString() : "-"); }
                catch { sb.Append('?'); }
                sb.Append(';');
            }
            return sb.ToString();
        }

        // Chaque abonné à part : l'échec de l'un n'empêche pas les autres.
        internal static ModelsReloaded Lancer()
        {
            var r = new ModelsReloaded();
            Action<ModelsReloaded> h = Reloading;
            if (h == null) return r;
            foreach (Delegate d in h.GetInvocationList())
            {
                try { ((Action<ModelsReloaded>)d)(r); }
                catch (Exception e) { r.Erreurs.Add((d.Method.DeclaringType != null ? d.Method.DeclaringType.FullName : "?") + " : " + e.Message); }
            }
            return r;
        }
    }
}
