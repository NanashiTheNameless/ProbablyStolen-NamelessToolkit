using System;
using HarmonyLib;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// Makes the gear next to Deactivate in the Mods screen open the mod's full settings screen
    /// (EditorWindow.OpenSettings) instead of the game's plain list of the AI settings.
    /// </summary>
    [HarmonyPatch(typeof(ModConfigWindow), nameof(ModConfigWindow.Open))]
    internal static class GearPatch
    {
        private static int bypass;

        internal static IDisposable Bypass()
        {
            bypass++;
            return new Release();
        }

        private sealed class Release : IDisposable
        {
            private bool done;
            public void Dispose() { if (!done) { done = true; bypass--; } }
        }

        private static bool Prefix(LoadedMod mod, ref CustomUIWindow __result)
        {
            if (bypass > 0 || mod == null || mod.Manifest == null || mod.Manifest.ID != ModEntry.ModId) return true;
            try
            {
                EditorWindow.OpenSettings();
                __result = null;
                return false; // skip the game's settings list
            }
            catch (Exception e)
            {
                ModEntry.Log?.Warning("Could not open the settings screen from the gear, showing the game's list instead: " + e.Message);
                return true;
            }
        }
    }
}
