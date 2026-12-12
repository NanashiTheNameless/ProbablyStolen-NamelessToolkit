using System;
using System.Collections.Generic;
using System.Linq;

namespace NamelessToolkit.Game
{
    /// <summary>
    /// IGameBridge on top of the game's own types (Assembly-CSharp 1.0.1) and its ModHelper API.
    /// Every list is read from the running game on each call, so items, customers, factions, events
    /// and endings added by updates or other mods appear without a change here.
    ///
    /// Rules this code keeps, because the game's capability scanner refuses the mod otherwise:
    ///  - no System.Reflection, no threads or timers, no System.IO;
    ///  - game types are used directly (compile-time references), never looked up by computed name.
    ///
    /// Where each call comes from (decompiled 1.0.1, the game's own debug tools use the same calls):
    ///  - items: DirectoryMaster.GetIdentifierList / GetDictionaryClassNameList, ItemSpawnerHiddenList
    ///    (CustomUIItemSpawner does the same), names by creating and destroying a throwaway item
    ///    (CustomUIItemSpawner.ResolveIcon does the same);
    ///  - credits: PlayerStore.playerCash and PlayerStore.ModCash;
    ///  - reputation: PlayerStore.storeReputations, StoreReputation.SetReputation (clamps to -200..200
    ///    and re-evaluates perks);
    ///  - customers: StoreClientListDict.storeClientDict and CreateStoreClient, then
    ///    StoreClientManager.AddNextClient (CustomUIDebugWindows.QueueCustomer does the same);
    ///  - night events: AfterhourEvents.GetAll / Start / End.
    /// </summary>
    public sealed class GameBridge : IGameBridge
    {
        // Safe ranges. The game itself clamps reputation to -200..200 in StoreReputation.SetReputation.
        public const int ReputationMin = -200;
        public const int ReputationMax = 200;
        // Credits: the game keeps them in an int. Capping at one billion leaves room for a lot of income
        // before the counter could wrap past int.MaxValue into a large negative number.
        public const long CreditsSafeMin = 0;
        public const long CreditsSafeMax = 1000000000;
        public const int EventDaysSafeMax = 365;

        private readonly ModLog log;
        private readonly Dictionary<string, ItemInfo> itemCache = new Dictionary<string, ItemInfo>(StringComparer.Ordinal);

        private List<CustomerInfo> customerCache;
        private int customerCacheCount = -1;

        public GameBridge(ModLog log) { this.log = log; }

        /// <summary>
        /// PlayerStore.Instance and StoreStation.Instance create an empty object when read with no run
        /// loaded, so never touch them before this check. GameOverUIManager only exists in the game scene.
        /// </summary>
        public bool InRun =>
            PlayerStore.HasInstance
            && GameOverUIManager.Instance != null
            && PlayerStore.Instance.storeClientManager != null
            && PlayerStore.Instance.storeReputations != null;

        // ---------------- Items ----------------

        public IReadOnlyList<ItemInfo> ListItems()
        {
            var groupOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string cls in DirectoryMaster.GetDictionaryClassNameList<GameItem>().Distinct())
            {
                string group = GroupName(cls);
                foreach (string id in DirectoryMaster.GetIdentifierList<GameItem>(cls))
                    if (!groupOf.ContainsKey(id)) groupOf[id] = group;
            }

            var result = new List<ItemInfo>();
            foreach (string id in DirectoryMaster.GetIdentifierList<GameItem>().Distinct())
            {
                if (ItemSpawnerHiddenList.IsHidden(id)) continue;
                if (itemCache.TryGetValue(id, out var cached)) { result.Add(cached); continue; }
                result.Add(new ItemInfo { Id = id, Name = null, Type = groupOf.TryGetValue(id, out var g) ? g : "" });
            }
            result.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// Fills in Name, BaseValue and SourceModId by creating a throwaway copy of the item and destroying
        /// it again. Costs one factory call per item, so callers resolve only what they show. Cached.
        /// </summary>
        public ItemInfo DescribeItem(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            if (itemCache.TryGetValue(itemId, out var cached)) return cached;
            var info = new ItemInfo { Id = itemId, Name = itemId, Type = "" };
            GameItem item = null;
            try
            {
                item = DirectoryMaster.Create<GameItem>(itemId);
                if (item != null)
                {
                    info.Name = Clean(item.GetDisplayName());
                    // The game's own sprite lookup for this item, which also finds sprites that mods ship.
                    var element = item as GameItemElement;
                    if (element != null && !string.IsNullOrEmpty(item.spritePath))
                    {
                        try { spriteCache[itemId] = element.ResolveSpriteByName(item.spritePath); }
                        catch (Exception e) { log.Warning("No sprite for '" + itemId + "': " + e.Message); }
                    }
                    info.BaseValue = item.GetBaseValue();
                    info.BuyTags = BuyTagsOf(item);
                    string mod = ModSourceHelper.GetItemModName(item);
                    info.SourceModId = string.IsNullOrEmpty(mod) ? null : Clean(mod);
                }
            }
            catch (Exception e)
            {
                log.Warning("Could not read item '" + itemId + "': " + e.Message);
            }
            finally
            {
                if (item != null)
                {
                    try
                    {
                        foreach (GameItem child in GraphUtils.FindAllChildrenType<GameItem>(item)) child.Destroy();
                        item.Destroy();
                    }
                    catch (Exception e) { log.Warning("Could not clean up item '" + itemId + "': " + e.Message); }
                }
            }
            itemCache[itemId] = info;
            return info;
        }

        private readonly Dictionary<string, UnityEngine.Sprite> spriteCache = new Dictionary<string, UnityEngine.Sprite>(StringComparer.Ordinal);

        public UnityEngine.Sprite GetItemSprite(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            if (!itemCache.ContainsKey(itemId)) DescribeItem(itemId);
            return spriteCache.TryGetValue(itemId, out var s) ? s : null;
        }

        // ---------------- Fully upgraded storage ----------------
        // Only the largest size of each bay and bag. Storage bays take expansion kits (StorageExpansionHelper;
        // its IDs are hardcoded, +1 tab per kit for the large bay, +2 for the gunsmith and chemist bays, 5 tabs
        // at most), so those come with every kit fitted. Smuggler bays and backpacks have no upgrade in the game,
        // so "maxed" means the biggest one: the large smuggler bay (8x8), the large backpack (8x9) and the large
        // military backpack (7x11, also armor). Machine bays have no upgrade either, so "maxed" means the
        // extended machine bay (11x14) rather than the plain one (6x8). The hypertech bay (2 tabs of 16x30, sold by
        // the hypertech smuggler) takes no kits and is the biggest bay in the game. The small storage bay (10x10)
        // is left out because the large one (17x10) is bigger at every tab count.
        private static readonly string[] MaxedStorage =
        {
            "hypertech_bay", "storage_bay_large", "storage_bay_gun", "storage_bay_chem",
            "machine_bay_ext", "smuggler_bay_mod", "backpack_large", "backpack_large_military",
        };
        private const string ExpansionKitId = "storage_bay_expansion_kit";

