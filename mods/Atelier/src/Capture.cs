// Castle Story Fix - Atelier 1.14.0: capture mode, for screenshots (F1, or the « Capture » button of the toolbar).
//
// Only the drawing changes, nothing of the scene: while it is on, the interface (toolbar, panels, timeline, status bar,
// windows, labels in the view) is not drawn, nor the grid, its axes and « front » arrow, the handles, the selection
// boxes, the axes of empty groups, the red boxes of missing pieces and the bones; the view takes the whole screen.
// What is shown is what the game shows: the model's pieces (those hidden in the structure stay hidden), and in
// Animation mode the template's scene with its actors and their animation (playing or not); in held-object mode the
// actor, the object and its mirrored copy when the game shows one (and the « show the copy » choice is kept). No object
// is hidden or shown by the mode, so leaving it restores nothing: everything is as it was.
// The game's interface is already hidden while the Workshop is open (its canvases, Awake).
//
// One small button stays at the top left to show the interface again (F1 too). In the mode the view can still be
// turned, zoomed and panned with the mouse, framed (F, keypad 1 / 3 / 7), and the animation played (Space) or moved key
// by key (, and .); the other shortcuts and the clicks that select do nothing, since their effect would not be seen.
// The mode ends by itself when a window opens (question, message) or when the Workshop changes mode, and with the
// Workshop. Per frame: one key test (F1) and, in the mode, two comparisons.
using UnityEngine;
using CastleStoryFix.Modeling;

namespace CastleStoryFix.Atelier
{
    partial class Workshop
    {
        bool capture;
        int captureMode;               // animMode / socketMode when the mode started: another one ends it
        GUIStyle sCapture;
        readonly TextCache tcCapture = new TextCache();

        int ModeKey { get { return (animMode ? 1 : 0) | (socketMode ? 2 : 0); } }

        void ToggleCapture()
        {
            if (capture) { capture = false; return; }
            // not in the middle of a drag, a box selection or an edit by the mouse: it would go on unseen (the left
            // button held: a drag of the timeline, of a colour bar or in the structure; the toolbar button acts on release)
            if (popup != Popup.None || Input.GetMouseButton(0) || dragAxis >= 0 || scrubId != null || dragEntry != null || treeDrag != null || boxSel) return;
            GUIUtility.keyboardControl = 0;
            leftPending = false;
            hoverAxis = -1;
            captureMode = ModeKey;
            capture = true;
        }

        // Each frame of the mode: a window that opens or another mode ends it.
        void CaptureTick()
        {
            if (popup != Popup.None || ModeKey != captureMode) capture = false;
        }

        // The shortcuts of the mode: the view, the animation's playing and its keys (nothing that edits).
        void CaptureShortcuts()
        {
            if (Input.GetKeyDown(KeyCode.F)) Frame(sel.Count == 0);
            else if (Input.GetKeyDown(KeyCode.Keypad1)) View(180, 0);
            else if (Input.GetKeyDown(KeyCode.Keypad3)) View(-90, 0);
            else if (Input.GetKeyDown(KeyCode.Keypad7)) View(180, 89.9f);
            else if (!animMode) return;
            else if (Input.GetKeyDown(KeyCode.Space)) { if (previewing) StopPreview(); else TogglePlay(); }
            else if (Input.GetKeyDown(KeyCode.Comma)) JumpKey(-1);
            else if (Input.GetKeyDown(KeyCode.Semicolon) || Input.GetKeyDown(KeyCode.Period)) JumpKey(1);
        }

        // The interface of the mode: the button that shows the rest again, discreet, at the top left.
        void CaptureGUI()
        {
            if (sCapture == null)
                sCapture = new GUIStyle(sBtn)
                {
                    fontSize = 11,
                    normal = { background = Tex(new Color(0f, 0f, 0f, 0.28f)), textColor = new Color(1f, 1f, 1f, 0.55f) },
                    hover = { background = Tex(new Color(0.21f, 0.23f, 0.27f, 0.9f)), textColor = Color.white }
                };
            if (!tcCapture.Hit(null, null, Lang, 0, 0f)) tcCapture.Text = ModLang.T("Afficher l'interface (F1)", "Show interface (F1)");
            if (GUI.Button(new Rect(6, 5, 150, 22), tcCapture.Text, sCapture)) capture = false;
        }
    }
}
