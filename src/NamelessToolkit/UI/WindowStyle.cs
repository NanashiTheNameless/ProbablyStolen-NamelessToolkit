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
            RequestFit(id);
            return b;
        }

        // ---------------- Fit to content ----------------
        // A window is built with a requested size before its contents exist, so it can come out taller or
        // shorter than what it holds. The game's buttons and labels are also taller before a save is loaded
        // (the main menu uses its larger menu-style parts), and text measurement can settle a few frames late.
        // So after a window opens, and again whenever one of its labels is re-measured, the window is checked
        // for a couple of seconds and resized to its contents, keeping its top edge where it was. A window with
        // a scrolling list only grows (so the list keeps its room). If the contents won't fit on the screen at
        // the window's size setting, a window without a list is scaled down until they do.
        private const int FitEveryFrameFor = 12;   // frames after opening checked every frame
        private const int FitCheckEvery = 10;      // then every this many frames
        private const int FitFor = 150;            // and given up after this many frames
        private const float MinFitScale = 0.5f;
        private static readonly Dictionary<string, int> fitPending = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly HashSet<string> fitWarned = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> fitLogged = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Checks a window's size against its contents again over the next frames.</summary>
        internal static void RequestFit(string id)
        {
            if (!string.IsNullOrEmpty(id)) fitPending[id] = Time.frameCount;
        }

        private static void ProcessFit()
        {
            if (fitPending.Count == 0) return;
            int now = Time.frameCount;
            var ids = new List<string>(fitPending.Keys);
            foreach (string id in ids)
            {
                int age = now - fitPending[id];
                if (age < 1) continue;
                if (age > FitFor) { fitPending.Remove(id); continue; }
                if (age > FitEveryFrameFor && age % FitCheckEvery != 0) continue;
                try
                {
                    int r = FitHeight(id);
                    if (r < 0) fitPending.Remove(id);       // window gone
                    else if (r > 0) SquareCloseLater(id);  // moved or resized: place the close button again
                }
                catch (Exception e)
                {
                    fitPending.Remove(id);
                    if (fitWarned.Add(id)) ModEntry.Log?.Warning("Could not fit the window " + id + " to its contents: " + e);
                }
            }
        }

        /// <summary>-1 if the window is gone, 0 if it already fits, 1 if it was resized.</summary>
        private static int FitHeight(string id)
        {
            CustomUIWindow w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(id) : null;
            if (w == null || !w.IsAlive || w.Rect == null || w.root == null) return -1;
            RectTransform content = w.frame != null && w.frame.contentRoot != null ? w.frame.contentRoot : null;
            if (content == null) return -1;
            VerticalLayoutGroup g = content.GetComponent<VerticalLayoutGroup>();

            LayoutRebuilder.ForceRebuildLayoutImmediate(w.Rect);
            if (PinHeights(content)) LayoutRebuilder.ForceRebuildLayoutImmediate(w.Rect);

            bool hasList = content.GetComponentInChildren<ScrollRect>(true) != null;
            float scale = w.root.transform.localScale.y;
            if (scale <= 0f) scale = 1f;
            float current = w.Rect.sizeDelta.y;

            // 1) From the layout. When the frame stacks its header and content with a layout group (the game's
            // window prefab does), the frame's own preferred height is exactly what it needs: header, padding and
            // contents. Otherwise the frame's parts are measured as the gap between the frame and its content.
            float need = ContentHeight(content, g);
            float target;
            bool measured;
            string how;
            var frameGroup = w.Rect.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (frameGroup != null && frameGroup.enabled && frameGroup.childControlHeight)
            {
                target = Math.Max(LayoutUtility.GetPreferredHeight(w.Rect), LayoutUtility.GetMinHeight(w.Rect)) + 2f;
                measured = target > need;
                how = "frame layout";
            }
            else
            {
                float chrome = w.Rect.rect.height - content.rect.height;
                measured = chrome >= 0f && chrome <= 400f;
                target = measured ? chrome + need + 4f : current;
                how = "frame gap " + chrome.ToString("0");
            }

            // 2) From what is on screen: anything drawn below the window's bottom edge makes it grow by that much.
            // This also covers frames laid out differently from the in-run one.
            float overflow = Overflow(w.Rect, content);
            if (overflow > 1f) target = Math.Max(target, current + overflow + 4f);
            if (fitLogged.Add(id))
                ModEntry.Log?.Log("Fitting " + id + ": window " + current.ToString("0") + ", contents " + need.ToString("0")
                    + ", wants " + target.ToString("0") + " (" + how + (measured ? "" : ", not measurable") + "), overflow " + overflow.ToString("0")
                    + ", scale " + scale.ToString("0.##") + ".");
            if (!measured && overflow <= 1f) return 0; // can't tell how much room the contents need: leave it

            target = Math.Max(target, 120f);
            if (hasList && target <= current) return 0;
            if (Mathf.Abs(target - current) < 2f) return 0;

            // Keep it on the screen. A window without a list is scaled down so everything shows; one with a list
            // stops at the screen's height and its list scrolls.
            float room = ScreenRoom(w.Rect);
            float newScale = scale;
            if (target * scale > room)
            {
                if (!hasList) newScale = Math.Max(MinFitScale, room / target);
                if (target * newScale > room) target = room / newScale;
                if (fitWarned.Add(id))
                    ModEntry.Log?.Log("The window " + id + " is taller than the screen at this window size, so it was "
                        + (newScale < scale ? "made smaller to fit." : "cut to the screen's height and scrolls."));
            }
            if (Mathf.Abs(target - current) < 2f && Mathf.Abs(newScale - scale) < 0.001f) return 0;

            Vector2 pos = w.Rect.anchoredPosition;
            pos.y += (1f - w.Rect.pivot.y) * (current * scale - target * newScale);
            if (Mathf.Abs(newScale - scale) >= 0.001f) w.root.transform.localScale = new Vector3(newScale, newScale, 1f);
            w.Rect.sizeDelta = new Vector2(w.Rect.sizeDelta.x, target);
            w.Rect.anchoredPosition = pos;
            return 1;
        }

        /// <summary>The height the window's contents need: the column's own figure, or the sum of its items if larger.</summary>
        private static float ContentHeight(RectTransform content, VerticalLayoutGroup g)
        {
            float sum = 0f;
            int n = 0;
            for (int i = 0; i < content.childCount; i++)
            {
                var child = content.GetChild(i) as RectTransform;
                if (child == null || !child.gameObject.activeSelf) continue;
                var le = child.GetComponent<LayoutElement>();
                if (le != null && le.ignoreLayout) continue;
                sum += Math.Max(LayoutUtility.GetPreferredHeight(child), LayoutUtility.GetMinHeight(child));
                n++;
            }
            if (g == null) return sum;
            sum += g.padding.vertical + g.spacing * Math.Max(0, n - 1);
            g.CalculateLayoutInputVertical();
            return Math.Max(sum, g.preferredHeight);
        }

        /// <summary>How far, in the window's own units, its items reach below its content area or its bottom edge.</summary>
        private static float Overflow(RectTransform window, RectTransform content)
        {
            float unit = Math.Abs(window.lossyScale.y);
            if (unit < 1e-6f) return 0f;
            content.GetWorldCorners(corners);
            float limit = corners[0].y;                       // bottom of the content area
            window.GetWorldCorners(corners);
            limit = Math.Max(limit, corners[0].y + 12f * unit); // never closer than this to the frame's bottom
            float lowest = float.MaxValue;
            for (int i = 0; i < content.childCount; i++)
            {
                var child = content.GetChild(i) as RectTransform;
                if (child == null || !child.gameObject.activeInHierarchy) continue;
                var le = child.GetComponent<LayoutElement>();
                if (le != null && le.ignoreLayout) continue;
                child.GetWorldCorners(corners);
                lowest = Math.Min(lowest, corners[0].y);
            }
            if (lowest == float.MaxValue) return 0f;
            return Math.Max(0f, (limit - lowest) / unit);
        }

        /// <summary>The usable screen height in the window's parent's units.</summary>
        private static float ScreenRoom(RectTransform window)
        {
            var parent = window.parent as RectTransform;
            float h = parent != null ? parent.rect.height : 0f;
            return h >= 300f ? h * 0.95f : 1020f;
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
