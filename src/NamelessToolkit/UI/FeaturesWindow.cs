using System;
using System.Collections.Generic;
using System.Linq;
using NamelessToolkit.Game;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// "Unlock features": Joe Wild's network upgrades, store features, store services and phone contacts,
    /// all read from the running game. Unlocks are free and use the game's own unlock code where it has one.
    /// </summary>
    internal static partial class EditorWindow
    {
        private const string FeaturesId = ModEntry.ModId + ".features";
        private const string FeaturesConfirmId = ModEntry.ModId + ".features_confirm";

        private static readonly string[] FeatureGroups =
            { FeatureUnlocks.GroupNetwork, FeatureUnlocks.GroupStore, FeatureUnlocks.GroupServices, FeatureUnlocks.GroupPhone, "Everything" };
        private static string featureGroup = FeatureUnlocks.GroupNetwork;
        private static string featureFilter = "";

        private static void OpenFeatures()
        {
            if (!Game.InRun) return;
            var all = Game.ListFeatures();
            string group = featureGroup == "Everything" ? null : featureGroup;
            var shown = all.Where(f => (group == null || f.Group == group)
                    && (featureFilter.Length == 0 || f.Name.IndexOf(featureFilter, StringComparison.OrdinalIgnoreCase) >= 0
                        || (f.Detail ?? "").IndexOf(featureFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();
            int locked = shown.Count(f => f.InUnlockAll && !f.Unlocked && f.Blocked == null);
            // With a filter, Unlock all covers only what the list shows.
            List<string> onlyKeys = featureFilter.Length == 0 ? null : shown.Select(f => f.Key).ToList();

            var b = Win(FeaturesId, "Unlock features")
                .Sized(FeaturesId, 820, 860).SetDraggable(true).SetCloseOnEscape(true)
                .AddLabel("Unlocks are free. Network upgrades use the game's own unlock, so you get what buying them gives (cards, phone contacts, starter kits, visitors the next day), without the cost. There is no lock button; load an earlier day to undo.")
                .BeginRow()
                    .AddDropdown(FeatureGroups.ToList(), Math.Max(0, Array.IndexOf(FeatureGroups, featureGroup)), k => { featureGroup = FeatureGroups[k]; OpenFeatures(); })
                    .AddInput("Filter", featureFilter, OnEnter(v => featureFilter = v ?? "", OpenFeatures))
                    .AddButton("Search", OpenFeatures)
                .End()
                .AddButton("Unlock all " + locked + (group == null ? "" : " in " + group), () => ConfirmUnlockAll(group, locked, onlyKeys));
            b.Last.SetInteractable(locked > 0);
            b.BeginScrollFlexible(420);
            string lastGroup = null;
            foreach (var f in shown)
            {
                if (group == null && f.Group != lastGroup) { b.AddHeader(f.Group); lastGroup = f.Group; }
                var feat = f;
                string tip = f.Detail + (f.Blocked != null ? "\n" + f.Blocked : "");
                b.BeginRow()
                    .AddLabel(f.Name + (f.Unlocked ? "  (unlocked)" : "")).WithTooltip(tip)
                    .AddFlexibleSpace();
                if (!f.Unlocked)
                {
                    b.AddButton(f.Button, () => { Report(Game.UnlockFeature(feat.Key, out var e), e, null); RunNextFrame(OpenFeatures); });
                    if (f.Blocked != null) { b.Last.SetInteractable(false); b.WithTooltip(f.Blocked); }
                }
                b.End();
            }
            if (shown.Count == 0) b.AddWarning("Nothing matches.");
            b.End().Show();
        }

        private static void ConfirmUnlockAll(string group, int count, List<string> onlyKeys)
        {
            Win(FeaturesConfirmId, "Unlock all?")
                .Sized(FeaturesConfirmId, 600, 420).Center().SetCloseOnEscape(true)
                .AddHeader("Unlock " + count + (group == null ? " features" : " in " + group) + (onlyKeys != null ? " that match the filter" : "") + "?")
                .AddLabel("Each one is unlocked the way buying or reaching it would, for free. Some send visitors the next day or drop starter kits in your back room, and the phone contacts skip their first-call introductions. Repeatable network services and anything the game hides in this run are left out.")
                .AddLabel("There is no undo except loading an earlier day.")
                .BeginRow()
                    .AddButton("Unlock " + count, () =>
                    {
                        CustomUIManager.Instance.CloseWindow(FeaturesConfirmId);
                        int n = Game.UnlockAllFeatures(group, onlyKeys, out List<string> problems);
                        ModEntry.Log.Log("Unlocked " + n + " features.");
                        foreach (var p in problems) ModEntry.Log.Warning(p);
                        RunNextFrame(OpenFeatures);
                    })
                    .AddButton("Cancel", () => CustomUIManager.Instance.CloseWindow(FeaturesConfirmId))
                .End()
                .Show();
        }
    }
}
