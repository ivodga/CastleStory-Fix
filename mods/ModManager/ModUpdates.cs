// Castle Story Fix - Mod Manager : mises à jour publiées sur GitHub.
//
// Un mod déclare son dépôt dans son manifest.json : "github": "auteur/depot" (pour un paquet Thunderstore : son
// website_url, s'il pointe vers un dépôt github.com). Au premier passage au menu principal, une fois par lancement et
// en arrière-plan, le Manager demande à l'API GitHub la dernière version publiée de chaque dépôt
// (releases/latest : ni brouillon ni pré-version) ; réponses gardées sur le disque
// (BepInEx\config\castlestoryfix.modmanager.updates.json), pas de nouvelle demande avant l'intervalle choisi.
// 1.28.0 : un dépôt peut porter plusieurs mods (un modpack). Sa version publiée joint alors un fichier versions.json
// ({ "format": "csf-versions", "mods": { "<id>": { "version": "x.y.z", "asset": "<zip du mod>" } } }) : chaque mod est
// comparé à SA version, et « Mettre à jour » télécharge SON zip (sinon le zip de la version, sinon la page s'ouvre).
// Sans versions.json : comme avant pour un dépôt à un seul mod ; dépôt partagé par plusieurs mods : rien d'annoncé.
// Un mod plus ancien que la version publiée : « Mise à jour x.y.z » sous son nom dans la liste et dans sa fiche, avec
// un bouton « Mettre à jour » qui télécharge le .zip de la version et le pose dans mods-to-install : l'import habituel
// (« Ajouter (.zip) » : atomique, sauvegarde, retour en arrière) fait le reste. Rien ne tourne pendant une partie.
//
// Pourquoi UnityWebRequest : GitHub n'accepte que TLS 1.2 ou plus. Le Mono 2.0 du jeu (HttpWebRequest, WebClient)
// ne connaît que SSL3/TLS 1.0 : il échoue sur GitHub. UnityWebRequest (Unity 5.6) passe par la pile réseau du moteur,
// qui s'appuie sous Windows sur celle du système (TLS 1.2 depuis Windows 7 à jour) : c'est la seule voie qui marche
// avec ce runtime sans lancer de programme externe. Elle doit être utilisée depuis le fil principal (coroutines).
//
// Vie privée : rien n'est envoyé à part la demande elle-même (adresse du dépôt) ; l'en-tête User-Agent, exigé par
// GitHub, nomme le Mod Manager et sa version.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace CastleStoryFix
{
    static class Updates
    {
        // taille maximale d'un .zip téléchargé : au-delà, refusé (un mod fait rarement plus de quelques Mo ; marge large
        // pour les paquets qui embarquent textures et sons). Constante interne, pas un réglage : rien à régler pour le joueur.
        const long MaxBytes = 100L * 1024 * 1024;
        const int Timeout = 20;   // secondes, par demande à l'API (le téléchargement du .zip n'a pas de limite de durée)

        static ConfigEntry<bool> active;
        static ConfigEntry<int> intervalle;

        public class Release
        {
            public string Tag, Version, Page;
            public DateTime Checked;
            public List<Asset> Zips = new List<Asset>();
            public string VersionsUrl;                 // versions.json joint à la version publiée (dépôt à plusieurs mods)
            public Dictionary<string, ModVersion> Mods; // son contenu ; null : pas de versions.json (le tag vaut pour tous)
        }
        public class Asset { public string Name, Url; public long Size; }
        public class ModVersion { public string Version, Asset; }

        const string VersionsFile = "versions.json";
        const int MaxVersionsBytes = 1024 * 1024;   // versions.json : quelques Ko ; au-delà, refusé
        // vue par mod d'un dépôt à plusieurs mods (sa version, son zip) : construite une fois par résultat, pas à chaque dessin
        static readonly Dictionary<string, Release> vues = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);

        static readonly Dictionary<string, Release> cache = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> installes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // id -> version posée
        static bool lance;
        static string CacheFile { get { return Path.Combine(Paths.ConfigPath, "castlestoryfix.modmanager.updates.json"); } }

        // téléchargement en cours (un seul à la fois)
        static UnityWebRequest enCours;
        static string enCoursId;
        internal static float Progres { get; private set; }
        internal static bool Telecharge(string id) { return enCours != null && string.Equals(enCoursId, id, StringComparison.OrdinalIgnoreCase); }
        internal static event Action Changed;   // résultats de la vérification ou état d'un téléchargement : la fiche se redessine

        public static void Bind(ConfigFile c)
        {
            const string S = "Mises à jour";
            active = c.Bind(S, "Vérifier les mises à jour", true,
                new ConfigDescription("Cherche les nouvelles versions sur GitHub.", null, 1));
            intervalle = c.Bind(S, "Intervalle de vérification", 6,
                new ConfigDescription("Temps minimal entre deux vérifications.", new AcceptableValueRange<int>(1, 72), "format:{0} h", 2));
            Lire();
        }

        // ---- dépôt d'un mod : "github" du manifeste, sinon website_url Thunderstore vers github.com
        internal static string Depot(Manifest m)
        {
            if (m == null) return null;
            string r = Nettoyer(m.Github);
            if (r == null && m.Thunderstore) r = Nettoyer(m.Website);
            return r;
        }

        // « auteur/depot », ou une adresse https://github.com/auteur/depot[/…] : renvoie « auteur/depot », sinon null
        internal static string Nettoyer(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            int i = s.IndexOf("github.com/", StringComparison.OrdinalIgnoreCase);
            if (i >= 0) s = s.Substring(i + 11);
            else if (s.Contains("://")) return null;   // autre site
            string[] p = s.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) return null;
            string repo = p[1];
            if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo.Substring(0, repo.Length - 4);
            if (!Sur(p[0]) || !Sur(repo)) return null;
            return p[0] + "/" + repo;
        }

        static bool Sur(string s)
        {
            if (s.Length == 0 || s.Length > 100) return false;
            foreach (char c in s) if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.')) return false;
            return s != "." && s != "..";
        }

        // ---- comparaison de versions : « v1.26.0 » / « 1.26.0 » ; un tag sans chiffres au début (« ReleasedBuild ») : null
        internal static int[] Numeros(string v)
        {
            if (string.IsNullOrEmpty(v)) return null;
            v = v.Trim();
            if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase)) v = v.Substring(1);
            var l = new List<int>();
            foreach (string part in v.Split('.'))
            {
                int n = 0, k = 0;
                while (k < part.Length && char.IsDigit(part[k]) && k < 9) { n = n * 10 + (part[k] - '0'); k++; }
                if (k == 0) break;
                l.Add(n);
                if (k < part.Length) break;   // « 3-beta » : on s'arrête après le nombre
            }
            return l.Count == 0 ? null : l.ToArray();
        }

        // > 0 : a plus récent que b ; null si l'une n'est pas un numéro de version
        internal static int? Comparer(string a, string b)
        {
            int[] x = Numeros(a), y = Numeros(b);
            if (x == null || y == null) return null;
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int u = i < x.Length ? x[i] : 0, w = i < y.Length ? y[i] : 0;
                if (u != w) return u.CompareTo(w);
            }
            return 0;
        }

        // ---- mise à jour disponible pour ce mod (null sinon)
        internal static Release Disponible(Manifest m)
        {
            if (active == null || !active.Value || m == null) return null;
            string repo = Depot(m);
            Release r;
            if (repo == null || m.Id == null || !cache.TryGetValue(repo, out r)) return null;
            r = Vue(repo, r, m.Id);
            if (r == null || r.Version == null) return null;
            if (installes.ContainsKey(m.Id)) return null;
            int? c = Comparer(r.Version, m.Version);
            return c.HasValue && c.Value > 0 ? r : null;
        }

        // Ce que la version publiée du dépôt offre à ce mod. Sans versions.json : la version elle-même. Avec : une vue
        // propre au mod (sa version ; son zip s'il est nommé et présent, sinon les zips de la version) ; mod absent de
        // versions.json : rien (pas de faux « Mise à jour » avec le numéro du modpack).
        static Dictionary<string, int> parDepot;
        static bool Partage(string repo)
        {
            if (parDepot == null)
            {
                parDepot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (Manifest m in Manifests.ById.Values)
                {
                    string d = Depot(m); if (d == null) continue;
                    int n; parDepot.TryGetValue(d, out n); parDepot[d] = n + 1;
                }
            }
            int c; return parDepot.TryGetValue(repo, out c) && c > 1;
        }

        static Release Vue(string repo, Release r, string id)
        {
            // Sans versions.json, le tag ne vaut que pour un dépôt à un seul mod : partagé par plusieurs mods (un modpack
            // dont la version publiée n'a pas encore de versions.json), il n'est le numéro d'aucun d'eux, donc rien n'est
            // annoncé (sinon : fausses mises à jour, et un « Mettre à jour » qui reposerait d'anciennes versions).
            if (r.Mods == null) return Partage(repo) ? null : r;
            string key = repo + "|" + id;
            Release v;
            if (vues.TryGetValue(key, out v)) return v;
            ModVersion mv;
            if (!r.Mods.TryGetValue(id, out mv) || Numeros(mv.Version) == null) v = null;
            else
            {
                v = new Release { Tag = r.Tag, Version = mv.Version.Trim().TrimStart('v', 'V'), Page = r.Page, Checked = r.Checked };
                Asset propre = null;
                if (!string.IsNullOrEmpty(mv.Asset))
                    foreach (Asset a in r.Zips) if (string.Equals(a.Name, mv.Asset, StringComparison.OrdinalIgnoreCase)) { propre = a; break; }
                if (propre != null) v.Zips.Add(propre); else v.Zips.AddRange(r.Zips);
            }
            vues[key] = v;
            return v;
        }

        // versions.json : null s'il n'a pas le bon format ; ids et versions illisibles ignorés
        internal static Dictionary<string, ModVersion> AnalyserVersions(string json)
        {
            JObject j = JObject.Parse(json.TrimStart('\uFEFF'));
            if ((string)j["format"] != "csf-versions") return null;
            var mods = j["mods"] as JObject;
            if (mods == null) return null;
            var d = new Dictionary<string, ModVersion>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in mods)
            {
                var o = kv.Value as JObject;
                if (o == null || string.IsNullOrEmpty(kv.Key) || kv.Key.Length > 200) continue;
                string ver = (string)o["version"];
                if (Numeros(ver) == null) continue;
                string asset = (string)o["asset"];
                if (asset != null && (asset.Length > 200 || asset.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)) asset = null;
                d[kv.Key] = new ModVersion { Version = ver, Asset = asset };
            }
            return d;
        }

        internal static string Installe(string id) { string v; return id != null && installes.TryGetValue(id, out v) ? v : null; }

        // .zip à télécharger : celui dont le nom rappelle le mod (dossier, DLL, nom), sinon le premier
        internal static Asset Choisir(Release r, Manifest m)
        {
            if (r == null || r.Zips.Count == 0) return null;
            var indices = new List<string>();
            if (m != null)
            {
                if (!string.IsNullOrEmpty(m.Folder)) indices.Add(Path.GetFileName(m.Folder.TrimEnd('\\', '/')));
                if (!string.IsNullOrEmpty(m.Assembly)) indices.Add(Path.GetFileNameWithoutExtension(m.Assembly));
                if (!string.IsNullOrEmpty(m.Name)) indices.Add(m.Name);
            }
            foreach (string ind in indices)
            {
                string k = Cle(ind);
                if (k.Length < 3) continue;
                foreach (Asset a in r.Zips) if (Cle(a.Name).Contains(k)) return a;
            }
            return r.Zips[0];
        }

        static string Cle(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in s ?? "") if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        // ---- réponse de l'API (releases/latest) : null si brouillon, pré-version ou tag sans numéro de version
        internal static Release Analyser(string json)
        {
            JObject j = JObject.Parse(json);
            if ((bool?)j["draft"] == true || (bool?)j["prerelease"] == true) return null;
            var r = new Release { Tag = (string)j["tag_name"] ?? "", Page = (string)j["html_url"] ?? "" };
            // tag non numérique (« ReleasedBuild ») : version inconnue, aucune mise à jour annoncée (pas de faux positif)
            r.Version = Numeros(r.Tag) != null ? r.Tag.Trim().TrimStart('v', 'V') : null;
            var assets = j["assets"] as JArray;
            if (assets != null)
                foreach (JToken a in assets)
                {
                    string n = (string)a["name"] ?? "", url = (string)a["browser_download_url"] ?? "";
                    if (!AdresseSure(url)) continue;
                    if (n.Equals(VersionsFile, StringComparison.OrdinalIgnoreCase)) { r.VersionsUrl = url; continue; }
                    if (!n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    long size = 0; try { size = (long?)a["size"] ?? 0; } catch { }
                    r.Zips.Add(new Asset { Name = n, Url = url, Size = size });
                }
            return r;
        }

        // téléchargements : https, seulement github.com et ses serveurs de fichiers
        internal static bool AdresseSure(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https") return false;
            string h = u.Host.ToLowerInvariant();
            return h == "github.com" || h == "api.github.com" || h.EndsWith(".githubusercontent.com");
        }

        // ---- cache sur le disque
        static void Lire()
        {
            cache.Clear();
            try
            {
                if (!File.Exists(CacheFile)) return;
                JObject j = JObject.Parse(File.ReadAllText(CacheFile, System.Text.Encoding.UTF8));
                var repos = j["repos"] as JObject;
                if (repos == null) return;
                foreach (var kv in repos)
                {
                    var o = kv.Value as JObject;
                    if (o == null || Nettoyer(kv.Key) == null) continue;
                    var r = new Release { Tag = (string)o["tag"] ?? "", Version = (string)o["version"], Page = (string)o["page"] ?? "" };
                    DateTime t;
                    r.Checked = DateTime.TryParse((string)o["checked"] ?? "", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t) ? t : DateTime.MinValue;
                    var zips = o["zips"] as JArray;
                    if (zips != null)
                        foreach (JToken z in zips)
                        {
                            string url = (string)z["url"] ?? "";
                            if (!AdresseSure(url)) continue;
                            long size = 0; try { size = (long?)z["size"] ?? 0; } catch { }
                            r.Zips.Add(new Asset { Name = (string)z["name"] ?? "", Url = url, Size = size });
                        }
                    var mods = o["mods"] as JObject;
                    if (mods != null)
                    {
                        r.Mods = new Dictionary<string, ModVersion>(StringComparer.OrdinalIgnoreCase);
                        foreach (var mk in mods)
                        {
                            var mo = mk.Value as JObject;
                            if (mo == null || Numeros((string)mo["version"]) == null) continue;
                            r.Mods[mk.Key] = new ModVersion { Version = (string)mo["version"], Asset = (string)mo["asset"] };
                        }
                    }
                    cache[kv.Key] = r;
                }
                vues.Clear();
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Mises à jour : cache illisible, ignoré (" + e.Message + ")"); cache.Clear(); }
        }

        static void Ecrire()
        {
            try
            {
                var repos = new JObject();
                foreach (var kv in cache)
                {
                    var zips = new JArray();
                    foreach (Asset a in kv.Value.Zips) zips.Add(new JObject { { "name", a.Name }, { "url", a.Url }, { "size", a.Size } });
                    var o = new JObject {
                        { "tag", kv.Value.Tag }, { "version", kv.Value.Version }, { "page", kv.Value.Page },
                        { "checked", kv.Value.Checked.ToString("o", CultureInfo.InvariantCulture) }, { "zips", zips } };
                    if (kv.Value.Mods != null)
                    {
                        var mods = new JObject();
                        foreach (var mv in kv.Value.Mods)
                        {
                            var e = new JObject { { "version", mv.Value.Version } };
                            if (mv.Value.Asset != null) e["asset"] = mv.Value.Asset;
                            mods[mv.Key] = e;
                        }
                        o["mods"] = mods;
                    }
                    repos[kv.Key] = o;
                }
                string tmp = CacheFile + ".new";
                File.WriteAllText(tmp, new JObject { { "repos", repos } }.ToString(), new System.Text.UTF8Encoding(false));
                if (File.Exists(CacheFile)) File.Delete(CacheFile);
                File.Move(tmp, CacheFile);
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Mises à jour : cache non enregistré (" + e.Message + ")"); }
        }

        static bool AuMenu { get { return UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == ModManagerPlugin.MenuScene; } }

        static string Agent { get { return "CastleStoryFix-ModManager/" + ModManagerPlugin.Version; } }

        static void Entetes(UnityWebRequest w, bool api)
        {
            try { w.SetRequestHeader("User-Agent", Agent); } catch { }   // refusé par certaines versions d'Unity : leur agent par défaut suffit
            if (api) { try { w.SetRequestHeader("Accept", "application/vnd.github+json"); } catch { } }
        }

        // ---- vérification : une fois par lancement, au premier menu principal
        internal static void Lancer(MonoBehaviour hote)
        {
            if (lance || active == null || !active.Value || hote == null) return;
            lance = true;
            hote.StartCoroutine(Verifier());
        }

        static IEnumerator Verifier()
        {
            yield return new WaitForSeconds(1f);   // après l'affichage du menu
            var depots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Manifest m in Manifests.ById.Values) { string r = Depot(m); if (r != null) depots.Add(r); }
            if (depots.Count == 0) yield break;
            TimeSpan delai = TimeSpan.FromHours(Math.Max(1, intervalle.Value));
            int demandes = 0, trouvees = 0;
            bool limite = false, change = false;
            foreach (string repo in depots)
            {
                Release vieux;
                if (cache.TryGetValue(repo, out vieux) && DateTime.UtcNow - vieux.Checked < delai) continue;
                if (limite || !AuMenu) break;   // partie lancée : la suite au prochain lancement
                demandes++;
                var w = UnityWebRequest.Get("https://api.github.com/repos/" + repo + "/releases/latest");
                w.timeout = Timeout;
                Entetes(w, true);
                yield return w.Send();
                long code = w.responseCode;
                string texte = null;
                try { if (!w.isError && code == 200) texte = w.downloadHandler.text; } catch { }
                string err = w.error;
                w.Dispose();
                if (code == 403 || code == 429) { limite = true; ModManagerPlugin.Log.LogInfo("Mises à jour : limite de l'API GitHub atteinte, nouvel essai plus tard"); continue; }
                if (code == 404) { cache[repo] = new Release { Checked = DateTime.UtcNow }; change = true; continue; }   // aucune version publiée
                if (texte == null) { ModManagerPlugin.Log.LogInfo("Mises à jour : " + repo + " injoignable (" + (err ?? ("HTTP " + code)) + ")"); continue; }
                Release r = null;
                try { r = Analyser(texte); }
                catch (Exception e) { ModManagerPlugin.Log.LogInfo("Mises à jour : réponse illisible pour " + repo + " (" + e.Message + ")"); }
                if (r == null) r = new Release();
                r.Checked = DateTime.UtcNow;
                if (r.VersionsUrl != null)
                {
                    // dépôt à plusieurs mods : la version de chacun est dans versions.json (une demande de plus)
                    var wv = UnityWebRequest.Get(r.VersionsUrl);
                    wv.timeout = Timeout;
                    wv.redirectLimit = 5;   // github.com redirige vers son serveur de fichiers
                    Entetes(wv, false);
                    yield return wv.Send();
                    string tv = null;
                    try { if (!wv.isError && wv.responseCode == 200 && wv.downloadHandler.data != null && wv.downloadHandler.data.Length <= MaxVersionsBytes) tv = wv.downloadHandler.text; } catch { }
                    wv.Dispose();
                    try { if (tv != null) r.Mods = AnalyserVersions(tv); }
                    catch (Exception e) { ModManagerPlugin.Log.LogInfo("Mises à jour : versions.json illisible pour " + repo + " (" + e.Message + ")"); }
                    if (r.Mods == null)
                    {
                        // versions.json joint mais pas lu : aucune mise à jour annoncée (le tag est celui du modpack,
                        // pas celui de chaque mod), nouvel essai au prochain lancement
                        ModManagerPlugin.Log.LogInfo("Mises à jour : versions.json de " + repo + " non lu, nouvel essai plus tard");
                        r.Mods = new Dictionary<string, ModVersion>(StringComparer.OrdinalIgnoreCase);
                        r.Checked = DateTime.MinValue;
                    }
                }
                cache[repo] = r;
                change = true;
            }
            if (change) { vues.Clear(); Ecrire(); }
            foreach (Manifest m in Manifests.ById.Values)
            {
                Release r = Disponible(m);
                if (r == null) continue;
                trouvees++;
                ModManagerPlugin.Log.LogInfo("Mise à jour disponible : " + m.Name + " " + m.Version + " -> " + r.Version);
            }
            if (demandes > 0 && trouvees == 0) ModManagerPlugin.Log.LogInfo("Mises à jour : tout est à jour (" + demandes + " dépôt(s) vérifié(s))");
            if (trouvees > 0) MenuInjector.RebuildIfClosed();   // « Mise à jour » sous le nom, dans la liste
            if (Changed != null) Changed();
        }

        // ---- téléchargement puis import : le .zip va dans mods-to-install, l'import habituel l'installe
        internal static void Telecharger(Manifest m, MonoBehaviour hote)
        {
            if (m == null || hote == null) return;
            if (enCours != null)
            {
                if (Telecharge(m.Id)) { enCours.Abort(); }   // deuxième clic : annulé
                return;
            }
            Release r = Disponible(m);
            Asset a = Choisir(r, m);
            if (r == null) return;
            if (a == null)
            {
                // pas de .zip dans la version publiée : sa page s'ouvre dans le navigateur
                if (AdresseSure(r.Page)) Application.OpenURL(r.Page);
                return;
            }
            if (a.Size > MaxBytes) { Erreur(m, Txt.T("fichier trop gros", "file too large") + " (" + (a.Size / (1024 * 1024)) + " Mo)"); return; }
            hote.StartCoroutine(Telechargement(m, r, a));
        }

        sealed class VersFichier : DownloadHandlerScript
        {
            readonly FileStream f;
            public long Recu, Annonce;
            public bool TropGros;
            public VersFichier(string chemin) : base(new byte[64 * 1024]) { f = new FileStream(chemin, FileMode.Create, FileAccess.Write); }
            protected override bool ReceiveData(byte[] data, int n)
            {
                if (data == null || n <= 0) return true;
                Recu += n;
                if (Recu > MaxBytes) { TropGros = true; return false; }   // false : Unity arrête le téléchargement
                f.Write(data, 0, n);
                return true;
            }
            protected override void ReceiveContentLength(int length) { Annonce = length; if (length > MaxBytes) TropGros = true; }
            protected override float GetProgress() { return Annonce > 0 ? Mathf.Clamp01(Recu / (float)Annonce) : 0f; }
            public void Fermer() { try { f.Close(); } catch { } }
        }

        static IEnumerator Telechargement(Manifest m, Release r, Asset a)
        {
            Importer.EnsureInbox();
            string tmpDir = Path.Combine(Importer.InboxDir, "temp");
            string part = Path.Combine(tmpDir, DateTime.Now.Ticks + ".part");
            VersFichier h = null;
            string err = null;
            try { Directory.CreateDirectory(tmpDir); h = new VersFichier(part); }
            catch (Exception e) { err = e.Message; }
            if (h == null) { Erreur(m, err); yield break; }

            var w = new UnityWebRequest(a.Url, "GET") { downloadHandler = h };
            w.redirectLimit = 5;   // github.com redirige vers son serveur de fichiers
            Entetes(w, false);
            enCours = w; enCoursId = m.Id; Progres = 0f;
            ModManagerPlugin.Log.LogInfo("Mise à jour : téléchargement de " + a.Name + " (" + m.Name + " " + r.Version + ")");
            if (Changed != null) Changed();
            AsyncOperation op = w.Send();
            float dernier = -1f;
            bool arrete = false;
            while (!op.isDone)
            {
                // partie lancée pendant le téléchargement : arrêté (l'import ne se fait qu'au menu principal, rien en partie)
                if (!arrete && !AuMenu) { arrete = true; w.Abort(); }
                Progres = w.downloadProgress < 0 ? 0f : w.downloadProgress;
                if (Progres - dernier >= 0.01f) { dernier = Progres; if (Changed != null) Changed(); }
                yield return null;
            }
            h.Fermer();
            bool annule = false;
            try
            {
                long code = w.responseCode;
                if (h.TropGros) err = Txt.T("fichier trop gros", "file too large");
                else if (w.isError || code != 200) { annule = w.error != null && w.error.IndexOf("abort", StringComparison.OrdinalIgnoreCase) >= 0; err = w.error ?? ("HTTP " + code); }
                else if (h.Recu == 0) err = Txt.T("fichier vide", "empty file");
            }
            catch (Exception e) { err = e.Message; }
            w.Dispose();
            enCours = null; enCoursId = null;

            if (err != null)
            {
                try { File.Delete(part); } catch { }
                if (annule) { ModManagerPlugin.Log.LogInfo("Mise à jour de " + m.Name + " annulée"); if (Changed != null) Changed(); }
                else Erreur(m, err);
                yield break;
            }
            // .zip complet : dans mods-to-install sous son nom, puis import (même chemin que « Ajouter (.zip) »)
            string dest = Path.Combine(Importer.InboxDir, Path.GetFileName(a.Name));
            try
            {
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
                Importer.Attendre(dest, m.Id);
                installes[m.Id] = r.Version;
            }
            catch (Exception e) { try { File.Delete(part); } catch { } Erreur(m, e.Message); yield break; }
            if (Changed != null) Changed();
            ModManagerPlugin.RequestRefresh();
        }

        static void Erreur(Manifest m, string err)
        {
            ModManagerPlugin.Log.LogWarning("Mise à jour de " + (m != null ? m.Name : "?") + " impossible : " + err);
            ModManagerPlugin.ShowDialog(Txt.T("MISE À JOUR", "UPDATE"), Txt.T("Mise à jour impossible : ", "Update failed: ") + err);
            if (Changed != null) Changed();
        }
    }
}
