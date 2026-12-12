using System;
using System.Collections.Generic;
using System.Linq;

namespace NamelessToolkit.Game
{
    public sealed class FeatureInfo
    {
        public string Key;          // "net:ID", "phone:NUMBER", "svc:ID" or "flag:NAME"
        public string Group;        // section shown in the window
        public string Name;
        public string Detail;       // what unlocking does, shown as a tooltip
        public bool Unlocked;
        public string Blocked;      // why it can't be unlocked now, or null
        public string Button;       // "Unlock", "Use free" or "Make callable"
        public bool InUnlockAll;    // part of "Unlock everything"
    }

    /// <summary>
    /// The game's unlockable features, read from the running game: every upgrade in Joe Wild's network
    /// (suppliers, water taps and the water trader, gun permits, vending machine and fountain, retired experts,
    /// renovations, the marketplace, and any a mod adds), phone contacts, store services, and the store features
    /// the game's own "skip intro" turns on. Network upgrades are unlocked with the game's own Unlock(), so
    /// they do what buying them does (cards, phone contacts, starter kits, visitors), only without the cost.
    /// </summary>
    internal static class FeatureUnlocks
    {
        internal const string GroupNetwork = "Joe Wild's network";
        internal const string GroupPhone = "Phone contacts";
        internal const string GroupServices = "Store services";
        internal const string GroupStore = "Store features";

        private sealed class Flag
        {
            public string Id, Name, Detail;
            public Func<bool> IsOn;
            public Func<string> Blocked;
            public Action Turn;
        }

        private static PlayerStore P => PlayerStore.Instance;

        private static readonly Flag[] Flags =
        {
            new Flag { Id = "network", Name = "Joe Wild's network",
                Detail = "Makes Joe Wild's network screen and his assistant's phone line available, and puts Joe Wild's card in your dossier if you don't have one. The game's skip-intro does the same.",
                IsOn = () => P.isNetworkIntroduced,
                Turn = () =>
                {
                    P.isNetworkIntroduced = true;
                    var wild = StorePhoneClient.GetWildPhoneClient();
                    if (wild != null && wild.phoneState != StorePhoneClient.PhoneState.Cooldown)
                    { wild.phoneState = StorePhoneClient.PhoneState.Regular; wild.dialedBefore = true; }
                    if (!GameBridge.OwnedItems().Any(p => p.item.identifier == "joe_card") && EmporiumEntry.Instance != null)
                        GraphUtils.TryAcceptAllOrDestroy(EmporiumEntry.Instance.dossier, DirectoryMaster.Item("joe_card"));
                } },
            new Flag { Id = "newspaper", Name = "Newspaper", Detail = "The daily newspaper.",
                IsOn = () => P.isNewspaperUnlocked, Turn = () => P.isNewspaperUnlocked = true },
            new Flag { Id = "afterhours", Name = "Night events (after hours)", Detail = "Marks the after-hours part of the day as introduced.",
                IsOn = () => P.isAfterhoursIntroduced, Turn = () => P.isAfterhoursIntroduced = true },
            new Flag { Id = "bargain", Name = "Bargaining", Detail = "Marks bargaining as introduced.",
                IsOn = () => P.isBargainIntroduced, Turn = () => P.isBargainIntroduced = true },
            new Flag { Id = "contraband", Name = "Contraband", Detail = "Marks contraband as introduced.",
                IsOn = () => P.isContrabandIntroduced, Turn = () => P.isContrabandIntroduced = true },
            new Flag { Id = "stolen", Name = "Stolen items", Detail = "Marks stolen items as introduced.",
                IsOn = () => P.isStolenItemIntroduced, Turn = () => P.isStolenItemIntroduced = true },
            new Flag { Id = "display_case", Name = "Display case", Detail = "Marks the display case as introduced.",
                IsOn = () => P.isDisplayCaseIntroduced, Turn = () => P.isDisplayCaseIntroduced = true },
            new Flag { Id = "security_record", Name = "Security record", Detail = "Marks the security record as introduced.",
                IsOn = () => P.isSecurityRecordIntroduced, Turn = () => P.isSecurityRecordIntroduced = true },
            new Flag { Id = "injector", Name = "Injectors", Detail = "Marks injectors as introduced.",
                IsOn = () => P.isInjectorIntroduced, Turn = () => P.isInjectorIntroduced = true },
            new Flag { Id = "stamp", Name = "Food stamps (commissary)", Detail = "Marks food stamps as introduced.",
                IsOn = () => P.isStampIntroduced,
                Blocked = () => StartingPerk.IsBannedCommissary() ? "One of this run's starting perks bans the commissary." : null,
                Turn = () => P.isStampIntroduced = true },
            new Flag { Id = "visual_inspection", Name = "Visual inspection", Detail = "Marks inspecting items by eye as introduced.",
                IsOn = () => P.isVisualInspectionIntroduced,
                Blocked = () => SpecialistHelper.CanInspectVisually() ? null : "This run can't inspect visually yet (the game ties it to the Counterfeit spotting upgrade or a specialist).",
                Turn = () => P.isVisualInspectionIntroduced = true },
            new Flag { Id = "jackson", Name = "Dr. Jackson", Detail = "Marks Dr. Jackson as introduced, as the game's skip-intro does.",
                IsOn = () => P.storeClientData != null && P.storeClientData.isJacksonIntroduced,
                Turn = () => { if (P.storeClientData != null) P.storeClientData.isJacksonIntroduced = true; } },
            new Flag { Id = "business_permit", Name = "Business permit", Detail = "Gives the store its business permit.",
                IsOn = () => P.hasBusinessPermit, Turn = () => P.hasBusinessPermit = true },
            new Flag { Id = "shotgun", Name = "Shotgun behind the counter",
                Detail = "Uses the game's own shotgun unlock. In the game this also starts the aug storyline (aug sightings begin), so that starts too.",
                IsOn = () => P.isShootingUnlocked, Turn = () => Shotgun.Unlock() },
        };

