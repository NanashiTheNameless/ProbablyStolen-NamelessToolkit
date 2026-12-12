using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NamelessToolkit.Game;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// The in-game editor, built with the game's own CustomUIManager widgets.
    /// A small main window opens one window per area. Each area window rebuilds only itself, because
    /// CustomUIManager.Window with an existing id closes and recreates it (a single tabbed window would
    /// jump back to its first tab on every rebuild). Every list is read from IGameBridge when a window is
    /// built, so new items, customers, factions and events appear without a mod update.
    /// </summary>
    internal static partial class EditorWindow
    {
        private const string MainId = ModEntry.ModId + ".main";
        private const string ItemsId = ModEntry.ModId + ".items";
        private const string MoneyId = ModEntry.ModId + ".money";
        private const string EncountersId = ModEntry.ModId + ".encounters";
        private const string DataId = ModEntry.ModId + ".data";
        private const string PerksId = ModEntry.ModId + ".perks";
        private const string ConfirmId = ModEntry.ModId + ".confirm";
        private const string UnsafeConfirmId = ModEntry.ModId + ".unsafe_confirm";
        private const string MaxStorageId = ModEntry.ModId + ".max_storage";
        // In a run: the "paper" layer, like the game's own item windows (Mind Reprogrammer, appraisal list),
        // so the windows float over the store without dimming it or blocking clicks. Elsewhere: the "menu" layer
        // of the main menu, or the manager's own overlay when a scene has no menu layer.
        internal static string Layer =>
            StoreUIManager.Instance != null ? CustomUIManager.LAYER_PAPER
            : CustomUIManager.HasLayer(CustomUIManager.LAYER_MENU) ? CustomUIManager.LAYER_MENU
            : CustomUIManager.LAYER_OVERLAY;

        private static readonly string[] AllIds = { MainId, ItemsId, MoneyId, EncountersId, PerksId, DataId, ConfirmId, UnsafeConfirmId, SettingsId, MaxStorageId,
            OwnedId, DeleteConfirmId, EditItemId, FeaturesId, FeaturesConfirmId, ItemDataId };

        private const int GridColumns = 5;
        private const int ItemsPerPage = 30; // six rows of five
        private static float CellWidth => 156f * TextSize.Scale;
        private static float CellHeight => 140f + 66f * TextSize.Scale;
        private const int NameLineChars = 13; // characters per name line that fit a cell at 100%
        private const int NameLines = 3;
        private static readonly int[] CountChoices = { 1, 5, 10, 50, 100 };

        // Window state kept across rebuilds.
        private static string itemFilter = "";
        private static string itemGroup = "All";
        private static int itemPage;
        private static int spawnCount = 1;
        private static ItemDestination destination = ItemDestination.Inventory;
        // In the order of ItemDestination.
        private static readonly string[] DestinationNames = { "Bag", "Front counter", "Back counter", "Display case", "Night bag" };
        private static string creditsText = "1000";
        private static string customerFilter = "";
        private static string eventDaysText = "0";
        private static string perkFilter = "";
        private static readonly string[] PerkKinds = { "All perks", "Good perks", "Bad perks", "Neutral perks" };
        private static string perkKind = "All perks";
        private static readonly Dictionary<string, string> repInputs = new Dictionary<string, string>();

        private static IGameBridge Game => ModEntry.Game;

        public static void Toggle()
        {
            var w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(MainId) : null;
            if (w != null && w.IsAlive) { CloseAll(); return; }
            Open();
        }

        public static void CloseAll()
        {
            if (CustomUIManager.Instance == null) return;
            foreach (string id in AllIds) CustomUIManager.Instance.CloseWindow(id);
            foreach (string id in ToolkitApi.WindowIds) CustomUIManager.Instance.CloseWindow(id);
        }

        public static void Open()
        {
            if (CustomUIManager.Instance == null) { ModEntry.Log.Warning("The game's UI isn't ready, so the toolkit can't open yet."); return; }
            // The toolkit menu is only for a loaded save. Before that, its settings open from the gear on the
            // Mods screen or All settings in Options.
            if (!Game.InRun) { ModEntry.Log.Log("Load a save to open the toolkit menu. Its settings are in the gear on the Mods screen."); return; }

            var b = Win(MainId, "Nameless Toolkit")
                .Sized(MainId, 440, 560).SetDraggable(true).SetCloseOnEscape(true);
            RunButton(b, "Items", OpenItems);
            RunButton(b, "Your items: edit and delete", OpenOwned);
            RunButton(b, "Credits and reputation", OpenMoney);
            RunButton(b, "Customers and night events", OpenEncounters);
            RunButton(b, "Perks", OpenPerks);
            RunButton(b, "Unlock features", OpenFeatures);
            RunButton(b, "Game data", OpenData);
            foreach (var extra in ToolkitApi.MenuButtons)
            {
                var add = extra;
                b.AddButton(add.Label, () => { try { add.Open(); } catch (Exception e) { ModEntry.Log.Warning(add.Label + " failed to open: " + e.Message); } });
            }
            b.AddButton("Settings", OpenSettings)
             .AddSeparator();
            if (UnsafeEdits.Enabled) b.AddWarning("Unsafe value edits are on until you restart the game. Turn them off in Settings.");
            if (ModEntry.Config == null || ModEntry.Config.ShowHotkeyHint.Value)
                b.AddLabel("Open with " + (ModEntry.Hotkey == UnityEngine.KeyCode.None ? "the Open editor button in Options" : ModEntry.HotkeyName()) + ".");
            b.AddButton("Close all", CloseAll).Show();
        }

        private static void RunButton(CustomUIBuilder b, string label, Action open) => b.AddButton(label, open);

        // ---------------- Unsafe value edits ----------------

        internal static void OnUnsafeToggled(bool on)
        {
            if (!on)
            {
                UnsafeEdits.Disable();
                ModEntry.Log.Log("Unsafe value edits are off. Safe ranges apply again.");
                RefreshOpenWindows();
                return;
            }
            if (UnsafeEdits.Enabled) return;
            RefreshOpenWindows(); // puts the toggle back to off until the player confirms
            ShowUnsafeConfirm();
        }

        private static void ShowUnsafeConfirm()
        {
            int days = UnsafeEdits.SavedDaysPerRun;
            Win(UnsafeConfirmId, "Allow potentially unsafe value edits?")
                .Sized(UnsafeConfirmId, 560, 440).Center().SetCloseOnEscape(true)
                .AddWarning("This lets the editor windows set values past the mod's safe ranges, up to what each value's type can hold.")
                .AddLabel("The game was not built for these values. What can go wrong:")
                .AddLabel("- A number at its type's limit can wrap around when the game adds to it. For example, credits set to 2,147,483,647 become a large negative number after the next sale or day of income.")
                .AddLabel("- Extreme values can break events, perks, prices, the store screens or the save itself, and the damage may only show days later.")
                .AddLabel("- Reputation past -200 or 200 is pulled back to that limit the next time the game changes that faction.")
                .AddLabel("- Perks can be combined past the 3 perk points and the slot count, incompatible perks can be taken together, and reputation perks can be forced on. The game was never tested with those combinations.")
                .AddLabel("The AI helper keeps the safe ranges either way. Read-only values stay read-only. This turns itself off when you restart the game.")
                .AddLabel("Your save file only changes when the game next saves. The game keeps the last "
                    + (days > 0 ? days.ToString(CultureInfo.InvariantCulture) : "few")
                    + " saved days of this run, which you can load from the Load menu if something breaks. You can raise that to 10 in Options, \"Saved days per run\".")
                .BeginRow()
                    .AddButton("Allow unsafe edits", ConfirmUnsafe)
                    .AddButton("Cancel", () => CustomUIManager.Instance.CloseWindow(UnsafeConfirmId))
                .End()
                .Show();
        }

        private static void ConfirmUnsafe()
        {
            CustomUIManager.Instance.CloseWindow(UnsafeConfirmId);
            UnsafeEdits.Enable();
            ModEntry.Log.Warning("Unsafe value edits are on until you restart the game or untick the box.");
            RefreshOpenWindows();
        }

        internal static void RefreshOpenWindows()
        {
            if (IsOpen(MainId)) Open();
            if (IsOpen(SettingsId)) OpenSettings();
            if (IsOpen(MoneyId)) OpenMoney();
            if (IsOpen(EncountersId)) OpenEncounters();
            if (IsOpen(PerksId)) OpenPerks();
            if (IsOpen(DataId)) OpenData();
            if (IsOpen(OwnedId)) OpenOwned();
            ToolkitApi.RaiseRefresh();
            if (IsOpen(EditItemId)) BuildEditItem();
            if (IsOpen(FeaturesId)) OpenFeatures();
            if (IsOpen(ItemDataId)) BuildItemData();
        }

        internal static bool IsOpen(string id)
        {
            var w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(id) : null;
            return w != null && w.IsAlive;
        }

        // ---------------- Items ----------------

        private static void OpenItems()
        {
            if (!Game.InRun) return;
            var all = Game.ListItems();
            var groups = new List<string> { "All" };
            groups.AddRange(all.Select(i => i.Type).Where(t => !string.IsNullOrEmpty(t)).Distinct().OrderBy(t => t, StringComparer.OrdinalIgnoreCase));
            if (!groups.Contains(itemGroup)) itemGroup = "All";

            var buy = BuyFilterChoices(out var buyKeys);
            if (!buyKeys.Contains(itemBuyTag)) itemBuyTag = "";
            CustomerBuying customer = itemBuyTag == CustomerKey ? Game.GetCustomerBuying(true) : null;
            if (itemBuyTag.Length > 0 && itemBuyTag != CustomerKey)
            {
                Game.DescribeAllItems(); // reads every item's tags once; cached after that
                all = Game.ListItems();
            }
            var shown = all.Where(i => itemGroup == "All" || i.Type == itemGroup).Where(MatchItem)
                .Where(i => itemBuyTag.Length == 0
                    || (itemBuyTag == CustomerKey ? customer != null && customer.Matches(i) : i.BuyTags != null && i.BuyTags.Contains(itemBuyTag)))
                .ToList();
            int pages = Math.Max(1, (shown.Count + ItemsPerPage - 1) / ItemsPerPage);
            itemPage = Math.Max(0, Math.Min(itemPage, pages - 1));

            var b = Win(ItemsId, "Items")
                .Sized(ItemsId, GridColumns * (CellWidth + 6f) + 90f, 900).SetDraggable(true).SetCloseOnEscape(true)
                .BeginRow()
                    .AddInput("Filter by id or name", itemFilter, OnEnter(v => itemFilter = v ?? "", () => { itemPage = 0; OpenItems(); }))
                    .AddButton("Search", () => { itemPage = 0; OpenItems(); })
                    .AddDropdown(groups, groups.IndexOf(itemGroup), k => { itemGroup = groups[k]; itemPage = 0; OpenItems(); })
                .End()
                .BeginRow()
                    .AddLabel("Customers buy")
                    .AddDropdown(buy, Math.Max(0, buyKeys.IndexOf(itemBuyTag)), k => { itemBuyTag = buyKeys[k]; itemPage = 0; OpenItems(); })
                    .WithTooltip("Only items with this buying tag, the tags customers ask for. The customer choice runs the game's own check on every item, so it also leaves out what that customer refuses. The first time for each tag or customer it reads every item, which can take a moment.")
                .End()
                .BeginRow()
                    .AddLabel("Count")
                    .AddDropdown(CountChoices.Select(c => c.ToString(CultureInfo.InvariantCulture)).ToList(),
                        Math.Max(0, Array.IndexOf(CountChoices, spawnCount)), k => spawnCount = CountChoices[k])
                    .AddLabel("Put in")
                    .AddDropdown(DestinationNames.ToList(), (int)destination, k => destination = (ItemDestination)k)
                .End();

            var fills = Game.ListFillChoices();
            var fillNames = new List<string> { "As the game makes them" };
            fillNames.AddRange(fills.Select(f => f.Name));
            spawnFill = Math.Max(0, Math.Min(spawnFill, fillNames.Count - 1));
            b.BeginRow()
                .AddLabel("Make")
                .AddDropdown(AuthenticityNames.ToList(), (int)spawnAuth, k => spawnAuth = (SpawnAuthenticity)k)
                .WithTooltip("For items that can be genuine or counterfeit, like cigarettes, stamps and injectors. Other items spawn as normal.")
            .End()
            .BeginRow()
                .AddLabel("Fill containers with")
                .AddDropdown(fillNames, spawnFill, k => spawnFill = k)
                .WithTooltip("Bottles, jugs and other containers come filled with this. Other items spawn as normal.")
                .AddDropdown(ItemFiller.WaterLabels.ToList(), spawnLabel, k => spawnLabel = k)
                .WithTooltip("A fake label makes filled containers show as a better water grade until someone tests them, like the game's own scam water.")
            .End();

            if (itemBuyTag == CustomerKey) CustomerLine(b, customer, OpenItems);

            b.BeginRow().AddButton("Maxed storage", OpenMaxedStorage)
             .WithTooltip("The largest of each bay and bag, storage bays with every expansion kit fitted.")
             .AddButton("Your items", OpenOwned)
             .WithTooltip("Every item you own, with Edit, Delete and Delete all.").End();

            b.AddLabel(shown.Count + " of " + all.Count + " items. The filter matches names on pages already shown.")
             .BeginScrollFlexible(320)
             .BeginGrid(GridColumns, CellWidth, CellHeight, 6f);

            foreach (var it in shown.Skip(itemPage * ItemsPerPage).Take(ItemsPerPage))
            {
                ItemInfo d = Game.DescribeItem(it.Id) ?? it;
                string idCopy = it.Id;
                string tip = (d.Name ?? it.Id) + "\n" + it.Id + "\nGroup: " + it.Type
                    + "\nBase value: " + d.BaseValue.ToString("N0", CultureInfo.InvariantCulture)
                    + (string.IsNullOrEmpty(d.SourceModId) ? "" : "\nFrom mod: " + d.SourceModId)
                    + BuyTagsLine(d.BuyTags);
                ItemCell(b, it.Id, d.Name ?? it.Id, tip, "Spawn", () => SpawnWithOptions(idCopy));
            }
            b.End();
            if (shown.Count == 0) b.AddWarning("No items match.");
            b.End()
             .BeginRow()
                .AddButton("Previous", () => { itemPage--; OpenItems(); })
                .AddLabel("Page " + (itemPage + 1) + " of " + pages)
                .AddButton("Next", () => { itemPage++; OpenItems(); })
             .End()
             .Show();
        }

        private static readonly string[] AuthenticityNames = { "As the game makes it", "Genuine", "Counterfeit", "Counterfeit passing as genuine" };
        private static SpawnAuthenticity spawnAuth = SpawnAuthenticity.AsMade;
        private static int spawnFill, spawnLabel;

        /// <summary>Spawns with the Make, Fill and label choices, and says what any item couldn't take.</summary>
        private static void SpawnWithOptions(string id)
        {
            var fills = Game.ListFillChoices();
            var opts = new SpawnOptions
            {
                Authenticity = spawnAuth,
                FillKey = spawnFill > 0 && spawnFill - 1 < fills.Count ? fills[spawnFill - 1].Key : null,
                WaterLabel = spawnLabel,
            };
            bool ok = Game.SpawnItem(id, spawnCount, destination, opts, out string note, out string e);
            string done = "Spawned " + spawnCount + " x " + id + "." + (note != null ? " For " + id + ", " + note : "");
            if (ok && note != null) ModEntry.Log.Warning(done);
            else Report(ok, e, done);
        }

        /// <summary>
        /// The largest of each bay and bag, in its own window so the item grid keeps its room. Storage bays come
        /// with every expansion kit fitted; smuggler bays and backpacks have no upgrade in the game.
        /// </summary>
        private static void OpenMaxedStorage()
        {
            if (!Game.InRun) return;
            const int cols = 3;
            var bays = Game.ListUpgradeableStorage();
            var b = Win(MaxStorageId, "Maxed storage")
                .Sized(MaxStorageId, cols * (CellWidth + 6f) + 70f, Math.Max(1, (bays.Count + cols - 1) / cols) * (CellHeight + 6f) + 260f).SetDraggable(true).SetCloseOnEscape(true)
                .AddLabel("Largest of each bay and bag. Storage bays have every expansion kit fitted (5 tabs). Uses Put in from Items; ignores Count.")
                .BeginGrid(cols, CellWidth, CellHeight, 6f);
            foreach (string bayId in bays)
            {
                string idCopy = bayId;
                ItemInfo d = Game.DescribeItem(bayId);
                bool takesKits = bayId.StartsWith("storage_bay", StringComparison.Ordinal);
                string tip = (d?.Name ?? bayId) + "\n" + bayId + "\n"
                    + (takesKits ? "Spawns one with every expansion kit already fitted (5 tabs)."
                       : bayId == "hypertech_bay" ? "The biggest bay in the game: 2 tabs of 16x30. The game has no upgrade for it."
                       : "The largest one. The game has no upgrade for it.");
                ItemCell(b, bayId, d?.Name ?? bayId, tip, "Max",
                    () => Report(Game.SpawnMaxedStorage(idCopy, destination, out var e), e, "Spawned a maxed " + idCopy + "."));
            }
            b.End();
            if (bays.Count == 0) b.AddWarning("None of these items exist in this game version.");
            b.Show();
        }

        /// <summary>One inventory-style cell: the item's sprite, its name on at most three short lines, a button.</summary>
        private static void ItemCell(CustomUIBuilder b, string id, string name, string tip, string buttonText, Action onClick)
        {
            b.BeginColumn(2f, UnityEngine.TextAnchor.UpperCenter);
            UnityEngine.Sprite sprite = Game.GetItemSprite(id);
            if (sprite != null) b.AddImage(sprite, 64f, 64f).WithTooltip(tip);
            else b.AddSpace(64f);
            b.AddLabel(WrapName(name)).WithTooltip(tip);
            b.Last.SetPreferredSize(CellWidth - 4f, 70f * TextSize.Scale);
            b.AddButton(buttonText, onClick).WithTooltip(tip);
            b.End();
        }

        /// <summary>
        /// Breaks a name into at most NameLines lines of NameLineChars characters, at spaces where it can. What does not
        /// fit is left out; the tooltip has the full name.
        /// </summary>
        internal static string WrapName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var lines = new List<string>();
            string line = "";
            foreach (string raw in name.Split(' '))
            {
                string word = raw;
                while (word.Length > 0)
                {
                    string join = line.Length == 0 ? word : line + " " + word;
                    if (join.Length <= NameLineChars) { line = join; word = ""; continue; }
                    if (line.Length > 0) { lines.Add(line); line = ""; }
                    else { lines.Add(word.Substring(0, NameLineChars)); word = word.Substring(NameLineChars); }
                    if (lines.Count == NameLines) return string.Join("\n", lines);
                }
            }
            if (line.Length > 0) lines.Add(line);
            if (lines.Count > NameLines) lines.RemoveRange(NameLines, lines.Count - NameLines);
            return string.Join("\n", lines);
        }

        private const string CustomerKey = "@customer";
        private static string itemBuyTag = "";

        /// <summary>The buying tag filter: any, what the customer at the counter buys, then every tag by the game's name.</summary>
        private static List<string> BuyFilterChoices(out List<string> keys)
        {
            keys = new List<string> { "", CustomerKey };
            var names = new List<string> { "Any buying tag", "What the customer at the counter buys" };
            foreach (var t in Game.ListBuyingTags()) { keys.Add(t.Key); names.Add(t.Value); }
            return names;
        }

        /// <summary>Says who is at the counter and what they buy, with a button to look again when the customer changes.</summary>
        private static void CustomerLine(CustomUIBuilder b, CustomerBuying c, Action refresh)
        {
            string text;
            if (c == null) text = "No customer at the counter right now.";
            else if (!c.IsBuying) text = c.Name + " is " + c.Intent + ", not buying, so nothing matches.";
            else
            {
                var wants = new List<string>();
                if (c.Everything) wants.Add("anything");
                if (c.EverythingButContraband) wants.Add("anything but contraband");
                wants.AddRange(c.Tags.Select(TagName));
                if (c.ItemIds.Count > 0) wants.Add(c.ItemIds.Count + " particular item" + (c.ItemIds.Count == 1 ? "" : "s"));
                text = c.Name + " buys " + (wants.Count > 0 ? string.Join(", ", wants) : "by their own rule") + ".";
            }
            b.BeginRow().AddLabel(text).AddFlexibleSpace()
             .AddButton("Check again", refresh).WithTooltip("Customers come and go while this window is open. This looks at whoever is at the counter now.")
             .End();
        }

        private static string TagName(string tag)
        {
            if (buyTagNames == null || buyTagNames.Count == 0) buyTagNames = Game.ListBuyingTags().ToDictionary(p => p.Key, p => p.Value);
            return buyTagNames.TryGetValue(tag, out var n) ? n : tag;
        }

        private static Dictionary<string, string> buyTagNames;

        private static string BuyTagsLine(List<string> tags)
        {
            if (tags == null || tags.Count == 0) return "";
            if (buyTagNames == null || buyTagNames.Count == 0) buyTagNames = Game.ListBuyingTags().ToDictionary(p => p.Key, p => p.Value);
            return "\nCustomers buying: " + string.Join(", ", tags.Select(t => buyTagNames.TryGetValue(t, out var n) ? n : t));
        }

        private static bool MatchItem(ItemInfo i) =>
            itemFilter.Length == 0
            || (i.Id ?? "").IndexOf(itemFilter, StringComparison.OrdinalIgnoreCase) >= 0
            || (i.Name ?? "").IndexOf(itemFilter, StringComparison.OrdinalIgnoreCase) >= 0;

        // ---------------- Credits and reputation ----------------

        private static void OpenMoney()
        {
            if (!Game.InRun) return;
            var b = Win(MoneyId, "Credits and reputation")
                .Sized(MoneyId, 480, 520).SetDraggable(true).SetCloseOnEscape(true)
                .AddHeader("Credits")
                .AddLabel(CreditsLabel(), "credits_label")
                .BeginRow()
                    .AddInput("Amount", creditsText, v => creditsText = v ?? "")
                    .AddButton("Add", () => ApplyCredits(add: true))
                    .AddButton("Set to", () => ApplyCredits(add: false))
                .End()
                .AddLabel(UnsafeEdits.Active
                    ? "Unsafe edits are on: any whole number from -2,147,483,648 to 2,147,483,647."
                    : "Safe range: 0 to 1,000,000,000.")
                .AddHeader(UnsafeEdits.Active ? "Reputation (unsafe: type an exact value past -200 or 200)" : "Reputation (-200 to 200)")
                .BeginScrollFlexible(260);

            var factions = Game.ListFactions();
            if (factions.Count == 0) b.AddWarning("The game reports no factions yet.");
            foreach (var f in factions)
            {
                string fid = f.Id;
                string labelId = "rep_" + fid;
                b.AddLabel(f.Name + ": " + f.Value, labelId)
                 .AddSlider(GameBridge.ReputationMin, GameBridge.ReputationMax,
                     Math.Max(GameBridge.ReputationMin, Math.Min(GameBridge.ReputationMax, f.Value)), v =>
                 {
                     if (Game.SetReputation(fid, (int)v, out var e)) SetText(MoneyId, labelId, f.Name + ": " + (int)v);
                     else ModEntry.Log.Warning(e);
                 }, wholeNumbers: true);
                if (UnsafeEdits.Active)
                {
                    string fname = f.Name;
                    b.BeginRow()
                        .AddInput("Exact value", repInputs.TryGetValue(fid, out var t) ? t : f.Value.ToString(CultureInfo.InvariantCulture), v => repInputs[fid] = v ?? "")
                        .AddButton("Set", () =>
                        {
                            if (!repInputs.TryGetValue(fid, out var txt) || !int.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                            { ModEntry.Log.Warning("Type a whole number between -2,147,483,648 and 2,147,483,647."); return; }
                            if (Game.SetReputation(fid, n, out var e)) SetText(MoneyId, labelId, fname + ": " + n);
                            else ModEntry.Log.Warning(e);
                        })
                    .End();
                }
            }
            b.End()
             .BeginRow()
                .AddButton("All to max", () => SetAllReputation(GameBridge.ReputationMax))
                .AddButton("All to 0", () => SetAllReputation(0))
                .AddButton("All to min", () => SetAllReputation(GameBridge.ReputationMin))
             .End()
             .Show();
        }

        private static string CreditsLabel() => "Current: " + Game.GetCredits().ToString("N0", CultureInfo.InvariantCulture);

        private static void ApplyCredits(bool add)
        {
            if (!long.TryParse(creditsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
            { ModEntry.Log.Warning("Type a whole number."); return; }
            string error;
            bool ok = add ? Game.AddCredits(n, out error) : Game.SetCredits(n, out error);
            if (!ok) ModEntry.Log.Warning(error);
            SetText(MoneyId, "credits_label", CreditsLabel());
        }

        private static void SetAllReputation(int value)
        {
            foreach (var f in Game.ListFactions())
                if (!Game.SetReputation(f.Id, value, out var e)) ModEntry.Log.Warning(e);
            OpenMoney();
        }

        // ---------------- Customers and night events ----------------

        private static void OpenEncounters()
        {
            if (!Game.InRun) return;
            var customers = Game.ListCustomers()
                .Where(c => customerFilter.Length == 0
                    || c.Id.IndexOf(customerFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || (c.Name ?? "").IndexOf(customerFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || (c.Faction ?? "").IndexOf(customerFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            var b = Win(EncountersId, "Customers and night events")
                .Sized(EncountersId, 620, 600).SetDraggable(true).SetCloseOnEscape(true)
                .AddHeader("Customers")
                .BeginRow()
                    .AddInput("Filter by id, name or faction", customerFilter, OnEnter(v => customerFilter = v ?? "", OpenEncounters))
                    .AddButton("Search", OpenEncounters)
                .End()
                .AddLabel(customers.Count + " customers. Queue next puts one at the front of the line.")
                .BeginScroll(230);
            foreach (var c in customers.Take(300))
            {
                string cid = c.Id;
                b.BeginRow()
                    .AddLabel(c.Name + "  [" + c.Faction + "]")
                    .WithTooltip(c.Id + (string.IsNullOrEmpty(c.Notes) ? "" : "\n" + c.Notes))
                    .AddFlexibleSpace()
                    .AddButton("Queue next", () => Report(Game.QueueCustomerNext(cid, out var e), e, "Queued " + cid + " as the next customer."))
                .End();
            }
            if (customers.Count > 300) b.AddLabel("Showing the first 300. Narrow the filter to see the rest.");
            b.End()
             .AddHeader("Night events")
             .BeginRow()
                .AddLabel(UnsafeEdits.Active ? "Days (0 uses the event's own length; unsafe, no upper limit)" : "Days (0 uses the event's own length, up to 365)")
                .AddInput("0", eventDaysText, v => eventDaysText = v ?? "0")
             .End()
             .BeginScrollFlexible(150);
            foreach (string ev in Game.ListAfterhourEvents())
            {
                string eid = ev;
                b.BeginRow()
                    .AddLabel(Game.DescribeAfterhourEvent(ev))
                    .AddFlexibleSpace()
                    .AddButton("Start", () =>
                    {
                        int days = int.TryParse(eventDaysText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
                        Report(Game.StartAfterhourEvent(eid, days, out var e), e, null);
                        OpenEncounters();
                    })
                    .AddButton("End", () => { Report(Game.EndAfterhourEvent(eid, out var e), e, null); OpenEncounters(); })
                .End();
            }
            b.End().Show();
        }

        // ---------------- Perks ----------------

        private static void OpenPerks()
        {
            if (!Game.InRun) return;
            bool unsafeOn = UnsafeEdits.Active;
            PerkBudget budget = Game.GetPerkBudget();
            var perks = Game.ListStartingPerks()
                .Where(p => perkFilter.Length == 0
                    || p.Id.IndexOf(perkFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || (p.Name ?? "").IndexOf(perkFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(p => PerkKindMatches(p, perkKind))
                .OrderBy(p => p.Active ? 0 : 1).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var b = Win(PerksId, "Perks")
                .Sized(PerksId, 660, 820).SetDraggable(true).SetCloseOnEscape(true)
                .AddHeader("Starting perks")
                .AddLabel("Points used: " + budget.PointsUsed + " of " + budget.PointsMax
                    + ".  Perks: " + budget.Count + " of " + budget.CountMax + " slots.")
                .AddLabel(unsafeOn
                    ? "Unsafe edits are on: point, slot and incompatibility limits are ignored."
                    : "The new game screen's limits apply: 3 perk points, 4 slots plus extra slots from perks, no incompatible pairs.")
                .BeginRow()
                    .AddInput("Filter by id or name", perkFilter, OnEnter(v => perkFilter = v ?? "", OpenPerks))
                    .AddButton("Search", OpenPerks)
                    .AddDropdown(PerkKinds, Math.Max(0, Array.IndexOf(PerkKinds, perkKind)), k => { perkKind = PerkKinds[k]; OpenPerks(); })
                .End()
                .BeginScrollFlexible(250);
            foreach (var p in perks)
            {
                string pid = p.Id;
                string cost = p.Cost > 0 ? p.Cost + " pts" : p.Cost < 0 ? "+" + (-p.Cost) + " pts" : "0 pts";
                string tip = (p.Description ?? "") + "\n\nId: " + p.Id + "\nType: " + p.Type + "\nCost: " + cost
                    + (p.ExtraSlots != 0 ? "\nExtra perk slots: " + p.ExtraSlots : "")
                    + (p.Incompatible.Count > 0 ? "\nIncompatible with: " + string.Join(", ", p.Incompatible) : "")
                    + (p.MindEditable ? "\nThe Mind Reprogrammer can change it." : "")
                    + (string.IsNullOrEmpty(p.SourceModId) ? "" : "\nFrom mod: " + p.SourceModId)
                    + "\nStarting items, cash or reputation this perk gives at new game are not given or taken back here."
                    + (pid == "minimalist" || pid == "ascetic" ? "\nShrinks your bag. Move items out of its right side first." : "")
                    + (p.BlockedReason != null ? "\n\n" + p.BlockedReason + (unsafeOn ? " (ignored)" : "") : "");
                b.BeginRow()
                    .AddLabel((p.Active ? "[on] " : "") + p.Name + "  (" + cost + ")")
                    .WithTooltip(tip)
                    .AddFlexibleSpace();
                if (p.Active)
                    b.AddButton("Remove", () => { Report(Game.RemoveStartingPerk(pid, out var e), e, "Removed perk " + pid + "."); OpenPerks(); });
                else
                    b.AddButton("Add", () => { Report(Game.AddStartingPerk(pid, out var e), e, "Added perk " + pid + "."); OpenPerks(); });
                b.End();
            }
            if (perks.Count == 0) b.AddWarning("No perks match.");
            b.End();

            b.AddHeader("Reputation perks")
             .AddLabel(unsafeOn
                ? "Reach sets the faction to the perk's threshold. Force keeps a perk on whatever the reputation; it is saved with the run."
                : "Reach sets the faction to the perk's threshold, which may also switch other perks of that faction. Turn on unsafe value edits to force perks on or off.")
             .BeginScrollFlexible(200);
            var rep = Game.ListReputationPerks();
            if (rep.Count == 0) b.AddWarning("The game reports no reputation perks yet.");
            foreach (var r in rep)
            {
                string rid = r.Id;
                string state = r.Forced ? "[forced] " : r.Unlocked ? "[on] " : "";
                b.BeginRow()
                    .AddLabel(state + r.FactionName + ": " + r.Name + "  (" + r.Threshold + ")")
                    .WithTooltip((r.Description ?? "") + "\n\nId: " + r.Id + "\nThreshold: " + r.Threshold
                        + (r.Threshold < 0 ? " or lower" : " or higher"))
                    .AddFlexibleSpace()
                    .AddButton("Reach", () => { Report(Game.ReachReputationPerk(rid, out var e), e, null); OpenPerks(); });
                if (unsafeOn)
                    b.AddButton(r.Forced ? "Unforce" : "Force", () =>
                    {
                        Report(Game.ForceReputationPerk(rid, !r.Forced, out var e), e, null);
                        OpenPerks();
                    });
                b.End();
            }
            b.End().Show();
        }

        // ---------------- Raw data ----------------

        private const float DataValueWidth = 200f;

        private static void OpenData()
        {
            if (!Game.InRun) return;
            var b = Win(DataId, "Game data")
                .Sized(DataId, 760, 600).SetDraggable(true).SetCloseOnEscape(true)
                .AddLabel("Fields listed in the mod's Data/fields.json. Press Enter in a box to apply. Hover a name for its safe range.")
                .BeginScrollFlexible(360);
            var fields = Game.ListEditableFields();
            if (fields.Count == 0) b.AddWarning("fields.json lists no fields.");
            foreach (var fld in fields)
            {
                string key = fld.Key;
                bool readable = Game.TryGetField(key, out var v, out var err);
                string cur = readable ? v : "(" + err + ")";
                bool readOnly = fld.ReadOnly;
                string range = string.IsNullOrEmpty(fld.Min) && string.IsNullOrEmpty(fld.Max) ? ""
                    : "\nSafe range: " + fld.Min + " to " + fld.Max + (UnsafeEdits.Active ? " (ignored while unsafe edits are on)" : "");
                b.BeginRow()
                    .AddLabel(key)
                    .WithTooltip((fld.Description ?? "") + "\nType: " + fld.ValueType + range + (fld.ReadOnly ? "\nRead-only" : ""));
                b.Last.SetFlexible(1f, -1f); // the name takes the room the value box doesn't need
                // The box reports its text whenever it loses focus, so only a changed value is written.
                b.AddInput(fld.ValueType, cur, nv =>
                {
                    if (readOnly || (readable && string.Equals((nv ?? "").Trim(), cur, StringComparison.Ordinal))) return;
                    Report(Game.TrySetField(key, nv, out var e), e, null);
                });
                if (readOnly) b.Last.SetInteractable(false);
                b.Last.SetFixedWidth(DataValueWidth);
                b.End();
            }
            b.End()
             .AddButton("Reload values", OpenData)
             .Show();
        }

        // ---------------- Helpers ----------------

        /// <summary>Good perks are the game's POSITIVE type (they cost points), bad ones NEGATIVE (they give points back).</summary>
        private static bool PerkKindMatches(StartingPerkInfo p, string kind)
        {
            switch (kind)
            {
                case "Good perks": return string.Equals(p.Type, "POSITIVE", StringComparison.OrdinalIgnoreCase);
                case "Bad perks": return string.Equals(p.Type, "NEGATIVE", StringComparison.OrdinalIgnoreCase);
                case "Neutral perks": return string.Equals(p.Type, "NEUTRAL", StringComparison.OrdinalIgnoreCase);
                default: return true;
            }
        }

        // An input box reports its text when editing ends, which is on Enter and also when it loses focus.
        // Only Enter runs the search, so clicking a button in the list doesn't rebuild the window under the click.
        // The search runs on the next frame, after the input box has finished handling its own event.
        private static Action<string> OnEnter(Action<string> set, Action run)
        {
            return v =>
            {
                set(v);
                if (UnityEngine.Input.GetKey(UnityEngine.KeyCode.Return) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.KeypadEnter))
                    RunNextFrame(run);
            };
        }

        private static void SetText(string windowId, string elementId, string text)
        {
            var w = CustomUIManager.Instance != null ? CustomUIManager.Instance.GetWindow(windowId) : null;
            var el = w != null && w.IsAlive ? w.Get(elementId) : null;
            if (el != null) el.SetText(text);
        }

        private static void Report(bool ok, string error, string success)
        {
            if (!ok) ModEntry.Log.Warning(error);
            else if (!string.IsNullOrEmpty(success)) ModEntry.Log.Log(success);
        }
    }
}
