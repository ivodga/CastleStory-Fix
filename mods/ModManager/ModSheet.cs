// Castle Story Fix - Manager de mods : fiche du mod sélectionné, colonne de droite du menu MODS.
// Miroir de la colonne de gauche : « Right: Mods » est une copie de « Left: Settings » (fond, titre, cases, boutons du
// jeu, avec leur survol, leurs sons et leurs clics), rangée dans le conteneur « Right » du menu principal à la place
// de « Right: Nothing ». En haut le nom du mod ; puis des cases : version et auteur, description, état (« ✓ Prêt »,
// ou une case par groupe de dépendances : Nécessite / Optionnel / Incompatible, avec les versions) ; l'aperçu
// (preview.png du dossier du mod, sinon icon.png des paquets Thunderstore) en haut, dans la place du logo, en miroir du
// logo du jeu de la colonne de gauche : contenu entier dans la zone, centré, proportions gardées. La description est
// la phrase courte du manifeste. En bas : « README » (si README.md existe, ou « details » dans le manifeste), « Ouvrir
// le dossier », « Nouveautés » (si changelog.txt existe) : le texte, mis en forme par ModReadme, remplace les cases,
// un second clic revient à la fiche. Les cases sont dans une zone qui défile (ModList) entre le titre et les boutons :
// rien ne se tasse ni ne se chevauche, quelle que soit la longueur. Le titre passe à la ligne entre les mots ; un mot
// trop long pour la largeur réduit la taille du titre (jamais coupé au milieu).
// Nouvelle version publiée sur GitHub (Updates) : case « Mise à jour x.y.z » sous la version, bouton « Mettre à jour »
// au-dessus de README (texte de progression pendant le téléchargement, second clic : annulé).
// Mise à jour seulement quand une page de mod s'ouvre (ModSheet sur chaque page) ou au clic sur un bouton.
using System;
using System.Collections.Generic;
using System.IO;
using Brix.External.Signals;
using Brix.UI.Builder.Menu;
using Brix.UI.Scripts;
using UnityEngine;
using UnityEngine.UI;

namespace CastleStoryFix
{
    // posé sur chaque page de mod (colonne centrale) : à son ouverture, la colonne de droite montre ce mod
    public class ModSheet : MonoBehaviour
    {
        ModPage page;
        internal static void Creer(Transform pageT, ModPage page) { pageT.gameObject.AddComponent<ModSheet>().page = page; }
        void OnEnable() { if (page != null) ModColumn.Afficher(page); }
    }

    public class ModColumn : MonoBehaviour
    {
        const float LargeurMin = 150f;      // en dessous : colonne non montrée
        const int MaxDescription = 300;      // caractères de la description courte au plus
        const int TitreMin = 12;             // taille de police minimale du titre (mot très long)
        const int MaxApercu = 768;           // côté max de la texture d'aperçu gardée en mémoire (≈ 2× l'affichage en 4K)
        const float MargeApercu = 12f;       // marge autour de l'aperçu dans sa zone
        static ModColumn courante;
        static bool logEtroit;
        static readonly Dictionary<string, Sprite> apercus = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);

        Container container;
        Container.Item headerTpl, caseTpl, spacerTpl, boutonTpl;
        RectTransform rt;
        Image apercu;
        RectTransform logoRt;
        ModPage page;
        string fichierNouveautes, fichierLire, texteLire;
        enum Vue { Fiche, Nouveautes, Lire }
        Vue vue;
        int idxDossier = -1, idxNouveautes = -1, idxLire = -1, idxMaj = -1;
        string formeMaj;                              // état de la mise à jour au dernier dessin (Updates.Changed)
        ModList liste;
        RectTransform contenu;                         // zone qui défile : les cases d'information
        static readonly Dictionary<int, int> taillesTitre = new Dictionary<int, int>();   // taille d'origine du titre (par objet texte)
        readonly List<int> infos = new List<int>();   // cases d'information : sans icône de flèche
        SignalConnection clickConn, popConn;