        public IReadOnlyList<string> ListUpgradeableStorage()
        {
            var list = new List<string>();
            foreach (string id in MaxedStorage) if (DirectoryMaster.Has<GameItem>(id)) list.Add(id);
            return list;
        }

        public bool SpawnMaxedStorage(string itemId, ItemDestination destination, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (Array.IndexOf(MaxedStorage, itemId) < 0) { error = "'" + itemId + "' is not on the maxed storage list."; return false; }
            GameItem bay = ModHelper.SpawnItem(itemId);
            if (bay == null) { error = "The game could not create '" + itemId + "'."; return false; }
            // Uses the game's own kit logic, so the tabs, their names and the bay's value match a bay upgraded
            // by hand. CanExpand is false for anything that takes no kits, so bags and smuggler bays skip this.
            for (int guard = 0; guard < 8 && StorageExpansionHelper.CanExpand(bay); guard++)
            {
                GameItem kit = ModHelper.SpawnItem(ExpansionKitId);
                if (kit == null) break;
                StorageExpansionHelper.Expand(bay, kit); // destroys the kit
            }
            int tabs = 1 + StorageExpansionHelper.GetExtraTabs(bay);
            if (!Place(bay, destination, out bool inBag))
            {
                error = "There is no room for " + itemId + " in " + DestinationName(destination) + (destination != ItemDestination.Inventory ? " or your bag." : ".");
                return false;
            }
            log.Log("Spawned " + itemId + (tabs > 1 ? " with " + tabs + " tabs" : "")
                + (inBag ? " in your bag, because " + DestinationName(destination) + " was full." : "."));
            return true;
        }

        /// <summary>
        /// Puts a new item where the player asked, or in the bag when that place is full. The game's move
        /// helpers leave an item that doesn't fit unplaced rather than deleting it, and an item that fully joined
        /// a matching stack is left behind empty; both are cleaned up here the way the game's own code does
        /// (GraphUtils.DestroyIfUnplaced). True when every unit found a place; on false the item is gone.
        /// </summary>
        private static bool Place(GameItem item, ItemDestination destination, out bool inBag)
        {
            inBag = false;
            var e = EmporiumEntry.Instance;
            if (item == null || e == null) return false;
            int left = GraphUtils.TryAcceptAll(Target(e, destination), item);
            if (left > 0 && destination != ItemDestination.Inventory)
            {
                left = GraphUtils.TryAcceptAll(e.invElement, item);
                inBag = true;
            }
            GraphUtils.DestroyIfUnplaced(item);
            return left <= 0;
        }

        private static GraphNodeStorage Target(EmporiumEntry e, ItemDestination destination)
        {
            switch (destination)
            {
                case ItemDestination.FrontCounter: return e.frontInvinvElement;
                case ItemDestination.BackCounter: return e.backInvinvElement;
                case ItemDestination.DisplayCase: return e.showcaseElement;
                case ItemDestination.AfterhourBag: return e.afterhourInventory;
                default: return e.invElement;
            }
        }

        /// <summary>The place as the Put in list shows it, in lower case for sentences.</summary>
        internal static string DestinationName(ItemDestination d)
        {
            switch (d)
            {
                case ItemDestination.FrontCounter: return "the front counter";
                case ItemDestination.BackCounter: return "the back counter";
                case ItemDestination.DisplayCase: return "the display case";
                case ItemDestination.AfterhourBag: return "the night bag";
                default: return "your bag";
            }
        }

        public bool SpawnItem(string itemId, int count, ItemDestination destination, out string error)
            => SpawnItem(itemId, count, destination, null, out _, out error);

        // ---------------- Buying tags ----------------
        // TypeHelper.ALL_TYPES_LIST is the list the game's negotiation tablet uses for a customer's interests.

        private static List<string> BuyingTagIds()
        {
            try { return TypeHelper.ALL_TYPES_LIST.Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList(); }
            catch { return new List<string>(); }
        }

        private static List<string> BuyTagsOf(GameItem it)
        {
            var list = new List<string>();
            if (it == null) return list;
            foreach (string t in BuyingTagIds())
                try { if (it.IsTag(t)) list.Add(t); } catch { }
            return list;
        }

        internal static string BuyingTagName(string tag)
        {
            try { string n = TypeHelper.GetTypeDisplayName(tag); if (!string.IsNullOrEmpty(n)) return Clean(n); } catch { }
            return tag;
        }

        public IReadOnlyList<KeyValuePair<string, string>> ListBuyingTags()
            => BuyingTagIds().Select(t => new KeyValuePair<string, string>(t, BuyingTagName(t)))
                             .OrderBy(p => p.Value, StringComparer.OrdinalIgnoreCase).ToList();

        public void DescribeAllItems()
        {
            if (!InRun) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = 0;
            foreach (var i in ListItems()) if (!itemCache.ContainsKey(i.Id)) { DescribeItem(i.Id); n++; }
            if (n > 0) log.Log("Read the tags of " + n + " items in " + sw.ElapsedMilliseconds + " ms.");
        }

        private static StoreClient CurrentClient()
        {
            try
            {
                var ps = PlayerStore.Instance;
                return ps != null && ps.currentClientInstance != null ? ps.currentClientInstance.GetClientBlueprint() : null;
            }
            catch { return null; }
        }

        private object buyCheckClient;
        private HashSet<string> buyCheckIds;

