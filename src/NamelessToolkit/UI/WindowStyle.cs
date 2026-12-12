using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// Every toolkit window is built the same way as the game's own in-run item windows (Mind Reprogrammer,
    /// appraisal list): CustomUIManager.CreateWindow with the game's default window frame, draggable, on the
    /// "paper" layer in a run. That frame has no backdrop, so the store stays visible and clickable and several
    /// windows can be open at once. Nothing is drawn by the mod itself, so the look follows the game.
    /// </summary>
    internal static partial class EditorWindow
    {
        internal const float UiScaleDefault = 1f;
        internal static readonly float[] UiScaleChoices = { 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1f, 1.1f, 1.25f, 1.5f, 1.75f, 2f };
        private const string UiScalePref = "nameless_toolkit.window_scale";

        internal static float UiScale
        {
            get
            {
                float s = PlayerPrefs.GetFloat(UiScalePref, UiScaleDefault);
                return s < 0.4f || s > 2.5f ? UiScaleDefault : s;
            }
            set { PlayerPrefs.SetFloat(UiScalePref, value); PlayerPrefs.Save(); }
        }

        internal const string MainWindowId = MainId;

        internal static CustomUIBuilder StyledWindow(string id, string title, float width, float height) => Win(id, title).Sized(id, width, height);

        internal static void QueueNextFrame(Action action) => RunNextFrame(action);

        /// <summary>Creates (or rebuilds in place) a toolkit window in the game's own style.</summary>
        private static CustomUIBuilder Win(string id, string title)
        {
            CustomUIManager mgr = CustomUIManager.Instance;
            CustomUIWindow old = mgr.GetWindow(id);
            Vector2? pos = old != null && old.IsAlive && old.Rect != null ? old.Rect.anchoredPosition : (Vector2?)null;
            CustomUIBuilder b = mgr.CreateWindow(id, title, Layer);
            // On the title screen the game's menu layer picks its larger main-menu widgets. Use the in-run ones
            // there too, so the settings window and its confirmations look and size the same everywhere.
            b.UseMetaPrefabs(false);
            if (pos.HasValue) { b.SetPosition(pos.Value); newlyOpened.Remove(id); }
            else { b.Center(); newlyOpened.Add(id); }
            return b;
        }

        // Windows opened this call with no earlier position; Sized() moves them beside the main menu.
        private static readonly HashSet<string> newlyOpened = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Sets the window's size in the game's 1920x1080 layout units, then scales the whole window (text
        /// included) by the "Window size" setting, shrinking it if it would not fit on the screen.
        /// </summary>
        private static CustomUIBuilder Sized(this CustomUIBuilder b, string id, float width, float height)
        {
            b.SetSize(width, height);
            float s = 1f;
            CustomUIWindow w = null;
            try
            {
                s = Math.Min(UiScale, Math.Min(1840f / width, 1020f / height));
                w = CustomUIManager.Instance.GetWindow(id);
                if (w != null && w.IsAlive) w.root.transform.localScale = new Vector3(s, s, 1f);
            }
            catch (Exception e) { ModEntry.Log?.Warning("Could not scale the window: " + e.Message); }
            try { SpaceContent(w); } catch (Exception e) { ModEntry.Log?.Warning("Could not space the window: " + e.Message); }
            if (newlyOpened.Remove(id) && id != MainId)
            {
                try { PlaceBesideMain(w, width * s); } catch (Exception e) { ModEntry.Log?.Warning("Could not place the window: " + e.Message); }
            }
            SquareCloseLater(id);
            fitPending[id] = Time.frameCount;
            return b;
        }

        // ---------------- Fit to content ----------------
        // A window is built with a requested size before its contents exist, so a short window (the menu, a
        // confirmation) came out taller than what it holds. For a few frames after it opens, once the labels
        // have been measured, a window with no stretching list is resized to exactly its contents, keeping its
        // top edge where it was. Windows with a scrolling list keep their size so the list has room.
        private static readonly Dictionary<string, int> fitPending = new Dictionary<string, int>(StringComparer.Ordinal);

        private static void ProcessFit()
        {
            if (fitPending.Count == 0) return;
            int now = Time.frameCount;
            var ids = new List<string>(fitPending.Keys);
            foreach (string id in ids)
            {
                int age = now - fitPending[id];
                if (age < 1) continue;
                bool stop = age >= 6;
                try { if (FitHeight(id)) SquareCloseLater(id); }
                catch (Exception e) { ModEntry.Log?.Warning("Could not fit the window: " + e.Message); stop = true; }
                if (stop) fitPending.Remove(id);
            }
        }

        private static bool FitHeight(string id)
        {
            CustomUIWindow w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(id) : null;
            if (w == null || !w.IsAlive || w.Rect == null || w.frame == null || w.frame.contentRoot == null) return false;
            RectTransform content = w.frame.contentRoot;
            VerticalLayoutGroup g = content.GetComponent<VerticalLayoutGroup>();
            if (g == null) return false;
            LayoutRebuilder.ForceRebuildLayoutImmediate(w.Rect);
            if (PinHeights(content)) LayoutRebuilder.ForceRebuildLayoutImmediate(w.Rect);
            g.CalculateLayoutInputVertical();
            bool hasList = content.GetComponentInChildren<ScrollRect>(true) != null;
            float chrome = w.Rect.rect.height - content.rect.height;
            if (chrome < 0f || chrome > 400f) return false;   // content isn't stretched to the frame: leave it
            float scale = w.root != null ? w.root.transform.localScale.y : 1f;
            if (scale <= 0f) scale = 1f;
            float target = Mathf.Clamp(chrome + g.preferredHeight + 4f, 120f, 1020f / scale);
            float current = w.Rect.sizeDelta.y;
            // A window with a list keeps its size so the list has room, but grows when its fixed parts and the
            // list's smallest height don't fit, so buttons and fields are never squashed or cut off.
            if (hasList && target <= current) return false;
            if (Mathf.Abs(target - current) < 2f) return false;
            Vector2 pos = w.Rect.anchoredPosition;
            pos.y += (1f - w.Rect.pivot.y) * (current - target) * scale;
            w.Rect.sizeDelta = new Vector2(w.Rect.sizeDelta.x, target);
            w.Rect.anchoredPosition = pos;
            return true;
        }

        /// <summary>
        /// Gives every item in the window (except a scrolling list) a smallest height equal to its full height,
        /// so the layout can't squash a button, field or row when the window is short; the window grows instead.
        /// Returns true if anything changed.
        /// </summary>
        private static bool PinHeights(RectTransform content)
        {
            bool changed = false;
            for (int i = 0; i < content.childCount; i++)
            {
                var child = content.GetChild(i) as RectTransform;
                if (child == null || !child.gameObject.activeSelf) continue;
                if (child.GetComponentInChildren<ScrollRect>(true) != null) continue;
                var le = child.GetComponent<LayoutElement>();
                if (le != null && le.ignoreLayout) continue;
                float pref = LayoutUtility.GetPreferredHeight(child);
                if (pref <= 0f) continue;
                if (le == null) le = child.gameObject.AddComponent<LayoutElement>();
                if (le.minHeight < pref - 0.5f) { le.minHeight = pref; changed = true; }
            }
            return changed;
        }

        /// <summary>Leaves a small gap between the items stacked in a window, so buttons don't touch.</summary>
        private static void SpaceContent(CustomUIWindow w)
        {
            if (w == null || !w.IsAlive || w.frame == null || w.frame.contentRoot == null) return;
            VerticalLayoutGroup g = w.frame.contentRoot.GetComponent<VerticalLayoutGroup>();
            if (g == null) return;
            if (g.spacing < 6f) g.spacing = 6f;
            g.childControlHeight = true;
            g.childForceExpandHeight = false;
        }

        /// <summary>
        /// A window opened from the toolkit menu starts beside the menu, on whichever side has room, so it
        /// doesn't cover the menu's buttons. If neither side has room it stays centred.
        /// </summary>
        private static void PlaceBesideMain(CustomUIWindow w, float scaledWidth)
        {
            if (w == null || !w.IsAlive || w.Rect == null) return;
            CustomUIWindow main = CustomUIManager.Instance.GetWindow(MainId);
            if (main == null || !main.IsAlive || main.Rect == null || main.Rect.parent != w.Rect.parent) return;
            RectTransform parent = w.Rect.parent as RectTransform;
            if (parent == null) return;
            float half = parent.rect.width / 2f - 8f;
            float mainHalf = main.Rect.sizeDelta.x * main.root.transform.localScale.x / 2f;
            float mainX = main.Rect.anchoredPosition.x;
            float gap = 12f;
            float right = mainX + mainHalf + gap + scaledWidth / 2f;
            float left = mainX - mainHalf - gap - scaledWidth / 2f;
            float y = main.Rect.anchoredPosition.y;
            if (right + scaledWidth / 2f <= half) w.SetPosition(new Vector2(right, y));
            else if (left - scaledWidth / 2f >= -half) w.SetPosition(new Vector2(left, y));
        }

        // ---------------- Close button ----------------
        // The frame's close button takes its size from the window's size, so it comes out stretched or tiny on
        // windows that aren't the menu's size. A frame later, once the frame has been laid out, the button is
        // given a fixed square size taken from the title text, and placed in the title bar's right corner with
        // the same inset as the title has on the left. Its icon keeps the sprite's shape.
        private static readonly Dictionary<string, int> squarePending = new Dictionary<string, int>(StringComparer.Ordinal);

        private static void SquareCloseLater(string id) { squarePending[id] = Time.frameCount; }

        /// <summary>Called every frame by the hotkey poll.</summary>
        private static readonly List<Action> nextFrame = new List<Action>();
        private static int nextFrameQueuedAt;

        /// <summary>Runs an action on a later frame, outside the UI event that asked for it.</summary>
        private static void RunNextFrame(Action action)
        {
            if (action == null) return;
            if (nextFrame.Count == 0) nextFrameQueuedAt = Time.frameCount;
            nextFrame.Add(action);
        }

        internal static void ProcessDeferred()
        {
            if (nextFrame.Count > 0 && Time.frameCount > nextFrameQueuedAt)
            {
                var run = nextFrame.ToArray();
                nextFrame.Clear();
                foreach (Action a in run)
                {
                    try { a(); } catch (Exception e) { ModEntry.Log?.Warning("A toolkit action failed: " + e.Message); }
                }
            }
            LabelFit.ProcessDeferred();
            ProcessFit();
            if (squarePending.Count == 0) return;
            int now = Time.frameCount;
            var done = new List<string>();
            foreach (var kv in squarePending)
            {
                if (now - kv.Value < 1) continue;
                PlaceClose(kv.Key);
                if (now - kv.Value >= 3) done.Add(kv.Key); // once more after layout settles
            }
            foreach (string id in done) squarePending.Remove(id);
        }

        private static readonly Vector3[] corners = new Vector3[4];

        private static void PlaceClose(string id)
        {
            try
            {
                CustomUIWindow w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(id) : null;
                if (w == null || !w.IsAlive || w.frame == null || w.frame.closeButton == null || w.Rect == null) return;
                RectTransform rt = w.frame.closeButton.transform as RectTransform;
                TMPro.TextMeshProUGUI title = w.frame.titleText;
                if (rt == null || title == null) return;
                RectTransform titleRect = title.rectTransform;

                // Side, in the title's units: a little over one line of the title text.
                float sideLocal = Mathf.Clamp(title.fontSize * 1.15f, 22f, 52f);
                float titleScale = Math.Abs(titleRect.lossyScale.y);
                float buttonScale = Math.Abs(rt.lossyScale.x);
                if (titleScale < 1e-5f || buttonScale < 1e-5f) return;
                float sideWorld = sideLocal * titleScale;

                w.Rect.GetWorldCorners(corners); // 0 bottom-left, 1 top-left, 2 top-right, 3 bottom-right
                float frameLeft = corners[0].x, frameRight = corners[2].x, frameTop = corners[1].y;
                titleRect.GetWorldCorners(corners);
                float titleLeft = corners[0].x;
                float titleMidY = (corners[0].y + corners[1].y) / 2f;
                float inset = Mathf.Clamp(titleLeft - frameLeft, 6f * titleScale, sideWorld);
                // Keep the button inside the frame even if the title text sits low.
                float midY = Math.Min(titleMidY, frameTop - inset - sideWorld / 2f);

                LayoutElement le = rt.GetComponent<LayoutElement>();
                if (le == null) le = rt.gameObject.AddComponent<LayoutElement>();
                le.ignoreLayout = true; // the header's layout must not resize or move it again

                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                float side = sideWorld / buttonScale;
                rt.sizeDelta = new Vector2(side, side);
                rt.position = new Vector3(frameRight - inset - sideWorld / 2f, midY, rt.position.z);

                foreach (Image img in rt.GetComponentsInChildren<Image>(true))
                    if (img.type == Image.Type.Simple || img.type == Image.Type.Filled) img.preserveAspect = true;
            }
            catch (Exception e) { ModEntry.Log?.Warning("Could not place the close button: " + e.Message); }
        }
    }
}
