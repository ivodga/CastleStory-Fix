// Castle Story Fix - Atelier 1.13.0: preview of how the game chains two clips (the template's transitions).
//
// Plays the end of From (its last second; the actor's rest pose when From is not set), then To (backwards if the game
// plays it so) crossfaded over the game's blend (Transition.BlendInto: computed by the mod from the To clip as it is
// now, else the declared Blend), then the rest of To. Read only: nothing is keyed while it plays, and the clip shown
// comes back as it was when it stops.
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        bool previewing;
        Transition prevTr;
        AnimClip prevFrom, prevTo;
        float prevT, prevFromSpan, prevTotal, prevBlend;
        readonly TextCache tcPreview = new TextCache();
        readonly System.Collections.Generic.List<TextCache> tcTransitions = new System.Collections.Generic.List<TextCache>();

        void PreviewRows(ref float y, float x, float w, float fullW)
        {
            if (animTemplate == null || animTemplate.Transitions.Count == 0) return;
            GUI.Label(new Rect(0, y, fullW, 24), ModLang.T("▶ Enchaînements du jeu", "▶ Game transitions"), sHead);
            y += 28;
            for (int i = 0; i < animTemplate.Transitions.Count; i++)
            {
                Transition tr = animTemplate.Transitions[i];
                if (tr.Variant != null && tr.Variant != animVariant) continue;
                while (tcTransitions.Count <= i) tcTransitions.Add(new TextCache());
                TextCache tc = tcTransitions[i];
                if (!tc.Hit(tr.From, tr.To, (tr.ToReversed ? 1 : 0) | (tr.BlendFor != null ? 2 : 0), Lang, tr.Blend))
                    tc.Text = (tr.From ?? ModLang.T("debout", "standing")) + " → " + tr.To + (tr.ToReversed ? ModLang.T(" (à l'envers)", " (backwards)") : "")
                        + "   " + (tr.BlendFor != null ? ModLang.T("fondu du jeu", "game blend") : ModelIO.Fmt(tr.Blend) + " s");
                if (GUI.Button(new Rect(x, y, w, 22), tc.Text, previewing && prevTr == tr ? sBtnOn : sBtn)) { if (previewing && prevTr == tr) StopPreview(); else StartPreview(tr); }
                y += 24;
            }
            y += 6;
        }

        void StartPreview(Transition tr)
        {
            Commit();
            int ti = FindClip(tr.To), fi = tr.From != null ? FindClip(tr.From) : -1;
            if (ti < 0 || (tr.From != null && fi < 0)) { Say(ModLang.T("Clip manquant pour cet enchaînement : ", "Clip missing for this transition: ") + (ti < 0 ? tr.To : tr.From)); return; }
            animPlaying = false;
            prevTr = tr;
            prevFrom = fi >= 0 ? anim.clips[fi] : null;
            prevTo = anim.clips[ti];
            prevFromSpan = prevFrom != null ? Mathf.Min(1f, prevFrom.length) : 0.5f;
            // the game's blend for this To clip as it is now (unbaked: only its keys are read)
            var one = new AnimFile();
            one.clips.Add(prevTo);
            prevBlend = Mathf.Max(0f, tr.BlendInto(AnimSet.From(one.ToDoc(), false).Clips[0]));
            prevTotal = prevFromSpan + prevBlend + prevTo.length;
            prevT = 0f;
            previewing = true;
            ApplyPreview();
        }

        void StopPreview()
        {
            if (!previewing) return;
            previewing = false;
            prevTr = null; prevFrom = prevTo = null;
            ApplyAnim(); // back to the clip shown; the poses of the preview never become keys
        }

        void PreviewTick()
        {
            if (dragAxis >= 0 || scrubId != null) { StopPreview(); return; }
            prevT += Time.unscaledDeltaTime;
            if (prevT > prevTotal) { StopPreview(); return; }
            ApplyPreview();
        }

        void ApplyPreview()
        {
            float blend = prevBlend;
            float into = prevT - prevFromSpan;                                   // time since To started
            float w = into < 0f ? 0f : blend > 1e-4f ? Mathf.Clamp01(into / blend) : 1f;
            float ta = 0f, tb = 0f;
            if (prevFrom != null)
            {
                ta = prevFrom.length - prevFromSpan + Mathf.Min(prevT, prevFromSpan + blend);  // From goes on during the blend
                ta = prevFrom.loop && prevFrom.length > 0.01f ? Mathf.Repeat(ta, prevFrom.length) : Mathf.Min(ta, prevFrom.length);
            }
            if (into >= 0f) tb = Mathf.Clamp(prevTr.ToReversed ? prevTo.length - into : into, 0f, prevTo.length);
            foreach (var kv in restPose)
            {
                Node n = kv.Key;
                if (n.Go == null) continue;
                string target = TargetOf(n);
                Vector3 pa = kv.Value.P, sa = kv.Value.S; Quaternion qa = Quaternion.Euler(kv.Value.E);
                if (prevFrom != null) { AnimTrack a = prevFrom.Track(target, false); if (a != null && a.keys.Count > 0) a.Sample(ta, prevFrom.smooth, out pa, out qa, out sa); }
                Vector3 p = pa, s = sa; Quaternion q = qa;
                if (w > 0f)
                {
                    Vector3 pb = kv.Value.P, sb = kv.Value.S; Quaternion qb = Quaternion.Euler(kv.Value.E);
                    AnimTrack b = prevTo.Track(target, false);
                    if (b != null && b.keys.Count > 0) b.Sample(tb, prevTo.smooth, out pb, out qb, out sb);
                    p = Vector3.Lerp(pa, pb, w); q = Quaternion.Slerp(qa, qb, w); s = Vector3.Lerp(sa, sb, w);
                }
                Transform t = n.Go.transform;
                t.localPosition = p; t.localRotation = q; t.localScale = s;
                n.Euler = Norm(q.eulerAngles);
            }
        }

        // Timeline area while the preview plays.
        void PreviewBar(Rect r)
        {
            float x = r.x + 8, y = r.y + 5, h = 22;
            if (B(ref x, y, 90, h, ModLang.T("■ Arrêter", "■ Stop"), ModLang.T("Fin de l'aperçu (Espace)", "End of the preview (Space)"))) { StopPreview(); return; }
            if (!tcPreview.Hit(prevTr.From, prevTr.To, Lang, 0, prevBlend))
                tcPreview.Text = ModLang.T("Aperçu de l'enchaînement : ", "Transition preview: ") + (prevTr.From ?? ModLang.T("debout", "standing")) + " → " + prevTr.To + ModLang.T(" (fondu ", " (crossfade ") + ModelIO.Fmt(prevBlend) + " s)" + (prevTr.At != null ? " · " + prevTr.At : "");
            GUI.Label(new Rect(x + 8, y, r.xMax - x - 16, h), tcPreview.Text, sMutedLine);
            Rect bar = new Rect(r.x + 14, r.y + 34, r.width - 28, 52);
            GUI.Box(bar, GUIContent.none, sField);
            float total = Mathf.Max(0.01f, prevTotal);
            float a = bar.x + prevFromSpan / total * bar.width, b = bar.x + (prevFromSpan + prevBlend) / total * bar.width;
            GUI.Box(new Rect(a, bar.y + 4, Mathf.Max(2f, b - a), bar.height - 8), GUIContent.none, sWarn);
            GUI.Box(new Rect(bar.x + Mathf.Clamp01(prevT / total) * bar.width - 1, bar.y - 2, 2, bar.height + 4), GUIContent.none, sBtnOn);
        }
    }
}