        public CustomerBuying GetCustomerBuying(bool checkEveryItem)
        {
            if (!InRun) return null;
            var ps = PlayerStore.Instance;
            var mono = ps != null ? ps.currentClientInstance : null;
            var c = CurrentClient();
            if (c == null) return null;
            var r = new CustomerBuying { Name = Clean(c.displayName), Intent = IntentText(c.clientIntent) };
            try { r.IsBuying = c.IsClientBuying() && !c.isBusinessComplete; } catch { r.IsBuying = false; }
            foreach (string t in c.clientBuyingTagList ?? new List<string>())
            {
                if (t == "ALL_TYPE") r.Everything = true;
                else if (t == "ALL_TYPE_EXCEPT_CONTRABAND") r.EverythingButContraband = true;
                else r.Tags.Add(t);
            }
            if (c.clientBuyingIdList != null) r.ItemIds.AddRange(c.clientBuyingIdList);
            if (!r.IsBuying || !checkEveryItem) return r;

            // The tags alone miss refusals (black lists, no contraband, variety, purity) and customers who pick by
            // their own rule, so ask the game about a throwaway copy of each item, once per customer visit.
            object key = (object)mono ?? c;
            if (!ReferenceEquals(key, buyCheckClient) || buyCheckIds == null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var info in ListItems())
                {
                    GameItem item = null;
                    try
                    {
                        item = DirectoryMaster.Create<GameItem>(info.Id);
                        if (item != null && c.IsClientBuyingThisItem(item, true)) ids.Add(info.Id);
                    }
                    catch { }
                    finally
                    {
                        if (item != null)
                            try { foreach (GameItem child in GraphUtils.FindAllChildrenType<GameItem>(item)) child.Destroy(); item.Destroy(); } catch { }
                    }
                }
                buyCheckClient = key;
                buyCheckIds = ids;
                log.Log("Checked every item against " + r.Name + ": they would buy " + ids.Count + " (" + sw.ElapsedMilliseconds + " ms).");
            }
            r.ItemsTheyBuy = buyCheckIds;
            return r;
        }

        private static string IntentText(StoreClient.ClientIntent i)
        {
            switch (i)
            {
                case StoreClient.ClientIntent.BUY: return "here to buy";
                case StoreClient.ClientIntent.SELL: return "here to sell to you";
                case StoreClient.ClientIntent.SELLNBUY: return "here to buy and sell";
                case StoreClient.ClientIntent.BARTER: return "here to trade items";
                case StoreClient.ClientIntent.DIALOGUE: return "here to talk";
                case StoreClient.ClientIntent.INSPECTION: return "here to inspect the store";
                case StoreClient.ClientIntent.RENT: return "here for the rent";
                case StoreClient.ClientIntent.LOAN_SHARK: return "the loan shark";
                case StoreClient.ClientIntent.PROCUREMENT_OFFER: return "offering a supply order";
                case StoreClient.ClientIntent.PROCUREMENT_COLLECT: return "collecting a supply order";
                case StoreClient.ClientIntent.WHOLESALE: return "here for wholesale";
                default: return "here for something else (" + i + ")";
            }
        }

        private static bool CustomerWantsLive(GameItem it)
        {
            var c = CurrentClient();
            if (c == null) return false;
            try { return c.IsClientBuying() && c.IsClientBuyingThisItem(it, false); } catch { return false; }
        }

        public IReadOnlyList<FillChoice> ListFillChoices() => InRun ? ItemFiller.Choices() : new List<FillChoice>();

        public bool SpawnItem(string itemId, int count, ItemDestination destination, SpawnOptions options, out string note, out string error)
        {
            error = null; note = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (count < 1 || count > 999) { error = "Count must be between 1 and 999."; return false; }
            if (!DirectoryMaster.GetIdentifierList<GameItem>().Contains(itemId)) { error = "Unknown item id '" + itemId + "'."; return false; }
            int made = 0, toBag = 0;
            for (int i = 0; i < count; i++)
            {
                GameItem item = ModHelper.SpawnItem(itemId);
                if (item == null) { error = "The game could not create '" + itemId + "'."; break; }
                if (options != null && !options.IsDefault)
                {
                    string n = ApplySpawnOptions(item, options, out error);
                    if (error != null) { try { item.Destroy(); } catch { } break; }
                    if (i == 0) note = n;
                }
                if (!Place(item, destination, out bool inBag))
                {
                    error = "There was no room " + (destination != ItemDestination.Inventory ? "in " + DestinationName(destination) + " or your bag" : "in your bag") + " for more.";
                    break;
                }
                made++;
                if (inBag) toBag++;
            }
            if (error != null && made > 0) error = "Spawned only " + made + " of " + count + ". " + error;
            if (toBag > 0)
            {
                string bagNote = toBag + " went to your bag because " + DestinationName(destination) + " was full.";
                note = note == null ? bagNote : note + " " + bagNote;
            }
            return error == null;
        }

        /// <summary>Applies the item giver's choices to one new item. Returns a note about what it couldn't take, or null.</summary>
        private static string ApplySpawnOptions(GameItem item, SpawnOptions o, out string error)
        {
            error = null;
            var notes = new List<string>();
            if (o.Authenticity != SpawnAuthenticity.AsMade)
            {
                bool done = ItemFiller.SetAuthenticity(item, o.Authenticity, out error);
                if (error != null) return null;
                if (!done) notes.Add("it has no genuine or counterfeit form in the game, so that choice was skipped (All data can mark it as a replica with unsafe edits on)");
            }
            if (!string.IsNullOrEmpty(o.FillKey))
            {
                if (!ItemFiller.IsContainer(item)) notes.Add("it doesn't hold liquid, so it wasn't filled");
                else if (!ItemFiller.Fill(item, o.FillKey, o.WaterLabel, true, out error)) return null;
            }
            return notes.Count == 0 ? null : string.Join("; ", notes) + ".";
        }

        // ---------------- Owned items: list, delete, edit ----------------
        // The same places EmporiumEntry.GetAllOwnedItems reads (bag, counters, display case, documents, trash,
        // vending machines, night bag, hidden stash), walked one at a time so each item can say where it is.
        // Items inside containers are included. Deleting uses GameItem.Destroy, which the game itself uses and
        // which also deletes whatever is inside a container.

        public const long ItemValueSafeMax = 10000000;

        private static IEnumerable<(string place, GraphNodeStorage root)> OwnedRoots()
        {
            var e = EmporiumEntry.Instance;
            if (e == null) yield break;
            yield return ("Bag", e.invElement);
            yield return ("Front counter", e.frontInvinvElement);
            yield return ("Back counter", e.backInvinvElement);
            // While the player is out after hours the game moves the back counter's items into this hidden grid.
            yield return ("Back counter (held while you're out)", e.backInvinvElementCounter);
            yield return ("Display case", e.showcaseElement);
            yield return ("Documents", e.docInvElement);
            yield return ("Trash", e.trashInvElement);
            yield return ("Vending fountain", e.vendingFountainElement);
            yield return ("Vending machine", e.vendingMachineElement);
            yield return ("Night bag", e.afterhourWindow);
            yield return ("Hidden stash", e.hiddenElement);
        }

        internal static List<(string place, GameItem item)> OwnedItems()
        {
            var result = new List<(string, GameItem)>();
            var seen = new HashSet<GameItem>();
            foreach (var (place, root) in OwnedRoots())
            {
                if (root == null) continue;
                var found = new List<GameItem>();
                GraphUtils.CollectAllChildrenType(root, found);
                foreach (GameItem it in found)
                    if (it != null && GeneralHelper.IsItemOwned(it) && seen.Add(it)) result.Add((place, it));
            }
            return result;
        }

