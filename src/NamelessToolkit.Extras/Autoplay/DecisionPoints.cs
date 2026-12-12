using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NamelessToolkit.Extras.Ai;

namespace NamelessToolkit.Extras.Autoplay
{
    /// <summary>
    /// The choices the game already reduces to a short list, handed to autoplay when it is on:
    ///  - dialogue choices in the store (rent, buyouts, yes or no answers, story lines);
    ///  - dialogue choices on the phone;
    ///  - the game's choice windows (for example which bag to take after hours).
    /// Each pick goes through the same method a click would call, and only if the same choice is still on
    /// screen, so a choice the player already made is never answered twice. When the model gives no usable
    /// answer the choice is left to the player.
    /// Customer trades on the trade tablet are not handled here.
    /// </summary>
    internal static class DecisionPoints
    {
        internal static bool Active =>
            ExtrasEntry.Agent != null && ExtrasEntry.Agent.AutoplayEnabled && ExtrasEntry.Config != null && ExtrasEntry.Config.AiEnabled.Value;

        private static object lastAsked; // the dialogue line or choice list last handed to the model

        internal static void Offer(object key, IDecisionPoint point)
        {
            if (!Active || key == null || point == null || point.Options.Count == 0) return;
            if (ReferenceEquals(lastAsked, key)) return;
            lastAsked = key;
            ExtrasEntry.Agent.Decide(point);
        }

        internal static string RecentLines(int count)
        {
            try
            {
                var hist = PlayerStore.Instance != null ? PlayerStore.Instance.dialogHistory : null;
                if (hist == null || hist.Count == 0) return "";
                return string.Join("\n", hist.Skip(Math.Max(0, hist.Count - count)));
            }
            catch { return ""; }
        }

        internal static string Plain(string text) => string.IsNullOrEmpty(text) ? "" : DialogUIManager.RemoveTag(text).Trim();
    }

    /// <summary>A dialogue line with choices, in the store (phone false) or on the phone (phone true).</summary>
    internal sealed class DialogueChoicePoint : IDecisionPoint
    {
        private readonly Dialogue line;
        private readonly bool phone;
        private readonly List<int> indexes = new List<int>(); // option number to the game's choice index
        private readonly List<string> options = new List<string>();

        internal DialogueChoicePoint(Dialogue line, bool phone)
        {
            this.line = line;
            this.phone = phone;
            for (int i = 0; i < line.choices.Count; i++)
            {
                if (!line.IsChoiceEnabledAt(i)) continue;
                var c = line.choices[i];
                string text = c.Item2 != null ? DecisionPoints.Plain(c.Item2.plainText) : "";
                if (text.Length == 0 && c.Item1 != null) text = DecisionPoints.Plain(c.Item1.GetDisplayName());
                if (text.Length == 0) text = "(no text)";
                indexes.Add(i);
                options.Add(text);
            }
        }

        public string Kind => phone ? "phone_dialogue" : "dialogue";
        public IReadOnlyList<string> Options => options;
        public int FallbackOption => -1;

        public string Describe()
        {
            string speaker = DecisionPoints.Plain(line.title);
            string said = DecisionPoints.Plain(line.plainText);
            return (phone ? "A phone conversation" : "A conversation in the store") + " is waiting on your answer.\n"
                + "Recent lines:\n" + DecisionPoints.RecentLines(8) + "\n"
                + "Current line" + (speaker.Length > 0 ? " (" + speaker + ")" : "") + ": " + said;
        }

        public void Choose(int option)
        {
            if (option < 0 || option >= indexes.Count) return;
            int index = indexes[option];
            if (phone)
            {
                var m = DialoguePhoneUIManager.Instance;
                if (m == null || m.currentDialog != line || !line.IsChoiceEnabledAt(index)) return;
                m.SelectChoice(index);
            }
            else
            {
                var m = DialogUIManager.Instance;
                if (m == null || m.currentDialog != line || !line.IsChoiceEnabledAt(index)) return;
                m.SelectChoice(index);
            }
        }
    }

    /// <summary>One of the game's choice windows, where each choice is an item to activate.</summary>
    internal sealed class ResponseWindowPoint : IDecisionPoint
    {
        private readonly string title;
        private readonly List<(GameItem, Action)> choices;
        private readonly List<GameItem> items = new List<GameItem>();
        private readonly List<string> options = new List<string>();

        internal ResponseWindowPoint(string title, List<(GameItem, Action)> choices)
        {
            this.title = title;
            this.choices = choices;
            foreach (var c in choices)
            {
                GameItem item = c.Item1;
                if (item == null || !item.MayActivateSlotItem() || !item.CanActivateSlotItem()) continue;
                string name = DecisionPoints.Plain(item.GetDisplayName());
                string note = DecisionPoints.Plain(item.shortDescription);
                items.Add(item);
                options.Add(note.Length > 0 ? name + " (" + note + ")" : name);
            }
        }

        public string Kind => "choice_window";
        public IReadOnlyList<string> Options => options;
        public int FallbackOption => -1;

        public string Describe()
        {
            return "The game shows a choice window titled \"" + DecisionPoints.Plain(title) + "\".\nRecent lines:\n" + DecisionPoints.RecentLines(6);
        }

        public void Choose(int option)
        {
            if (option < 0 || option >= items.Count) return;
            var entry = EmporiumEntry.Instance;
            if (entry == null || !ReferenceEquals(entry.choices, choices)) return; // the window changed or closed
            GameItem item = items[option];
            if (item == null || item.parentInventory == null || !item.MayActivateSlotItem() || !item.CanActivateSlotItem()) return;
            item.ActivateSlotItem();
        }
    }

    [HarmonyPatch(typeof(DialogUIManager), nameof(DialogUIManager.DisplayChoice))]
    internal static class DialogueChoicePatch
    {
        private static void Postfix(DialogUIManager __instance)
        {
            try
            {
                if (!DecisionPoints.Active) return;
                Dialogue line = __instance.currentDialog;
                if (line == null || line.choices.Count == 0) return;
                DecisionPoints.Offer(line, new DialogueChoicePoint(line, false));
            }
            catch (Exception e) { ExtrasEntry.Log?.Warning("Autoplay could not read a dialogue choice: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(DialoguePhoneUIManager), nameof(DialoguePhoneUIManager.DisplayChoice))]
    internal static class PhoneChoicePatch
    {
        private static void Postfix(DialoguePhoneUIManager __instance)
        {
            try
            {
                if (!DecisionPoints.Active) return;
                Dialogue line = __instance.currentDialog;
                if (line == null || line.choices.Count == 0) return;
                DecisionPoints.Offer(line, new DialogueChoicePoint(line, true));
            }
            catch (Exception e) { ExtrasEntry.Log?.Warning("Autoplay could not read a phone choice: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(EmporiumEntry), nameof(EmporiumEntry.ShowResponseWindow))]
    internal static class ResponseWindowPatch
    {
        private static void Postfix(StoreResponse response)
        {
            try
            {
                if (!DecisionPoints.Active || response == null || response.choices == null) return;
                DecisionPoints.Offer(response.choices, new ResponseWindowPoint(response.title, response.choices));
            }
            catch (Exception e) { ExtrasEntry.Log?.Warning("Autoplay could not read a choice window: " + e.Message); }
        }
    }
}
