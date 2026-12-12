using System;
using System.Collections.Generic;
using System.Linq;

namespace NamelessToolkit.Game
{
    /// <summary>How a spawned item should come out: as the game makes it, genuine, counterfeit, or counterfeit passing as genuine.</summary>
    public enum SpawnAuthenticity { AsMade, Genuine, Counterfeit, CounterfeitPassingAsGenuine }

    /// <summary>One thing a liquid container can be filled with. Key is what the bridge takes back; Name is shown to the player.</summary>
    public sealed class FillChoice
    {
        public string Key;
        public string Name;
    }

    /// <summary>Extra choices for the item giver. Anything an item can't take is skipped and reported in the note.</summary>
    public sealed class SpawnOptions
    {
        public SpawnAuthenticity Authenticity = SpawnAuthenticity.AsMade;
        public string FillKey;   // null or "" leaves containers as the game makes them
        public int WaterLabel;   // index into ItemFiller.WaterLabels; 0 shows what it really is
        public bool IsDefault => Authenticity == SpawnAuthenticity.AsMade && string.IsNullOrEmpty(FillKey);
    }

    /// <summary>
    /// Fills, empties and relabels liquid containers (bottles, jugs, pitchers and so on) with the game's own
    /// WaterHelper calls, and sets genuine or counterfeit on new items. The fill list is read from the game,
    /// so liquids added by updates or other mods show up on their own.
    /// </summary>
    internal static class ItemFiller
    {
        private const string ContainerTag = "LIQUID_CONTAINER_TAG";

        /// <summary>What the water label dropdown offers, and the purity each fake label shows (from the game's own ranges).</summary>
        internal static readonly string[] WaterLabels =
        {
            "Shows what it really is", "Shows as pure water", "Shows as high quality water", "Shows as base water",
        };
        private static readonly int[] LabelPurity = { 0, 9995, 9950, 9850 };

        internal static bool IsContainer(GameItem it)
        {
            try { return it != null && it.IsTag(ContainerTag); } catch { return false; }
        }

        internal static List<FillChoice> Choices()
        {
            var list = new List<FillChoice>();
            string[] names = null;
            try { names = WaterFeatureHelper.WATER_DISPLAY; } catch { }
            string[] fallback = { "Pure water", "High quality water", "Base water", "Ghostwater", "Rust water", "Gutterflow" };
            for (int g = 0; g < 6; g++)
            {
                string n = names != null && g < names.Length && !string.IsNullOrEmpty(names[g]) ? names[g] : fallback[g];
                list.Add(new FillChoice { Key = "water:" + g, Name = n });
            }
            list.Add(new FillChoice { Key = "nutrient", Name = "Nutrient solution" });
            try
            {
                foreach (var l in Liquid.Liquids)
                {
                    if (l == null || string.IsNullOrEmpty(l.identifier)) continue;
                    string n = string.IsNullOrEmpty(l.displayName) ? l.identifier : l.displayName;
                    list.Add(new FillChoice { Key = "liquid:" + l.identifier, Name = "Only " + n });
                }
            }
            catch { }
            return list;
        }

        internal static string ChoiceName(string key)
            => Choices().FirstOrDefault(c => c.Key == key)?.Name ?? key;