        private static OwnedItemInfo Describe(string place, GameItem it)
        {
            string custom = GeneralHelper.HasCustomName(it) ? GeneralHelper.GetCustomName(it) : null;
            GameItem container = it.parentInventory?.GetParentItem();
            int maxAdd = 0;
            try { maxAdd = Math.Max(0, it.MaxNumAdd()); } catch { }
            bool stolen = StolenHelper.IsStolenItem(it);
            int contained = 0;
            try { var inside = new List<GameItem>(); GraphUtils.CollectAllChildrenType(it, inside); contained = inside.Count(c => c != it); } catch { }
            return new OwnedItemInfo
            {
                Id = it.identifier,
                Name = Clean(string.IsNullOrEmpty(custom) ? it.GetDisplayName() : custom),
                CustomName = string.IsNullOrEmpty(custom) ? null : custom,
                Location = place,
                Container = container != null && container != it ? Clean(container.GetDisplayName(true)) : null,
                Count = it.unitCount,
                MaxCount = (int)Math.Min(int.MaxValue, (long)it.unitCount + maxAdd),
                UnitValue = it.unitValue,
                Stolen = stolen,
                Heat = stolen ? HeatOf(it) : 0,
                ContainedItems = contained,
                OnFrontCounter = place == "Front counter",
                BuyTags = BuyTagsOf(it),
                CustomerWants = CustomerWantsLive(it),
                Handle = it,
            };
        }

        private static int HeatOf(GameItem it)
        {
            try { return StolenHelper.GetFoundChance(it); } catch { return 0; }
        }

        public IReadOnlyList<OwnedItemInfo> ListOwnedItems(string itemIdOrNull)
        {
            var list = new List<OwnedItemInfo>();
            if (!InRun) return list;
            foreach (var (place, it) in OwnedItems())
            {
                if (!string.IsNullOrEmpty(itemIdOrNull) && it.identifier != itemIdOrNull) continue;
                try { list.Add(Describe(place, it)); }
                catch (Exception e) { log.Warning("Could not read an owned '" + it.identifier + "': " + e.Message); }
            }
            return list;
        }

        /// <summary>The live game item behind an entry, or null when it has since been sold, moved out or deleted.</summary>
        internal static GameItem Live(OwnedItemInfo info)
        {
            var it = info?.Handle as GameItem;
            if (it == null) return null;
            foreach (var (_, owned) in OwnedItems()) if (owned == it) return it;
            return null;
        }

        public bool DeleteOwnedItem(OwnedItemInfo item, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            GameItem it = Live(item);
            if (it == null) { error = "That item is no longer in the store. Refresh the list."; return false; }
            string name = item.Name;
            it.Destroy();
            log.Log("Deleted " + name + " (" + item.Id + ", " + item.Count + " in the stack) from " + item.Location
                + (item.ContainedItems > 0 ? ", with " + item.ContainedItems + " items inside." : "."));
            return true;
        }

        // ---------------- Duplicate ----------------
        // The copy goes through the game's own save encoder and loader (SaveManager.EncodeNodes and DecodeNodes),
        // so state, shapes, values, names, sprites and everything inside come out the way a save and load would
        // give them. Features (genuine or counterfeit, water labels and so on) are saved apart from items by the
        // game, so they are copied one by one through the game's own save serializer and moved to the new ids.

        private static ItemDestination DestinationFor(string place)
        {
            switch (place)
            {
                case "Front counter": return ItemDestination.FrontCounter;
                case "Back counter":
                case "Back counter (held while you're out)": return ItemDestination.BackCounter;
                case "Display case": return ItemDestination.DisplayCase;
                case "Night bag": return ItemDestination.AfterhourBag;
                default: return ItemDestination.Inventory;
            }
        }

        private static ItemFeature CopyFeature(ItemFeature f)
        {
            byte[] bytes = ES3.Serialize<ItemFeature>(f);
            return ES3.Deserialize<ItemFeature>(bytes);
        }

        private static GameItem CopyTree(GameItem original)
        {
            var store = PlayerStore.Instance;
            int featuresBefore = store.savedItemFeatureList.Count;
            List<SaveItemNode> nodes;
            try { nodes = SaveManager.EncodeNodes(original); }
            finally
            {
                // The encoder queues each item's features for the next save; take ours back out.
                int extra = store.savedItemFeatureList.Count - featuresBefore;
                if (extra > 0) store.savedItemFeatureList.RemoveRange(featuresBefore, extra);
            }

            var originals = new Dictionary<int, GameItem>();
            var all = new List<GameItem>();
            GraphUtils.CollectAllChildrenType(original, all);
            if (!all.Contains(original)) all.Add(original);
            foreach (GameItem g in all) if (g != null && !originals.ContainsKey(g.uniqueId)) originals[g.uniqueId] = g;

            GameItem root = SaveManager.DecodeNodes(nodes);
            foreach (SaveItemNode node in nodes)
            {
                GameItem copy = node.tempLink;
                if (copy == null) continue;
                copy.RemoveAllFeature();
                copy.uniqueId = store.GetUniqueID();
                if (!originals.TryGetValue(node.uniqueId, out GameItem from)) continue;
                foreach (ItemFeature f in from.itemFeatures.ToList())
                {
                    ItemFeature c = CopyFeature(f);
                    if (c == null) continue;
                    c.parentItemUniqueId = copy.uniqueId;
                    copy.itemFeatures.Add(c);
                }
                try { copy.ValidateShapeState(); } catch { }
            }
            return root;
        }

        public bool DuplicateOwnedItem(OwnedItemInfo item, int copies, out string note, out string error)
        {
            error = null;
            note = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            GameItem it = Live(item);
            if (it == null) { error = "That item is no longer in the store. Refresh the list."; return false; }
            if (copies < 1) copies = 1;
            if (copies > 50) copies = 50;
            ItemDestination dest = DestinationFor(item.Location);
            int made = 0;
            bool inBag = false;
            for (int i = 0; i < copies; i++)
            {
                GameItem copy;
                try { copy = CopyTree(it); }
                catch (Exception e) { error = "The game could not copy this item: " + e.Message; break; }
                if (copy == null) { error = "The game could not copy this item."; break; }
                if (!Place(copy, dest, out bool toBag))
                {
                    error = made == 0 ? "There is no room for the copy." : "There was room for only " + made + " of the copies.";
                    break;
                }
                if (toBag) inBag = true;
                made++;
            }
            if (made == 0) return false;
            string where = dest == ItemDestination.Inventory ? "your bag"
                : inBag ? DestinationName(dest) + " and your bag" : DestinationName(dest);
            note = "Made " + made + (made == 1 ? " copy" : " copies") + " of " + item.Name + " in " + where
                + ". If the place had a matching stack, the game may have added to it.";
            log.Log("Duplicated " + item.Name + " (" + item.Id + ") x" + made + " into " + where + ".");
            return true;
        }

