using System;
using System.Collections.Generic;
using System.Linq;
using NamelessToolkit.Game;
using Newtonsoft.Json.Linq;

namespace NamelessToolkit.Extras.Ai
{
    /// <summary>
    /// The only actions the AI can take. Each maps 1:1 to an IGameBridge call, so the model can never
    /// reach game code, files or the network on its own. Write tools are flagged so the controller can
    /// ask the player to confirm them (on by default).
    /// </summary>
    public sealed class AgentTools
    {
        private sealed class Tool
        {
            public AiToolSpec Spec;
            public bool Writes;
            public Func<JObject, string> Run;
        }

        private readonly IGameBridge game;
        private readonly Dictionary<string, Tool> tools = new Dictionary<string, Tool>();

        public AgentTools(IGameBridge game)
        {
            this.game = game;

            Add("get_state", "Current day, credits, rent, reputation and the customer at the counter.", Schema(), false,
                a => JObject.FromObject(game.Snapshot()).ToString());

            Add("list_items", "Every item id the running game knows, with name and type. Optional text filter.",
                Schema(("filter", "string", "Case-insensitive substring of the id or name", false)), false,
                a =>
                {
                    string f = (string)a["filter"];
                    var items = game.ListItems().Where(i => string.IsNullOrEmpty(f)
                        || (i.Id ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0
                        || (i.Name ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0).Take(200);
                    return JArray.FromObject(items).ToString();
                });

            Add("spawn_item", "Spawn items by id.",
                Schema(("item_id", "string", "Item id from list_items", true), ("count", "integer", "1 to 999", true),
                       ("destination", "string", "Inventory, FrontCounter, BackCounter, DisplayCase or AfterhourBag", false)), true,
                a =>
                {
                    var dest = Enum.TryParse((string)a["destination"] ?? "Inventory", true, out ItemDestination d) ? d : ItemDestination.Inventory;
                    return game.SpawnItem((string)a["item_id"], (int?)a["count"] ?? 1, dest, null, out var note, out var err)
                        ? (note == null ? "ok" : "ok: " + note) : "error: " + err;
                });

            Add("add_credits", "Add (or with a negative number remove) credits.",
                Schema(("amount", "integer", "Credits to add", true)), true,
                a => game.AddCredits((long?)a["amount"] ?? 0, out var err) ? "ok" : "error: " + err);

            Add("list_factions", "Factions with their current reputation and limits.", Schema(), false,
                a => JArray.FromObject(game.ListFactions()).ToString());

            Add("set_reputation", "Set one faction's reputation.",
                Schema(("faction_id", "string", "From list_factions", true), ("value", "integer", "Within the faction's limits", true)), true,
                a => game.SetReputation((string)a["faction_id"], (int?)a["value"] ?? 0, out var err) ? "ok" : "error: " + err);

            Add("list_customers", "Customers the game can send to the counter.", Schema(), false,
                a => JArray.FromObject(game.ListCustomers()).ToString());

            Add("queue_customer", "Put a customer at the front of today's line.",
                Schema(("customer_id", "string", "From list_customers", true)), true,
                a => game.QueueCustomerNext((string)a["customer_id"], out var err) ? "ok" : "error: " + err);

            Add("list_afterhour_events", "Night events that can be started.", Schema(), false,
                a => JArray.FromObject(game.ListAfterhourEvents()).ToString());

            Add("start_afterhour_event", "Start a night event.",
                Schema(("event_id", "string", "From list_afterhour_events", true), ("days", "integer", "How many days it runs", false)), true,
                a => game.StartAfterhourEvent((string)a["event_id"], (int?)a["days"] ?? 1, out var err) ? "ok" : "error: " + err);

            Add("list_fields", "Raw game values that can be read or edited.", Schema(), false,
                a => JArray.FromObject(game.ListEditableFields()).ToString());

            Add("get_field", "Read a raw game value.", Schema(("key", "string", "From list_fields", true)), false,
                a => game.TryGetField((string)a["key"], out var v, out var err) ? v : "error: " + err);

            Add("set_field", "Write a raw game value.",
                Schema(("key", "string", "From list_fields", true), ("value", "string", "New value", true)), true,
                a => game.TrySetField((string)a["key"], (string)a["value"], out var err) ? "ok" : "error: " + err);

            Add("list_perks", "Starting perks: id, name, cost in perk points, type, whether active, and why adding or removing it is blocked. Also the point and slot budget.", Schema(), false,
                a => new JObject
                {
                    ["budget"] = JObject.FromObject(game.GetPerkBudget()),
                    ["perks"] = JArray.FromObject(game.ListStartingPerks().Select(p => new { p.Id, p.Name, p.Type, p.Cost, p.ExtraSlots, p.Active, p.BlockedReason, p.Incompatible }))
                }.ToString());

            Add("add_perk", "Give the run a starting perk, within the new game screen's point, slot and incompatibility rules.",
                Schema(("perk_id", "string", "From list_perks", true)), true,
                a => game.AddStartingPerk((string)a["perk_id"], out var err) ? "ok" : "error: " + err);

            Add("remove_perk", "Remove an active starting perk.",
                Schema(("perk_id", "string", "From list_perks", true)), true,
                a => game.RemoveStartingPerk((string)a["perk_id"], out var err) ? "ok" : "error: " + err);

            Add("list_reputation_perks", "Faction perks with their reputation threshold and whether each is on.", Schema(), false,
                a => JArray.FromObject(game.ListReputationPerks().Select(p => new { p.Id, p.Name, p.FactionId, p.Threshold, p.Unlocked, p.Forced })).ToString());

            Add(BatchTool, "Make several changes at once. The player approves the whole list with one prompt, so use this (or several tool calls in one reply) whenever the player asks for more than one change. Each entry names one change tool and its arguments, exactly as you would call it alone.",
                new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject
                    {
                        ["changes"] = new JObject
                        {
                            ["type"] = "array",
                            ["description"] = "1 to " + MaxBatch + " changes, applied in order",
                            ["items"] = new JObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JObject
                                {
                                    ["tool"] = new JObject { ["type"] = "string", ["description"] = "Name of a change tool, for example spawn_item or set_reputation" },
                                    ["arguments"] = new JObject { ["type"] = "object", ["description"] = "That tool's arguments" }
                                },
                                ["required"] = new JArray("tool", "arguments")
                            }
                        }
                    },
                    ["required"] = new JArray("changes")
                }, true, RunBatch);

            // Forcing reputation perks needs unsafe edits, which the AI never gets, so it is not offered.
            // Endings are deliberately not exposed to the AI: they end the run.
        }