        internal static List<FeatureInfo> List()
        {
            var list = new List<FeatureInfo>();
            var p = P;

            foreach (var f in Flags)
            {
                bool on = false; string blocked = null;
                try { on = f.IsOn(); blocked = on ? null : f.Blocked?.Invoke(); } catch (Exception e) { blocked = "Can't read it: " + e.Message; }
                list.Add(new FeatureInfo { Key = "flag:" + f.Id, Group = GroupStore, Name = f.Name, Detail = f.Detail, Unlocked = on, Blocked = blocked, Button = "Unlock", InUnlockAll = true });
            }

            if (p.networkUpgrade != null)
            {
                var order = new List<string>();
                try { order = NetworkUpgrade.GetDefinitionsInOrder().Select(d => d.id).ToList(); } catch { }
                foreach (var id in p.networkUpgrade.Keys) if (!order.Contains(id)) order.Add(id);
                foreach (var id in order)
                {
                    if (!p.networkUpgrade.TryGetValue(id, out var u) || u == null) continue;
                    string title = id, tab = "", desc = "";
                    try { title = GameBridge.Clean(u.GetLocalizedTitle()); } catch { }
                    try { tab = GameBridge.Clean(NetworkUpgrade.GetTabLabel(u.tab)); } catch { }
                    try { desc = GameBridge.Clean(u.GetLocalizedDescription()); } catch { }
                    bool hidden = false;
                    try { hidden = NetworkUpgrade.IsHiddenForRun(id); } catch { }
                    string blocked = null;
                    if (hidden && !UnsafeEdits.Active) blocked = "The game hides this one in this run (for example the Advanced tab before the store property is paid off). Turn on unsafe value edits to unlock it anyway.";
                    var missing = MissingPrerequisites(u);
                    list.Add(new FeatureInfo
                    {
                        Key = "net:" + id, Group = GroupNetwork,
                        Name = title + (string.IsNullOrEmpty(tab) ? "" : " (" + tab + ")"),
                        Detail = id + (desc.Length > 0 ? "\n" + desc : "") + (u.source != null && u.source.Length > 0 ? "\nAdded by mod: " + u.source : "")
                            + (missing.Count > 0 ? "\nAlso unlocks first: " + string.Join(", ", missing) : "")
                            + (u.isRepeatable ? "\nRepeatable: each use applies its effect once, free." : ""),
                        Unlocked = !u.isRepeatable && u.IsUnlocked(),
                        Blocked = blocked,
                        Button = u.isRepeatable ? "Use free" : "Unlock",
                        InUnlockAll = !u.isRepeatable && !hidden,
                    });
                }
            }

            if (p.storeService != null)
                foreach (var s in p.storeService)
                {
                    if (s == null || s.isMandatory) continue;
                    list.Add(new FeatureInfo
                    {
                        Key = "svc:" + s.id, Group = GroupServices, Name = GameBridge.Clean(s.displayName ?? s.id),
                        Detail = s.id + (string.IsNullOrEmpty(s.description) ? "" : "\n" + GameBridge.Clean(s.description)) + "\nMakes the service available in the services list. Turning it on and paying for it stays up to you.",
                        Unlocked = s.unlocked, Button = "Unlock", InUnlockAll = true,
                    });
                }

            if (p.PhoneClientDict != null)
                foreach (var kv in p.PhoneClientDict.OrderBy(k => k.Key))
                {
                    var c = kv.Value;
                    if (c == null) continue;
                    string name = c.displayName ?? kv.Key.ToString();
                    try { name = c.GetLocalizedDisplayName(); } catch { }
                    bool ready = c.phoneState == StorePhoneClient.PhoneState.Regular && c.dialedBefore;
                    bool cooling = c.phoneState == StorePhoneClient.PhoneState.Cooldown;
                    string blocked = PhoneBlocked(kv.Key);
                    list.Add(new FeatureInfo
                    {
                        Key = "phone:" + kv.Key, Group = GroupPhone, Name = GameBridge.Clean(name) + " (" + kv.Key + ")",
                        Detail = "Now: " + c.phoneState + (cooling ? ", " + c.currentCooldown + " days until they answer again" : "")
                            + "\nMakes them answer as a regular contact, skipping their first-call introduction, the way the game's skip-intro and the Supplier connection perk do. A contact on cooldown answers again right away."
                            + PhoneNote(kv.Key),
                        Unlocked = ready, Blocked = ready ? null : blocked, Button = cooling ? "End cooldown" : "Make callable", InUnlockAll = !cooling,
                    });
                }
            return list;
        }

