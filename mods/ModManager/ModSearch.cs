// Castle Story Fix - Manager de mods : barre de recherche de la colonne de gauche du menu MODS (1.21.0).
// La barre est une vraie case de la colonne (copie des boutons du bas : même fond, mêmes polices, même survol et
// mêmes sons), insérée juste sous le titre « MODS ». Clic sur la case = saisie ; le titre affiche le texte tapé ou
// l'invite (« Rechercher… »). La saisie est lue par ModSearchTyping (le champ Unity ne reçoit pas le clavier ici).
// Filtre en direct pendant la frappe : nom et auteur du mod, sans tenir compte des accents ni de la casse ; les cases
// qui ne correspondent pas sont cachées et la liste se recompacte. Échap vide le champ. Pendant la saisie, les
// commandes du jeu (caméra, général, bricktrons) sont coupées comme pour les autres champs du jeu (ControlContext).
// Aucun coût hors saisie : rien par image, le filtre ne tourne qu'à chaque changement de texte (et quand le menu
// redessine ses cases).
using System;
using System.Globalization;
using System.Text;
using Brix.Input;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CastleStoryFix
{
    // Saisie de la recherche, lue par le mod lui-même : le champ de saisie Unity ne reçoit pas le clavier dans les
    // menus du jeu (pas de module d'entrée pour lui). Composant activé seulement pendant la saisie (clic sur la case),
    // donc aucun coût le reste du temps. Entrée, Échap ou un clic ailleurs terminent ; Échap vide aussi le texte.
    // Pendant la saisie, les commandes du jeu (caméra, général, bricktrons) sont coupées (ControlContext).
    public class ModSearchTyping : MonoBehaviour
    {
        const string Lien = "UI Input Field: CSF Recherche des mods";
        const int Max = 40;
        static bool lienCree;
        internal Text Title;
        internal string Hint = "";
        internal string Value = "";
        internal Action<string> Changed;
        bool contexte, premierCar;
        float debut;

        internal void Begin()
        {
            if (enabled) return;
            enabled = true;
            debut = Time.unscaledTime;
            Contexte(true);
            Show();
        }

        void End(bool clear)
        {
            if (clear && Value.Length > 0) { Value = ""; Fire(); }
            enabled = false;
            Contexte(false);
            Show();
        }

        void OnDisable() { Contexte(false); }

        void Update()
        {
            if (UnityEngine.Input.GetKeyDown(KeyCode.Escape)) { End(true); return; }
            // clic ailleurs (le clic sur la case elle-même relance la saisie au relâchement)
            if (Time.unscaledTime - debut > 0.1f && (UnityEngine.Input.GetMouseButtonDown(0) || UnityEngine.Input.GetMouseButtonDown(1))) { End(false); return; }
            string s = UnityEngine.Input.inputString;
            bool change = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\b') { if (Value.Length > 0) { Value = Value.Substring(0, Value.Length - 1); change = true; } }
                else if (c == '\n' || c == '\r') { End(false); return; }
                else if (!char.IsControl(c) && Value.Length < Max) { Value += c; change = true; }
            }
            if (change)
            {
                if (!premierCar) { premierCar = true; ModManagerPlugin.Log.LogInfo("Manager de mods : recherche : premier caractère reçu"); }
                Fire();
            }
            Show();
        }

        void Fire() { if (Changed != null) try { Changed(Value); } catch (Exception e) { ModManagerPlugin.Log.LogWarning("Manager de mods : recherche (" + e.Message + ")"); } }

        string caretFrom, caretOn, caretOff;
        // texte de la case : la saisie (curseur clignotant pendant la frappe), sinon l'invite
        internal void Show()
        {
            if (Title == null) return;
            string t;
            if (enabled)
            {
                // 1.30.1 (audit mémoire) : les deux textes du curseur clignotant sont refaits seulement quand la saisie change
                // (avant : une chaîne neuve par image pendant la frappe)
                if (!ReferenceEquals(caretFrom, Value)) { caretFrom = Value; caretOn = Value + "|"; caretOff = Value + " "; }
                t = ((int)(Time.unscaledTime * 2f) & 1) == 0 ? caretOn : caretOff;
            }
            else t = Value.Length > 0 ? Value : Hint;
            if (Title.text != t) Title.text = t;
            Color c = Title.color; float a = enabled || Value.Length > 0 ? 1f : 0.55f;
            if (!Mathf.Approximately(c.a, a)) { c.a = a; Title.color = c; }
        }

        void Contexte(bool on)
        {
            if (on == contexte) return;
            try
            {
                if (!lienCree)
                {
                    lienCree = true;
                    ControlContext.CreateLink(Lien, "Camera");
                    ControlContext.CreateLink(Lien, "General");
                    ControlContext.CreateLink(Lien, "Bricktron");
                }
                ControlContext.SetContext(Lien, on);
                contexte = on;
            }
            catch { contexte = false; lienCree = false; }
        }
    }

    static class RechercheMods
    {
        // clé de recherche : minuscules, sans accents
        internal static string Cle(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char ch in d)
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        // prépare la case dessinée par le menu (refait à chaque nouveau dessin) : flèche cachée, titre = saisie ou
        // invite, composant de saisie posé (désactivé tant qu'on ne clique pas sur la case).
        internal static ModSearchTyping Equiper(Containee inst, string texte, string invite, Action<string> changement)
        {
            if (inst == null) return null;
            if (inst.title == null) throw new Exception("case sans texte de titre");
            foreach (Image im in inst.GetComponentsInChildren<Image>(true))   // flèche éventuelle : sans objet ici
                if (im.gameObject != inst.gameObject && im.name.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0) im.enabled = false;
            if (inst.subtitle != null) inst.subtitle.enabled = false;
            ModSearchTyping f = inst.GetComponent<ModSearchTyping>();
            if (f == null)
            {
                f = inst.gameObject.AddComponent<ModSearchTyping>();
                f.enabled = false;
                f.Value = texte ?? "";
            }
            f.Title = inst.title; f.Hint = invite; f.Changed = changement;
            inst.title.enabled = true;
            f.Show();
            return f;
        }
    }
}