        // construit la colonne (copie de « Left: Settings ») et l'ajoute au conteneur « Right » ; renvoie son élément
        internal static Container.Item Construire(Transform leftSettingsT, Container right, Container.Item slotTpl,
            Container.Item header, Container.Item kase, Container.Item spacer, Container.Item bouton, Func<Container.Item, Container.Item> cloner)
        {
            GameObject go = UnityEngine.Object.Instantiate(leftSettingsT.gameObject);
            go.name = "Right: Mods";
            go.transform.SetParent(right.transform, false);
            go.SetActive(false);
            foreach (var c in go.GetComponents<LegacyOptionActionsMenu>()) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in go.GetComponents<LegacyOptionCategoriesMenu>()) UnityEngine.Object.DestroyImmediate(c);
            foreach (var c in go.GetComponents<BreadBarClient>()) UnityEngine.Object.DestroyImmediate(c);
            Container cont = go.GetComponent<Container>();
            foreach (Container.Item it in cont.items)   // éléments déjà dessinés dans le menu copié : orphelins
                if (it.isDynamic && it.instance != null && it.instance.transform.IsChildOf(cont.transform))
                    UnityEngine.Object.DestroyImmediate(it.instance.gameObject);
            cont.items = new List<Container.Item>();

            // « Right » n'a pas de mise en page : la colonne le remplit
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            // logo du jeu : gardé pour la hauteur (titre aligné sur « MODS »), pas affiché ; fond en miroir
            Transform logo = go.transform.Find("Logo");
            if (logo != null) { var ri = logo.GetComponent<RawImage>(); if (ri != null) ri.enabled = false; }
            Transform bg = go.transform.Find("Bg");
            if (bg != null) { Vector3 s = bg.localScale; s.x = -Mathf.Abs(s.x); bg.localScale = s; }

            var col = go.AddComponent<ModColumn>();
            col.container = cont; col.rt = rt; col.logoRt = logo as RectTransform;
            col.headerTpl = header; col.caseTpl = kase; col.spacerTpl = spacer; col.boutonTpl = bouton; col.cloner = cloner;
            col.clickConn = cont.OnItemClickSignal.Connect((Action<int>)col.Clic);
            col.popConn = cont.OnPopulateSignal.Connect((Action)col.Peuple);
            Updates.Changed += col.SurMaj;
            // cases dans une zone qui défile, juste après le titre ; titre et boutons du bas restent fixes
            col.contenu = ModList.Build(go, -1);
            col.liste = go.GetComponent<ModList>();
            if (col.liste != null) col.liste.SuivrePointeur = false;

            // aperçu : image hors des éléments du conteneur et hors de la mise en page, posée dans la zone du haut
            // (Placer) ; couleur d'origine : blanc, matériau UI par défaut
            var ig = new GameObject("CSF Apercu", typeof(RectTransform));
            ig.layer = go.layer;
            ig.transform.SetParent(go.transform, false);
            col.apercu = ig.AddComponent<Image>();
            col.apercu.type = Image.Type.Simple;
            col.apercu.preserveAspect = true; col.apercu.raycastTarget = false;
            col.apercu.color = Color.white; col.apercu.material = null;
            ig.AddComponent<LayoutElement>().ignoreLayout = true;
            var irt = (RectTransform)ig.transform;
            irt.anchorMin = new Vector2(0f, 1f); irt.anchorMax = new Vector2(1f, 1f); irt.pivot = new Vector2(0.5f, 1f);
            ig.SetActive(false);
            courante = col;

