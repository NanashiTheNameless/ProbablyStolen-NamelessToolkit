using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// Makes the text in the toolkit's own windows bigger than the game's in-run widgets draw it, by wrapping it
    /// in a TextMeshPro size tag as the builder adds it. Only windows whose id starts with the mod's id are
    /// touched, so the game's and other mods' windows keep their own text size.
    /// </summary>
    internal static class TextSize
    {
        internal const float Default = 1.25f;
        internal static readonly float[] Choices = { 1f, 1.15f, 1.25f, 1.4f, 1.6f, 1.8f, 2f };
        private const string Pref = "nameless_toolkit.text_size";

        internal static float Scale
        {
            get
            {
                float s = PlayerPrefs.GetFloat(Pref, Default);
                return s < 0.75f || s > 2.5f ? Default : s;
            }
            set { PlayerPrefs.SetFloat(Pref, value); PlayerPrefs.Save(); }
        }

        internal static bool IsOurs(CustomUIBuilder b)
        {
            string id = b?.Handle?.id;
            return id != null && id.StartsWith(ModEntry.ModId, StringComparison.Ordinal);
        }

        internal static string Apply(string text)
        {
            float s = Scale;
            if (string.IsNullOrEmpty(text) || Math.Abs(s - 1f) < 0.01f || text.StartsWith("<size=", StringComparison.Ordinal)) return text;
            return "<size=" + Mathf.RoundToInt(s * 100f).ToString(CultureInfo.InvariantCulture) + "%>" + text + "</size>";
        }

        internal static string Apply(CustomUIBuilder b, string text) => IsOurs(b) ? Apply(text) : text;
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddLabel))]
    internal static class TextSizeLabelPatch
    {
        private static void Prefix(CustomUIBuilder __instance, ref string text) { text = TextSize.Apply(__instance, text); }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddHeader))]
    internal static class TextSizeHeaderPatch
    {
        private static void Prefix(CustomUIBuilder __instance, ref string text) { text = TextSize.Apply(__instance, text); }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddWarning))]
    internal static class TextSizeWarningPatch
    {
        private static void Prefix(CustomUIBuilder __instance, ref string text) { text = TextSize.Apply(__instance, text); }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddButton))]
    internal static class TextSizeButtonPatch
    {
        private static void Prefix(CustomUIBuilder __instance, ref string text) { text = TextSize.Apply(__instance, text); }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddToggle))]
    internal static class TextSizeTogglePatch
    {
        private static void Prefix(CustomUIBuilder __instance, ref string label) { label = TextSize.Apply(__instance, label); }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddDropdown))]
    internal static class TextSizeDropdownPatch
    {
        private static void Prefix(CustomUIBuilder __instance, ref IList<string> options)
        {
            if (options == null || !TextSize.IsOurs(__instance)) return;
            var sized = new List<string>(options.Count);
            foreach (string o in options) sized.Add(TextSize.Apply(o));
            options = sized;
        }
    }
}

namespace NamelessToolkit.UI
{
    /// <summary>
    /// The game's label prefab keeps a fixed height, so text that wraps onto more lines than that height draws
    /// over the next row. After each label, header or warning is added to one of the toolkit's windows, this
    /// gives it a preferred height for the number of lines its text will take at the window's width, and in a
    /// row a preferred width so it does not run under the buttons beside it. The first guess comes from the
    /// text length; on the next frames, once the window is laid out and each label's real width is known,
    /// TextMeshPro measures the text at that width and the height is set to exactly what it needs.
    /// </summary>
    internal static class LabelFit
    {
        private const float CharWidth = 11.5f;  // average glyph width at 100% text size, in layout units
        private const float LineHeight = 28f;   // line height at 100% text size
        private const float WindowPadding = 90f; // frame borders, content padding and a scroll bar
        private const float RowReserve = 300f;   // room left in a row for the buttons beside a label

