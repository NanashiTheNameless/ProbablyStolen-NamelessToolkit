using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace NamelessToolkit.Extras.Autoplay
{
    /// <summary>
    /// Customer trades for autoplay, one step at a time: lay the items on the back counter to see the prices,
    /// maybe haggle, then pick what to buy or sell. Two ways to decide, set in Settings:
    ///  - Fixed rules: no AI calls. Buys only below the buy limit of the item's lasting value (its value without
    ///    today's market events), and lowers that limit the more of the same item the player already owns.
    ///    Sells duplicates first and sells into market spikes. Haggles only when the odds the game shows make it
    ///    worth it on average, and never past the walk-out risk the player set.
    ///  - AI decides: the AI picks the haggle and the items, from the same facts a player sees. Each question
    ///    counts against the daily AI limit; past the limit, or on any unusable answer, the fixed rules decide.
    /// </summary>
    internal static class Trader
    {
        internal const string FixedRules = "Fixed rules";
        internal const string AiDecides = "AI decides";
        internal static readonly string[] Modes = { FixedRules, AiDecides };
        private static readonly int[] HagglePercents = { 10, 25, 50, 75 };
        private static readonly int[] MarkupBudgetCuts = { 10, 15, 20, 25 }; // what the game takes off a buyer's budget per markup step

        private enum Phase { Start, BuyHaggle, BuyPick, SellLay, SellHaggle, SellPick, Barter, Done }

        private static StoreClientInstance client;
        private static Phase phase;
        private static bool waiting;            // an AI question is out
        private static int? aiPercent;          // the AI's haggle answer, when it gave a usable one
        private static List<int> aiPicks;       // the AI's item numbers, when it gave a usable answer
        private static List<GameItem> laid = new List<GameItem>();

        private static ExtrasConfig Cfg => ExtrasEntry.Config;
        private static bool AiMode => Cfg != null && Cfg.AutoplayTrades.Value == AiDecides;

        /// <summary>True while the trade with this customer still has steps to take (or waits for the AI).</summary>
        internal static bool Step(PlayerStore ps, EmporiumEntry entry, StoreClient c)
        {
            if (!ReferenceEquals(client, ps.currentClientInstance))
            {
                client = ps.currentClientInstance;
                phase = Phase.Start; waiting = false; aiPercent = null; aiPicks = null; laid.Clear();
            }
            if (waiting) return true;
            if (c.isBusinessComplete && phase != Phase.Done) phase = Phase.Done;

            switch (phase)
            {
                case Phase.Start:
                    switch (c.clientIntent)
                    {
                        case StoreClient.ClientIntent.SELL:
                        case StoreClient.ClientIntent.SELLNBUY:
                            if (c.isRegularSellDisable || !LayTheirs(entry)) { phase = c.clientIntent == StoreClient.ClientIntent.SELLNBUY ? Phase.SellLay : Phase.Done; return true; }
                            phase = Phase.BuyHaggle; return true;
                        case StoreClient.ClientIntent.BUY: phase = Phase.SellLay; return true;
                        case StoreClient.ClientIntent.BARTER: phase = Phase.Barter; return true;
                        default: phase = Phase.Done; return false;
                    }

                case Phase.BuyHaggle:
                    phase = Phase.BuyPick;
                    return Haggle(ps, entry, c, buying: true);

                case Phase.BuyPick:
                    if (!Buy(ps, entry, c)) return true; // waiting for the AI
                    phase = c.clientIntent == StoreClient.ClientIntent.SELLNBUY ? Phase.SellLay : Phase.Done;
                    return true;

                case Phase.SellLay:
                    if (!LayOurs(entry, c)) { phase = Phase.Done; return false; }
                    phase = Phase.SellHaggle; return true;

                case Phase.SellHaggle:
                    phase = Phase.SellPick;
                    return Haggle(ps, entry, c, buying: false);

                case Phase.SellPick:
                    if (!Sell(entry, c)) return true;
                    phase = Phase.Done; return true;

                case Phase.Barter:
                    phase = Phase.Done;
                    return TryBarter(c);
            }
            return false;
        }

        // ---------------- Facts a player sees ----------------

        private sealed class Line
        {
            public GameItem Item;
            public string Name;
            public long Price;      // what they ask, or what they offer
            public long Worth;      // value shown, without today's market events
            public long Today;      // value shown, with today's events
            public int Owned;       // how many of this item the player owns (not counting this one when buying)
        }

        private static Line Describe(GameItem it, Dictionary<string, int> owned)
        {
            string id = it.identifier ?? "";
            owned.TryGetValue(id, out int n);
            return new Line
            {
                Item = it,
                Name = DecisionPoints.Plain(it.GetDisplayName()),
                Price = it.GetNegociatedValue(),
                Worth = SafeValue(it, false),
                Today = SafeValue(it, true),
                Owned = n,
            };
        }

        private static long SafeValue(GameItem it, bool events)
        {
            try { return it.GetCurrentValue(false, true, events); } catch { return it.GetCurrentValue(false); }
        }

        private static Dictionary<string, int> OwnedCounts(EmporiumEntry entry)
        {
            var d = new Dictionary<string, int>();
            try
            {
                foreach (var it in entry.GetAllOwnedItems(false, false))
                {
                    string id = it.identifier ?? "";
                    d.TryGetValue(id, out int n);
                    d[id] = n + 1;
                }
            }
            catch { }
            return d;
        }

        private static List<Line> TheirLines(EmporiumEntry entry)
        {
            var owned = OwnedCounts(entry);
            return entry.backInvinvElement.childItems.Where(i => !GeneralHelper.IsItemOwned(i)).Select(i => Describe(i, owned)).ToList();
        }

        private static List<Line> OurLines(EmporiumEntry entry)
        {
            var owned = OwnedCounts(entry);
            return entry.backInvinvElement.childItems.Where(i => GeneralHelper.IsItemOwned(i) && laid.Contains(i)).Select(i => Describe(i, owned)).ToList();
        }

        // ---------------- Laying items out ----------------

        private static bool LayTheirs(EmporiumEntry entry)
        {
            foreach (var it in entry.frontInvinvElement.childItems.Where(i => !GeneralHelper.IsItemOwned(i)).ToList())
                ModHelper.MoveItemToBackCounter(it);
            return entry.backInvinvElement.childItems.Any(i => !GeneralHelper.IsItemOwned(i));
        }

        /// <summary>Shows the customer what they want from the stock room: duplicates first, then the most valuable.</summary>
        private static bool LayOurs(EmporiumEntry entry, StoreClient c)
        {
            var owned = OwnedCounts(entry);
            var wanted = entry.invElement.childItems
                .Where(i => GeneralHelper.IsItemOwned(i) && !ItemPinHelper.IsPinned(i) && c.IsClientBuyingThisItem(i))
                .OrderByDescending(i => owned.TryGetValue(i.identifier ?? "", out int n) ? n : 0)
                .ThenByDescending(i => i.GetCurrentValue(false))
                .Take(6).ToList();
            if (wanted.Count == 0) return false;
            laid = wanted;
            foreach (var it in wanted) ModHelper.MoveItemToBackCounter(it);
            return true;
        }

        // ---------------- Fixed rules ----------------

        /// <summary>The most this item is worth paying, as a share of its lasting value: lower the more the player already has.</summary>
        private static double BuyLimit(Line l)
        {
            double pct = Cfg.AutoplayBuyPercent.Value - 10.0 * Math.Max(0, l.Owned - 2);
            return Math.Max(Cfg.AutoplayBuyPercent.Value / 2.0, pct) / 100.0;
        }

        /// <summary>What the rules would buy at these prices (factor scales every asking price), and how much value it gains.</summary>
        private static List<Line> RuleBuys(List<Line> lines, long budget, double factor, out double surplus)
        {
            var keep = new List<Line>();
            surplus = 0; long spend = 0;
            foreach (var l in lines.Where(x => x.Worth > 0).OrderBy(x => x.Price * factor / x.Worth))
            {
                long ask = (long)Math.Round(l.Price * factor);
                if (ask <= l.Worth * BuyLimit(l) && spend + ask <= budget) { keep.Add(l); spend += ask; surplus += l.Worth - ask; }
            }
            return keep;
        }

        /// <summary>What the rules would sell at these offers (factor scales every offer) within the buyer's budget, and the gain over the sell limit.</summary>
        private static List<Line> RuleSells(List<Line> lines, StoreClient c, double factor, double budgetFactor, out double surplus)
        {
            var keep = new List<Line>();
            surplus = 0; long total = 0;
            double limit = Cfg.AutoplaySellPercent.Value / 100.0;
            long budget = c.useClientBudget ? (long)(c.GetBudget() * budgetFactor) : long.MaxValue;
            foreach (var l in lines.OrderByDescending(x => x.Price))
            {
                long offer = (long)Math.Round(l.Price * factor);
                if (offer >= l.Worth * limit && total + offer <= budget) { keep.Add(l); total += offer; surplus += offer - l.Worth * limit; }
            }
            return keep;
        }

        /// <summary>
        /// Picks the haggle with the best average outcome from the odds the game shows: a win changes the price,
        /// a refusal keeps it, a walk-out loses the deal and some standing with the customer's faction.
        /// 0 means don't haggle.
        /// </summary>
        private static int RulePercent(List<Line> lines, PlayerStore ps, StoreClient c, bool buying, BargainUIManager bm, out string why)
        {
            why = null;
            int risk = Cfg.AutoplayHaggleRisk.Value;
            if (risk <= 0) return 0;
            long budget = ps.playerCash - Cfg.AutoplayCashReserve.Value;
            double baseGain;
            if (buying) RuleBuys(lines, budget, 1.0, out baseGain); else RuleSells(lines, c, 1.0, 1.0, out baseGain);
            double penalty = 0.05 * lines.Sum(l => l.Price);
            double best = baseGain; int bestPct = 0;
            BargainType type = buying ? BargainType.BuyingDiscount : BargainType.Markup;
            for (int k = 0; k < HagglePercents.Length; k++)
            {
                int p = HagglePercents[k];
                double s = bm.GetBargainSuccessChance(type, p) / 100.0;
                double l = bm.GetBargainLeaveChance(type, p) / 100.0;
                if (l * 100 > risk) continue;
                double won;
                if (buying) RuleBuys(lines, budget, 1 - p / 100.0, out won);
                else RuleSells(lines, c, 1 + p / 100.0, 1 - MarkupBudgetCuts[k] / 100.0, out won);
                double ev = s * won + Math.Max(0, 1 - s - l) * baseGain - l * penalty;
                if (ev > best + 0.5) { best = ev; bestPct = p; why = $"{bm.GetBargainSuccessChance(type, p)}% chance they agree, {bm.GetBargainLeaveChance(type, p)}% they walk out"; }
            }
            return bestPct;
        }

        // ---------------- Haggling ----------------

        /// <summary>Returns true when it haggled or asked the AI this step.</summary>
        private static bool Haggle(PlayerStore ps, EmporiumEntry entry, StoreClient c, bool buying)
        {
            var bm = BargainUIManager.Instance;
            if (bm == null || c.isSecurity) return false;
            if (buying ? !bm.CanDemandBuyingDiscount() : !bm.CanOfferMarkup()) return false;
            var lines = buying ? TheirLines(entry) : OurLines(entry);
            if (lines.Count == 0) return false;

            if (AiMode && aiPercent == null && !waiting)
            {
                string q = HaggleQuestion(lines, ps, c, buying, bm);
                var askedFor = client;
                bool asked = ExtrasEntry.Agent != null && ExtrasEntry.Agent.TryAskTrade(q, answer =>
                {
                    if (!ReferenceEquals(askedFor, client)) return; // that customer has gone; the answer was about them
                    waiting = false;
                    aiPercent = ParsePercent(answer) ?? -1; // -1: unusable, fall back to the rules
                });
                if (asked)
                {
                    waiting = true;
                    phase = buying ? Phase.BuyHaggle : Phase.SellHaggle; // come back here with the answer
                    return true;
                }
            }

            int pct; string why = null;
            if (aiPercent.HasValue && aiPercent.Value >= 0) { pct = aiPercent.Value; why = "the AI's call"; }
            else pct = RulePercent(lines, ps, c, buying, bm, out why);
            aiPercent = null;
            if (pct <= 0) return false;

            if (buying) { bm.DemandBuyingDiscount(pct); Say($"Asked for {pct}% off ({why})."); }
            else { bm.OfferMarkup(pct); Say($"Asked {pct}% more ({why})."); }
            return true;
        }

        private static string HaggleQuestion(List<Line> lines, PlayerStore ps, StoreClient c, bool buying, BargainUIManager bm)
        {
            var sb = new StringBuilder();
            sb.AppendLine(buying ? "A customer is selling you these items:" : "A customer wants to buy these items from you:");
            AppendLines(sb, lines, buying);
            AppendMoney(sb, ps, c);
            BargainType type = buying ? BargainType.BuyingDiscount : BargainType.Markup;
            sb.AppendLine(buying ? "You can ask for a discount on all of them, once:" : "You can ask for more on all of them, once:");
            foreach (int p in HagglePercents)
                sb.AppendLine($"{p}%: {bm.GetBargainSuccessChance(type, p)}% chance they agree, {bm.GetBargainLeaveChance(type, p)}% chance they walk out (and your standing with their faction drops)");
            if (!buying && c.useClientBudget) sb.AppendLine("If they agree to pay more, their budget shrinks by 10 to 25%.");
            sb.AppendLine("Reply with only the percent to ask for (10, 25, 50 or 75), or 0 to not haggle.");
            return sb.ToString();
        }

        private static int? ParsePercent(string answer)
        {
            if (string.IsNullOrEmpty(answer)) return null;
            var digits = new string(answer.Trim().TakeWhile(ch => char.IsDigit(ch)).ToArray());
            if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return null;
            if (n == 0 || HagglePercents.Contains(n)) return n;
            return null;
        }

        // ---------------- Picking ----------------

        /// <summary>False while the AI's answer is out.</summary>
        private static bool Buy(PlayerStore ps, EmporiumEntry entry, StoreClient c)
        {
            var lines = TheirLines(entry);
            if (lines.Count == 0) return true;
            long budget = ps.playerCash - Cfg.AutoplayCashReserve.Value;

            List<Line> keep = PickWithAi(lines, ps, c, true, Phase.BuyPick, budget);
            if (keep == null) return false; // waiting for the AI
            string how = aiPicks != null ? " (the AI's pick)" : "";
            aiPicks = null;

            foreach (var l in lines.Where(x => !keep.Contains(x))) ModHelper.MoveItemToFrontCounter(l.Item);
            if (keep.Count == 0) { Say("Passed on " + Names(lines) + ": not worth the price."); return true; }
            NegociationUIManager.Instance.currentNegociatedItem = keep[0].Item;
            NegociationUIManager.Instance.OnBuyAllClick();
            Say("Bought " + Names(keep) + " for " + keep.Sum(x => x.Price) + " credits" + how + ".");
            return true;
        }

        private static bool Sell(EmporiumEntry entry, StoreClient c)
        {
            var lines = OurLines(entry);
            if (lines.Count == 0) return true;

            List<Line> keep = PickWithAi(lines, PlayerStore.Instance, c, false, Phase.SellPick, 0);
            if (keep == null) return false;
            string how = aiPicks != null ? " (the AI's pick)" : "";
            aiPicks = null;

            foreach (var l in lines.Where(x => !keep.Contains(x))) ModHelper.MoveItemToInventory(l.Item);
            if (keep.Count == 0) { Say("Didn't sell to this customer: their offers were too low."); return true; }
            NegociationUIManager.Instance.currentNegociatedItem = keep[0].Item;
            NegociationUIManager.Instance.OnSellAllClick();
            Say("Sold " + Names(keep) + " for " + keep.Sum(x => x.Price) + " credits" + how + ".");
            return true;
        }

        /// <summary>
        /// The items to trade: the AI's pick in AI mode (null while its answer is out), the rules otherwise or
        /// when the AI can't be asked or gave no usable answer.
        /// </summary>
        private static List<Line> PickWithAi(List<Line> lines, PlayerStore ps, StoreClient c, bool buying, Phase here, long budget)
        {
            if (AiMode && aiPicks == null)
            {
                var sb = new StringBuilder();
                sb.AppendLine(buying ? "A customer is selling you these items at these prices:" : "A customer offers these prices for your items:");
                AppendLines(sb, lines, buying);
                AppendMoney(sb, ps, c);
                sb.AppendLine(buying ? "Reply with only the numbers of the items to buy, separated by commas, or none."
                                     : "Reply with only the numbers of the items to sell, separated by commas, or none.");
                int count = lines.Count;
                var askedFor = client;
                bool asked = ExtrasEntry.Agent != null && ExtrasEntry.Agent.TryAskTrade(sb.ToString(), answer =>
                {
                    if (!ReferenceEquals(askedFor, client)) return; // that customer has gone; the answer was about them
                    waiting = false;
                    aiPicks = ParsePicks(answer, count) ?? new List<int> { -1 };
                });
                if (asked) { waiting = true; phase = here; return null; }
            }

            if (aiPicks != null && !(aiPicks.Count == 1 && aiPicks[0] == -1))
            {
                var chosen = aiPicks.Where(i => i >= 0 && i < lines.Count).Select(i => lines[i]).ToList();
                if (buying)
                {
                    // Never past the cash the player keeps back, whatever the AI said.
                    var within = new List<Line>(); long spend = 0;
                    foreach (var l in chosen) if (spend + l.Price <= budget) { within.Add(l); spend += l.Price; }
                    return within;
                }
                if (c.useClientBudget)
                {
                    var within = new List<Line>(); long total = 0;
                    foreach (var l in chosen) if (total + l.Price <= c.GetBudget()) { within.Add(l); total += l.Price; }
                    return within;
                }
                return chosen;
            }
            aiPicks = null;
            return buying ? RuleBuys(lines, budget, 1.0, out _) : RuleSells(lines, c, 1.0, 1.0, out _);
        }

        private static List<int> ParsePicks(string answer, int count)
        {
            if (string.IsNullOrWhiteSpace(answer)) return null;
            string a = answer.Trim().ToLowerInvariant();
            if (a.StartsWith("none")) return new List<int>();
            var picks = new List<int>();
            foreach (var part in a.Split(new[] { ',', ' ', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = part.Trim('.', ')', '#');
                if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return null;
                if (n < 1 || n > count) return null;
                if (!picks.Contains(n - 1)) picks.Add(n - 1);
            }
            return picks;
        }

        private static void AppendLines(StringBuilder sb, List<Line> lines, bool buying)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                var l = lines[i];
                string today = l.Today != l.Worth ? $" (today's market puts it at {l.Today})" : "";
                sb.AppendLine($"{i + 1}. {l.Name}: {(buying ? "asking" : "offering")} {l.Price}, value shown {l.Worth}{today}, you own {l.Owned}");
            }
        }

        private static void AppendMoney(StringBuilder sb, PlayerStore ps, StoreClient c)
        {
            sb.AppendLine($"Your cash: {ps.playerCash}. Keep at least {Cfg.AutoplayCashReserve.Value} back.");
            if (c.useClientBudget) sb.AppendLine($"The customer's budget: {c.GetBudget()}.");
        }

        // ---------------- Barter ----------------

        private static bool TryBarter(StoreClient c)
        {
            if (c.barterOffer == null || !c.barterOffer.IsBarterAcceptable()) return false;
            var entry = EmporiumEntry.Instance;
            long get = entry.GetAllNonOwnedItem().Sum(i => i.GetCurrentValue(false));
            long give = entry.backInvinvElement.childItems.Concat(entry.frontInvinvElement.childItems)
                .Where(GeneralHelper.IsItemOwned).Sum(i => i.GetCurrentValue(false));
            if (get < give) { Say("Turned down a trade: you'd give more than you get."); return false; }
            NegociationUIManager.Instance.OnOfferAcceptClick();
            Say("Took a barter offer.");
            return true;
        }

        private static string Names(List<Line> lines)
        {
            var names = lines.Select(l => l.Name).ToList();
            return names.Count <= 3 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + " and " + (names.Count - 3) + " more";
        }

        private static void Say(string text)
        {
            ExtrasEntry.Log?.Log("Autoplay: " + text);
            ExtrasEntry.Agent?.Transcript("Autoplay: " + text);
        }
    }
}
