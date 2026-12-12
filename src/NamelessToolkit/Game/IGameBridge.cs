using System.Linq;
using System.Collections.Generic;

namespace NamelessToolkit.Game
{
    /// <summary>
    /// Everything the editor UI and the AI helper may do to the game goes through this interface.
    /// The AI never calls game code directly: it can only request one of these operations, so the
    /// set of things it can change is exactly the set listed here.
    /// Every list is read from the running game each time it is asked for, never hard-coded,
    /// so items, factions, events and endings added by updates or other mods show up on their own.
    /// </summary>
    public interface IGameBridge
    {
        bool InRun { get; }

        // Items
        IReadOnlyList<ItemInfo> ListItems();
        ItemInfo DescribeItem(string itemId); // name, value and source mod; cached, costs one factory call
        UnityEngine.Sprite GetItemSprite(string itemId);
        IReadOnlyList<string> ListUpgradeableStorage();
        bool SpawnMaxedStorage(string itemId, ItemDestination destination, out string error);
        bool SpawnItem(string itemId, int count, ItemDestination destination, out string error);
        // The item giver's extra choices: genuine or counterfeit, and what liquid containers come filled with.
        // note says what an item couldn't take (no counterfeit form, doesn't hold liquid), or null.
        bool SpawnItem(string itemId, int count, ItemDestination destination, SpawnOptions options, out string note, out string error);
        IReadOnlyList<FillChoice> ListFillChoices();

        // The tags customers buy by (FOOD, WEAPON, CONTRABAND and so on), read from the game, with the game's names.
        IReadOnlyList<KeyValuePair<string, string>> ListBuyingTags();
        void DescribeAllItems(); // fills BuyTags for every item once, so the item list can be filtered by them
        CustomerBuying GetCustomerBuying(bool checkEveryItem); // the customer at the counter, or null when none; checkEveryItem runs the game's own check on every item (cached per customer)

        // Items the player owns, one entry per stack, wherever they are. Editor windows only: the AI helper
        // has no way to call these, so it can't delete or change items.
        IReadOnlyList<OwnedItemInfo> ListOwnedItems(string itemIdOrNull);
        bool DeleteOwnedItem(OwnedItemInfo item, out string error);
        /// <summary>Makes exact copies of an owned item, with everything inside it, through the game's own save format.</summary>
        bool DuplicateOwnedItem(OwnedItemInfo item, int copies, out string note, out string error);
        bool DeleteAllOwned(string itemId, out int stacksDeleted, out string error);
        bool EditOwnedItem(OwnedItemInfo item, OwnedItemEdit edit, out string error);
        ItemDetails GetItemDetails(OwnedItemInfo item);  // every data value and condition on the item, or null
        bool SetItemTag(OwnedItemInfo item, string tag, string kind, string value, bool enabled, out string error);
        bool SetItemCondition(OwnedItemInfo item, int conditionIndex, string realId, string shownId, out string error);
        bool SetItemBonusAccuracy(OwnedItemInfo item, int value, out string error);
        bool AddItemReplica(OwnedItemInfo item, out string error);
        bool SetItemAuthenticity(OwnedItemInfo item, SpawnAuthenticity mode, out string error); // the way the game builds its own
        string GetContainerContents(OwnedItemInfo item); // null when it doesn't hold liquid
        bool FillOwnedContainer(OwnedItemInfo item, string fillKey, int waterLabel, bool replace, out string error);
        bool EmptyOwnedContainer(OwnedItemInfo item, out string error);

        // Unlockable features: Joe Wild's network, store services, phone contacts, store features.
        // Editor windows only.
        IReadOnlyList<FeatureInfo> ListFeatures();
        bool UnlockFeature(string key, out string error);
        int UnlockAllFeatures(string groupOrNull, out List<string> problems);
        /// <summary>Unlocks only the listed keys (still locked, not blocked) in the group, or in every group when it is null.</summary>
        int UnlockAllFeatures(string groupOrNull, ICollection<string> onlyKeys, out List<string> problems);

        // Credits
        long GetCredits();
        bool AddCredits(long delta, out string error);
        bool SetCredits(long value, out string error);

        // Reputation
        IReadOnlyList<FactionInfo> ListFactions();
        bool SetReputation(string factionId, int value, out string error);

        // Customers and encounters
        IReadOnlyList<CustomerInfo> ListCustomers();
        bool QueueCustomerNext(string customerId, out string error);
        IReadOnlyList<string> ListAfterhourEvents();
        string DescribeAfterhourEvent(string eventId);
        bool StartAfterhourEvent(string eventId, int days, out string error);
        bool EndAfterhourEvent(string eventId, out string error);

        // Starting perks (the perks picked on the new game screen) and reputation perks.
        IReadOnlyList<StartingPerkInfo> ListStartingPerks();
        PerkBudget GetPerkBudget();
        bool AddStartingPerk(string perkId, out string error);
        bool RemoveStartingPerk(string perkId, out string error);
        IReadOnlyList<ReputationPerkInfo> ListReputationPerks();
        bool ReachReputationPerk(string perkId, out string error);           // sets the faction to the perk's threshold
        bool ForceReputationPerk(string perkId, bool on, out string error);  // unsafe edits only