        internal static void Fit(CustomUIBuilder b, float fontFactor)
        {
            try
            {
                if (!TextSize.IsOurs(b) || b.Last == null || !b.Last.IsAlive) return;
                var container = b.CurrentContainer;
                string kind = container != null ? container.gameObject.name : "";
                if (kind.StartsWith("column", StringComparison.Ordinal) || kind.StartsWith("grid", StringComparison.Ordinal)) return; // item cells size their own labels
                var rect = b.Handle != null ? b.Handle.Rect : null;
                float windowWidth = rect != null && rect.sizeDelta.x > 100f ? rect.sizeDelta.x : 600f;
                float scale = TextSize.Scale * fontFactor;
                float charW = CharWidth * scale;
                float lineH = LineHeight * scale;
                bool inRow = kind.StartsWith("row", StringComparison.Ordinal);
                float avail = Math.Max(140f, windowWidth - WindowPadding - (inRow ? RowReserve : 0f));

                string plain = StripTags(b.Last.GetText());
                float widest = 0f;
                int lines = 0;
                foreach (string line in plain.Split('\n'))
                {
                    float w = line.Length * charW;
                    widest = Math.Max(widest, w);
                    lines += Math.Max(1, (int)Math.Ceiling(w / avail));
                }
                float height = lines * lineH + 8f * scale;
                float width = inRow ? Math.Min(widest + 12f, avail) : -1f;
                b.Last.SetPreferredSize(width, height);
                PinMinHeight(b.Last.Rect, height);
                if (inRow && widest + 12f > avail) b.Last.SetFlexible(1f, -1f);
                Pending.Add((b.Handle.id, b.Last, Time.frameCount));
            }
            catch (Exception e) { ModEntry.Log?.Warning("Could not size a label: " + e.Message); }
        }

        private static readonly List<(string window, CustomUIElement el, int frame)> Pending = new List<(string, CustomUIElement, int)>();

        private const int MeasureFrames = 3;     // a measured label is checked again this many frames
        private const int MeasureGiveUp = 60;    // a label that never gets a width is dropped after this

        /// <summary>
        /// Called every frame by the hotkey poll: measures labels added in the last frames. A label whose width
        /// isn't known yet (its window not laid out) is kept and tried again. When a label's height changes, its
        /// window is checked against its contents again.
        /// </summary>
        internal static void ProcessDeferred()
        {
            if (Pending.Count == 0) return;
            int now = Time.frameCount;
            var touched = new HashSet<string>(StringComparer.Ordinal);
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                var (window, el, frame) = Pending[i];
                int age = now - frame;
                if (age < 1) continue;
                if (el == null || !el.IsAlive || age > MeasureGiveUp) { Pending.RemoveAt(i); continue; }
                int r;
                try { r = Measure(el); }
                catch (Exception e) { ModEntry.Log?.Warning("Could not measure a label: " + e.Message); Pending.RemoveAt(i); continue; }
                if (r > 0) touched.Add(window);
                if (r >= 0 && age >= MeasureFrames) Pending.RemoveAt(i);
            }
            foreach (string id in touched)
            {
                var w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(id) : null;
                if (w != null && w.IsAlive && w.Rect != null) LayoutRebuilder.MarkLayoutForRebuild(w.Rect);
                EditorWindow.RequestFit(id);
            }
        }

