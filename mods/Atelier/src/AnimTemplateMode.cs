// Castle Story Fix - Atelier 1.13.0: Animation mode by templates.
//
// The mods declare what they animate (Mod Manager 1.31.0, AnimTemplates): the file they read, the scene (a Workshop
// model, or built by the mod from its own game values), the actors, the clips they play. "Animer" opens a picker of the
// registered templates, plus « Modèle libre » (the model open in the editor, read by no mod). The scene of Animation
// mode is its own: the model being edited is set aside as it is (its pieces, selection and undo kept, hidden) and comes
// back unchanged when the mode is left; nothing of it is serialized or rebuilt. The actors show the game's rest pose
// (the bone settings of a model are a Model-mode feature: the game does not use them for animated actors).
//
// A template built by its mod (BuildScene) is locked: only its actors move. A template on a Workshop model (SceneModel)
// animates the model's pieces and actors, like the free model. Variants (the ladder's edge level, for example) each
// have their scene; a clip expected for one variant shows its scene. The file of a template is read from CSF_Modeles,
// otherwise the copy shipped with its mod; it is written (in CSF_Modeles, as csf-anim version 2) only when saved.
using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        AnimTemplate animTemplate;   // null: free model
        string animVariant;
        readonly List<Node> animSeats = new List<Node>();   // animated characters (actors)
        bool animAfterOpen;

        // ---------------------------------------------------------------- the model set aside during the mode
        sealed class ModelStash
        {
            internal GameObject Root;
            internal readonly List<Node> Roots = new List<Node>(), Sel = new List<Node>(), SkinParts = new List<Node>();
            internal readonly Dictionary<int, Node> ById = new Dictionary<int, Node>();
            internal readonly List<object> Undo = new List<object>(), Redo = new List<object>();
            internal int NextId, NextBoneId;
            internal string ModelName;
            internal ModelFile Copy;          // its content when set aside (autosave of an unsaved model only)
        }
        ModelStash stash;

        void StashModel()
        {
            var s = new ModelStash { Root = root, NextId = nextId, NextBoneId = nextBoneId, ModelName = modelName };
            if (dirty) s.Copy = Snapshot();
            s.Roots.AddRange(roots); s.Sel.AddRange(sel); s.SkinParts.AddRange(skinParts);
            foreach (var kv in byId) s.ById[kv.Key] = kv.Value;
            s.Undo.AddRange(undo); s.Redo.AddRange(redo);
            roots.Clear(); sel.Clear(); skinParts.Clear(); byId.Clear(); undo.Clear(); redo.Clear();
            stash = s;
            root.SetActive(false);
            root = new GameObject("CSF_Atelier_Animation");
            root.layer = L;
            nextId = 1;
        }

        void UnstashModel()
        {
            ModelStash s = stash;
            if (s == null) return;
            stash = null;
            try { ClearAll(); }               // the animation scene
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: animation scene not fully cleared\n" + e); }
            if (root != null) Destroy(root);
            root = s.Root;
            root.SetActive(true);
            // the model's own state, as it was (lists replaced, never merged: the mode's undo entries are not the model's)
            roots.Clear(); sel.Clear(); skinParts.Clear(); byId.Clear(); undo.Clear(); redo.Clear();
            roots.AddRange(s.Roots); sel.AddRange(s.Sel); skinParts.AddRange(s.SkinParts);
            foreach (var kv in s.ById) byId[kv.Key] = kv.Value;
            undo.AddRange(s.Undo); redo.AddRange(s.Redo);
            nextId = s.NextId; nextBoneId = s.NextBoneId;
            modelName = s.ModelName;          // Restore (scene of the mode) wrote its own name
        }

        // ---------------------------------------------------------------- picker
        sealed class TemplateCard { internal AnimTemplate T; internal string Title, Detail; }
        readonly List<TemplateCard> cards = new List<TemplateCard>();
        Vector2 cardScroll;

        void ShowTemplatePicker()
        {
            if (Busy) return;
            cards.Clear();
            foreach (AnimTemplate t in AnimTemplates.All)
            {
                string state;
                if (t.Kind == TemplateKind.Socket)
                {
                    string sf = t.Socket != null ? t.Socket.File : null;
                    state = ModLang.T("objet tenu par un os · ", "object held by a bone · ")
                        + (string.IsNullOrEmpty(sf) ? ModLang.T("fichier du mod", "the mod's file")
                        : ModelReader.InWorkshop(sf + ".json") != null ? ModLang.T("fichier : CSF_Modeles", "file: CSF_Modeles")
                        : ModLang.T("pas encore de fichier (places automatiques)", "no file yet (automatic places)"));
                }
                else
                {
                    string own = ModelReader.InWorkshop(t.File + ".anim.json");
                    state = own != null ? ModLang.T("fichier : CSF_Modeles", "file: CSF_Modeles")
                        : AnimLibrary.PathOf(t.File, OwnerFolder(t)) != null ? ModLang.T("fichier livré avec le mod", "file shipped with the mod")
                        : ModLang.T("pas encore de fichier", "no file yet");
                    state = t.Clips.Count + ModLang.T(" clip(s) attendu(s) · ", " expected clip(s) · ") + state;
                }
                cards.Add(new TemplateCard { T = t, Title = ModLang.French ? t.NameFr ?? t.NameEn ?? t.Id : t.NameEn ?? t.NameFr ?? t.Id, Detail = OwnerName(t) + " · " + state });
            }
            cards.Add(new TemplateCard
            {
                T = null,
                Title = ModLang.T("Modèle libre", "Free model"),
                Detail = (string.IsNullOrEmpty(lastFile) ? ModLang.T("le modèle ouvert (à enregistrer d'abord)", "the open model (save it first)") : ModLang.T("le modèle ouvert : ", "the open model: ") + lastFile)
                    + ModLang.T(" · non lu par le jeu tant qu'aucun mod ne le déclare", " · not read by the game until a mod declares it")
            });
            popup = Popup.Templates;
        }

        void TemplateWindow(float W, float H)
        {
            Rect r = Center(W, H, 520, 460);
            GUI.Label(new Rect(r.x, r.y, r.width, 28), ModLang.T("Animer : choisis un template", "Animate: choose a template"), sHead);
            Rect list = new Rect(r.x + 10, r.y + 38, r.width - 20, r.height - 90);
            cardScroll = GUI.BeginScrollView(list, cardScroll, new Rect(0, 0, list.width - 16, cards.Count * 52));
            for (int i = 0; i < cards.Count; i++)
            {
                TemplateCard c = cards[i];
                Rect row = new Rect(0, i * 52, list.width - 16, 48);
                if (GUI.Button(row, GUIContent.none, sRow)) { popup = Popup.None; EnterTemplate(c.T); }
                GUI.Label(new Rect(row.x + 8, row.y + 4, row.width - 16, 20), c.Title, sLabel);
                GUI.Label(new Rect(row.x + 8, row.y + 24, row.width - 16, 20), c.Detail, sMutedLine);
            }
            GUI.EndScrollView();
            if (cards.Count == 1) GUI.Label(new Rect(r.x + 14, r.yMax - 44, r.width - 140, 36), ModLang.T("Aucun mod ne déclare d'animation : seul le modèle libre est proposé.", "No mod declares an animation: only the free model is offered."), sMuted);
            if (GUI.Button(new Rect(r.xMax - 110, r.yMax - 40, 100, 28), ModLang.T("Annuler", "Cancel"), sBtn)) popup = Popup.None;
        }

        static string OwnerFolder(AnimTemplate t)
        {
            try
            {
                PluginInfo pi;
                if (t != null && !string.IsNullOrEmpty(t.Owner) && Chainloader.PluginInfos.TryGetValue(t.Owner, out pi) && pi != null && !string.IsNullOrEmpty(pi.Location))
                    return Path.GetDirectoryName(pi.Location);
            }
            catch { }
            return null;
        }

        static string OwnerName(AnimTemplate t)
        {
            try
            {
                PluginInfo pi;
                if (!string.IsNullOrEmpty(t.Owner) && Chainloader.PluginInfos.TryGetValue(t.Owner, out pi) && pi != null && pi.Metadata != null) return pi.Metadata.Name;
            }
            catch { }
            return t.Owner;
        }

        // ---------------------------------------------------------------- enter / leave
        void EnterTemplate(AnimTemplate t)
        {
            if (Busy) return;
            if (t != null && t.Kind == TemplateKind.Socket) { EnterSocket(t); return; }
            ModelFile scene;
            string file;
            if (t == null)
            {
                if (string.IsNullOrEmpty(lastFile))
                {
                    // no saved model open: offer to open one, then Animation mode starts on it
                    animAfterOpen = true;
                    ShowOpen();
                    Say(ModLang.T("Le modèle doit être enregistré : choisis le fichier à animer.", "The model must be saved: choose the file to animate."));
                    return;
                }
                scene = Snapshot();           // a copy of the model open in the editor (fresh objects)
                file = lastFile;
            }
            else
            {
                string why;
                scene = TemplateScene(t, DefaultVariant(t), out why);
                if (scene == null) { Say(ModLang.T("Template « ", "Template \"") + TemplateName(t) + ModLang.T(" » : scène introuvable (", "\": scene not found (") + why + ")"); return; }
                file = t.File;
            }
            // the animations: CSF_Modeles, else (template) the copy shipped with its mod, else a new file
            string own = AnimFile.PathFor(file);
            string src = File.Exists(own) ? own : t != null ? AnimLibrary.PathOf(t.File, OwnerFolder(t)) : null;
            AnimFile f;
            try { f = src != null ? AnimFile.Read(src) : new AnimFile { model = file }; }
            catch (Exception e) { Say(ModLang.T("Animations illisibles (", "Animations unreadable (") + Path.GetFileName(src) + ") : " + e.Message); return; }

            Commit0();
            StashModel();
            animTemplate = t;
            animVariant = t != null ? DefaultVariant(t) : null;
            animModel = file;
            anim = f;
            clipIdx = 0;
            animTime = 0;
            animPlaying = false;
            animDirty = false;
            animMode = true;
            lastAnimSnap = null;
            keyClipboard.Clear(); poseClipboard.Clear(); clipSeat = null; boneClipName = null;
            ClipsChanged();
            try
            {
                BuildScene(scene);
                // the first clip expected for another variant shows its scene
                ClipSpec cs = SpecOf(Clip);
                if (cs != null && cs.Variant != null && cs.Variant != animVariant) SetVariant(cs.Variant, false);
            }
            catch (Exception e)
            {
                // never left half-built: back to the model as it was
                AtelierPlugin.Log.LogError("Workshop: animation scene not built\n" + e);
                Say(ModLang.T("Scène d'animation impossible : ", "Animation scene not possible: ") + e.Message);
                animDirty = false;
                LeaveAnimNow();
                return;
            }
            if (!animMode) return; // the first variant's scene failed: SetVariant has already left the mode
            Frame(true);
            Say(ModLang.French
                ? "Mode Animation : " + TemplateName(t) + ", " + anim.clips.Count + " clip(s), " + animSeats.Count + " acteur(s). Chaque changement crée une clé."
                : "Animation mode: " + TemplateName(t) + ", " + anim.clips.Count + " clip(s), " + animSeats.Count + " actor(s). Each change creates a key.");
            OfferAnimAutosave(own);
            OfferImports();
        }

        // field edit in progress in the model editor: released before the model is set aside
        void Commit0() { GUIUtility.keyboardControl = 0; editId = null; dragAxis = -1; }

        static string DefaultVariant(AnimTemplate t) { return t != null && t.Variants.Count > 0 ? t.Variants[0].Id : null; }

        string TemplateName(AnimTemplate t)
        {
            if (t == null) return ModLang.T("modèle libre « ", "free model \"") + animModel + ModLang.T(" »", "\"");
            return ModLang.French ? t.NameFr ?? t.NameEn ?? t.Id : t.NameEn ?? t.NameFr ?? t.Id;
        }

        // The scene of a template for a variant: built by its mod, or its Workshop model (CSF_Modeles, else shipped).
        static ModelFile TemplateScene(AnimTemplate t, string variant, out string why)
        {
            why = null;
            try
            {
                if (t.BuildScene != null)
                {
                    ModelFile f = t.BuildScene(variant);
                    if (f == null || f.parts == null) why = ModLang.T("le mod n'a rien construit", "the mod built nothing");
                    return why == null ? f : null;
                }
                if (!string.IsNullOrEmpty(t.SceneModel))
                {
                    string p = ModelReader.Find(t.SceneModel + ".json", OwnerFolder(t), t.SceneModel + ".json");
                    if (p == null) { why = t.SceneModel + ".json"; return null; }
                    return ModelIO.FromJson(File.ReadAllText(p));
                }
                why = ModLang.T("le template n'a pas de scène", "the template has no scene");
            }
            catch (Exception e) { why = e.Message; }
            return null;
        }

        // Builds the animation scene from f (the current animation scene is cleared first): rest pose for the actors,
        // animated characters and pieces, locked scenery for a template built by its mod.
        void BuildScene(ModelFile f)
        {
            restRestPose = true;   // actors in the game's rest pose (bone settings: Model mode); f itself is not changed
            try { Restore(f, false); }
            finally { restRestPose = false; }
            animSeats.Clear();
            skeletons.Clear();
            bool built = animTemplate != null && animTemplate.BuildScene != null;
            var actorIds = new HashSet<int>();
            if (animTemplate != null) foreach (Actor a in animTemplate.Actors) actorIds.Add(a.PartId);
            int bones = 0;
            foreach (Node n in All())
            {
                if (n.Bone) continue;
                // declared actors; a template that declares none (free model): every character piece that has a skeleton
                bool actor = actorIds.Count > 0 ? actorIds.Contains(n.Id) : n.CharRig != null && n.BoneList != null;
                if (actor && n.CharRig != null && n.BoneList != null)
                {
                    animSeats.Add(n);
                    foreach (Node bn in n.BoneList) { bn.AnimTarget = "seat:" + n.Id + "/" + bn.BonePath; bones++; }
                }
                else if (actor) AtelierPlugin.Log.LogWarning("Workshop: actor " + n.Name + " (" + n.Asset + ") has no skeleton: not animated");
            }
            restPose.Clear();
            applied.Clear();
            foreach (Node n in All())
            {
                if (n.Bone) { if (n.AnimTarget != null) restPose[n] = Cur(n); continue; }   // bones of the other characters: not animated
                if (built && !animSeats.Contains(n)) { n.Locked = true; continue; }        // scenery of a built scene
                restPose[n] = Cur(n);
            }
            lastApplyValid = false;
            SyncAttach();
            ApplyAnim();
        }

        // flush: keep the change in progress first (false when the file was just replaced: undo, restore).
        void SetVariant(string v, bool flush = true)
        {
            if (animTemplate == null || animTemplate.BuildScene == null || v == animVariant) { animVariant = v; return; }
            string why;
            ModelFile f = TemplateScene(animTemplate, v, out why);
            if (f == null) { Say(ModLang.T("Variante introuvable : ", "Variant not found: ") + why); return; }
            if (previewing) StopPreview();
            if (flush) FlushKeys();
            animVariant = v;
            sel.Clear();
            try { BuildScene(f); }
            catch (Exception e)
            {
                // the animations are kept (automatic save), the mode is left cleanly
                AtelierPlugin.Log.LogError("Workshop: scene of variant " + v + " not built\n" + e);
                Say(ModLang.T("Scène de la variante impossible : ", "Scene of the variant not possible: ") + e.Message);
                if (animDirty) AutosaveAnim();
                animDirty = false;
                LeaveAnimNow();
                return;
            }
            rulesDue = true;
        }

        string VariantName(string id)
        {
            if (animTemplate != null) foreach (SceneVariant v in animTemplate.Variants) if (v.Id == id) return ModLang.French ? v.NameFr ?? v.NameEn ?? v.Id : v.NameEn ?? v.NameFr ?? v.Id;
            return id;
        }

        void ExitAnim(bool thenClose = false)
        {
            if (animDirty)
            {
                string copy = AnimAutosaveName(animModel);
                Ask(ModLang.T("Les animations ne sont pas enregistrées. Quitter quand même ?\n(une copie est gardée dans " + copy + ", proposée la prochaine fois que ces animations sont ouvertes)", "The animations are not saved. Quit anyway?\n(a copy is kept in " + copy + ", offered the next time these animations are opened)"),
                    () => { AutosaveAnim(); animDirty = false; ExitAnim(thenClose); }, null);
                return;
            }
            LeaveAnimNow();
            if (thenClose) Confirm(ModLang.T("Le modèle n'est pas enregistré. Quitter quand même ?\n(une copie du modèle est gardée dans _autosave)", "The model is not saved. Quit anyway?\n(a copy of the model is kept in _autosave)"), CloseKeepingCopy);
        }

        // Leaves the mode whatever happens: the model always comes back (never the animation scene with its file name).
        void LeaveAnimNow()
        {
            try { if (previewing) StopPreview(); }
            catch (Exception e) { AtelierPlugin.Log.LogWarning("Workshop: leaving Animation mode\n" + e); }
            finally
            {
                previewing = false;
                restPose.Clear();
                applied.Clear();
                animSeats.Clear();
                lastApplyValid = false;
                animMode = false;
                animPlaying = false;
                anim = null;
                animTemplate = null;
                lastAnimSnap = null;
                specCacheClip = null; specCache = null;
                rules.Clear(); ruleLines = null; rulesRan = rulesPending = false; skeletons.Clear();
                keyClipboard.Clear(); poseClipboard.Clear(); clipSeat = null;
                UnstashModel();
            }
        }

        // ---------------------------------------------------------------- expected clips
        // Rows of the clip list: the template's expected clips (made or missing), then the file's other clips.
        struct ClipRow { public int Clip; public int Spec; }
        readonly List<ClipRow> clipRows = new List<ClipRow>();
        int clipsVersion, rowsVersion = -1;
        AnimFile rowsFile;

        void ClipsChanged() { clipsVersion++; rulesDue = true; }

        void BuildClipRows()
        {
            if (rowsVersion == clipsVersion && ReferenceEquals(rowsFile, anim)) return;
            rowsVersion = clipsVersion; rowsFile = anim;
            clipRows.Clear();
            var used = new bool[anim.clips.Count];
            if (animTemplate != null)
                for (int s = 0; s < animTemplate.Clips.Count; s++)
                {
                    int ci = FindClip(animTemplate.Clips[s].Name);
                    if (ci >= 0) used[ci] = true;
                    clipRows.Add(new ClipRow { Clip = ci, Spec = s });
                }
            for (int i = 0; i < anim.clips.Count; i++) if (!used[i]) clipRows.Add(new ClipRow { Clip = i, Spec = -1 });
        }

        int FindClip(string name)
        {
            string k = AnimLibrary.Norm(name);
            for (int i = 0; i < anim.clips.Count; i++) if (AnimLibrary.Norm(anim.clips[i].name) == k) return i;
            return -1;
        }

        // Expected clip of c (name compared without accents nor case); the answer for the clip shown is kept while its
        // name and the clip list do not change (it is asked at each drawing of the panel).
        AnimClip specCacheClip;
        string specCacheName;
        int specCacheVersion = -1;
        ClipSpec specCache;

        ClipSpec SpecOf(AnimClip c)
        {
            if (c == null || animTemplate == null) return null;
            if (ReferenceEquals(c, specCacheClip) && ReferenceEquals(c.name, specCacheName) && specCacheVersion == clipsVersion) return specCache;
            string k = AnimLibrary.Norm(c.name);
            ClipSpec found = null;
            foreach (ClipSpec s in animTemplate.Clips) if (AnimLibrary.Norm(s.Name) == k) { found = s; break; }
            specCacheClip = c; specCacheName = c.name; specCacheVersion = clipsVersion; specCache = found;
            return found;
        }

        void SelectClip(int i)
        {
            if (i == clipIdx || i < 0 || i >= anim.clips.Count) return;
            Commit();
            clipIdx = i;
            animTime = 0;
            animPlaying = false;
            ClipSpec cs = SpecOf(Clip);
            if (cs != null && cs.Variant != null && cs.Variant != animVariant) SetVariant(cs.Variant);
            ApplyAnim();
        }

        void CreateExpected(ClipSpec s)
        {
            Commit();
            BeginChange();
            anim.clips.Add(new AnimClip { name = s.Name, loop = s.Loop, length = Mathf.Clamp(s.LengthHint > 0f ? s.LengthHint : 1f, 0.05f, 60f) });
            clipIdx = anim.clips.Count - 1;
            animTime = 0;
            animDirty = true;
            ClipsChanged();
            if (s.Variant != null && s.Variant != animVariant) SetVariant(s.Variant);
            ApplyAnim();
        }

        // ---------------------------------------------------------------- expected clips found in other files
        // A missing expected clip that exists in another animation file of CSF_Modeles (made before the template, the
        // ladder's Hisser_bas / Hisser_haut for example) is offered for import, one prompt each; the other file is only
        // read. Done once when the template opens (files read then, never per frame).
        void OfferImports()
        {
            if (animTemplate == null) return;
            var missing = new List<ClipSpec>();
            foreach (ClipSpec s in animTemplate.Clips) if (FindClip(s.Name) < 0) missing.Add(s);
            if (missing.Count == 0) return;
            string[] files;
            try { files = Directory.GetFiles(ModelIO.Dir, "*.anim.json"); } catch { return; }
            string mine = ModelIO.Clean(animModel) + ".anim.json";
            foreach (string path in files)
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith("_") || string.Equals(name, mine, StringComparison.OrdinalIgnoreCase)) continue;
                AnimFile other;
                try { other = AnimFile.Read(path); }
                catch { continue; }
                for (int i = missing.Count - 1; i >= 0; i--)
                {
                    ClipSpec s = missing[i];
                    string k = AnimLibrary.Norm(s.Name);
                    AnimClip found = null;
                    foreach (AnimClip c in other.clips) if (AnimLibrary.Norm(c.name) == k) { found = c; break; }
                    if (found == null) continue;
                    missing.RemoveAt(i);
                    AnimClip src = found;
                    string from = name;
                    Ask(ModLang.T("Le clip attendu « ", "The expected clip \"") + s.Name + ModLang.T(" » existe dans ", "\" exists in ") + from + ModLang.T(". L'importer dans ces animations ?\n(", ". Import it into these animations?\n(")
                        + src.tracks.Count + ModLang.T(" piste(s) ; l'autre fichier n'est pas modifié ; enregistre ensuite)", " track(s); the other file is not changed; save afterwards)"),
                        () => ImportClip(src, s, from), null);
                }
                if (missing.Count == 0) break;
            }
        }

        void ImportClip(AnimClip src, ClipSpec s, string from)
        {
            if (!animMode || anim == null || FindClip(s.Name) >= 0) return;
            Commit();
            BeginChange();
            var holder = new AnimFile();
            holder.clips.Add(src);
            AnimClip c = holder.Copy().clips[0];   // deep copy: nothing shared with the other file
            c.name = s.Name;
            anim.clips.Add(c);
            clipIdx = anim.clips.Count - 1;
            animTime = 0;
            animDirty = true;
            ClipsChanged();
            if (s.Variant != null && s.Variant != animVariant) SetVariant(s.Variant);
            ApplyAnim();
            Say(ModLang.T("Clip « ", "Clip \"") + s.Name + ModLang.T(" » importé de ", "\" imported from ") + from + ModLang.T(" (pas encore enregistré).", " (not saved yet)."));
        }

        // ---------------------------------------------------------------- left panel
        void AnimPanel(Rect r)
        {
            GUI.Box(r, GUIContent.none, sPanel);
            if (!tcHint.Hit(animModel, animVariant, (animTemplate != null ? 1 : 0) | (Lang << 1), 0, 0f))
                tcHint.Text = TemplateName(animTemplate);
            GUI.Label(new Rect(r.x, r.y, r.width, 26), tcHint.Text, sHead);
            Rect body = new Rect(r.x, r.y + 28, r.width, r.height - 28 - 70);
            float x = 10, w = r.width - 36, y = 4;
            animPanelScroll = GUI.BeginScrollView(body, animPanelScroll, new Rect(0, 0, r.width - 16, animPanelH));

            if (animTemplate == null)
            {
                GUI.Label(new Rect(x, y, w, 30), ModLang.T("Non lu par le jeu tant qu'aucun mod ne déclare ces animations.", "Not read by the game until a mod declares these animations."), sMuted);
                y += 34;
            }
            else if (animTemplate.Variants.Count > 0)
            {
                GUI.Label(new Rect(x, y, w, 18), ModLang.T("Variante de la scène", "Scene variant"), sLabel);
                y += 20;
                for (int i = 0; i < animTemplate.Variants.Count; i++)
                {
                    SceneVariant v = animTemplate.Variants[i];
                    TextCache tv = VariantCache(i);
                    if (!tv.Hit(v.Id, null, Lang, 0, 0f)) tv.Text = VariantName(v.Id);
                    if (GUI.Button(new Rect(x, y, w, 22), tv.Text, v.Id == animVariant ? sBtnOn : sBtn) && v.Id != animVariant) SetVariant(v.Id);
                    y += 24;
                }
                y += 4;
            }

            // clips: expected ones first (missing: « Créer »), then the file's others (« non lu par le jeu »)
            BuildClipRows();
            float listH = Mathf.Min(clipRows.Count * 23 + 4, 230);
            Rect list = new Rect(0, y, r.width - 16, listH);
            animScroll = GUI.BeginScrollView(list, animScroll, new Rect(0, 0, list.width - 16, clipRows.Count * 23));
            for (int i = 0; i < clipRows.Count; i++)
            {
                ClipRow row = clipRows[i];
                TextCache rc = ClipRowCache(i);
                Rect rr = new Rect(4, i * 23, list.width - 24, 22);
                if (row.Clip < 0)
                {
                    ClipSpec s = animTemplate.Clips[row.Spec];
                    // an optional clip is not "missing": the game works without it (Fallback: what it plays instead)
                    if (!rc.Hit(s.Name, s.Variant, s.Optional ? -2 : -1, Lang, 0f))
                        rc.Text = s.Name + (s.Variant != null ? "  [" + VariantName(s.Variant) + "]" : "") + (s.Optional ? ModLang.T("   — facultatif", "   — optional") : ModLang.T("   — manquant", "   — missing"));
                    Color keep = GUI.contentColor;
                    if (!s.Optional) GUI.contentColor = new Color(0.6f, 0.63f, 0.68f);
                    GUI.Label(new Rect(rr.x + 4, rr.y, rr.width - 70, 22), rc.Text, s.Optional ? sMutedLine : sLabel);
                    GUI.contentColor = keep;
                    if (GUI.Button(new Rect(rr.xMax - 62, rr.y + 1, 62, 20), ModLang.T("Créer", "Create"), sBtn)) CreateExpected(s);
                    continue;
                }
                AnimClip c = anim.clips[row.Clip];
                int keys = 0;
                foreach (AnimTrack t in c.tracks) keys += t.keys.Count;
                if (!rc.Hit(c.name, row.Spec < 0 && animTemplate != null ? "x" : null, keys, (c.loop ? 1 : 0) | (Lang << 1), c.length))
                    rc.Text = c.name + "   " + F(c.length) + " s" + (c.loop ? ModLang.T(" (boucle)", " (loop)") : "") + (keys > 0 ? "   •" + keys : "") + (row.Spec < 0 && animTemplate != null ? ModLang.T("   — non lu par le jeu", "   — not read by the game") : "");
                if (GUI.Button(rr, rc.Text, row.Clip == clipIdx ? sRowSel : sRow)) SelectClip(row.Clip);
            }
            GUI.EndScrollView();
            y += listH + 6;
            GUI.SetNextControlName("newClip");
            newClipName = GUI.TextField(new Rect(x, y, w - 76, 24), newClipName ?? "", sField);
            if (string.IsNullOrEmpty(newClipName) && Focused() != "newClip") GUI.Label(new Rect(x + 6, y, w - 86, 24), ModLang.T("Autre clip…", "Other clip…"), sMutedMid);
            if (GUI.Button(new Rect(x + w - 72, y, 72, 24), ModLang.T("+ Ajouter", "+ Add"), sBtn) && newClipName.Trim().Length > 0) AddClip(newClipName.Trim());
            y += 32;

            AnimClip cur = Clip;
            if (cur != null)
            {
                GUI.Label(new Rect(0, y, r.width - 16, 24), "Clip", sHead);
                y += 28;
                ClipSpec spec = SpecOf(cur);
                if (spec != null && (spec.HelpFr != null || spec.HelpEn != null || spec.Optional || !string.IsNullOrEmpty(spec.Fallback)))
                {
                    if (!tcClipHelp.Hit(spec.Name, spec.Fallback, spec.Optional ? 1 : 0, Lang, 0f))
                    {
                        string help = ModLang.French ? spec.HelpFr ?? spec.HelpEn : spec.HelpEn ?? spec.HelpFr;
                        string extra = (spec.Optional ? ModLang.T("Facultatif. ", "Optional. ") : "")
                            + (!string.IsNullOrEmpty(spec.Fallback) ? ModLang.T("Sans ce clip, le jeu joue « ", "Without this clip, the game plays \"") + spec.Fallback + ModLang.T(" ».", "\".") : "");
                        tcClipHelp.Text = string.IsNullOrEmpty(help) ? extra : extra.Length > 0 ? help + "\n" + extra : help;
                    }
                    GUI.Label(new Rect(x, y, w, 58), tcClipHelp.Text, sMuted);
                    y += 62;
                }
                GUI.Label(new Rect(x, y, 58, 22), ModLang.T("Nom", "Name"), sLabel);
                string nm = TextField(new Rect(x + 60, y, w - 60, 22), "clipName", cur.name);
                if (nm != cur.name) { cur.name = nm; animDirty = true; ClipsChanged(); }
                y += 28;
                GUI.Label(new Rect(x, y, 58, 22), ModLang.T("Durée", "Length"), sLabel);
                float len = FloatField(new Rect(x + 60, y, 70, 22), "clipLen", cur.length, true);
                if (Mathf.Abs(len - cur.length) > 1e-5f) { cur.length = Mathf.Clamp(len, 0.05f, 60f); animTime = Mathf.Min(animTime, cur.length); animDirty = true; rulesDue = true; }
                GUI.Label(new Rect(x + 134, y, 20, 22), "s", sMutedMid);
                y += 28;
                bool loop = GUI.Toggle(new Rect(x, y, w, 20), cur.loop, ModLang.T("  En boucle", "  Loop"), sToggle);
                if (loop != cur.loop) { BeginChange(); cur.loop = loop; animDirty = true; ClipsChanged(); }
                y += 22;
                bool sm = GUI.Toggle(new Rect(x, y, w, 20), cur.smooth, ModLang.T("  Mouvement adouci entre les clés", "  Smoothed movement between keys"), sToggle);
                if (sm != cur.smooth) { Commit(); BeginChange(); cur.smooth = sm; animDirty = true; ApplyAnim(); }
                y += 28;
                StartPoseRows(ref y, x, w);
                bool ge = GUI.enabled;
                GUI.enabled = ge && clipSeat != null && animSeats.Count > 1;
                if (GUI.Button(new Rect(x, y, w, 24), ModLang.T("Coller la pose sur tous les acteurs", "Paste the pose on all the actors"), sBtn)) PastePose(true);
                GUI.enabled = ge;
                y += 28;
                if (GUI.Button(new Rect(x, y, (w - 4) / 2, 24), ModLang.T("Effacer la sélection", "Clear the selection"), sBtn)) ClearSelectionTracks();
                if (GUI.Button(new Rect(x + (w + 4) / 2, y, (w - 4) / 2, 24), ModLang.T("Supprimer le clip", "Delete the clip"), sBtn)) AskDeleteClip(cur);
                y += 32;
            }
            PreviewRows(ref y, x, w, r.width - 16);
            RulesRows(ref y, x, w, r.width - 16);
            GUI.Label(new Rect(x, y, w, 100), ModLang.T("K : clé · Espace : lecture · Suppr : effacer les clés ici · , et ; : clé précédente / suivante · Ctrl+C / Ctrl+V : copier / coller une clé · Ctrl+Maj+C / Ctrl+Maj+V : la rotation d'un os · Ctrl+Alt+C / Ctrl+Alt+V : la pose d'un acteur", "K: key · Space: play · Del: delete the keys here · , and ;: previous / next key · Ctrl+C / Ctrl+V: copy / paste a key · Ctrl+Shift+C / Ctrl+Shift+V: a bone's rotation · Ctrl+Alt+C / Ctrl+Alt+V: an actor's pose"), sMuted);
            y += 104;
            animPanelH = y;
            GUI.EndScrollView();
            if (GUI.Button(new Rect(r.x + 10, r.yMax - 64, r.width - 20, 28), ModLang.T("Enregistrer les animations", "Save the animations"), sBtnOn)) SaveAnim();
            if (GUI.Button(new Rect(r.x + 10, r.yMax - 32, r.width - 20, 26), ModLang.T("Quitter le mode Animation", "Leave Animation mode"), sBtn)) ExitAnim();
        }

        readonly List<TextCache> tcVariants = new List<TextCache>();
        readonly TextCache tcClipHelp = new TextCache();
        TextCache VariantCache(int i) { while (tcVariants.Count <= i) tcVariants.Add(new TextCache()); return tcVariants[i]; }

        void AddClip(string wanted)
        {
            if (FindClip(wanted) >= 0) { Say(ModLang.T("Un clip porte déjà ce nom (accents et majuscules ignorés).", "A clip already has this name (accents and case ignored).")); return; }
            Commit();
            BeginChange();
            anim.clips.Add(new AnimClip { name = wanted });
            clipIdx = anim.clips.Count - 1;
            newClipName = "";
            animDirty = true;
            ClipsChanged();
            ApplyAnim();
        }

        // in its own method: the closure is made only on the click (made at each drawing when it was in AnimPanel)
        void AskDeleteClip(AnimClip cur)
        {
            Ask(ModLang.T("Supprimer le clip « ", "Delete the clip \"") + cur.name + ModLang.T(" » ?", "\"?"),
                () => { BeginChange(); anim.clips.Remove(cur); clipIdx = Mathf.Clamp(clipIdx, 0, Mathf.Max(0, anim.clips.Count - 1)); animDirty = true; ClipsChanged(); ApplyAnim(); }, null);
        }

        // ---------------------------------------------------------------- starting poses (template)
        // « Partir de : repos / accroché… »: the template's poses inserted as a key for that actor at the current instant.
        void StartPoseRows(ref float y, float x, float w)
        {
            if (animTemplate == null || animTemplate.StartPoses.Count == 0) return;
            GUI.Label(new Rect(x, y, w, 18), ModLang.T("Partir de :", "Start from:"), sLabel);
            y += 20;
            for (int i = 0; i < animTemplate.StartPoses.Count; i++)
            {
                StartPose sp = animTemplate.StartPoses[i];
                if (GUI.Button(new Rect(x, y, w, 22), ModLang.French ? sp.NameFr ?? sp.NameEn ?? sp.Id : sp.NameEn ?? sp.NameFr ?? sp.Id, sBtn)) InsertStartPose(sp);
                y += 24;
            }
            y += 4;
        }

        void InsertStartPose(StartPose sp)
        {
            AnimClip c = Clip;
            Actor a = animTemplate.ActorOf(sp.Role);
            Node seat = null;
            if (a != null) foreach (Node s in animSeats) if (s.Id == a.PartId) { seat = s; break; }
            if (c == null || seat == null) { Say(ModLang.T("Acteur de la pose introuvable.", "Actor of the pose not found.")); return; }
            AnimClip from = null;
            if (!string.IsNullOrEmpty(sp.Clip)) { int fi = FindClip(sp.Clip); if (fi < 0) { Say(ModLang.T("Clip « ", "Clip \"") + sp.Clip + ModLang.T(" » introuvable.", "\" not found.")); return; } from = anim.clips[fi]; }
            Commit();
            BeginChange();
            foreach (Node b in seat.BoneList)
            {
                if (!IsAnimBone(b) || !restPose.ContainsKey(b)) continue;
                Pose p = restPose[b];
                AnimTrack tr = from != null ? from.Track(TargetOf(b), false) : null;
                if (tr != null && tr.keys.Count > 0)
                {
                    Vector3 pp, ps; Quaternion pq;
                    tr.Sample(sp.Time, from.smooth, out pp, out pq, out ps);
                    p = new Pose { P = pp, E = Norm(pq.eulerAngles), S = ps };
                }
                c.Track(TargetOf(b), true).Set(animTime, p.P, p.E, p.S);
            }
            animDirty = true;
            animEdits++;
            ApplyAnim();
            Say(ModLang.T("Pose « ", "Pose \"") + (ModLang.French ? sp.NameFr ?? sp.Id : sp.NameEn ?? sp.Id) + ModLang.T(" » posée à ", "\" set at ") + ModelIO.Fmt(animTime) + " s.");
        }
    }
}
