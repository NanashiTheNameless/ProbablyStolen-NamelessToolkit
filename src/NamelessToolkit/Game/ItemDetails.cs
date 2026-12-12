using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NamelessToolkit.Game
{
    /// <summary>One data value stored on an item (the game calls them tags), e.g. CURRENT_CHARGE_INT or GUN_ACCURACY_TAG.</summary>
    public sealed class ItemTagInfo
    {
        public string Tag;
        public string Name;      // readable name made from the tag
        public bool Enabled;     // for plain on/off tags
        public string Kind;      // "int", "long", "float", "double", "bool", "text" or "flag"
        public string Value;     // current stored value as text ("" for a flag)
        public string Effective; // value after attachments and mods change it, when different, else null
    }

    /// <summary>One condition on an item: genuine or counterfeit, purity, freshness, equipment condition and so on.</summary>
    public sealed class ItemConditionSlot
    {
        public int Index;               // position among the item's features
        public string Category;         // e.g. CATEGORY_GENUINE_CIGARETTE
        public string CategoryName;     // e.g. "Genuine or counterfeit"
        public string ShownId, ShownName; // what customers and the player see before it is exposed
        public string RealId, RealName;   // what it really is
        public bool Exposed;
        public List<KeyValuePair<string, string>> Choices; // id, name with value change
        public bool IsAuthenticity;     // genuine or counterfeit
    }

    public sealed class ItemDetails
    {
        public List<ItemTagInfo> Tags = new List<ItemTagInfo>();
        public List<ItemConditionSlot> Conditions = new List<ItemConditionSlot>();
        public int BonusAccuracy;
        public bool CanSetAuthenticity; // genuine or counterfeit can be set (its own condition, or a cigarette, stamp or injector)
    }

    /// <summary>
    /// Reads and changes the data the game stores on one owned item: every tag value (battery charge, water
    /// amount, durability, gun accuracy, quality bonuses, ammo and so on), and its conditions, including
    /// genuine or counterfeit.
    /// </summary>
    internal static class ItemDetailsEditor
    {
        private static readonly Dictionary<string, string> CategoryNames = new Dictionary<string, string>
        {
            { "CATEGORY_GENUINE_CIGARETTE", "Genuine or counterfeit" },
            { "CATEGORY_GENUINE_STAMP", "Genuine or counterfeit" },
            { "CATEGORY_GENUINE_INJECTOR", "Genuine, counterfeit, expired or unusable" },
            { "CATEGORY_REPLICA", "Replica or real" },
            { "CATEGORY_OPEN_BOX", "Open box or factory sealed" },
            { "CATEGORY_RUSTED", "Rusted" },
            { "CATEGORY_DENTED", "Dented" },
            { "CATEGORY_EXPIRED", "Expired" },
            { "CATEGORY_INGOT_PURITY", "Ingot purity" },
            { "CATEGORY_WATER_PURITY", "Water purity" },
            { "CATEGORY_FREE", "Free" },
            { "CATEGORY_EQUIPMENT_CONDITION", "Equipment condition" },
            { "CATEGORY_CHEMICAL_PURITY", "Chemical purity" },
            { "CATEGORY_WINE_QUALITY", "Wine quality" },
        };

        /// <summary>The choice that means genuine on a genuine-or-counterfeit condition, or null.</summary>
        internal static string GenuineKey(ItemConditionSlot c) =>
            c?.Choices?.Select(x => x.Key).FirstOrDefault(k => k.IndexOf("genuine", StringComparison.OrdinalIgnoreCase) >= 0 || k == "non_replica");

        /// <summary>The choice that means counterfeit on a genuine-or-counterfeit condition, or null.</summary>
        internal static string CounterfeitKey(ItemConditionSlot c) =>
            c?.Choices?.Select(x => x.Key).FirstOrDefault(k => k.IndexOf("counterfeit", StringComparison.OrdinalIgnoreCase) >= 0 || k == "replica");

        internal static bool IsAuthenticityCategory(string cat) =>
            cat != null && (cat.StartsWith("CATEGORY_GENUINE_", StringComparison.Ordinal) || cat == "CATEGORY_REPLICA");

        internal static string KindOf(string tag, TagState s)
        {
            if (tag.EndsWith("_INT", StringComparison.Ordinal)) return "int";
            if (tag.EndsWith("_LONG", StringComparison.Ordinal)) return "long";
            if (tag.EndsWith("_FLOAT", StringComparison.Ordinal)) return "float";
            if (tag.EndsWith("_DOUBLE", StringComparison.Ordinal)) return "double";
            if (tag.EndsWith("_BOOL", StringComparison.Ordinal)) return "bool";
            if (tag.EndsWith("_STRING", StringComparison.Ordinal)) return "text";
            if (s == null) return "flag";
            if (s.valueInt != 0) return "int";
            if (s.valueLong != 0) return "long";
            if (s.valueFloat != 0f) return "float";
            if (s.valueDouble != 0.0) return "double";
            if (!string.IsNullOrEmpty(s.valueString)) return "text";
            if (s.valueBool) return "bool";
            return "flag";
        }

        private static string ValueText(string kind, TagState s)
        {
            if (s == null) return "";
            switch (kind)
            {
                case "int": return s.valueInt.ToString(CultureInfo.InvariantCulture);
                case "long": return s.valueLong.ToString(CultureInfo.InvariantCulture);
                case "float": return s.valueFloat.ToString("R", CultureInfo.InvariantCulture);
                case "double": return s.valueDouble.ToString("R", CultureInfo.InvariantCulture);
                case "bool": return s.valueBool ? "true" : "false";
                case "text": return s.valueString ?? "";
                default: return "";
            }
        }

        internal static string Readable(string tag)
        {
            string t = tag;
            foreach (var suffix in new[] { "_INT", "_LONG", "_FLOAT", "_DOUBLE", "_BOOL", "_STRING", "_TAG" })
                if (t.EndsWith(suffix, StringComparison.Ordinal)) { t = t.Substring(0, t.Length - suffix.Length); break; }
            t = t.Replace('_', ' ').ToLowerInvariant();
            return t.Length == 0 ? tag : char.ToUpperInvariant(t[0]) + t.Substring(1);
        }

        private static string ConditionName(ItemCondition c)
        {
            if (c == null) return "(none)";
            string name = GameBridge.Clean(c.display ?? c.identifier ?? "?");
            int mod = c.modValue;
            return name + (mod != 0 ? " (" + (mod > 0 ? "+" : "") + mod + "% value)" : "");
        }

        internal static ItemDetails Read(GameItem it)
        {
            var d = new ItemDetails();
            try { d.BonusAccuracy = it.bonusAccuracy; } catch { }
            if (it.state?.dict != null)
            {
                foreach (var kv in it.state.dict.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    var s = kv.Value;
                    string kind = KindOf(kv.Key, s);
                    var info = new ItemTagInfo { Tag = kv.Key, Name = Readable(kv.Key), Enabled = s != null && s.IsEnabled(), Kind = kind, Value = ValueText(kind, s) };
                    try
                    {
                        if (it.modifiedState != null && it.modifiedState.TryGetTag(kv.Key, out var m) && kind != "flag")
                        {
                            string eff = ValueText(kind, m);
                            if (eff != info.Value) info.Effective = eff;
                        }
                    }
                    catch { }
                    d.Tags.Add(info);
                }
            }
            if (it.itemFeatures != null)
            {
                for (int i = 0; i < it.itemFeatures.Count; i++)
                {
                    var f = it.itemFeatures[i];
                    if (f == null || !f.useCondition || f.realCondition == null || f.fakeCondition == null) continue;
                    string cat = f.GetCategory();
                    if (cat.Length == 0) cat = f.realCondition.category ?? "";
                    var choices = new List<KeyValuePair<string, string>>();
                    if (ItemConditionList.conditionLookup.TryGetValue(cat, out var options))
                        foreach (var c in options) choices.Add(new KeyValuePair<string, string>(c.identifier, ConditionName(c)));
                    foreach (var c in new[] { f.fakeCondition, f.realCondition })
                        if (!choices.Any(x => x.Key == c.identifier)) choices.Add(new KeyValuePair<string, string>(c.identifier, ConditionName(c)));
                    d.Conditions.Add(new ItemConditionSlot
                    {
                        Index = i, Category = cat,
                        CategoryName = CategoryNames.TryGetValue(cat, out var n) ? n : Readable(cat.StartsWith("CATEGORY_") ? cat.Substring(9) : cat),
                        ShownId = f.fakeCondition.identifier, ShownName = ConditionName(f.fakeCondition),
                        RealId = f.realCondition.identifier, RealName = ConditionName(f.realCondition),
                        Exposed = f.IsExposed(), Choices = choices, IsAuthenticity = IsAuthenticityCategory(cat),
                    });
                }
            }
            return d;
        }

        /// <summary>Sets a tag's value (and turns it on). New tags and turning tags off need unsafe edits.</summary>
        internal static bool SetTag(GameItem it, string tag, string kind, string value, bool enabled, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(tag)) { error = "Give the tag's name."; return false; }
            tag = tag.Trim();
            bool exists = it.state?.dict != null && it.state.dict.ContainsKey(tag);
            if (!exists && !UnsafeEdits.Active) { error = "Adding a new tag can change how the game treats the item. Turn on unsafe value edits first."; return false; }
            if (exists && !enabled && !UnsafeEdits.Active) { error = "Turning a tag off can change what the item is. Turn on unsafe value edits first."; return false; }
            kind = kind ?? KindOf(tag, exists ? it.state.dict[tag] : null);
            value = (value ?? "").Trim();
            Action<TagState> apply;
            switch (kind)
            {
                case "int":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv)) { error = tag + " needs a whole number."; return false; }
                    apply = s => s.SetInt(iv); break;
                case "long":
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv)) { error = tag + " needs a whole number."; return false; }
                    apply = s => s.SetLong(lv); break;
                case "float":
                    if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float fv) || float.IsNaN(fv) || float.IsInfinity(fv)) { error = tag + " needs a number, for example 0.5."; return false; }
                    apply = s => s.SetFloat(fv); break;
                case "double":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv) || double.IsNaN(dv) || double.IsInfinity(dv)) { error = tag + " needs a number, for example 0.5."; return false; }
                    apply = s => s.SetDouble(dv); break;
                case "bool":
                    if (!bool.TryParse(value, out bool bv)) { error = tag + " needs true or false."; return false; }
                    apply = s => s.SetBool(bv); break;
                case "text":
                    if (value.Length > 200) { error = "Keep text values to 200 characters."; return false; }
                    apply = s => s.SetString(value); break;
                default:
                    apply = s => { }; break;
            }
            it.ModifyTag(tag, s => { apply(s); s.SetEnabled(enabled); });
            ModEntry.Log?.Log("Set " + tag + " on " + it.identifier + (kind == "flag" ? (enabled ? " on." : " off.") : " to " + value + (enabled ? "." : " (off).")));
            return true;
        }

        internal static bool SetBonusAccuracy(GameItem it, int value, out string error)
        {
            error = null;
            if (!UnsafeEdits.Active && (value < -100 || value > 100)) { error = "Bonus accuracy must be between -100 and 100."; return false; }
            it.bonusAccuracy = value;
            ModEntry.Log?.Log("Set bonus accuracy on " + it.identifier + " to " + value + ".");
            return true;
        }

        private static ItemCondition Copy(ItemCondition c) => new ItemCondition
        {
            display = c.display, identifier = c.identifier, modValue = c.modValue, modValueDisplay = c.modValueDisplay,
            isTransformative = c.isTransformative, category = c.category, hiddenAsPublic = c.hiddenAsPublic,
            customValue = c.customValue, onActivateActionId = c.onActivateActionId, compareValue = c.compareValue,
        };

        private static ItemCondition Find(ItemFeature f, string cat, string id)
        {
            if (ItemConditionList.conditionLookup.TryGetValue(cat, out var options))
                foreach (var c in options) if (c.identifier == id) return Copy(c);
            if (f.realCondition?.identifier == id) return Copy(f.realCondition);
            if (f.fakeCondition?.identifier == id) return Copy(f.fakeCondition);
            return null;
        }

        /// <summary>
        /// Sets what an item really is and what it shows as. The game's own condition actions run, so a
        /// counterfeit cigarette packet or stamp gets the game's "counterfeit" name; going back to genuine
        /// restores the item's normal name.
        /// </summary>
        internal static bool SetCondition(GameItem it, int index, string realId, string shownId, out string error)
        {
            error = null;
            if (it.itemFeatures == null || index < 0 || index >= it.itemFeatures.Count) { error = "That condition is no longer on the item. Reopen the editor."; return false; }
            var f = it.itemFeatures[index];
            if (f == null || !f.useCondition) { error = "That condition is no longer on the item. Reopen the editor."; return false; }
            string cat = f.GetCategory(); if (cat.Length == 0) cat = f.realCondition?.category ?? "";
            var real = Find(f, cat, realId);
            var shown = Find(f, cat, shownId);
            if (real == null || shown == null) { error = "The game has no such condition for " + cat + "."; return false; }

            string oldName = it.name;
            bool hadAction = f.GetCurrentItemCondition()?.HasOnActivateAction() == true;
            f.realCondition = real;
            f.fakeCondition = shown;
            f.isFeatureMatch = real.identifier == shown.identifier;
            var now = f.GetCurrentItemCondition();
            if (now != null && now.HasOnActivateAction()) now.ExecuteOnActivateAction(it);
            else if (hadAction)
            {
                // The counterfeit actions rename the item; undo that with the item's normal name.
                try { var fresh = DirectoryMaster.Item(it.identifier); if (fresh != null) { it.name = fresh.name; fresh.Destroy(); } } catch { it.name = oldName; }
            }
            try { it.ValidateShapeState(); } catch { }
            ModEntry.Log?.Log("Set " + cat + " on " + it.identifier + ": really " + real.identifier + ", shows as " + shown.identifier + ".");
            return true;
        }

        /// <summary>Unsafe edits only: gives an item a replica (counterfeit) condition when it has no genuine or counterfeit state of its own.</summary>
        internal static bool AddReplica(GameItem it, out string error)
        {
            error = null;
            if (!UnsafeEdits.Active) { error = "Adding a condition the item doesn't normally have needs unsafe value edits on."; return false; }
            if (it.itemFeatures != null && it.itemFeatures.Any(f => f != null && IsAuthenticityCategory(f.GetCategory()))) { error = "It already has a genuine or counterfeit condition; change that one."; return false; }
            var feat = ItemFeatureList.ReplicaFeature();
            feat.realCondition = ItemConditionList.CreateReplica();
            feat.fakeCondition = ItemConditionList.CreateReplica();
            feat.isFeatureMatch = true;
            it.AddItemFeature(feat);
            ModEntry.Log?.Log("Marked " + it.identifier + " as a replica.");
            return true;
        }
    }
}