        // Endings
        IReadOnlyList<string> ListEndings();
        bool TriggerEnding(string endingId, out string error);

        // Raw data editing (whitelisted fields only, see FieldCatalog)
        IReadOnlyList<FieldInfoEntry> ListEditableFields();
        bool TryGetField(string key, out string value, out string error);
        bool TrySetField(string key, string value, out string error);

        // Snapshot for the AI: a compact, serialisable description of the current state.
        GameSnapshot Snapshot();
    }

    public enum ItemDestination { Inventory, FrontCounter, BackCounter, DisplayCase, AfterhourBag }

    public sealed class ItemInfo
    {
        public string Id;
        public string Name;
        public string Type;
        public long BaseValue;
        public string SourceModId; // null for vanilla
        public List<string> BuyTags; // the customer buying tags the item has (FOOD, WEAPON, ...); null until described
    }

    /// <summary>What the customer at the counter is buying, as the game's negotiation tablet lists it.</summary>
    public sealed class CustomerBuying
    {
        public string Name;
        public bool IsBuying;                // false when the customer is here to sell, talk, rent and so on
        public string Intent;                // what they are here for, in plain words
        public List<string> Tags = new List<string>();
        public List<string> ItemIds = new List<string>();
        public bool Everything;             // ALL_TYPE
        public bool EverythingButContraband; // ALL_TYPE_EXCEPT_CONTRABAND
        public HashSet<string> ItemsTheyBuy; // every spawnable item the game's own check says they would buy

        public bool Matches(ItemInfo i)
        {
            if (!IsBuying) return false;
            if (ItemsTheyBuy != null) return ItemsTheyBuy.Contains(i.Id);
            if (Everything || ItemIds.Contains(i.Id)) return true;
            var t = i.BuyTags ?? new List<string>();
            if (EverythingButContraband) return !t.Contains("CONTRABAND");
            return t.Any(Tags.Contains);
        }
    }

    public sealed class OwnedItemInfo
    {
        public string Id;
        public string Name;          // the game's name, or the custom name when one is set
        public string CustomName;    // null when none
        public string Location;      // which part of the store, e.g. "Bag" or "Display case"
        public string Container;     // the item it sits inside, or null
        public int Count;            // units in this stack
        public int MaxCount;         // the most this stack can hold where it is now
        public long UnitValue;       // base value of one unit, before the market and markups
        public bool Stolen;
        public int Heat;             // stolen items: chance in percent that an inspector finds it
        public int ContainedItems;   // items inside it, deleted with it
        public bool OnFrontCounter;  // may be part of a deal in progress
        public List<string> BuyTags; // the customer buying tags the item has (FOOD, WEAPON, ...)
        public bool CustomerWants;   // the customer at the counter would buy it, by the game's own check
        internal object Handle;      // the game object; checked before every change
    }

    /// <summary>Only the non-null fields are changed.</summary>
    public sealed class OwnedItemEdit
    {
        public string CustomName;    // "" clears it
        public int? Count;
        public long? UnitValue;
        public bool? Stolen;
        public int? Heat;
    }

    public sealed class FactionInfo
    {
        public string Id;
        public string Name;
        public int Value;
        public int Min;
        public int Max;
    }

    public sealed class CustomerInfo
    {
        public string Id;
        public string Name;
        public string Faction;
        public string Notes;
    }

    public sealed class FieldInfoEntry
    {
        public string Key;          // stable key the UI and the AI use, e.g. "store.rent"
        public string Description;
        public string ValueType;    // "int", "float", "bool", "string"
        public string Min, Max;     // optional safe bounds, as strings (ignored while unsafe edits are on)
        public bool ReadOnly;
    }

    public sealed class StartingPerkInfo
    {
        public string Id;
        public string Name;
        public string Description;
        public string Type;          // POSITIVE, NEGATIVE or NEUTRAL
        public int Cost;             // perk points; negative perks give points back
        public int ExtraSlots;       // maxSlot: extra perk slots this perk grants
        public bool MindEditable;    // the in-game Mind Reprogrammer may toggle it
        public List<string> Incompatible = new List<string>();
        public string SourceModId;   // null for vanilla
        public bool Active;
        public string BlockedReason; // why adding it would break a game rule, or null
    }

    public sealed class PerkBudget
    {
        public int PointsUsed;
        public int PointsMax;
        public int Count;
        public int CountMax;
    }

    public sealed class ReputationPerkInfo
    {
        public string Id;
        public string Name;
        public string Description;
        public string FactionId;
        public string FactionName;
        public int Threshold;        // reached at or above it, or at or below it when negative
        public bool Unlocked;        // from reputation
        public bool Forced;          // isAlwaysActive
    }

    public sealed class GameSnapshot
    {
        public int Day;
        public long Credits;
        public long Rent;
        public List<FactionInfo> Reputation = new List<FactionInfo>();
        public List<string> InventorySummary = new List<string>();
        public string CurrentCustomer;
        public List<string> Notes = new List<string>();
    }
}