        /// <summary>
        /// Fills a container. With replace on it is emptied first; otherwise only the free room is filled, mixing
        /// with what is already there. A fake label only applies when it differs from what the contents really are.
        /// </summary>
        internal static bool Fill(GameItem it, string key, int label, bool replace, out string error)
        {
            error = null;
            if (!IsContainer(it)) { error = "That item doesn't hold liquid."; return false; }
            if (string.IsNullOrEmpty(key)) { error = "Pick what to fill it with."; return false; }
            try
            {
                if (replace) WaterHelper.EmptyContainer(it);
                else if (WaterHelper.GetFreeCapacity(it) <= 0) { error = "It's already full. Use Replace contents to swap what's in it."; return false; }

                if (key.StartsWith("water:", StringComparison.Ordinal) && int.TryParse(key.Substring(6), out int grade) && grade >= 0 && grade <= 5)
                    WaterHelper.AddWater(it, grade);
                else if (key == "nutrient")
                    WaterHelper.FillWithNutrientSolution(it);
                else if (key.StartsWith("liquid:", StringComparison.Ordinal))
                {
                    string id = key.Substring(7);
                    if (Liquid.GetLiquidFromId(id) == null) { error = "The game has no liquid called '" + id + "'."; return false; }
                    WaterHelper.AddMaxLiquid(it, id);
                }
                else { error = "Unknown fill choice '" + key + "'."; return false; }

                ApplyLabel(it, label);
                try { SpriteHelper.UpdateWaterContainerSprite(it); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                error = "The game refused to fill it: " + ex.Message;
                ModEntry.Log?.Log("Fill " + it.identifier + " with " + key + " failed: " + ex);
                return false;
            }
        }

        /// <summary>Makes a filled container show a water grade it may not really be, the way the game's own fake water does.</summary>
        internal static void ApplyLabel(GameItem it, int label)
        {
            if (label <= 0 || label >= LabelPurity.Length || WaterHelper.IsEmpty(it)) return;
            int fake = LabelPurity[label];
            int real = WaterHelper.GetWaterPurity(it);
            if (WaterFeatureHelper.GetPurityArrayIndex(fake) == WaterFeatureHelper.GetPurityArrayIndex(real)) return;
            WaterFeatureHelper.UpdateWaterFeatureFake(it, fake);
        }

        internal static bool Empty(GameItem it, out string error)
        {
            error = null;
            if (!IsContainer(it)) { error = "That item doesn't hold liquid."; return false; }
            try { WaterHelper.EmptyContainer(it); return true; }
            catch (Exception ex) { error = "The game refused to empty it: " + ex.Message; return false; }
        }

        /// <summary>Returns a plain summary of what is in a container, or null when it isn't one.</summary>
        internal static string Contents(GameItem it)
        {
            if (!IsContainer(it)) return null;
            try
            {
                if (WaterHelper.IsEmpty(it)) return "Empty (holds " + WaterHelper.GetTotalCapacityML(it) + " ml).";
                var parts = new List<string>();
                foreach (var l in Liquid.Liquids)
                {
                    int v = it.ReadTagInt(l.currentPart);
                    if (v > 0) parts.Add((string.IsNullOrEmpty(l.displayName) ? l.identifier : l.displayName) + " " + (v / 1000) + " ml");
                }
                return WaterHelper.GetCurrentCapacityML(it) + " of " + WaterHelper.GetTotalCapacityML(it) + " ml: " + string.Join(", ", parts) + ".";
            }
            catch { return "Holds liquid."; }
        }

        /// <summary>
        /// Sets genuine or counterfeit on an item. Cigarettes, food stamps and injectors are rebuilt the way the game
        /// builds its own (the seal, logo, lettering and serial details the inspection checks, plus the condition the
        /// label comes from), because the plain items in the spawn list carry no genuine or counterfeit condition at
        /// all. Other items use their own genuine or counterfeit condition. Returns false with no error when the item
        /// has no such form in the game.
        /// </summary>
        internal static bool SetAuthenticity(GameItem it, SpawnAuthenticity mode, out string error)
        {
            error = null;
            if (InspectKind(it) != Kind.None) return Rebuild(it, mode, out error);
            if (mode == SpawnAuthenticity.AsMade) return true;
            var d = ItemDetailsEditor.Read(it);
            var slot = d.Conditions.FirstOrDefault(c => c.IsAuthenticity);
            if (slot == null) return false;
            string genuine = ItemDetailsEditor.GenuineKey(slot), fake = ItemDetailsEditor.CounterfeitKey(slot);
            switch (mode)
            {
                case SpawnAuthenticity.Genuine:
                    if (genuine == null) return false;
                    return ItemDetailsEditor.SetCondition(it, slot.Index, genuine, genuine, out error);
                case SpawnAuthenticity.Counterfeit:
                    if (fake == null) return false;
                    return ItemDetailsEditor.SetCondition(it, slot.Index, fake, fake, out error);
                default:
                    if (fake == null || genuine == null) return false;
                    return ItemDetailsEditor.SetCondition(it, slot.Index, fake, genuine, out error);
            }
        }

        private enum Kind { None, Cigarette, Stamp, Injector }

        private static Kind InspectKind(GameItem it)
        {
            try
            {
                if (it.IsTag("CIGARETTE_TAG")) return Kind.Cigarette;
                if (it.identifier == "food_stamp" || it.state?.dict?.ContainsKey("STAMP_LOGO") == true) return Kind.Stamp;
                if (it.identifier == "large_purple_injector" || it.state?.dict?.ContainsKey("INJECTOR_INDICATOR") == true) return Kind.Injector;
            }
            catch { }
            return Kind.None;
        }

        private static readonly string[] AuthCategories = { "CATEGORY_GENUINE_CIGARETTE", "CATEGORY_GENUINE_STAMP", "CATEGORY_GENUINE_INJECTOR" };

        private static bool Rebuild(GameItem it, SpawnAuthenticity mode, out string error)
        {
            error = null;
            var kind = InspectKind(it);
            var existing = it.itemFeatures?.FirstOrDefault(f => f != null && AuthCategories.Contains(f.GetCategory()));
            if (mode == SpawnAuthenticity.AsMade)
            {
                // The plain item is built genuine; give it the matching label so it reads like the game's own.
                if (existing != null) return true;
                mode = SpawnAuthenticity.Genuine;
            }
            bool reallyFake = mode != SpawnAuthenticity.Genuine;
            bool showsGenuine = mode != SpawnAuthenticity.Counterfeit;
            try
            {
                string oldName = it.name;
                string prefix = kind == Kind.Cigarette ? "CIGARETTE_" : kind == Kind.Stamp ? "STAMP_" : "INJECTOR_";
                if (it.state?.dict != null)
                    foreach (string tag in it.state.dict.Keys.ToList())
                        if (tag.StartsWith(prefix, StringComparison.Ordinal) && tag.EndsWith("_ISSUE", StringComparison.Ordinal))
                            it.DisableTag(tag);

                ItemFeature feature;
                switch (kind)
                {
                    case Kind.Cigarette:
                        if (reallyFake) InsCigaretteHelper.SetConterfeit(it); else InsCigaretteHelper.SetGenuine(it);
                        feature = !reallyFake ? ItemFeatureList.CigaretteAuthenticity()
                                : showsGenuine ? ItemFeatureList.CigaretteFakeAuthenticity() : ItemFeatureList.CigaretteCounterfeit();
                        break;
                    case Kind.Stamp:
                        int amount = 40;
                        try { int a = it.ReadTagInt("STAMP_AMOUNT"); if (a > 0) amount = a; } catch { }
                        InsStampHelper.Init(it);
                        if (reallyFake) InsStampHelper.SetCounterfeit(it, amount); else InsStampHelper.SetGenuine(it, amount);
                        feature = !reallyFake ? ItemFeatureList.StampAuthenticity()
                                : showsGenuine ? ItemFeatureList.StampFakeAuthenticity() : ItemFeatureList.StampCounterfeit();
                        break;
                    default:
                        if (reallyFake) InsInjectorHelper.SetCounterfeit(it); else InsInjectorHelper.SetGenuine(it);
                        var real = reallyFake ? ItemFeatureList.InjectorConditionType.Counterfeit : ItemFeatureList.InjectorConditionType.Genuine;
                        var shown = showsGenuine ? ItemFeatureList.InjectorConditionType.Genuine : ItemFeatureList.InjectorConditionType.Counterfeit;
                        feature = ItemFeatureList.InjectorFeature(shown, real);
                        break;
                }
                if (existing != null) it.itemFeatures.Remove(existing);
                it.AddItemFeature(feature);
                // A counterfeit the player can already see is named like the game's own exposed fakes.
                var now = feature.GetCurrentItemCondition();
                if (!showsGenuine && now != null && now.HasOnActivateAction()) now.ExecuteOnActivateAction(it);
                else if (kind == Kind.Cigarette && showsGenuine)
                {
                    try { var fresh = DirectoryMaster.Item(it.identifier); if (fresh != null) { it.name = fresh.name; fresh.Destroy(); } } catch { it.name = oldName; }
                }
                try { it.ValidateShapeState(); } catch { }
                ModEntry.Log?.Log("Made " + it.identifier + " " + mode + ".");
                return true;
            }
            catch (Exception ex)
            {
                error = "The game refused to change it: " + ex.Message;
                ModEntry.Log?.Log("Authenticity on " + it.identifier + " failed: " + ex);
                return false;
            }
        }

        internal static bool HasInspectableForm(GameItem it) => InspectKind(it) != Kind.None;
    }
}