        public bool DeleteAllOwned(string itemId, out int stacksDeleted, out string error)
        {
            error = null;
            stacksDeleted = 0;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (string.IsNullOrEmpty(itemId)) { error = "No item id given."; return false; }
            var targets = OwnedItems().Where(p => p.item.identifier == itemId).Select(p => p.item).ToList();
            if (targets.Count == 0) { error = "You own no '" + itemId + "'."; return false; }
            foreach (GameItem it in targets)
            {
                try { it.Destroy(); stacksDeleted++; } // Destroy ignores an item already deleted with its container
                catch (Exception e) { log.Warning("Could not delete one '" + itemId + "': " + e.Message); }
            }
            log.Log("Deleted " + stacksDeleted + " stacks of " + itemId + ".");
            return stacksDeleted > 0;
        }

        public bool EditOwnedItem(OwnedItemInfo item, OwnedItemEdit edit, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (edit == null) { error = "Nothing to change."; return false; }
            GameItem it = Live(item);
            if (it == null) { error = "That item is no longer in the store. Refresh the list."; return false; }
            bool unsafeOn = UnsafeEdits.Active;

            // Check everything before changing anything.
            int maxCount = Describe(item.Location, it).MaxCount;
            if (edit.Count.HasValue)
            {
                int c = edit.Count.Value;
                if (c < 1) { error = "Count must be at least 1. Use Delete to remove the item."; return false; }
                if (!unsafeOn && c > maxCount) { error = "This stack holds at most " + maxCount + " here. Turn on unsafe value edits to go past that."; return false; }
            }
            if (edit.UnitValue.HasValue)
            {
                long v = edit.UnitValue.Value;
                if (!unsafeOn && (v < 0 || v > ItemValueSafeMax)) { error = "Value must be between 0 and " + ItemValueSafeMax.ToString("N0") + "."; return false; }
            }
            if (edit.Heat.HasValue && (edit.Heat.Value < 0 || edit.Heat.Value > 100) && !unsafeOn)
            { error = "Heat must be between 0 and 100."; return false; }
            if (edit.CustomName != null && edit.CustomName.Length > 60) { error = "Keep the name to 60 characters."; return false; }

            var changes = new List<string>();
            if (edit.CustomName != null)
            {
                if (edit.CustomName.Length == 0) GeneralHelper.RemoveCustomName(it);
                else GeneralHelper.SetCustomName(it, edit.CustomName);
                changes.Add(edit.CustomName.Length == 0 ? "name reset" : "name \"" + edit.CustomName + "\"");
            }
            if (edit.Count.HasValue && edit.Count.Value != it.unitCount) { it.SetAmount(edit.Count.Value); changes.Add("count " + edit.Count.Value); }
            if (edit.UnitValue.HasValue && edit.UnitValue.Value != it.unitValue) { it.SetValue(edit.UnitValue.Value); changes.Add("value " + edit.UnitValue.Value); }
            if (edit.Stolen.HasValue)
            {
                if (edit.Stolen.Value)
                {
                    if (edit.Heat.HasValue && edit.Heat.Value > 0) StolenHelper.SetHeat(it, edit.Heat.Value);
                    else StolenHelper.InitStolenItem(it);
                    changes.Add("stolen" + (StolenHelper.IsStolenItem(it) ? "" : " (the game keeps items worth 17 or less clean)"));
                }
                else if (StolenHelper.IsStolenItem(it)) { StolenHelper.RemoveStolenStatus(it); changes.Add("not stolen"); }
            }
            else if (edit.Heat.HasValue && StolenHelper.IsStolenItem(it)) { StolenHelper.SetHeat(it, edit.Heat.Value); changes.Add("heat " + edit.Heat.Value); }
            log.Log(changes.Count == 0 ? "Nothing changed on " + item.Id + "." : "Changed " + item.Id + ": " + string.Join(", ", changes) + ".");
            return true;
        }

        public ItemDetails GetItemDetails(OwnedItemInfo item)
        {
            if (!InRun) return null;
            GameItem it = Live(item);
            if (it == null) return null;
            var d = ItemDetailsEditor.Read(it);
            d.CanSetAuthenticity = d.Conditions.Any(c => c.IsAuthenticity) || ItemFiller.HasInspectableForm(it);
            return d;
        }

        public bool SetItemAuthenticity(OwnedItemInfo item, SpawnAuthenticity mode, out string error)
        {
            if (!WithLive(item, out var it, out error)) return false;
            if (ItemFiller.SetAuthenticity(it, mode, out error)) return true;
            if (error == null) error = "This item has no genuine or counterfeit form in the game.";
            return false;
        }

        private bool WithLive(OwnedItemInfo item, out GameItem it, out string error)
        {
            error = null; it = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            it = Live(item);
            if (it == null) { error = "That item is no longer in the store. Refresh the list."; return false; }
            return true;
        }

        public bool SetItemTag(OwnedItemInfo item, string tag, string kind, string value, bool enabled, out string error)
            => WithLive(item, out var it, out error) && ItemDetailsEditor.SetTag(it, tag, kind, value, enabled, out error);

        public bool SetItemCondition(OwnedItemInfo item, int conditionIndex, string realId, string shownId, out string error)
            => WithLive(item, out var it, out error) && ItemDetailsEditor.SetCondition(it, conditionIndex, realId, shownId, out error);

        public bool SetItemBonusAccuracy(OwnedItemInfo item, int value, out string error)
            => WithLive(item, out var it, out error) && ItemDetailsEditor.SetBonusAccuracy(it, value, out error);

        public bool AddItemReplica(OwnedItemInfo item, out string error)
            => WithLive(item, out var it, out error) && ItemDetailsEditor.AddReplica(it, out error);

        public string GetContainerContents(OwnedItemInfo item)
        {
            if (!InRun) return null;
            var it = Live(item);
            return it == null ? null : ItemFiller.Contents(it);
        }

        public bool FillOwnedContainer(OwnedItemInfo item, string fillKey, int waterLabel, bool replace, out string error)
            => WithLive(item, out var it, out error) && ItemFiller.Fill(it, fillKey, waterLabel, replace, out error);

        public bool EmptyOwnedContainer(OwnedItemInfo item, out string error)
            => WithLive(item, out var it, out error) && ItemFiller.Empty(it, out error);

        // ---------------- Feature unlocks ----------------

