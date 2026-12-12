using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NamelessToolkit.Game;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// "Your items": every stack the player owns, wherever it is, with Edit, Duplicate, Delete and Delete all. Each delete
    /// opens a confirmation that names the item, how many, where it is and what goes with it.
    /// </summary>
    internal static partial class EditorWindow
    {
        private const string OwnedId = ModEntry.ModId + ".owned";
        private const string DeleteConfirmId = ModEntry.ModId + ".delete_confirm";
        private const string EditItemId = ModEntry.ModId + ".edit_item";
        private const int OwnedPerPage = 40;

        private static string ownedFilter = "";
        private static string ownedBuyTag = "";
        private static int ownedPage;

        // Edit window state.
        private static OwnedItemInfo editing;
        private static string editName, editCount, editValue, editHeat;
        private static bool editStolen;

        private static void OpenOwned()
        {
            if (!Game.InRun) return;
            var all = Game.ListOwnedItems(null);
            var buy = BuyFilterChoices(out var buyKeys);
            if (!buyKeys.Contains(ownedBuyTag)) ownedBuyTag = "";
            var shown = all.Where(o => ownedBuyTag.Length == 0
                    || (ownedBuyTag == CustomerKey ? o.CustomerWants : o.BuyTags != null && o.BuyTags.Contains(ownedBuyTag)))
                .Where(o => ownedFilter.Length == 0
                    || (o.Id ?? "").IndexOf(ownedFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || (o.Name ?? "").IndexOf(ownedFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || (o.Location ?? "").IndexOf(ownedFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Location, StringComparer.Ordinal)
                .ToList();
            int pages = Math.Max(1, (shown.Count + OwnedPerPage - 1) / OwnedPerPage);
            ownedPage = Math.Max(0, Math.Min(ownedPage, pages - 1));

            var b = Win(OwnedId, "Your items")
                .Sized(OwnedId, 860, 860).SetDraggable(true).SetCloseOnEscape(true)
                .BeginRow()
                    .AddInput("Filter by id, name or place", ownedFilter, OnEnter(v => ownedFilter = v ?? "", () => { ownedPage = 0; OpenOwned(); }))
                    .AddButton("Search", () => { ownedPage = 0; OpenOwned(); })
                    .AddButton("Refresh", OpenOwned)
                .End()
                .BeginRow()
                    .AddLabel("Customers buy")
                    .AddDropdown(buy, Math.Max(0, buyKeys.IndexOf(ownedBuyTag)), k => { ownedBuyTag = buyKeys[k]; ownedPage = 0; OpenOwned(); })
                    .WithTooltip("Only items with this buying tag. \"What the customer at the counter buys\" uses the game's own check, so it also leaves out what that customer refuses.")
                .End()
                ;
            if (ownedBuyTag == CustomerKey) CustomerLine(b, Game.GetCustomerBuying(false), OpenOwned);
            b.AddLabel(shown.Count + " of " + all.Count + " stacks you own, including items inside containers. Delete all removes every stack of that item.")
                .BeginScrollFlexible(400);

            foreach (var o in shown.Skip(ownedPage * OwnedPerPage).Take(OwnedPerPage))
            {
                var item = o;
                string where = o.Location + (o.Container != null ? ", in " + o.Container : "");
                string tip = o.Name + "\n" + o.Id + "\nWhere: " + where
                    + "\nCount: " + o.Count + " (this stack holds up to " + o.MaxCount + " here)"
                    + "\nValue of one: " + o.UnitValue.ToString("N0", CultureInfo.InvariantCulture)
                    + (o.Stolen ? "\nStolen, heat " + o.Heat + "%" : "")
                    + (o.ContainedItems > 0 ? "\nHolds " + o.ContainedItems + " items, deleted with it" : "")
                    + BuyTagsLine(o.BuyTags);
                b.BeginRow();
                UnityEngine.Sprite sprite = Game.GetItemSprite(o.Id);
                if (sprite != null) b.AddImage(sprite, 40f, 40f).WithTooltip(tip);
                else b.AddSpace(40f);
                b.AddLabel(o.Name + (o.Count > 1 ? " x" + o.Count : "") + "  (" + where + ")").WithTooltip(tip)
                 .AddFlexibleSpace()
                 .AddButton("Edit", () => OpenEditItem(item))
                 .AddButton("All data", () => OpenItemData(item))
                 .AddButton("Duplicate", () => DuplicateOne(item))
                 .WithTooltip("Make an exact copy: count, condition, genuine or counterfeit, contents, serials and everything inside. It goes in the same place, or your bag when there is no room.")
                 .AddButton("Delete", () => ConfirmDeleteOne(item))
                 .AddButton("Delete all", () => ConfirmDeleteAll(item.Id, item.Name))
                 .End();
            }
            if (shown.Count == 0) b.AddWarning(all.Count == 0 ? "You own no items right now." : "No items match.");
            b.End()
             .BeginRow()
                .AddButton("Previous", () => { ownedPage--; OpenOwned(); })
                .AddLabel("Page " + (ownedPage + 1) + " of " + pages)
                .AddButton("Next", () => { ownedPage++; OpenOwned(); })
             .End()
             .Show();
        }

        // ---------------- Duplicate ----------------

        private static void DuplicateOne(OwnedItemInfo o)
        {
            bool ok = Game.DuplicateOwnedItem(o, 1, out var note, out var error);
            if (ok) ModEntry.Log.Log(note);
            if (!string.IsNullOrEmpty(error)) ModEntry.Log.Warning(error);
            if (IsOpen(OwnedId)) OpenOwned();
        }

        // ---------------- Delete ----------------

        private static void ConfirmDeleteOne(OwnedItemInfo o)
        {
            string where = o.Location + (o.Container != null ? ", inside " + o.Container : "");
            var b = Win(DeleteConfirmId, "Delete this item?")
                .Sized(DeleteConfirmId, 600, 470).Center().SetCloseOnEscape(true)
                .AddHeader("Delete " + o.Name + (o.Count > 1 ? " (stack of " + o.Count + ")" : "") + "?")
                .AddLabel("Only this one stack goes: " + o.Count + (o.Count == 1 ? " unit" : " units") + " of " + o.Id + ", in " + where + ". Other stacks of it stay.");
            if (o.ContainedItems > 0)
                b.AddWarning("It holds " + o.ContainedItems + (o.ContainedItems == 1 ? " item" : " items") + ". They are deleted with it. Move them out first to keep them.");
            if (o.OnFrontCounter)
                b.AddWarning("It is on the front counter, so it may be part of a deal in progress.");
            b.AddLabel("There is no undo. To get it back, load one of this run's earlier saved days from the Load menu, or spawn a new one from Items.")
             .BeginRow()
                .AddButton("Delete this stack", () =>
                {
                    CustomUIManager.Instance.CloseWindow(DeleteConfirmId);
                    Report(Game.DeleteOwnedItem(o, out var e), e, null);
                    if (IsOpen(OwnedId)) OpenOwned();
                })
                .AddButton("Cancel", () => CustomUIManager.Instance.CloseWindow(DeleteConfirmId))
             .End()
             .Show();
        }

        private static void ConfirmDeleteAll(string itemId, string name)
        {
            var stacks = Game.ListOwnedItems(itemId);
            int units = stacks.Sum(s => s.Count);
            int inside = stacks.Sum(s => s.ContainedItems);
            var places = stacks.GroupBy(s => s.Location).Select(g => g.Key + " (" + g.Count() + ")").ToList();
            var b = Win(DeleteConfirmId, "Delete every one?")
                .Sized(DeleteConfirmId, 620, 520).Center().SetCloseOnEscape(true)
                .AddHeader("Delete all " + name + "?");
            if (stacks.Count == 0)
            {
                b.AddLabel("You own none right now.")
                 .AddButton("Close", () => CustomUIManager.Instance.CloseWindow(DeleteConfirmId)).Show();
                return;
            }
            b.AddLabel("This deletes every " + itemId + " you own: " + stacks.Count + (stacks.Count == 1 ? " stack, " : " stacks, ")
                    + units + (units == 1 ? " unit" : " units") + " in all.")
             .AddLabel("Where they are: " + string.Join(", ", places) + ".");
            if (inside > 0)
                b.AddWarning("They hold " + inside + (inside == 1 ? " other item" : " other items") + ", which are deleted with them.");
            if (stacks.Any(s => s.OnFrontCounter))
                b.AddWarning("Some are on the front counter, so they may be part of a deal in progress.");
            b.AddLabel("Items for sale in the store that you don't own yet, and items a customer is carrying, are not touched. There is no undo; load one of this run's earlier saved days to get them back.")
             .BeginRow()
                .AddButton("Delete all " + stacks.Count, () =>
                {
                    CustomUIManager.Instance.CloseWindow(DeleteConfirmId);
                    Report(Game.DeleteAllOwned(itemId, out int n, out var e), e, null);
                    if (IsOpen(OwnedId)) OpenOwned();
                })
                .AddButton("Cancel", () => CustomUIManager.Instance.CloseWindow(DeleteConfirmId))
             .End()
             .Show();
        }

        // ---------------- Edit ----------------

        private static void OpenEditItem(OwnedItemInfo o)
        {
            editing = o;
            editName = o.CustomName ?? "";
            editCount = o.Count.ToString(CultureInfo.InvariantCulture);
            editValue = o.UnitValue.ToString(CultureInfo.InvariantCulture);
            editHeat = o.Heat.ToString(CultureInfo.InvariantCulture);
            editStolen = o.Stolen;
            BuildEditItem();
        }

        private static void BuildEditItem()
        {
            var o = editing;
            if (o == null) return;
            bool unsafeOn = UnsafeEdits.Active;
            string where = o.Location + (o.Container != null ? ", in " + o.Container : "");
            Win(EditItemId, "Edit item")
                .Sized(EditItemId, 620, 700).SetDraggable(true).SetCloseOnEscape(true)
                .AddHeader(o.Name)
                .AddLabel(o.Id + ", " + where + ".")
                .AddLabel("Name shown in the game (leave empty for the normal name)")
                .AddInput(o.Name, editName, v => editName = v ?? "", null, v => editName = v ?? "")
                .AddLabel(unsafeOn
                    ? "Count (unsafe edits are on: no upper limit; a stack past " + o.MaxCount + " may not fit its slot)"
                    : "Count, 1 to " + o.MaxCount + " (the most this stack holds here)")
                .AddInput("Count", editCount, v => editCount = v ?? "", null, v => editCount = v ?? "")
                .AddLabel(unsafeOn
                    ? "Base value of one unit (unsafe edits are on: any whole number)"
                    : "Base value of one unit, 0 to " + GameBridge.ItemValueSafeMax.ToString("N0", CultureInfo.InvariantCulture) + ". The price customers see also depends on the market and your markup.")
                .AddInput("Value", editValue, v => editValue = v ?? "", null, v => editValue = v ?? "")
                .AddToggle("Stolen", editStolen, v => editStolen = v)
                .AddLabel("Heat, 0 to 100: the chance an inspector finds it. Leave 0 to let the game pick from the item's value.")
                .AddInput("Heat", editHeat, v => editHeat = v ?? "", null, v => editHeat = v ?? "")
                .AddButton("All data: genuine or counterfeit, condition, charge, stats", () => OpenItemData(o))
                .BeginRow()
                    .AddButton("Save", SaveEditItem)
                    .AddButton("Cancel", () => CustomUIManager.Instance.CloseWindow(EditItemId))
                .End()
                .Show();
        }

        private static void SaveEditItem()
        {
            var o = editing;
            if (o == null) return;
            var edit = new OwnedItemEdit();
            string name = (editName ?? "").Trim();
            if (name != (o.CustomName ?? "")) edit.CustomName = name;
            if (!int.TryParse((editCount ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
            { ModEntry.Log.Warning("Count must be a whole number."); return; }
            if (count != o.Count) edit.Count = count;
            if (!long.TryParse((editValue ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
            { ModEntry.Log.Warning("Value must be a whole number."); return; }
            if (value != o.UnitValue) edit.UnitValue = value;
            if (!int.TryParse((editHeat ?? "0").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int heat))
            { ModEntry.Log.Warning("Heat must be a whole number."); return; }
            if (editStolen != o.Stolen) edit.Stolen = editStolen;
            if (editStolen && heat != o.Heat) edit.Heat = heat;

            if (!Game.EditOwnedItem(o, edit, out var e)) { ModEntry.Log.Warning(e); return; }
            CustomUIManager.Instance.CloseWindow(EditItemId);
            editing = null;
            if (IsOpen(OwnedId)) OpenOwned();
        }
    }
}
