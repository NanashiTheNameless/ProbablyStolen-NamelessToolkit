using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NamelessToolkit.Game;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// "All data" for one owned item: genuine or counterfeit and every other condition, plus every value the game
    /// stores on it (battery charge, water, durability, gun accuracy, quality bonuses, ammo and so on).
    /// </summary>
    internal static partial class EditorWindow
    {
        private const string ItemDataId = ModEntry.ModId + ".item_data";
        private static OwnedItemInfo dataItem;
        private static string tagFilter = "";
        private static readonly Dictionary<string, string> tagEdits = new Dictionary<string, string>();
        private static readonly Dictionary<int, string> condReal = new Dictionary<int, string>(), condShown = new Dictionary<int, string>();
        private static string newTag = "", newTagValue = "", accuracyEdit;
        private static int dataFill, dataLabel;

        private static void OpenItemData(OwnedItemInfo o)
        {
            dataItem = o;
            tagEdits.Clear(); condReal.Clear(); condShown.Clear();
            accuracyEdit = null;
            BuildItemData();
        }

        private static void SetAuth(SpawnAuthenticity mode)
        {
            var o = dataItem;
            if (o == null) return;
            Report(Game.SetItemAuthenticity(o, mode, out var e), e, null);
            condReal.Clear(); condShown.Clear();
            RunNextFrame(BuildItemData);
        }

        private static void BuildItemData()
        {
            var o = dataItem;
            if (o == null || !Game.InRun) return;
            var d = Game.GetItemDetails(o);
            if (d == null) { ModEntry.Log.Warning("That item is no longer in the store. Refresh Your items."); CustomUIManager.Instance.CloseWindow(ItemDataId); return; }
            bool unsafeOn = UnsafeEdits.Active;

            var b = Win(ItemDataId, "All data: " + o.Name)
                .Sized(ItemDataId, 860, 900).SetDraggable(true).SetCloseOnEscape(true)
                .AddLabel(o.Id + ", " + o.Location + (o.Container != null ? ", in " + o.Container : "") + ". Changes apply at once.")
                .BeginScrollFlexible(500);

            // What a bottle, jug or other container holds.
            string contents = Game.GetContainerContents(o);
            if (contents != null)
            {
                var fills = Game.ListFillChoices();
                dataFill = Math.Max(0, Math.Min(dataFill, fills.Count - 1));
                b.AddHeader("Contents");
                b.AddLabel(contents);
                if (fills.Count > 0)
                {
                    b.BeginRow()
                        .AddLabel("Fill with")
                        .AddDropdown(fills.Select(f => f.Name).ToList(), dataFill, k => dataFill = k)
                        .AddDropdown(ItemFiller.WaterLabels.ToList(), dataLabel, k => dataLabel = k)
                        .WithTooltip("A fake label makes it show as a better water grade until someone tests it, like the game's own scam water.")
                    .End();
                }
                b.BeginRow();
                if (fills.Count > 0)
                {
                    b.AddButton("Fill (replace contents)", () => { var f = Game.ListFillChoices(); if (dataFill < f.Count) Report(Game.FillOwnedContainer(o, f[dataFill].Key, dataLabel, true, out var e), e, "Filled " + o.Name + " with " + f[dataFill].Name + "."); RunNextFrame(BuildItemData); })
                     .WithTooltip("Empties it, then fills it to the top.");
                    b.AddButton("Top up", () => { var f = Game.ListFillChoices(); if (dataFill < f.Count) Report(Game.FillOwnedContainer(o, f[dataFill].Key, dataLabel, false, out var e), e, "Topped up " + o.Name + " with " + f[dataFill].Name + "."); RunNextFrame(BuildItemData); })
                     .WithTooltip("Fills only the empty room, mixed with what is already in it.");
                }
                b.AddButton("Empty", () => { Report(Game.EmptyOwnedContainer(o, out var e), e, "Emptied " + o.Name + "."); RunNextFrame(BuildItemData); });
                b.End();
            }

            // Conditions, genuine or counterfeit first.
            b.AddHeader("Condition");
            if (d.CanSetAuthenticity)
            {
                b.BeginRow()
                    .AddButton("Make genuine", () => SetAuth(SpawnAuthenticity.Genuine))
                    .AddButton("Make counterfeit", () => SetAuth(SpawnAuthenticity.Counterfeit))
                    .AddButton("Counterfeit passing as genuine", () => SetAuth(SpawnAuthenticity.CounterfeitPassingAsGenuine))
                    .WithTooltip("Really counterfeit, but it shows as genuine until someone inspects it, like the game's own scams.")
                .End();
                if (!d.Conditions.Any(x => x.IsAuthenticity)) b.AddLabel("Genuine or counterfeit: not labelled yet. The buttons above give it the game's label.");
            }
            if (d.Conditions.Count == 0 && !d.CanSetAuthenticity) b.AddLabel("This item has no conditions the game tracks (no genuine or counterfeit, purity, freshness or wear).");
            foreach (var c in d.Conditions.OrderByDescending(x => x.IsAuthenticity))
            {
                var slot = c;
                b.AddLabel(c.CategoryName + ": really " + c.RealName + ", shows as " + c.ShownName + (c.Exposed ? " (already found out)" : ""));
                var names = c.Choices.Select(x => x.Value).ToList();
                var ids = c.Choices.Select(x => x.Key).ToList();
                if (!condReal.ContainsKey(c.Index)) condReal[c.Index] = c.RealId;
                if (!condShown.ContainsKey(c.Index)) condShown[c.Index] = c.ShownId;
                b.BeginRow()
                    .AddLabel("Really")
                    .AddDropdown(names, Math.Max(0, ids.IndexOf(condReal[c.Index])), k => condReal[slot.Index] = ids[k])
                    .AddLabel("Shows as")
                    .AddDropdown(names, Math.Max(0, ids.IndexOf(condShown[c.Index])), k => condShown[slot.Index] = ids[k])
                    .AddButton("Set", () => SetCond(slot.Index, condReal[slot.Index], condShown[slot.Index]))
                .End();
            }
            if (!d.CanSetAuthenticity)
            {
                b.AddButton("Mark as replica (counterfeit)", () => { Report(Game.AddItemReplica(o, out var e), e, null); RunNextFrame(BuildItemData); });
                b.WithTooltip("This item has no genuine or counterfeit form in the game. This gives it the game's generic replica condition (75% less value). Needs unsafe value edits.");
                if (!unsafeOn) b.Last.SetInteractable(false);
            }

            // Bonus accuracy (weapons).
            b.AddHeader("Values");
            if (accuracyEdit == null) accuracyEdit = d.BonusAccuracy.ToString(CultureInfo.InvariantCulture);
            b.BeginRow()
                .AddLabel("Bonus accuracy").WithTooltip("Added to hit chance when the item is used in a fight. -100 to 100 unless unsafe edits are on.")
                .AddFlexibleSpace()
                .AddInput("0", accuracyEdit, v => accuracyEdit = v ?? "", null, v => accuracyEdit = v ?? "")
                .AddButton("Set", () =>
                {
                    if (!int.TryParse((accuracyEdit ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int a)) { ModEntry.Log.Warning("Bonus accuracy must be a whole number."); return; }
                    Report(Game.SetItemBonusAccuracy(o, a, out var e), e, null);
                })
            .End();

            b.AddLabel("Every value the game stores on this item. Hover a name for the game's own tag. A value in brackets is what attachments or mods currently make it.");
            b.BeginRow()
                .AddInput("Filter values", tagFilter, OnEnter(v => tagFilter = v ?? "", BuildItemData))
                .AddButton("Search", BuildItemData)
            .End();
            foreach (var t in d.Tags.Where(t => tagFilter.Length == 0
                         || t.Tag.IndexOf(tagFilter, StringComparison.OrdinalIgnoreCase) >= 0
                         || t.Name.IndexOf(tagFilter, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var tag = t;
                string tip = t.Tag + " (" + t.Kind + (t.Enabled ? ", on" : ", off") + ")";
                b.BeginRow().AddLabel(t.Name + (t.Effective != null ? " [" + t.Effective + "]" : "")).WithTooltip(tip).AddFlexibleSpace();
                if (t.Kind == "flag")
                {
                    b.AddToggle("On", t.Enabled, v => { Report(Game.SetItemTag(o, tag.Tag, "flag", "", v, out var e), e, null); RunNextFrame(BuildItemData); });
                    if (!unsafeOn) { b.Last.SetInteractable(false); b.WithTooltip("Turning tags on or off needs unsafe value edits."); }
                }
                else
                {
                    if (!tagEdits.ContainsKey(t.Tag)) tagEdits[t.Tag] = t.Value;
                    b.AddInput(t.Kind, tagEdits[t.Tag], v => tagEdits[tag.Tag] = v ?? "", null, v => tagEdits[tag.Tag] = v ?? "")
                     .AddButton("Set", () => { Report(Game.SetItemTag(o, tag.Tag, tag.Kind, tagEdits[tag.Tag], true, out var e), e, null); RunNextFrame(BuildItemData); });
                }
                b.End();
            }

            b.AddHeader("Add a value");
            b.AddLabel(unsafeOn
                ? "Name ending in _INT, _LONG, _FLOAT, _DOUBLE, _BOOL or _STRING sets that kind; any other name is an on/off tag."
                : "Adding values the item doesn't have needs unsafe value edits (Settings).");
            b.BeginRow()
                .AddInput("TAG_NAME_INT", newTag, v => newTag = v ?? "", null, v => newTag = v ?? "")
                .AddInput("value", newTagValue, v => newTagValue = v ?? "", null, v => newTagValue = v ?? "")
                .AddButton("Add", () =>
                {
                    string kind = ItemDetailsEditor.KindOf((newTag ?? "").Trim(), null);
                    Report(Game.SetItemTag(o, newTag, kind, newTagValue, true, out var e), e, null);
                    RunNextFrame(BuildItemData);
                });
            if (!unsafeOn) b.Last.SetInteractable(false);
            b.End();

            b.End()
             .AddLabel("Some values are kept in step by the game (for example a battery's charge against its maximum). Going past what the item supports can make it act oddly; load an earlier day to undo.")
             .Show();
        }

        private static void SetCond(int index, string realId, string shownId)
        {
            if (dataItem == null) return;
            Report(Game.SetItemCondition(dataItem, index, realId, shownId, out var e), e, null);
            condReal.Remove(index); condShown.Remove(index);
            RunNextFrame(BuildItemData);
        }
    }
}