        public List<AiToolSpec> Specs(bool includeWrites) =>
            tools.Values.Where(t => includeWrites || !t.Writes).Select(t => t.Spec).ToList();

        public bool IsWrite(string name) => tools.TryGetValue(name, out var t) && t.Writes;

        public const string BatchTool = "make_changes";
        private const int MaxBatch = 50;

        public string Describe(AiToolCall call) => string.Join("\n", DescribeLines(call));

        /// <summary>One plain line per change this call would make. A batch gives one line per entry.</summary>
        public List<string> DescribeLines(AiToolCall call)
        {
            var lines = new List<string>();
            if (call.Name == BatchTool)
            {
                var list = BatchEntries(call.Arguments, out string err);
                if (list == null) { lines.Add("make_changes: " + err); return lines; }
                foreach (var (name, args) in list) lines.Add(DescribeOne(name, args));
            }
            else lines.Add(DescribeOne(call.Name, call.Arguments ?? new JObject()));
            return lines;
        }

        private string DescribeOne(string name, JObject a)
        {
            string S(string k) => (string)a?[k] ?? "?";
            switch (name)
            {
                case "spawn_item": return $"Spawn {((string)a?["count"]) ?? "1"} x {ItemName(S("item_id"))} into {((string)a?["destination"]) ?? "Inventory"}";
                case "add_credits": return (((long?)a?["amount"]) ?? 0) >= 0 ? $"Add {S("amount")} credits" : $"Remove {S("amount").TrimStart('-')} credits";
                case "set_reputation": return $"Set {S("faction_id")} reputation to {S("value")}";
                case "queue_customer": return $"Send {S("customer_id")} to the counter next";
                case "start_afterhour_event": return $"Start night event {S("event_id")} for {((string)a?["days"]) ?? "1"} day(s)";
                case "set_field": return $"Set {S("key")} to {S("value")}";
                case "add_perk": return $"Add starting perk {S("perk_id")}";
                case "remove_perk": return $"Remove starting perk {S("perk_id")}";
                default: return $"{name} {(a ?? new JObject()).ToString(Newtonsoft.Json.Formatting.None)}";
            }
        }