            Container.Item slot = cloner(slotTpl);
            slot.instance = go.GetComponent<Containee>();
            slot.instance.container = right;
            slot.isDynamic = false;
            slot.currentState = Containee.State.Closed;
            slot.targetState = Containee.State.None;
            slot.menuContext = Container.MenuContext.Title;
            slot.actionItems = new List<Container.Item.ActionItem>();
            right.items.Add(slot);
            return slot;
        }

        Func<Container.Item, Container.Item> cloner;

        void OnDestroy()
        {
            clickConn.Disconnect();
            popConn.Disconnect();
            Updates.Changed -= SurMaj;
            if (courante == this) courante = null;
        }

        internal static void Afficher(ModPage p)
        {
            ModColumn c = courante;
            if (c == null || p == null) return;
            if (c.page == p && c.container.items.Count > 0 && c.vue == Vue.Fiche) { c.Verifier(); return; }
            c.page = p;
            c.vue = Vue.Fiche;
            c.fichierNouveautes = c.fichierLire = null;
            if (!string.IsNullOrEmpty(p.Folder))
            {
                string f = Path.Combine(p.Folder, "changelog.txt");
                if (File.Exists(f)) c.fichierNouveautes = f;
                f = Path.Combine(p.Folder, "README.md");
                if (File.Exists(f)) c.fichierLire = f;
            }
            c.texteLire = c.fichierLire == null && p.Man != null && !string.IsNullOrEmpty(ModLang.Details(p.Man)) ? ModLang.Details(p.Man) : null;
            c.Remplir();
        }

        Container.Item Titre(string s)
        {
            Container.Item it = cloner(headerTpl);
            it.parentTrs = null;
            it.titleText = Txt.LitTitre(s);
            it.localizeTitle = it.titleText;
            it.actionItems = new List<Container.Item.ActionItem>();
            return it;
        }

        void Case(List<Container.Item> l, string titre, string sous)
        {
            Container.Item it = cloner(caseTpl);
            it.parentTrs = contenu;
            it.titleText = Txt.LitTitre(titre);
            it.subtitleText = Txt.Lit(sous ?? "");
            it.localizeTitle = it.titleText;
            it.localizeSubtitle = it.subtitleText;
            it.IsSubtitleCaps = false;
            it.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
            it.actionItems = new List<Container.Item.ActionItem>();
            infos.Add(l.Count);
            l.Add(it);
        }

        int Bouton(List<Container.Item> l, string titre)
        {
            Container.Item it = cloner(boutonTpl);
            it.parentTrs = null;
            it.titleText = Txt.LitTitre(titre);
            it.localizeTitle = it.titleText;
            it.containerPopulatorOperation = LegacyBaseMenu.Operation.None;
            it.actionItems = new List<Container.Item.ActionItem>();
            l.Add(it);
            return l.Count - 1;
        }

        void Remplir()
        {
            var l = new List<Container.Item>();
            infos.Clear();
            idxDossier = idxNouveautes = idxLire = idxMaj = -1;
            formeMaj = FormeMaj();
            Manifest m = page.Man;
            l.Add(Titre(page.Title ?? ""));

            if (vue == Vue.Nouveautes) Texte(l, Lire(fichierNouveautes, null), Txt.T("Nouveautés", "What's new"));
            else if (vue == Vue.Lire) Texte(l, Lire(fichierLire, texteLire), page.Title ?? "");
            else
            {
                string ligne = string.IsNullOrEmpty(page.Version) ? "" : "v" + page.Version;
                Case(l, ligne.Length > 0 ? ligne : Txt.T("Version inconnue", "Unknown version"), page.Author ?? "");
                CaseMaj(l, m);
                string desc = m != null ? Court(ModLang.Description(m)) : "";
                if (!string.IsNullOrEmpty(desc)) Case(l, Txt.T("Description", "Description"), desc);
                Etat(l, m);
            }

            Container.Item sp = cloner(spacerTpl);
            sp.parentTrs = null;
            sp.actionItems = new List<Container.Item.ActionItem>();
            l.Add(sp);
            if (vue == Vue.Fiche && m != null && Updates.Disponible(m) != null) idxMaj = Bouton(l, TexteBoutonMaj(m));
            if (fichierLire != null || texteLire != null) idxLire = Bouton(l, vue == Vue.Lire ? Txt.T("Fiche du mod", "Mod sheet") : "README");
            if (!string.IsNullOrEmpty(page.Folder) && Directory.Exists(page.Folder)) idxDossier = Bouton(l, Txt.T("Ouvrir le dossier", "Open folder"));
            if (fichierNouveautes != null) idxNouveautes = Bouton(l, vue == Vue.Nouveautes ? Txt.T("Fiche du mod", "Mod sheet") : Txt.T("Nouveautés", "What's new"));
            // les éléments de la fiche précédente sortent de la liste : leurs objets dessinés sont détruits ici
            // (Container.Populate ne purge que les éléments de la nouvelle liste ; sans ça les fiches s'empilaient)
            Purger();
            container.items = l;

            // aperçu
            string fichierApercu = Thunderstore.Preview(page.Folder);   // aussi sur les vues README et Nouveautés
            Sprite ap = fichierApercu == null ? null : Apercu(fichierApercu);
            apercu.sprite = ap;
            apercu.gameObject.SetActive(ap != null);
            if (container.gameObject.activeInHierarchy) container.Populate(false);
            if (liste != null) liste.RemettreEnHaut();   // nouvelle fiche ou texte : lecture depuis le haut
            Verifier();
        }

        // texte long (README, détails, nouveautés) : une case par section
        void Texte(List<Container.Item> l, string texte, string titre)
        {
            List<ModReadme.Section> secs = ModReadme.Sections(texte, titre);
            if (secs.Count == 0) { Case(l, titre, ""); return; }
            foreach (ModReadme.Section sec in secs) Case(l, sec.Titre, sec.Texte);
        }

        static string Lire(string fichier, string sinon)
        {
            if (fichier == null) return sinon ?? "";
            try { return File.ReadAllText(fichier, System.Text.Encoding.UTF8); }
            catch (Exception e) { return e.Message; }
        }

        // description courte : une phrase ; au-delà de MaxDescription, coupée entre deux mots
        static string Court(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace('\n', ' ').Trim();
            if (s.Length <= MaxDescription) return s;
            int c = s.LastIndexOf(' ', MaxDescription);
            return s.Substring(0, c > MaxDescription / 2 ? c : MaxDescription).TrimEnd(',', ';', ' ') + "…";
        }

        // ---- mises à jour (Updates) : case sous la version, bouton au-dessus de README
        void CaseMaj(List<Container.Item> l, Manifest m)
        {
            if (m == null) return;
            Updates.Release r = Updates.Disponible(m);
            if (r != null) { Case(l, Txt.T("Mise à jour ", "Update ") + r.Version, Txt.T("Publiée sur GitHub", "Published on GitHub")); return; }
            string v = Updates.Installe(m.Id);
            if (v == null) return;
            bool moi = string.Equals(m.Id, "castlestoryfix.modmanager", StringComparison.OrdinalIgnoreCase);
            Case(l, Txt.T("Mise à jour ", "Update ") + v, moi ? Txt.T("Au prochain lancement", "On next launch") : Txt.T("Installée", "Installed"));
        }

        static string TexteBoutonMaj(Manifest m)
        {
            if (!Updates.Telecharge(m.Id)) return Txt.T("Mettre à jour", "Update");
            int pc = Mathf.RoundToInt(Updates.Progres * 100f);
            return Txt.T("Téléchargement… ", "Downloading… ") + pc + " %";
        }

        // ce qui change le contenu de la fiche (pas la progression : elle ne touche que le texte du bouton)
        string FormeMaj()
        {
            Manifest m = page != null ? page.Man : null;
            if (m == null) return "";
            Updates.Release r = Updates.Disponible(m);
            return (r != null ? r.Version : "-") + "|" + Updates.Installe(m.Id) + "|" + Updates.Telecharge(m.Id);
        }

        // résultat de la vérification ou progression d'un téléchargement : fiche redessinée si son contenu change,
        // sinon seul le texte du bouton (le défilement reste où il est)
        void SurMaj()
        {
            if (page == null || vue != Vue.Fiche || !isActiveAndEnabled) return;
            if (FormeMaj() != formeMaj) { Remplir(); return; }
            Container.Item it = idxMaj >= 0 && idxMaj < container.items.Count ? container.items[idxMaj] : null;
            if (it == null || it.instance == null || it.instance.title == null || page.Man == null) return;
            string t = TexteBoutonMaj(page.Man);
            it.titleText = Txt.LitTitre(t); it.localizeTitle = it.titleText;
            string vieux = it.instance.title.text ?? "";
            it.instance.title.text = vieux.Length > 0 && vieux == vieux.ToUpperInvariant() ? t.ToUpperInvariant() : t;
        }

        void Purger()
        {
            List<Container.Item> vieux = container.items;
            if (vieux != null)
                foreach (Container.Item it in vieux)
                    if (it != null && it.isDynamic) it.Purge();
            // objets orphelins éventuels (fiche dessinée avant ce correctif, ou interrompue) : tout ce qui porte un
            // Containee sous la colonne, sauf l'aperçu
            foreach (Transform parent in new[] { container.transform, (Transform)contenu })
            {
                if (parent == null) continue;
                for (int i = parent.childCount - 1; i >= 0; i--)
                {
                    Transform t = parent.GetChild(i);
                    if (t.GetComponent<Containee>() != null && t.gameObject.name.EndsWith(" *")) UnityEngine.Object.DestroyImmediate(t.gameObject);
                }
            }
        }

        // état : « ✓ Prêt » ou problème, puis une case par groupe de dépendances (Deps.Details : en-têtes, lignes « ✓ … »)
        void Etat(List<Container.Item> l, Manifest m)
        {
            string d = "";
            try { d = m != null ? Deps.Details(m) : ""; } catch { }
            if (d.Length == 0) { Case(l, "✓ " + Txt.T("Prêt", "Ready"), ""); return; }
            string titre = null;
            var sous = new System.Text.StringBuilder();
            foreach (string brut in d.Split('\n'))
            {
                string ligne = brut.TrimEnd('\r');
                if (ligne.Length == 0) continue;
                if (ligne.StartsWith("  ")) { if (sous.Length > 0) sous.Append('\n'); sous.Append(ligne.Trim()); continue; }
                if (titre != null) Case(l, titre, sous.ToString());
                titre = ligne; sous.Length = 0;
            }
            if (titre != null) Case(l, titre, sous.ToString());
        }

        void Clic(int idx)
        {
            if (idx < 0) return;
            if (idx == idxMaj && page != null && page.Man != null) { Updates.Telecharger(page.Man, ModManagerPlugin.Instance); return; }
            if (idx == idxDossier && page != null)
            {
                try { Application.OpenURL(FileUrl(page.Folder)); } catch { }
                return;
            }
            if (idx == idxNouveautes && fichierNouveautes != null) { vue = vue == Vue.Nouveautes ? Vue.Fiche : Vue.Nouveautes; Remplir(); return; }
            if (idx == idxLire && (fichierLire != null || texteLire != null)) { vue = vue == Vue.Lire ? Vue.Fiche : Vue.Lire; Remplir(); }
        }

        // après chaque dessin : pas de flèche sur les cases d'information ; aperçu placé dans la zone du haut
        void Peuple()
        {
            foreach (int i in infos)
            {
                Container.Item it = i < container.items.Count ? container.items[i] : null;
                if (it == null || it.instance == null) continue;
                foreach (Image im in it.instance.GetComponentsInChildren<Image>(true))
                    if (im.gameObject != it.instance.gameObject && im.name.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0) im.enabled = false;
                if (it.instance.subtitle != null) it.instance.subtitle.gameObject.SetActive(!string.IsNullOrEmpty(it.subtitleText));
            }
            Hauteurs();
            Placer();
        }

        // titre : retour à la ligne entre les mots seulement ; si un mot ne tient pas dans la largeur, taille réduite
        // (jusqu'à TitreMin) au lieu de le couper. Taille d'origine reprise à chaque fiche (objet texte réutilisé).
        void AjusterTitre()
        {
            Container.Item it = container.items.Count > 0 ? container.items[0] : null;
            Text t = it != null && it.instance != null ? it.instance.title : null;
            if (t == null || string.IsNullOrEmpty(t.text)) return;
            int id = t.GetInstanceID(), orig;
            if (!taillesTitre.TryGetValue(id, out orig)) { orig = t.fontSize; taillesTitre[id] = orig; }
            t.resizeTextForBestFit = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.fontSize = orig;
            float largeur = t.rectTransform.rect.width;
            if (largeur < 1f) return;
            TextGenerationSettings g = t.GetGenerationSettings(Vector2.zero);
            g.horizontalOverflow = HorizontalWrapMode.Overflow;
            g.generateOutOfBounds = true;
            float ppu = Mathf.Max(0.01f, t.pixelsPerUnit), plusLong = 0f;
            foreach (string mot in t.text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                plusLong = Mathf.Max(plusLong, t.cachedTextGeneratorForLayout.GetPreferredWidth(mot, g) / ppu);
            if (plusLong <= largeur) return;
            int taille = Mathf.Max(TitreMin, Mathf.FloorToInt(orig * largeur / plusLong * 0.97f));
            if (taille < orig) t.fontSize = taille;
        }

        // zone de l'aperçu : toute la largeur de la colonne, du haut de la colonne au haut du titre (sinon au bas du
        // logo caché) ; l'image y est contenue entière par preserveAspect (ni rognage ni déformation), centrée.
        // Recalculée à chaque dessin et quand la taille de la colonne change (résolution), jamais par image.
        void Placer()
        {
            if (apercu == null || !apercu.gameObject.activeSelf || rt == null || rt.rect.height < 1f) return;
            // bas de la zone : le plus haut entre le haut du titre et le bas du logo caché (jamais sur le titre)
            Container.Item titre = container.items.Count > 0 ? container.items[0] : null;
            float bas = Math.Min(Depuis(titre != null && titre.instance != null ? titre.instance.transform as RectTransform : null, 1),
                                 Depuis(logoRt, 0));
            if (float.IsInfinity(bas) || bas < 2f * MargeApercu + 8f) { apercu.enabled = false; return; }   // pas de place
            apercu.enabled = true;
            var irt = apercu.rectTransform;
            irt.SetAsLastSibling();                                    // au-dessus du fond de la colonne
            irt.offsetMin = new Vector2(MargeApercu, -(bas - MargeApercu));
            irt.offsetMax = new Vector2(-MargeApercu, -MargeApercu);
        }

        void OnRectTransformDimensionsChange() { Placer(); }

        // distance du haut de la colonne à un coin d'un élément (1 = haut gauche, 0 = bas gauche), unités locales
        float Depuis(RectTransform r, int coin)
        {
            if (r == null || !r.gameObject.activeInHierarchy) return float.PositiveInfinity;
            var c = new Vector3[4];
            r.GetWorldCorners(c);
            return rt.rect.yMax - rt.InverseTransformPoint(c[coin]).y;
        }

        // chaque case d'information prend la hauteur de son texte (titre + sous-titre sur plusieurs lignes), comme les
        // cases de la colonne de gauche : sans ça le texte débordait sur la case suivante
        void Hauteurs()
        {
            if (liste != null) liste.Largeur();
            LayoutRebuilder.ForceRebuildLayoutImmediate(rt);   // largeurs des textes connues avant le calcul
            AjusterTitre();
            if (infos.Count == 0) return;
            bool change = false;
            foreach (int i in infos)
            {
                Container.Item it = i < container.items.Count ? container.items[i] : null;
                if (it == null || it.instance == null) continue;
                var cr = it.instance.transform as RectTransform;
                LayoutElement le = it.instance.layoutElement ?? it.instance.GetComponent<LayoutElement>();
                if (cr == null || le == null) continue;
                float base0 = le.preferredHeight > 0f ? le.preferredHeight : cr.rect.height;
                float extra = 0f;
                extra += Depasse(it.instance.title);
                Text st = it.instance.subtitle;
                if (st != null && st.gameObject.activeSelf) { st.verticalOverflow = VerticalWrapMode.Overflow; extra += Depasse(st); }
                if (extra < 0.5f) continue;
                float h = base0 + extra + 4f;
                le.minHeight = h; le.preferredHeight = h;
                change = true;
            }
            if (change) LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
        }

        // hauteur de texte qui ne tient pas dans le cadre du texte
        static float Depasse(Text t)
        {
            if (t == null || !t.gameObject.activeSelf || string.IsNullOrEmpty(t.text)) return 0f;
            var r = t.rectTransform.rect;
            if (r.width < 1f) return 0f;
            float besoin = t.cachedTextGeneratorForLayout.GetPreferredHeight(t.text, t.GetGenerationSettings(new Vector2(r.width, 0f))) / Mathf.Max(0.01f, t.pixelsPerUnit);
            return Mathf.Max(0f, besoin - r.height);
        }

        // chemin en adresse file:/// (« % », « # » et espaces échappés, sinon l'adresse est coupée)
        internal static string FileUrl(string path)
        {
            return "file:///" + path.Replace('\\', '/').Replace("%", "%25").Replace("#", "%23").Replace(" ", "%20");
        }

        // trop étroit (petite résolution) : colonne cachée, une ligne de journal
        // différé d'une image : SetActive(false) pendant une activation (OnEnable) est refusé par Unity
        void Verifier()
        {
            if (isActiveAndEnabled) StartCoroutine(VerifierApres());
        }

        System.Collections.IEnumerator VerifierApres()
        {
            yield return null;
            if (rt == null || !gameObject.activeInHierarchy || rt.rect.width < 1f) yield break;
            if (rt.rect.width >= LargeurMin) yield break;
            gameObject.SetActive(false);
            if (!logEtroit) { logEtroit = true; ModManagerPlugin.Log.LogInfo("Manager de mods : colonne de droite trop étroite (" + rt.rect.width.ToString("0") + " px), fiche du mod non affichée"); }
        }

        void OnEnable() { Verifier(); }

        // Rafraîchir : les aperçus sont relus (image changée sur le disque)
        internal static void ViderApercus()
        {
            foreach (Sprite sp in apercus.Values)
                if (sp != null) { try { UnityEngine.Object.Destroy(sp.texture); UnityEngine.Object.Destroy(sp); } catch { } }
            apercus.Clear();
        }

        static Sprite Apercu(string chemin)
        {
            Sprite sp;
            if (apercus.TryGetValue(chemin, out sp)) return sp;
            sp = null;
            try
            {
                if (File.Exists(chemin))
                {
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (tex.LoadImage(File.ReadAllBytes(chemin)))
                    {
                        tex = Reduire(tex);
                        tex.wrapMode = TextureWrapMode.Clamp;
                        tex.filterMode = FilterMode.Bilinear;
                        sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                    }
                    else UnityEngine.Object.Destroy(tex);
                }
            }
            catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : aperçu illisible (" + chemin + ") : " + e.Message); }
            apercus[chemin] = sp;
            return sp;
        }

        // texture ramenée à MaxApercu au plus (côté le plus long), une fois au chargement : réductions bilinéaires
        // successives de moitié au plus (sur la carte graphique), puis copie non lisible (pas de copie en mémoire vive)
        static Texture2D Reduire(Texture2D src)
        {
            int w = src.width, h = src.height;
            float k = Mathf.Min(1f, MaxApercu / (float)Mathf.Max(w, h));
            int cw = Mathf.Max(1, Mathf.RoundToInt(w * k)), ch = Mathf.Max(1, Mathf.RoundToInt(h * k));
            if (k >= 1f) { src.Apply(false, true); return src; }
            RenderTexture prev = RenderTexture.active, cur = null;
            Texture from = src;
            try
            {
                while (true)
                {
                    int nw = Mathf.Max(cw, from.width / 2), nh = Mathf.Max(ch, from.height / 2);
                    RenderTexture rtx = RenderTexture.GetTemporary(nw, nh, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    rtx.filterMode = FilterMode.Bilinear;
                    from.filterMode = FilterMode.Bilinear;
                    Graphics.Blit(from, rtx);
                    if (cur != null) RenderTexture.ReleaseTemporary(cur);
                    cur = rtx; from = rtx;
                    if (nw == cw && nh == ch) break;
                }
                var dst = new Texture2D(cw, ch, TextureFormat.RGBA32, false);
                RenderTexture.active = cur;
                dst.ReadPixels(new Rect(0, 0, cw, ch), 0, 0, false);
                dst.Apply(false, true);
                UnityEngine.Object.Destroy(src);
                return dst;
            }
            catch (Exception e)
            {
                ModManagerPlugin.Log.LogWarning("Manager de mods : réduction de l'aperçu impossible : " + e.Message);
                src.Apply(false, true);
                return src;
            }
            finally
            {
                RenderTexture.active = prev;
                if (cur != null) RenderTexture.ReleaseTemporary(cur);
            }
        }
    }
}