        public IReadOnlyList<FeatureInfo> ListFeatures() => InRun ? FeatureUnlocks.List() : new List<FeatureInfo>();

        public bool UnlockFeature(string key, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            return FeatureUnlocks.Unlock(key, out error);
        }

        public int UnlockAllFeatures(string groupOrNull, out List<string> problems)
            => UnlockAllFeatures(groupOrNull, null, out problems);

        public int UnlockAllFeatures(string groupOrNull, ICollection<string> onlyKeys, out List<string> problems)
        {
            problems = new List<string>();
            if (!InRun) { problems.Add("No run is loaded."); return 0; }
            return FeatureUnlocks.UnlockAll(groupOrNull, onlyKeys, out problems);
        }

        // ---------------- Credits ----------------

        public long GetCredits() => InRun ? PlayerStore.Instance.playerCash : 0;

        public bool AddCredits(long delta, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            long target = PlayerStore.Instance.playerCash + delta;
            if (!CreditsAllowed(target, out error)) return false;
            if (delta > int.MaxValue || delta < int.MinValue) { error = "Change that in two steps; one step must fit an int."; return false; }
            PlayerStore.Instance.ModCash((int)delta, false);
            return true;
        }

        public bool SetCredits(long value, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (!CreditsAllowed(value, out error)) return false;
            // Go through ModCash so the counter on screen and anything listening to cash changes update.
            return AddCredits(value - PlayerStore.Instance.playerCash, out error);
        }

        private static bool CreditsAllowed(long value, out string error)
        {
            error = null;
            if (UnsafeEdits.Active)
            {
                if (value > int.MaxValue || value < int.MinValue)
                { error = "Credits must stay between " + int.MinValue + " and " + int.MaxValue + ", the most the game's counter can hold."; return false; }
                return true;
            }
            if (value < CreditsSafeMin || value > CreditsSafeMax)
            { error = "Credits must stay between 0 and 1,000,000,000. Turn on unsafe value edits to go further."; return false; }
            return true;
        }

        // ---------------- Reputation ----------------

        public IReadOnlyList<FactionInfo> ListFactions()
        {
            var list = new List<FactionInfo>();
            if (!InRun) return list;
            foreach (StoreReputation r in PlayerStore.Instance.storeReputations)
            {
                if (r == null || string.IsNullOrEmpty(r.factionId)) continue;
                string name = string.IsNullOrEmpty(r.factionDisplay) ? StoreReputation.GetFactionNameByID(r.factionId) : r.factionDisplay;
                list.Add(new FactionInfo
                {
                    Id = r.factionId,
                    Name = Clean(name ?? r.factionId),
                    Value = r.GetReputation(),
                    Min = UnsafeEdits.Active ? int.MinValue : ReputationMin,
                    Max = UnsafeEdits.Active ? int.MaxValue : ReputationMax,
                });
            }
            return list;
        }

        public bool SetReputation(string factionId, int value, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            StoreReputation rep = PlayerStore.Instance.storeReputations.FirstOrDefault(r => r != null && r.factionId == factionId);
            if (rep == null) { error = "Unknown faction '" + factionId + "'."; return false; }
            if (value >= ReputationMin && value <= ReputationMax)
            {
                rep.SetReputation(value); // absolute value, no difficulty multipliers, perks re-checked
                return true;
            }
            if (!UnsafeEdits.Active) { error = "Reputation must be between -200 and 200. Turn on unsafe value edits to go further."; return false; }
            // SetReputation clamps to -200..200, so write the stored value directly and re-check perks.
            // The game clamps it again the next time anything changes this faction's reputation.
            try
            {
                ModReflect.Set(rep, "amount", (double)value);
                StoreReputation.UpdateReputation();
            }
            catch (Exception e) { error = "The game refused the value: " + e.Message; return false; }
            return true;
        }

        // ---------------- Customers and encounters ----------------

        /// <summary>
        /// Every customer the game can create. Each factory runs once to read its name and faction, the
        /// same way the game's own Customer Viewer does, and the result is cached until the set of ids changes.
        /// </summary>
        public IReadOnlyList<CustomerInfo> ListCustomers()
        {
            var dict = StoreClientListDict.storeClientDict;
            if (customerCache != null && customerCacheCount == dict.Count) return customerCache;
            var list = new List<CustomerInfo>();
            foreach (var kv in dict)
            {
                var info = new CustomerInfo { Id = kv.Key, Name = kv.Key, Faction = "NONE" };
                try
                {
                    StoreClient c = kv.Value();
                    if (c != null)
                    {
                        if (!string.IsNullOrEmpty(c.displayName)) info.Name = Clean(c.displayName);
                        if (!string.IsNullOrEmpty(c.clientFaction)) info.Faction = c.clientFaction;
                    }
                }
                catch (Exception e) { info.Notes = "could not read: " + e.Message; }
                list.Add(info);
            }
            list.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            customerCache = list;
            customerCacheCount = dict.Count;
            return list;
        }

        public bool QueueCustomerNext(string customerId, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            // CreateStoreClient quietly falls back to a generic scavenger for an unknown id, so check first.
            if (!StoreClientListDict.storeClientDict.ContainsKey(customerId)) { error = "Unknown customer id '" + customerId + "'."; return false; }
            StoreClient client = StoreClientListDict.CreateStoreClient(customerId);
            if (client == null) { error = "The game could not create '" + customerId + "'."; return false; }
            StoreClientManager mgr = PlayerStore.Instance.storeClientManager;
            mgr.AddNextClient(client);
            // AddNextClient refuses some customers without saying so (a known snitch, a banned commissary,
            // a specialist, or a pop-culture customer it holds back). Report that instead of claiming success.
            if (mgr.clientStack == null || mgr.clientStack.Count == 0 || !ReferenceEquals(mgr.clientStack[0], client))
            {
                error = "The game held this customer back (its own rules block them right now).";
                return false;
            }
            return true;
        }

        public IReadOnlyList<string> ListAfterhourEvents()
        {
            var list = new List<string>();
            foreach (AfterhourEventDefinition d in AfterhourEvents.GetAll())
                if (d != null && !string.IsNullOrEmpty(d.id)) list.Add(d.id);
            return list;
        }

        /// <summary>Title, location, source and whether the event is running, for the UI.</summary>
        public string DescribeAfterhourEvent(string eventId)
        {
            AfterhourEventDefinition d = AfterhourEvents.GetAll().FirstOrDefault(e => e != null && e.id == eventId);
            if (d == null) return eventId;
            string title = Clean(d.GetTitle());
            string state = InRun && AfterhourEvents.IsActive(eventId) ? ", active, " + AfterhourEvents.GetDaysLeft(eventId) + " days left" : "";
            return (string.IsNullOrEmpty(title) ? eventId : title) + " (" + d.locationId + (d.source == "vanilla" ? "" : ", " + d.source) + state + ")";
        }