        private string ItemName(string id)
        {
            try
            {
                var it = game.ListItems().FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
                return it != null && !string.IsNullOrEmpty(it.Name) && it.Name != id ? $"{it.Name} ({id})" : id;
            }
            catch { return id; }
        }

        /// <summary>Reads a make_changes call into (tool, arguments) pairs. Null with a reason when it can't be used.</summary>
        private List<(string, JObject)> BatchEntries(JObject args, out string err)
        {
            err = null;
            var arr = args?["changes"] as JArray;
            if (arr == null || arr.Count == 0) { err = "no changes given"; return null; }
            if (arr.Count > MaxBatch) { err = $"more than {MaxBatch} changes; split them"; return null; }
            var list = new List<(string, JObject)>();
            foreach (var entry in arr)
            {
                string name = (string)entry?["tool"];
                JToken raw = entry?["arguments"];
                JObject a = raw as JObject;
                if (a == null && raw != null && raw.Type == JTokenType.String)
                {
                    try { a = JObject.Parse((string)raw); } catch { a = null; }
                }
                if (string.IsNullOrEmpty(name) || name == BatchTool || !IsWrite(name)) { err = $"'{name}' is not a change tool"; return null; }
                list.Add((name, a ?? new JObject()));
            }
            return list;
        }

        private string RunBatch(JObject args)
        {
            var list = BatchEntries(args, out string err);
            if (list == null) return "error: " + err;
            var results = new List<string>();
            int ok = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var (name, a) = list[i];
                string r;
                try { r = tools[name].Run(a); } catch (Exception e) { r = "error: " + e.Message; }
                if (r == "ok" || r.StartsWith("ok:", StringComparison.Ordinal)) ok++;
                results.Add($"{i + 1}. {name}: {r}");
            }
            return $"{ok} of {list.Count} changes applied\n" + string.Join("\n", results);
        }

        public string Execute(AiToolCall call)
        {
            if (!tools.TryGetValue(call.Name ?? "", out var t)) return "error: unknown tool";
            // The AI always works within the safe ranges, even when the player turned on unsafe value edits.
            using (UnsafeEdits.Suspend())
            {
                try { return t.Run(call.Arguments ?? new JObject()); }
                catch (Exception e) { return "error: " + e.Message; }
            }
        }

        private void Add(string name, string description, JObject schema, bool writes, Func<JObject, string> run) =>
            tools[name] = new Tool { Spec = new AiToolSpec { Name = name, Description = description, Parameters = schema }, Writes = writes, Run = run };

        private static JObject Schema(params (string name, string type, string desc, bool required)[] props)
        {
            var p = new JObject();
            var req = new JArray();
            foreach (var x in props)
            {
                p[x.name] = new JObject { ["type"] = x.type, ["description"] = x.desc };
                if (x.required) req.Add(x.name);
            }
            return new JObject { ["type"] = "object", ["properties"] = p, ["required"] = req };
        }
    }
}