        /// <summary>
        /// Sets the label's preferred height to what its text needs at its current width.
        /// 1 if it changed, 0 if it already fit, -1 if the label has no width yet.
        /// </summary>
        private static int Measure(CustomUIElement el)
        {
            TextMeshProUGUI tmp = el.text;
            RectTransform root = el.Rect;
            if (tmp == null || root == null) return 0;
            RectTransform textRect = tmp.rectTransform;
            float width = textRect.rect.width;
            if (width < 8f) return -1;
            float needed = tmp.GetPreferredValues(tmp.text, width, 0f).y;
            // Some of the game's label parts (the larger main-menu ones) keep their text in a box of fixed height,
            // so wrapped lines spill above and below the label. Such a box is stretched to the label's full
            // height, so it grows with it.
            bool changed = false;
            if (textRect != root && textRect.parent == root && needed > textRect.rect.height + 1f
                && !(Mathf.Abs(textRect.anchorMin.y) < 0.001f && Mathf.Abs(textRect.anchorMax.y - 1f) < 0.001f))
            {
                textRect.anchorMin = new Vector2(textRect.anchorMin.x, 0f);
                textRect.anchorMax = new Vector2(textRect.anchorMax.x, 1f);
                textRect.offsetMin = new Vector2(textRect.offsetMin.x, 0f);
                textRect.offsetMax = new Vector2(textRect.offsetMax.x, 0f);
                changed = true;
            }
            // Space the prefab keeps around the text, when the text sits on a child. Capped so a text object that
            // doesn't stretch with its label can't make the label grow on every pass.
            float padding = textRect == root ? 0f : Mathf.Clamp(root.rect.height - textRect.rect.height, 0f, 16f);
            float target = Mathf.Ceil(needed + padding + 2f);
            LayoutElement le = root.GetComponent<LayoutElement>();
            if (le == null) le = root.gameObject.AddComponent<LayoutElement>();
            if (Math.Abs(le.preferredHeight - target) < 1f && Math.Abs(le.minHeight - target) < 1f) return changed ? 1 : 0;
            le.preferredHeight = target;
            le.minHeight = target;
            return 1;
        }

        /// <summary>
        /// A window's content column shrinks its children toward their minimum height when they don't all fit.
        /// A label's text reports no minimum, so without this a full window squeezes its labels to nothing and
        /// they draw over each other. With the minimum pinned, the scroll lists give up the space instead.
        /// </summary>
        private static void PinMinHeight(RectTransform root, float height)
        {
            if (root == null) return;
            LayoutElement le = root.GetComponent<LayoutElement>();
            if (le == null) le = root.gameObject.AddComponent<LayoutElement>();
            le.minHeight = height;
        }

        internal static string StripTags(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new System.Text.StringBuilder(text.Length);
            bool inTag = false;
            foreach (char c in text)
            {
                if (c == '<') { inTag = true; continue; }
                if (c == '>' && inTag) { inTag = false; continue; }
                if (!inTag) sb.Append(c);
            }
            return sb.ToString();
        }
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddLabel))]
    internal static class LabelFitLabelPatch
    {
        private static void Postfix(CustomUIBuilder __instance) => LabelFit.Fit(__instance, 1f);
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddHeader))]
    internal static class LabelFitHeaderPatch
    {
        private static void Postfix(CustomUIBuilder __instance) => LabelFit.Fit(__instance, 1.35f);
    }

    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddWarning))]
    internal static class LabelFitWarningPatch
    {
        private static void Postfix(CustomUIBuilder __instance) => LabelFit.Fit(__instance, 1.1f);
    }

    /// <summary>
    /// The scroll lists in the toolkit's windows take whatever height is left. Their minimum is capped so that,
    /// when a window is short, a list shrinks to a few rows instead of pushing the labels into each other.
    /// </summary>
    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.BeginScrollFlexible))]
    internal static class ScrollMinPatch
    {
        internal const float MaxMin = 110f;
        private static void Prefix(CustomUIBuilder __instance, ref float minHeight)
        {
            if (TextSize.IsOurs(__instance) && minHeight > MaxMin) minHeight = MaxMin;
        }
    }

    /// <summary>Buttons placed straight in a toolkit window (not in a row) fill the window's width.</summary>
    [HarmonyPatch(typeof(CustomUIBuilder), nameof(CustomUIBuilder.AddButton))]
    internal static class FullWidthButtonPatch
    {
        private static void Postfix(CustomUIBuilder __instance)
        {
            try
            {
                if (!TextSize.IsOurs(__instance) || __instance.Last == null || !__instance.Last.IsAlive) return;
                var w = __instance.Handle;
                if (w == null || w.frame == null || w.frame.contentRoot == null) return;
                if (__instance.CurrentContainer != w.frame.contentRoot) return;
                __instance.Last.SetFlexible(1f, -1f);
            }
            catch (Exception e) { ModEntry.Log?.Warning("Could not widen a button: " + e.Message); }
        }
    }
}
