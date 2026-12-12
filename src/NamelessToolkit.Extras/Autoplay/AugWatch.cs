using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace NamelessToolkit.Extras.Autoplay
{
    /// <summary>
    /// "Mod aims and inspects": autoplay looks over each customer for the signs of an aug a player can see,
    /// and shoots only when one of them is certain. It never reads the hidden "is an aug" flag on its own:
    ///  - the customer stands frozen or shakes in place instead of the normal idle sway (read from what the
    ///    game is drawing right now, through the patch below);
    ///  - the customer's sprite shows aug parts (the game only gives those sprites to augs);
    ///  - the player's aug scanner, when they own one with a charged battery, says "aug detected"
    ///    (autoplay presses it the way the player would, which uses 25 of the battery's charge).
    /// A customer whose clothes just don't match their name is left alone, because ordinary customers can look
    /// like that too. The magnifier opens for a moment for each customer once augs can show up, so the player
    /// can see what autoplay looked at.
    /// </summary>
    internal static class AugWatch
    {
        internal const string PauseForMe = "Pause for me";
        internal const string ModHandles = "Mod aims and inspects";
        internal static readonly string[] Modes = { PauseForMe, ModHandles };

        internal static bool ModMode => ExtrasEntry.Config != null && ExtrasEntry.Config.AutoplayFights.Value == ModHandles;

        // What the customer's idle animation is doing on screen, recorded when the game picks it.
        private static StoreClient idleClient;
        private static bool idleFrozen, idleShaking;

        internal static void OnIdle(StoreClient client, bool frozen, bool shaking)
        {
            idleClient = client; idleFrozen = frozen; idleShaking = shaking;
        }

        private static HashSet<string> augSprites;

        private static bool IsAugSprite(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (augSprites == null)
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pool in new[] { "augLLMale", "augLLFemale", "augBMMale", "augBMFemale", "augULMale", "augULFemale" })
                {
                    try { foreach (var s in SpriteDict.GetPool(pool)) set.Add(s); } catch { }
                }
                if (set.Count == 0) return false; // sprite lists not loaded yet; try again next time
                augSprites = set;
            }
            return augSprites.Contains(name);
        }

        /// <summary>The sign a player could see that this customer is an aug, or null when there is none.</summary>
        internal static string VisibleSign(StoreClient c)
        {
            if (c == null) return null;
            if (c.isAugScanned && c.isAug) return "your aug scanner flagged them";
            if (ReferenceEquals(idleClient, c))
            {
                if (idleFrozen) return "they stood frozen instead of moving";
                if (idleShaking) return "they kept shaking in place";
            }
            if (IsAugSprite(c.spriteName)) return "the magnifier showed aug parts on them";
            return null;
        }

        internal static bool AugsPossible()
        {
            try { return StoreStation.Instance != null && StoreStation.Instance.dayCounter >= PlayerStore.GetAugIntroducedDay(); }
            catch { return false; }
        }

        /// <summary>Presses the player's aug scanner on this customer if they own one that can be used now.</summary>
        internal static bool TryScan(StoreClient c)
        {
            if (c == null || c.isAugScanned || EmporiumEntry.Instance == null) return false;
            GameItem scanner = null;
            try { scanner = EmporiumEntry.Instance.GetAllOwnedItemsByTag(AugScanner.AUG_SCANNER_TAG).FirstOrDefault(i => i.MayActivateSlotItem()); }
            catch { }
            if (scanner == null) return false;
            scanner.ActivateSlotItem();
            return true;
        }

        internal static Shotgun FindShotgun()
        {
            var ui = StoreUIManager.Instance;
            if (ui == null || ui.shotgun == null || !ui.shotgun.activeInHierarchy) return null;
            var gun = ui.shotgun.GetComponent<Shotgun>() ?? ui.shotgun.GetComponentInChildren<Shotgun>();
            return gun != null && gun.CanPickup() ? gun : null;
        }
    }

    /// <summary>Records the idle animation the game picked for the customer, which is what the player sees.</summary>
    [HarmonyPatch(typeof(StoreClientMono), "PlayIdleForCurrentClient")]
    internal static class AugIdlePatch
    {
        private static void Postfix(StoreClient ___idleDecisionClient, bool ___idleSuppressed, bool ___idleShakeHorizontal)
        {
            try { AugWatch.OnIdle(___idleDecisionClient, ___idleSuppressed, ___idleShakeHorizontal); } catch { }
        }
    }
}
