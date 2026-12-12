using System;
using HarmonyLib;

namespace NamelessToolkit.Extras.UI
{
    /// <summary>The add-on's gear in the Mods screen opens the toolkit's settings screen, where its section is.</summary>
    [HarmonyPatch(typeof(ModConfigWindow), nameof(ModConfigWindow.Open))]
    internal static class ExtrasGearPatch
    {
        private static bool Prefix(LoadedMod mod, ref CustomUIWindow __result)
        {
            if (mod == null || mod.Manifest == null || mod.Manifest.ID != ExtrasEntry.ModId) return true;
            try
            {
                ToolkitApi.OpenSettings();
                __result = null;
                return false;
            }
            catch (Exception e)
            {
                ExtrasEntry.Log?.Warning("Could not open the settings screen from the gear, showing the game's list instead: " + e.Message);
                return true;
            }
        }
    }
}
