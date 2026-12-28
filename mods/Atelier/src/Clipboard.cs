// Castle Story Fix - Atelier: copy / cut / paste (Ctrl+C, Ctrl+X, Ctrl+V).
// The clipboard is the Windows one: you can copy in a model, open another one (or restart the game)
// and paste. Pasted pieces keep their place in the model (same position, rotation and size seen from the model).
using System;
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        const string ClipTag = "CSF-ATELIER-PIECES\n";
        static string clipLocal; // fallback if the Windows clipboard is unavailable

        bool ClipBlocked()
        {
            if (animMode) { Say(ModLang.T("Copier / coller : uniquement en mode Modèle.", "Copy / paste: only in Model mode.")); return true; }
            return RigBlocked();
        }

        void CopySel(bool cut)
        {
            if (ClipBlocked()) return;
            if (sel.Count == 0) { Say(ModLang.T("Rien à copier.", "Nothing to copy.")); return; }
            var f = new ModelFile { name = "clipboard" };
            int count = 0;
            List<Node> tops = TopParts(ModLang.T("Les os d'un personnage ne se copient pas : copie le personnage entier.", "The bones of a character are not copied: copy the whole character."));
            if (tops.Count == 0) return;
            foreach (Node top in tops)
            {
                // bones: not pieces (their settings follow in the character piece, Dto)
                foreach (Node n in Subtree(top))
                {
                    if (n.Bone) continue;
                    f.parts.Add(Dto(n, n == top));
                    count++;
                }
            }
            string json = ModelIO.ToJson(f);
            clipLocal = json;
            try { GUIUtility.systemCopyBuffer = ClipTag + json; } catch { }
            if (cut)
            {
                BeginChange();
                foreach (Node n in tops) Remove(n);
                sel.Clear();
                Say(count + ModLang.T(" pièce(s) coupée(s).", " piece(s) cut."));
            }
            else Say(count + ModLang.T(" pièce(s) copiée(s).", " piece(s) copied."));
        }

        void PasteClip()
        {
            if (ClipBlocked()) return;
            string json = null;
            try
            {
                string s = GUIUtility.systemCopyBuffer;
                if (!string.IsNullOrEmpty(s) && s.StartsWith(ClipTag, StringComparison.Ordinal)) json = s.Substring(ClipTag.Length);
            }
            catch { }
            if (json == null) json = clipLocal;
            if (string.IsNullOrEmpty(json)) { Say(ModLang.T("Le presse-papiers ne contient pas de pièces de l'Atelier.", "The clipboard holds no Workshop pieces.")); return; }
            ModelFile f;
            try { f = ModelIO.FromJson(json); }
            catch (Exception e) { Say(ModLang.T("Collage impossible : ", "Paste failed: ") + e.Message); return; }
            if (f.parts.Count == 0) { Say(ModLang.T("Rien à coller.", "Nothing to paste.")); return; }
            BeginChange();
            var map = new Dictionary<int, Node>();
            var made = new List<Node>();
            int lost = 0;
            // parents always come before their pieces in the copy
            foreach (PartDto p in f.parts)
            {
                Node par = null;
                if (p.parent != 0) map.TryGetValue(p.parent, out par);
                par = AttachTarget(par, p.bone, ref lost); // attached to a bone of the parent character
                Node n = NewNode(string.IsNullOrEmpty(p.name) ? (p.asset ?? ModLang.T("Vide", "Empty")) : p.name, string.IsNullOrEmpty(p.asset) ? null : p.asset, par);
                if (p.id != 0) map[p.id] = n;
                Transform t = n.Go.transform;
                t.localPosition = ModelIO.V(p.pos, Vector3.zero);
                n.Euler = ModelIO.V(p.rot, Vector3.zero);
                t.localEulerAngles = n.Euler;
                t.localScale = ModelIO.V(p.scale, Vector3.one);
                n.Pivot = p.pivot;
                SetMirror(n, p.mirror);
                n.Hidden = p.hidden;
                n.Go.SetActive(!n.Hidden);
                n.Mat = p.material; n.Col = p.color;
                if (!MatLook.IsDefault(n.Mat, n.Col)) BuildVisual(n);
                if (p.bones != null) ApplyBones(n, p.bones);
                SetDetached(n, p.detached);
                if (par == null) made.Add(n);
            }
            sel.Clear();
            sel.AddRange(made);
            Say(f.parts.Count + ModLang.T(" pièce(s) collée(s).", " piece(s) pasted."));
        }
    }
}