        // Odin (the Revolution's merchant) is the one contact the game turns off again by itself: calling him while
        // the REV_BLACKLISTED reputation perk is on (Revolution reputation -40 or lower) makes him hang up and sets
        // his phone back to not answering. The perk follows the reputation, so raising it above -40 clears it.
        private static string PhoneBlocked(long number)
        {
            if (number != StorePhoneClient.REV_MERCHANT_NUMBER) return null;
            try
            {
                if (StoreReputation.IsPerkUnlocked("REV_BLACKLISTED"))
                    return "Revolution reputation is -40 or lower, so Odin hangs up and stops answering again when you call. Raise it above -40 in Credits and reputation first, or turn on unsafe value edits to do it anyway.";
            }
            catch { }
            return null;
        }

        private static string PhoneNote(long number)
        {
            if (number != StorePhoneClient.REV_MERCHANT_NUMBER) return "";
            string note = "\nOdin only visits after a call where you pick the $ answer, two days later. He turns calls down during a crackdown, and reporting him turns his phone off again.";
            try { if (StartingPerk.IsKnownSnitch()) note += "\nThis run's Known Snitch starting perk keeps wanted customers, Odin included, from visiting at all."; }
            catch { }
            return note;
        }

        private static List<string> MissingPrerequisites(NetworkUpgrade u)
        {
            var result = new List<string>();
            var seen = new HashSet<string>();
            void Walk(NetworkUpgrade x)
            {
                if (x?.prerequisite == null) return;
                foreach (var pre in x.prerequisite)
                {
                    if (!seen.Add(pre)) continue;
                    if (P.networkUpgrade.TryGetValue(pre, out var pu) && pu != null && !pu.IsUnlocked())
                    {
                        Walk(pu);
                        string t = pre; try { t = GameBridge.Clean(pu.GetLocalizedTitle()); } catch { }
                        result.Add(t);
                    }
                }
            }
            Walk(u);
            return result;
        }