        public bool StartAfterhourEvent(string eventId, int days, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (days < 0) { error = "Days cannot be negative (0 uses the event's own length)."; return false; }
            if (days > EventDaysSafeMax && !UnsafeEdits.Active) { error = "Days must be between 0 and 365. Turn on unsafe value edits to go further."; return false; }
            if (AfterhourEvents.Start(eventId, days)) return true;
            error = "The game refused to start '" + eventId + "' (unknown id or already running).";
            return false;
        }

        public bool EndAfterhourEvent(string eventId, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (AfterhourEvents.End(eventId)) return true;
            error = "'" + eventId + "' is not running.";
            return false;
        }

        // ---------------- Perks ----------------
        //
        // Starting perks: StartingPerkList.AllPerkDefinitionsWithMods() is the full catalog, including
        // perks other mods register. PlayerStore.startingPerks is what the run has.
        // The new game screen (NewGamePerksUI) enforces three rules, and safe mode keeps them:
        //  - the summed cost of chosen perks may not go over 3 points (negative perks give points back);
        //  - the number of perks may not go over 4 plus the extra slots the chosen perks grant (maxSlot);
        //  - two perks that list each other as incompatible can't both be taken.
        // The 3 and the 4 are literals inside private methods of NewGamePerksUI, so they can't be read
        // at runtime; they are copied here and must be checked after game updates.
        // Mid-run the game only allows changes through the Mind Reprogrammer, which runs
        // MindReprogrammerHelper.OnPerkAdded/OnPerkRemoved (addiction counters, bag size). We call
        // those same methods so the side effects stay whatever the game's version does.
        // Perks that hand out items, cash or reputation at new game (StartingPerkContent.HandleNewGamePerk)
        // do that once only, so adding one mid-run gives its ongoing effect but not the starting bonus,
        // and removing one doesn't take the bonus back.

        public const int PerkPointsMax = 3;
        public const int PerkBaseSlots = 4;

        private static List<StartingPerk> PerkCatalog()
        {
            var seen = new HashSet<string>();
            var list = new List<StartingPerk>();
            foreach (StartingPerk p in StartingPerkList.AllPerkDefinitionsWithMods())
                if (p != null && !string.IsNullOrEmpty(p.id) && seen.Add(p.id)) list.Add(p);
            return list;
        }

        private static List<StartingPerk> ActivePerks()
        {
            return PlayerStore.Instance.startingPerks ?? (PlayerStore.Instance.startingPerks = new List<StartingPerk>());
        }

        public PerkBudget GetPerkBudget()
        {
            var b = new PerkBudget { PointsMax = PerkPointsMax, CountMax = PerkBaseSlots };
            if (!InRun) return b;
            foreach (StartingPerk p in ActivePerks())
            {
                if (p == null) continue;
                b.PointsUsed += p.cost;
                b.CountMax += p.maxSlot;
                b.Count++;
            }
            return b;
        }

        private static bool Incompatible(StartingPerk a, StartingPerk b)
        {
            return (a.incompatiblePerks != null && a.incompatiblePerks.Contains(b.id))
                || (b.incompatiblePerks != null && b.incompatiblePerks.Contains(a.id));
        }

        /// <summary>Why the new game screen's rules would refuse adding this perk now, or null.</summary>
        private string AddBlockedReason(StartingPerk def)
        {
            List<StartingPerk> active = ActivePerks();
            foreach (StartingPerk p in active)
                if (p != null && p.id != def.id && Incompatible(p, def))
                    return "Can't be combined with " + Clean(p.GetLocalizedDisplayName()) + ".";
            PerkBudget b = GetPerkBudget();
            if (b.PointsUsed + def.cost > PerkPointsMax)
                return "Needs " + def.cost + " perk points; " + (PerkPointsMax - b.PointsUsed) + " left.";
            if (b.Count + 1 > b.CountMax + def.maxSlot)
                return "No free perk slot (" + b.Count + "/" + b.CountMax + ").";
            return null;
        }

        /// <summary>Why removing this perk would break the rules, or null.</summary>
        private string RemoveBlockedReason(StartingPerk def)
        {
            PerkBudget b = GetPerkBudget();
            if (b.PointsUsed - def.cost > PerkPointsMax)
                return "Removing it would put you at " + (b.PointsUsed - def.cost) + " of " + PerkPointsMax + " perk points.";
            if (b.Count - 1 > b.CountMax - def.maxSlot)
                return "Removing it would take away slots the other perks use.";
            return null;
        }

