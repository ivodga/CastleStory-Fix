// Castle Story Fix - Mod Manager : texte long d'un mod (README.md, « details » du manifeste, changelog.txt) mis en
// forme pour la fiche du mod (colonne de droite) : Markdown rendu lisible en texte simple et découpé en cases.
//  - titres # et ## : une case par section (le titre de la section en titre de case) ; ### et plus : ligne en capitales ;
//  - retirés : images, balises HTML, emphase (* ** _ __ ~~ `), « > » des citations, lignes --- ; liens [texte](adresse)
//    -> texte ; listes - * + -> « • » ; tableaux -> cellules séparées par « · » (ligne de séparation retirée) ;
//  - README bilingue (section « Français ») : la partie dans la langue du jeu ;
//  - section trop longue : coupée entre deux paragraphes en plusieurs cases (limite de sommets d'un texte Unity).
// Lu seulement au clic sur le bouton de la fiche, jamais en partie.
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CastleStoryFix
{
    static class ModReadme
    {
        const int MaxCase = 2500;     // caractères par case au plus
        const int MaxTotal = 30000;   // caractères montrés au plus

        static readonly Regex image = new Regex(@"!\[[^\]]*\]\([^)]*\)");
        static readonly Regex lien = new Regex(@"\[([^\]]*)\]\([^)]*\)");
        static readonly Regex lienAuto = new Regex(@"<(https?://[^>\s]+)>");
        static readonly Regex balise = new Regex(@"</?[A-Za-z][^>]*>");
        static readonly Regex souligne = new Regex(@"(?<![\w\\])_(?=\S)(.+?)(?<=\S)_(?![\w])");
        static readonly Regex echappe = new Regex(@"\\([\\`*_{}\[\]()#+\-.!>|~])");
        static readonly Regex numero = new Regex(@"^\d+[.)]\s");

        internal struct Section { public string Titre, Texte; }

        // titre par défaut : celui de la première section si le texte ne commence pas par un titre
        internal static List<Section> Sections(string md, string titreParDefaut)
        {
            var lignes = new List<string>((md ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
            lignes = Langue(lignes);

            var res = new List<Section>();
            string titre = titreParDefaut ?? "";
            var sb = new StringBuilder();
            bool code = false;
            int total = 0;
            foreach (string brut in lignes)
            {
                string l = brut.TrimEnd();
                string t = l.TrimStart();
                if (t.StartsWith("```") || t.StartsWith("~~~")) { code = !code; continue; }
                if (code) { Ajouter(sb, l); continue; }

                int niveau = Niveau(t);
                if (niveau > 0)
                {
                    string h = Enligne(t.Substring(niveau).Trim().TrimEnd('#').Trim());
                    if (h.Length == 0) continue;
                    if (niveau <= 2)
                    {
                        Fermer(res, titre, sb, ref total);
                        titre = h;
                    }
                    else { Paragraphe(sb); Ajouter(sb, h.ToUpperInvariant()); }
                    continue;
                }
                if (t.Length >= 3 && (Repete(t, '-') || Repete(t, '*') || Repete(t, '_') || Repete(t, '='))) { Paragraphe(sb); continue; }
                if (t.StartsWith("<") && balise.Replace(t, "").Trim().Length == 0) continue;   // ligne HTML seule

                // citations
                while (t.StartsWith(">")) t = t.Substring(1).TrimStart();
                // tableaux
                if (t.StartsWith("|"))
                {
                    if (t.Replace("|", "").Replace("-", "").Replace(":", "").Trim().Length == 0) continue;
                    var cells = new List<string>();
                    foreach (string c in t.Trim('|').Split('|')) { string s = Enligne(c.Trim()); if (s.Length > 0) cells.Add(s); }
                    Ajouter(sb, string.Join(" · ", cells.ToArray()));
                    continue;
                }
                // listes (retrait gardé : deux espaces par niveau)
                int retrait = l.Length - l.TrimStart().Length;
                string puce = "";
                if (t.StartsWith("- ") || t.StartsWith("* ") || t.StartsWith("+ ")) { puce = "• "; t = t.Substring(2); }
                else if (numero.IsMatch(t)) { int p = t.IndexOfAny(new[] { '.', ')' }); puce = t.Substring(0, p + 1) + " "; t = t.Substring(p + 1).TrimStart(); }
                string texte = Enligne(t);
                if (texte.Length == 0 && puce.Length == 0) { Paragraphe(sb); continue; }
                Ajouter(sb, (puce.Length > 0 ? new string(' ', Math.Min(6, retrait / 2 * 2)) : "") + puce + texte);
                if (total + sb.Length > MaxTotal) break;
            }
            Fermer(res, titre, sb, ref total);
            if (total > MaxTotal && res.Count > 0)
            {
                Section d = res[res.Count - 1];
                d.Texte = d.Texte + "\n…";
                res[res.Count - 1] = d;
            }
            return res;
        }

        // README bilingue : une section titrée « Français » ; jeu en français -> elle seule (jusqu'à une section
        // « English ») ; sinon tout ce qui la précède. Sans section « Français » : tout.
        static List<string> Langue(List<string> lignes)
        {
            int fr = -1, en = -1;
            for (int i = 0; i < lignes.Count; i++)
            {
                string t = lignes[i].Trim();
                int n = Niveau(t);
                if (n == 0) continue;
                string h = t.Substring(n).Trim().TrimEnd('#').Trim().Trim('*', '_').ToLowerInvariant();
                if (fr < 0 && (h == "français" || h == "francais" || h == "french" || h == "version française" || h == "en français")) fr = i;
                else if (fr >= 0 && en < 0 && (h == "english" || h == "anglais")) en = i;
            }
            if (fr < 0) return lignes;
            if (Txt.IsFrench) return lignes.GetRange(fr, (en > fr ? en : lignes.Count) - fr);
            var avant = lignes.GetRange(0, fr);
            // « English below · Français plus bas » et lignes du même genre : sans objet une fois la partie choisie
            avant.RemoveAll(s => s.IndexOf("plus bas", StringComparison.OrdinalIgnoreCase) >= 0 && s.IndexOf("below", StringComparison.OrdinalIgnoreCase) >= 0);
            return avant;
        }

        static int Niveau(string t)
        {
            int n = 0;
            while (n < t.Length && n < 6 && t[n] == '#') n++;
            return n > 0 && n < t.Length && t[n] == ' ' ? n : 0;
        }

        static bool Repete(string t, char c)
        {
            foreach (char x in t) if (x != c && x != ' ') return false;
            return true;
        }

        // mise en forme dans une ligne
        static string Enligne(string s)
        {
            if (s.Length == 0) return s;
            s = s.Replace("\\*", "\u0002").Replace("\\_", "\u0003");   // \* et \_ : caractères voulus, gardés
            s = image.Replace(s, "");
            s = lien.Replace(s, "$1");
            s = lienAuto.Replace(s, "$1");
            s = balise.Replace(s, "");
            s = s.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "");
            s = souligne.Replace(s, "$1");
            s = s.Replace("*", "");
            s = echappe.Replace(s, "$1").Replace('\u0002', '*').Replace('\u0003', '_');
            s = s.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&amp;", "&");
            return s.Trim();
        }

        static void Ajouter(StringBuilder sb, string l)
        {
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
            sb.Append(l);
        }

        // ligne vide entre deux paragraphes (jamais deux de suite, jamais en tête)
        static void Paragraphe(StringBuilder sb)
        {
            if (sb.Length == 0) return;
            if (sb[sb.Length - 1] != '\n') sb.Append('\n');
            if (sb.Length >= 2 && sb[sb.Length - 2] == '\n') return;
            sb.Append('\n');
        }

        // section terminée : une case, ou plusieurs si elle est longue (coupe entre paragraphes, sinon entre lignes)
        static void Fermer(List<Section> res, string titre, StringBuilder sb, ref int total)
        {
            string texte = sb.ToString().Trim('\n', ' ');
            sb.Length = 0;
            if (texte.Length == 0) return;
            total += texte.Length;
            int part = 0;
            while (texte.Length > 0)
            {
                string morceau = texte;
                if (texte.Length > MaxCase)
                {
                    int coupe = texte.LastIndexOf("\n\n", MaxCase, StringComparison.Ordinal);
                    if (coupe < MaxCase / 3) coupe = texte.LastIndexOf('\n', MaxCase);
                    if (coupe < MaxCase / 3) coupe = texte.LastIndexOf(' ', MaxCase);
                    if (coupe < MaxCase / 3) coupe = MaxCase;
                    morceau = texte.Substring(0, coupe);
                    texte = texte.Substring(coupe).Trim('\n', ' ');
                }
                else texte = "";
                string t = part == 0 ? titre : titre + Txt.T(" (suite)", " (cont.)");
                res.Add(new Section { Titre = t, Texte = morceau.TrimEnd() });
                part++;
            }
        }
    }
}
