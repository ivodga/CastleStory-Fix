// Castle Story Fix - Atelier 1.12.1: texts of the interface made once and reused.
//
// The interface (OnGUI) runs several times per frame; it rebuilt its numbers and labels as new strings each time
// (number formatting, concatenations, name of the focused field). Over a long session that garbage fragmented the
// game's memory (non-moving collector) until "Too many heap sections". Each text is now rebuilt only when one of
// its parts changes; what is shown stays exactly the same.
using System.Collections.Generic;
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    // One text and the parts it was made from: Hit() says whether they are still the same (strings by reference,
    // then by content; no allocation). On a miss the caller rebuilds the text and stores it in Text.
    sealed class TextCache
    {
        string s1, s2;
        int i1, i2;
        float f1;
        public string Text;

        public bool Hit(string a, string b, int i, int j, float f)
        {
            if (Text != null && Same(s1, a) && Same(s2, b) && i1 == i && i2 == j && f1.Equals(f)) return true;
            s1 = a; s2 = b; i1 = i; i2 = j; f1 = f;
            Text = null;
            return false;
        }

        static bool Same(string x, string y) { return ReferenceEquals(x, y) || string.Equals(x, y); }
    }

    partial class Workshop
    {
        // ModelIO.Fmt of a value, kept: the same value always gives the same text (bounded: emptied when full)
        static readonly Dictionary<float, string> fmtCache = new Dictionary<float, string>();
        const int FmtCacheMax = 2048;

        static string F(float v)
        {
            string s;
            if (fmtCache.TryGetValue(v, out s)) return s;
            if (fmtCache.Count >= FmtCacheMax) fmtCache.Clear();
            s = ModelIO.Fmt(v);
            fmtCache[v] = s;
            return s;
        }

        // Name of the focused field. GUI.GetNameOfFocusedControl makes a new string at each call; with no keyboard
        // focus it is always "" (nothing focused, nothing to name).
        static string Focused() { return GUIUtility.keyboardControl == 0 ? "" : GUI.GetNameOfFocusedControl(); }

        // language bit of the cache keys (ModLang.T gives the same literal strings for one language)
        static int Lang { get { return ModLang.French ? 1 : 0; } }

        // "X" / "Y" / "Z" and the field ids of a Vec3Row ("p" -> "p0", "p1", "p2"), made once per id
        static readonly string[] AxisLetters = { "X", "Y", "Z" };
        static readonly Dictionary<string, string[]> fieldIds = new Dictionary<string, string[]>();

        static string[] FieldIds(string id)
        {
            string[] a;
            if (!fieldIds.TryGetValue(id, out a)) { a = new[] { id + "0", id + "1", id + "2" }; fieldIds[id] = a; }
            return a;
        }

        readonly TextCache tcTitle = new TextCache(), tcDrag = new TextCache(), tcTimeLen = new TextCache(), tcTimeSel = new TextCache(),
            tcToolBtn = new TextCache(), tcHint = new TextCache(), tcMulti = new TextCache(), tcMat = new TextCache(), tcChar = new TextCache(),
            tcAttach = new TextCache(), tcCatTitle = new TextCache(), tcCatTip = new TextCache(), tcRigTitle = new TextCache(), tcSavePath = new TextCache();
        readonly List<TextCache> tcClipRows = new List<TextCache>();
        readonly TextCache[] tcRigKinds = { new TextCache(), new TextCache(), new TextCache() };

        TextCache ClipRowCache(int i)
        {
            while (tcClipRows.Count <= i) tcClipRows.Add(new TextCache());
            return tcClipRows[i];
        }

        // hovering a colour swatch: "Couleur RRGGBB" / "Colour RRGGBB", made once per language
        static string[] swatchTipFr, swatchTipEn;

        static string SwatchTip(int i)
        {
            string[] a = ModLang.French ? swatchTipFr : swatchTipEn;
            if (a == null)
            {
                a = new string[Swatches.Length];
                for (int k = 0; k < a.Length; k++) a[k] = ModLang.T("Couleur ", "Colour ") + Swatches[k];
                if (ModLang.French) swatchTipFr = a; else swatchTipEn = a;
            }
            return a[i];
        }

        // colours of the swatches and of the preview square (MatLook.TryColor makes new strings at each call)
        static Color[] swatchCols;

        static Color SwatchColor(int i)
        {
            if (swatchCols == null)
            {
                var a = new Color[Swatches.Length];
                for (int k = 0; k < a.Length; k++) MatLook.TryColor(Swatches[k], out a[k]);
                swatchCols = a;
            }
            return swatchCols[i];
        }

        string previewSrc;
        bool previewValid, previewOk;
        Color previewCol;

        bool PreviewColor(string hex, out Color c)
        {
            if (!previewValid || !ReferenceEquals(hex, previewSrc)) { previewOk = MatLook.TryColor(hex, out previewCol); previewSrc = hex; previewValid = true; }
            c = previewCol;
            return previewOk;
        }

        // names of the game's clips listed in the back tools (AnimationClip.name makes a new string at each call)
        List<AnimationClip> rigClipSrc;
        readonly List<string> rigClipNames = new List<string>();

        string RigClipName(List<AnimationClip> clips, int i)
        {
            if (!ReferenceEquals(clips, rigClipSrc) || rigClipNames.Count != clips.Count)
            {
                rigClipSrc = clips;
                rigClipNames.Clear();
                for (int k = 0; k < clips.Count; k++) rigClipNames.Add(clips[k] != null ? clips[k].name : "");
            }
            return rigClipNames[i];
        }
    }
}