        public IReadOnlyList<StartingPerkInfo> ListStartingPerks()
        {
            var result = new List<StartingPerkInfo>();
            bool inRun = InRun;
            foreach (StartingPerk p in PerkCatalog())
            {
                bool active = inRun && StartingPerk.IsPerkActive(p.id);
                var info = new StartingPerkInfo
                {
                    Id = p.id,
                    Name = Or(Clean(Safe(p.GetLocalizedDisplayName)), p.id),
                    Description = Clean(Safe(p.GetLocalizedDescription)),
                    Type = p.type.ToString(),
                    Cost = p.cost,
                    ExtraSlots = p.maxSlot,
                    MindEditable = p.mindEditable,
                    SourceModId = string.IsNullOrEmpty(p.source) ? null : p.source,
                    Active = active,
                };
                if (p.incompatiblePerks != null) info.Incompatible.AddRange(p.incompatiblePerks);
                if (inRun) info.BlockedReason = active ? RemoveBlockedReason(p) : AddBlockedReason(p);
                result.Add(info);
            }
            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public bool AddStartingPerk(string perkId, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            StartingPerk def = PerkCatalog().FirstOrDefault(p => p.id == perkId);
            if (def == null) { error = "Unknown perk '" + perkId + "'."; return false; }
            if (StartingPerk.IsPerkActive(perkId)) { error = "That perk is already active."; return false; }
            if (!UnsafeEdits.Active)
            {
                string why = AddBlockedReason(def);
                if (why != null) { error = why + " Turn on unsafe value edits to ignore perk limits."; return false; }
            }
            ActivePerks().Add(def);
            RunPerkHook("OnPerkAdded", perkId);
            // The game shrinks the bag for these on every load, so do it now rather than leave it to the next load.
            if (StartingPerk.IsMinimalist() || StartingPerk.IsAscetic())
                EmporiumEntry.Instance.SetSmallInv();
            return true;
        }

        public bool RemoveStartingPerk(string perkId, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            StartingPerk def = ActivePerks().FirstOrDefault(p => p != null && p.id == perkId);
            if (def == null) { error = "That perk isn't active."; return false; }
            if (!UnsafeEdits.Active)
            {
                string why = RemoveBlockedReason(def);
                if (why != null) { error = why + " Turn on unsafe value edits to ignore perk limits."; return false; }
            }
            StartingPerk.RemovePerk(perkId);
            RunPerkHook("OnPerkRemoved", perkId);
            // OnPerkRemoved restores the full bag; if the other bag perk is still active, shrink it again.
            if (StartingPerk.IsMinimalist() || StartingPerk.IsAscetic())
                EmporiumEntry.Instance.SetSmallInv();
            return true;
        }

        private static void RunPerkHook(string method, string perkId)
        {
            try { ModReflect.CallStatic(typeof(MindReprogrammerHelper), method, perkId); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[NamelessToolkit] " + method + " for '" + perkId + "' failed: " + e.Message); }
        }

        private static IEnumerable<(StoreReputation rep, StoreReputationPerk perk)> RepPerks()
        {
            foreach (StoreReputation r in PlayerStore.Instance.storeReputations)
            {
                if (r == null || r.perks == null) continue;
                foreach (StoreReputationPerk p in r.perks)
                    if (p != null && !string.IsNullOrEmpty(p.perkId)) yield return (r, p);
            }
        }

        public IReadOnlyList<ReputationPerkInfo> ListReputationPerks()
        {
            var result = new List<ReputationPerkInfo>();
            if (!InRun) return result;
            foreach (var (r, p) in RepPerks())
            {
                string faction = string.IsNullOrEmpty(r.factionDisplay) ? StoreReputation.GetFactionNameByID(r.factionId) : r.factionDisplay;
                result.Add(new ReputationPerkInfo
                {
                    Id = p.perkId,
                    Name = Or(Clean(Safe(p.GetLocalizedPerkName)), p.perkId),
                    Description = Clean(Safe(p.GetLocalizedDescription)),
                    FactionId = r.factionId,
                    FactionName = Clean(faction ?? r.factionId),
                    Threshold = p.perkThreshold,
                    Unlocked = p.isUnlocked,
                    Forced = p.isAlwaysActive,
                });
            }
            return result;
        }

        public bool ReachReputationPerk(string perkId, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            foreach (var (r, p) in RepPerks())
                if (p.perkId == perkId) return SetReputation(r.factionId, p.perkThreshold, out error);
            error = "Unknown reputation perk '" + perkId + "'.";
            return false;
        }

        public bool ForceReputationPerk(string perkId, bool on, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (!UnsafeEdits.Active) { error = "Forcing a reputation perk needs unsafe value edits. Use Reach to earn it through reputation."; return false; }
            foreach (var (_, p) in RepPerks())
            {
                if (p.perkId != perkId) continue;
                // isAlwaysActive is saved with the run and UpdateReputation never touches it.
                // isUnlocked is recomputed from reputation, so a perk earned by reputation stays on.
                p.isAlwaysActive = on;
                StoreReputation.UpdateReputation();
                return true;
            }
            error = "Unknown reputation perk '" + perkId + "'.";
            return false;
        }

        private static string Or(string a, string b) => string.IsNullOrEmpty(a) ? b : a;

        private static string Safe(Func<string> f)
        {
            try { return f(); } catch (Exception) { return null; }
        }

        // ---------------- Endings ----------------

        public IReadOnlyList<string> ListEndings()
        {
            try { return ModHelper.GetEndingIds(); }
            catch (Exception e) { log.Warning("GetEndingIds failed: " + e.Message); return Array.Empty<string>(); }
        }

        public bool TriggerEnding(string endingId, out string error)
        {
            error = null;
            if (!InRun) { error = "No run is loaded."; return false; }
            if (ModHelper.TriggerEnding(ModEntry.ModId, endingId)) return true;
            error = "The game refused the ending (unknown id, or an ending is already showing).";
            return false;
        }

        // ---------------- Raw fields ----------------

        public IReadOnlyList<FieldInfoEntry> ListEditableFields() => FieldCatalog.Entries;

        public bool TryGetField(string key, out string value, out string error) => FieldCatalog.TryGet(key, out value, out error);

        public bool TrySetField(string key, string value, out string error) => FieldCatalog.TrySet(key, value, out error);

        // ---------------- Snapshot ----------------

        public GameSnapshot Snapshot()
        {
            var s = new GameSnapshot();
            if (!InRun) { s.Notes.Add("No run loaded."); return s; }
            PlayerStore ps = PlayerStore.Instance;
            s.Day = StoreStation.Instance.dayCounter;
            s.Credits = ps.playerCash;
            try { s.Rent = ps.GetRentValue(); } catch (Exception) { s.Rent = ps.rentValue; }
            s.Notes.Add("Rent is due in " + ps.GetRentDayCounter() + " days.");
            s.Reputation.AddRange(ListFactions());
            StoreClient current = ps.currentClientInstance != null ? ps.currentClientInstance.GetClientBlueprint() : null;
            s.CurrentCustomer = current == null ? null : Clean(current.displayName) + " (" + current.clientFaction + ")";
            if (ps.storeClientManager.clientStack != null)
                s.Notes.Add("Customers waiting: " + ps.storeClientManager.clientStack.Count + ".");
            foreach (string id in ListAfterhourEvents())
                if (AfterhourEvents.IsActive(id)) s.Notes.Add("Night event running: " + id + ".");
            var perks = ActivePerks().Where(p => p != null).Select(p => p.id).ToList();
            if (perks.Count > 0) s.Notes.Add("Starting perks: " + string.Join(", ", perks) + ".");
            if (ModHelper.IsGameOver()) s.Notes.Add("The run has ended.");
            return s;
        }

        // ---------------- Helpers ----------------

        /// <summary>Same group names the game's own item spawner shows.</summary>
        private static string GroupName(string className)
        {
            string t = className ?? "";
            if (t.EndsWith("ItemDirectory", StringComparison.Ordinal)) t = t.Substring(0, t.Length - "ItemDirectory".Length);
            else if (t.EndsWith("Directory", StringComparison.Ordinal)) t = t.Substring(0, t.Length - "Directory".Length);
            return string.IsNullOrEmpty(t) ? className : t;
        }

        /// <summary>Strips rich-text tags (the game's names carry colour markup).</summary>
        internal static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var sb = new System.Text.StringBuilder(s.Length);
            bool inTag = false;
            foreach (char c in s)
            {
                if (c == '<') { inTag = true; continue; }
                if (c == '>' && inTag) { inTag = false; continue; }
                if (!inTag) sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }
}