        internal static bool Unlock(string key, out string error)
        {
            error = null;
            int colon = key?.IndexOf(':') ?? -1;
            if (colon < 0) { error = "Unknown feature."; return false; }
            string kind = key.Substring(0, colon), id = key.Substring(colon + 1);
            try
            {
                switch (kind)
                {
                    case "flag":
                        var f = Flags.FirstOrDefault(x => x.Id == id);
                        if (f == null) { error = "Unknown feature " + id + "."; return false; }
                        if (f.IsOn()) return true;
                        string b = f.Blocked?.Invoke();
                        if (b != null && !UnsafeEdits.Active) { error = f.Name + ": " + b; return false; }
                        f.Turn();
                        ModEntry.Log?.Log("Unlocked " + f.Name + ".");
                        return true;

                    case "net":
                        if (!P.networkUpgrade.TryGetValue(id, out var u) || u == null) { error = "This run has no upgrade " + id + "."; return false; }
                        bool hidden = false; try { hidden = NetworkUpgrade.IsHiddenForRun(id); } catch { }
                        if (hidden && !UnsafeEdits.Active) { error = "The game hides " + id + " in this run. Turn on unsafe value edits to unlock it anyway."; return false; }
                        if (!u.isRepeatable && u.IsUnlocked()) return true;
                        UnlockPrerequisites(u, new HashSet<string>());
                        u.Unlock(); // the game's own unlock: runs its unlock action and tells other mods
                        ModEntry.Log?.Log((u.isRepeatable ? "Used " : "Unlocked ") + id + " for free.");
                        return true;

                    case "svc":
                        var s = P.storeService?.FirstOrDefault(x => x != null && x.id == id);
                        if (s == null) { error = "This run has no service " + id + "."; return false; }
                        s.unlocked = true; s.introduced = true;
                        ModEntry.Log?.Log("Unlocked the " + id + " service.");
                        return true;

                    case "phone":
                        if (!long.TryParse(id, out long number) || !P.PhoneClientDict.TryGetValue(number, out var c) || c == null)
                        { error = "No phone contact " + id + "."; return false; }
                        string pb = PhoneBlocked(number);
                        if (pb != null && !UnsafeEdits.Active) { error = pb; return false; }
                        c.currentCooldown = 0;
                        c.phoneState = StorePhoneClient.PhoneState.Regular;
                        c.dialedBefore = true;
                        ModEntry.Log?.Log("Phone contact " + id + " now answers.");
                        return true;
                }
            }
            catch (Exception e) { error = "The game's unlock for " + id + " failed: " + e.Message; return false; }
            error = "Unknown feature."; return false;
        }

        private static void UnlockPrerequisites(NetworkUpgrade u, HashSet<string> seen)
        {
            if (u?.prerequisite == null) return;
            foreach (var pre in u.prerequisite)
            {
                if (!seen.Add(pre)) continue;
                if (P.networkUpgrade.TryGetValue(pre, out var pu) && pu != null && !pu.IsUnlocked())
                {
                    UnlockPrerequisites(pu, seen);
                    pu.Unlock();
                    ModEntry.Log?.Log("Unlocked " + pre + " first (needed by " + u.id + ").");
                }
            }
        }

        /// <summary>Unlocks every feature in the group (or all groups when null) that is part of "unlock all".</summary>
        internal static int UnlockAll(string groupOrNull, out List<string> problems) => UnlockAll(groupOrNull, null, out problems);

        /// <summary>As UnlockAll, limited to the given keys when onlyKeys is not null (the list a filter shows).</summary>
        internal static int UnlockAll(string groupOrNull, ICollection<string> onlyKeys, out List<string> problems)
        {
            problems = new List<string>();
            int n = 0;
            // Network first: some upgrades turn on services and phone contacts the same way buying them would.
            foreach (var g in new[] { GroupStore, GroupNetwork, GroupServices, GroupPhone })
            {
                if (groupOrNull != null && g != groupOrNull) continue;
                foreach (var f in List().Where(x => x.Group == g && x.InUnlockAll && !x.Unlocked && x.Blocked == null && (onlyKeys == null || onlyKeys.Contains(x.Key))))
                {
                    if (Unlock(f.Key, out var e)) n++;
                    else problems.Add(e);
                }
            }
            return n;
        }
    }
}
