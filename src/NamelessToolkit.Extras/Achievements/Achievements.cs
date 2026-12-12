using System;
using System.Collections.Generic;
using HarmonyLib;
using NamelessToolkit.Extras;

namespace NamelessToolkit.Extras.Achievements
{
    /// <summary>
    /// Unlocks the game's Steam achievements through the game's own AchievementTracker.Unlock, so the game's
    /// rules still apply: nothing happens while Steam isn't running or hasn't sent the player's stats yet (the
    /// mod can't tell which, so it says so), on a
    /// custom difficulty that turns achievements off, or for an achievement already earned. The mod never calls
    /// Steam itself, which is why the Mods screen doesn't list a Steam permission for it.
    ///
    /// Names are made from the IDs; Steam holds the real titles and descriptions.
    /// The IDs are private constants in AchievementTracker (1.0.1), so they are copied here; an achievement the
    /// game adds later won't show until this list is updated.
    /// </summary>
    internal static class Achievements
    {
        internal static readonly (string id, string name)[] All =
        {
            ("ACH_TUTORIAL", "Tutorial"),
            ("ACH_BUYOUT", "Buyout"),
            ("ACH_HONEST_MERCHANT", "Honest merchant"),
            ("ACH_AUTHORIZED", "Authorized"),
            ("ACH_RATS", "Rats"),
            ("ACH_RAG_TO_RICHES", "Rags to riches"),
            ("ACH_NOTHING_TO_RICHES", "Nothing to riches"),
            ("ACH_PERFECT_MEDIATOR", "Perfect mediator"),
            ("ACH_LUCKY", "Lucky"),
            ("ACH_SETTLED", "Settled"),
            ("ACH_RICH", "Rich"),
            ("ACH_LAB_PURE", "Lab pure"),
            ("ACH_HUGE_NUTRIFRUIT", "Huge nutrifruit"),
            ("ACH_PRODIGIOUS", "Prodigious"),
            ("ACH_SHINY", "Shiny"),
            ("ACH_OVERLOAD", "Overload"),
            ("ACH_MODEL_CITIZEN", "Model citizen"),
            ("ACH_AUG_HUNTER", "Aug hunter"),
            ("ACH_LOWER_LEVELS_SPECIAL", "Lower levels special"),
            ("ACH_MASTER_APPRAISER", "Master appraiser"),
            ("ACH_INDUSTRIOUS", "Industrious"),
        };

        /// <summary>Why unlocking would do nothing right now, or null when it can go through.</summary>
        internal static string BlockedReason()
        {
            if (AchievementTracker.Instance == null) return "The game's achievement tracker isn't running.";
            bool steamOn;
            try { steamOn = SteamManager.Initialized; } catch { steamOn = false; }
            if (!steamOn) return "Steam isn't running for this game, so achievements can't be unlocked.";
            if (Difficulty.AchievementsDisabledForRun()) return "This run's custom difficulty turns achievements off.";
            return null;
        }

        internal static bool Unlock(string id, out string error)
        {
            error = BlockedReason();
            if (error != null) return false;
            if (Array.FindIndex(All, a => a.id == id) < 0) { error = "Unknown achievement '" + id + "'."; return false; }
            try { UnlockPatch.Unlock(AchievementTracker.Instance, id); }
            catch (Exception e) { error = "The game's unlock failed: " + e.Message; return false; }
            ExtrasEntry.Log?.Log("Asked the game to unlock " + id + ".");
            return true;
        }

        internal static int UnlockAll(out string error)
        {
            error = BlockedReason();
            if (error != null) return 0;
            int n = 0;
            foreach (var a in All) if (Unlock(a.id, out error)) n++; else break;
            return n;
        }
    }

    /// <summary>Lets the mod call the game's private AchievementTracker.Unlock(string) as it is.</summary>
    [HarmonyPatch(typeof(AchievementTracker), "Unlock")]
    internal static class UnlockPatch
    {
        [HarmonyReversePatch]
        internal static void Unlock(AchievementTracker instance, string apiName) => throw new NotImplementedException("Harmony replaces this.");
    }
}
