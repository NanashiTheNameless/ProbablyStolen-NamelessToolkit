using System;
using HarmonyLib;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// The Mods screen gives its gear and Workshop icons a preferred size of 42x42 but no minimum width, so when
    /// the row with Deactivate is short of room the layout squeezes them narrower than they are tall. This keeps
    /// both square. It changes nothing else on that screen.
    /// </summary>
    [HarmonyPatch(typeof(ModUIManager), "ShowMod")]
    internal static class GearSizePatch
    {
        private static readonly AccessTools.FieldRef<ModUIManager, CustomUIWindow> Handle =
            AccessTools.FieldRefAccess<ModUIManager, CustomUIWindow>("handle");

        private static void Postfix(ModUIManager __instance)
        {
            try
            {
                CustomUIWindow w = Handle(__instance);
                if (w == null || !w.IsAlive) return;
                foreach (string id in new[] { "settings", "workshop_page" })
                    w.Get(id)?.SetFixedWidth(42f).SetPreferredSize(42f, 42f);
            }
            catch (Exception e)
            {
                ModEntry.Log?.Warning("Could not keep the Mods screen icons square: " + e.Message);
            }
        }
    }
}
