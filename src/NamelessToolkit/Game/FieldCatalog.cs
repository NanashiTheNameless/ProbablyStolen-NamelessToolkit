using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace NamelessToolkit.Game
{
    /// <summary>
    /// Generic "edit game data" support. Each editable value is one row of Data/fields.json in the
    /// mod folder: a game type, a member name, and whether it is read from the type's Instance.
    /// Access goes through ModReflect, which the game itself limits to Assembly-CSharp types, so a
    /// row can never reach System, UnityEngine or the mod loader. Adding a row needs no rebuild.
    /// </summary>
    public static class FieldCatalog
    {
        // Filled by Newtonsoft.Json from Data/fields.json, so the compiler cannot see the assignments (CS0649).
#pragma warning disable CS0649
        private sealed class Row
        {
            public string key;
            public string description;
            public string type;        // game type name, e.g. "PlayerStore"
            public string member;      // field or property name
            public bool viaInstance = true; // read from <type>.Instance (singletons) instead of static
            public string valueType = "int";
            public string min, max;
            public bool readOnly;
        }
#pragma warning restore CS0649

        private static readonly List<Row> rows = new List<Row>();
        private static readonly List<FieldInfoEntry> entries = new List<FieldInfoEntry>();

        private static bool loaded;

        public static IReadOnlyList<FieldInfoEntry> Entries { get { EnsureLoaded(); return entries; } }

        /// <summary>
        /// Loads Data/fields.json the first time it is needed. Not in Init: the game calls Init and OnEnable
        /// before it adds the mod to its list, and ReadModFileText throws "Unknown mod" until then.
        /// </summary>
        private static void EnsureLoaded()
        {
            if (loaded) return;
            if (ModHelper.GetModFolder(ModEntry.ModId) == null) return; // not registered yet, try again later
            loaded = true;
            try { Load(ModEntry.Log); }
            catch (System.Exception e) { ModEntry.Log?.Error("Could not read Data/fields.json: " + e.Message); }
        }

        private static void Load(ModLog log)
        {
            rows.Clear(); entries.Clear();
            string json = ModHelper.ReadModFileText(ModEntry.ModId, "Data/fields.json");
            if (string.IsNullOrEmpty(json)) { log.Warning("Data/fields.json not found; no raw fields to edit."); return; }
            var settings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None };
            var loaded = JsonConvert.DeserializeObject<List<Row>>(json, settings) ?? new List<Row>();
            foreach (var r in loaded)
            {
                if (string.IsNullOrEmpty(r.key) || string.IsNullOrEmpty(r.type) || string.IsNullOrEmpty(r.member)) continue;
                rows.Add(r);
                entries.Add(new FieldInfoEntry { Key = r.key, Description = r.description, ValueType = r.valueType, Min = r.min, Max = r.max, ReadOnly = r.readOnly });
            }
            log.Log($"Loaded {rows.Count} editable fields.");
        }

        private static Row Find(string key) { EnsureLoaded(); return rows.Find(r => r.key == key); }

        private static object Target(Row r, out Type t)
        {
            t = ModReflect.FindType(r.type); // refuses anything that is not a game (or our own) type
            if (t == null) return null;
            // PlayerStore.Instance and StoreStation.Instance create an empty object when no run is loaded.
            if (r.viaInstance && !ModEntry.Game.InRun) throw new InvalidOperationException("No run is loaded.");
            return r.viaInstance ? ModReflect.GetStatic<object>(t, "Instance") : null;
        }

        public static bool TryGet(string key, out string value, out string error)
        {
            value = null; error = null;
            var r = Find(key);
            if (r == null) { error = $"Unknown field '{key}'."; return false; }
            try
            {
                object target = Target(r, out Type t);
                if (t == null) { error = $"Type '{r.type}' not found."; return false; }
                object v = r.viaInstance ? ModReflect.Get<object>(target, r.member) : ModReflect.GetStatic<object>(t, r.member);
                value = Convert.ToString(v, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception e) { error = e.Message; return false; }
        }

        public static bool TrySet(string key, string value, out string error)
        {
            error = null;
            var r = Find(key);
            if (r == null) { error = $"Unknown field '{key}'."; return false; }
            if (r.readOnly) { error = $"Field '{key}' is read-only."; return false; }
            object parsed;
            try { parsed = Parse(r, value); }
            catch (Exception e) { error = $"Bad value: {e.Message}"; return false; }
            try
            {
                object target = Target(r, out Type t);
                if (t == null) { error = $"Type '{r.type}' not found."; return false; }
                if (r.viaInstance) ModReflect.Set(target, r.member, parsed);
                else ModReflect.SetStatic(t, r.member, parsed);
                return true;
            }
            catch (Exception e) { error = e.Message; return false; }
        }

        private static object Parse(Row r, string s)
        {
            var ci = CultureInfo.InvariantCulture;
            // Parsing alone enforces what the type can hold (int.Parse refuses 2147483648, and so on).
            // The row's min and max are the mod's safe range, skipped while unsafe edits are on.
            bool safe = !UnsafeEdits.Active;
            switch (r.valueType)
            {
                case "int":
                    int i = int.Parse(s, NumberStyles.Integer, ci);
                    if (safe) CheckRange(r, (long)i, long.Parse);
                    return i;
                case "long":
                    long l = long.Parse(s, NumberStyles.Integer, ci);
                    if (safe) CheckRange(r, l, long.Parse);
                    return l;
                case "float":
                    float f = float.Parse(s, NumberStyles.Float, ci);
                    if (float.IsNaN(f) || float.IsInfinity(f)) throw new FormatException("not a finite number");
                    if (safe) CheckRange(r, (double)f, double.Parse);
                    return f;
                case "double":
                    double d = double.Parse(s, NumberStyles.Float, ci);
                    if (double.IsNaN(d) || double.IsInfinity(d)) throw new FormatException("not a finite number");
                    if (safe) CheckRange(r, d, double.Parse);
                    return d;
                case "bool": return bool.Parse(s);
                default: return s;
            }
        }

        private static void CheckRange<T>(Row r, T value, Func<string, IFormatProvider, T> parse) where T : IComparable<T>
        {
            var ci = CultureInfo.InvariantCulture;
            if (r.min != null && value.CompareTo(parse(r.min, ci)) < 0)
                throw new FormatException("below " + r.min + " (turn on unsafe value edits to go further)");
            if (r.max != null && value.CompareTo(parse(r.max, ci)) > 0)
                throw new FormatException("above " + r.max + " (turn on unsafe value edits to go further)");
        }
    }
}
