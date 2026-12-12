using System;
using HarmonyLib;
using UnityEngine;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// Puts "Open editor" (in a loaded save only), "All settings" and "Unbind key" buttons in the game's own Options
    /// window, under the toolkit's key binding. All settings opens the same settings screen as the toolkit and the
    /// Mods gear. The Options window opens from the main menu and, during a run, from Escape, Options.
    /// The game's loader applies this patch (PatchAll on the mod assembly) and removes it with the mod.
    /// </summary>
    [HarmonyPatch(typeof(GameOptionUIManager), "BuildEntry")]
    internal static class OptionsPatch
    {
        private static readonly string EntryId = ModHelper.GameOptionId(ModEntry.ModId, ModEntry.OpenEditorOption + "_ctrl");

        private static void Postfix(CustomUIBuilder builder, GameOptionRegistry.Entry entry)
        {
            try
            {
                if (builder == null || entry == null || entry.id != EntryId) return;
                builder.BeginRow(4f, TextAnchor.MiddleLeft);
                builder.AddLabel("Toolkit");
                builder.AddFlexibleSpace();
                // The toolkit menu only opens in a loaded save, so the title screen's Options leaves it out.
                if (ModEntry.Game != null && ModEntry.Game.InRun) builder.AddButton("Open editor", OpenEditor, ModEntry.ModId + "_open");
                builder.AddButton("All settings", OpenSettings, ModEntry.ModId + "_settings");
                builder.AddButton("Unbind key", Unbind, ModEntry.ModId + "_unbind");
                builder.Last.SetInteractable(ModEntry.Hotkey != KeyCode.None);
                builder.End();
            }
            catch (Exception e)
            {
                ModEntry.Log?.Warning("Could not add the editor button to Options: " + e.Message);
            }
        }

        private static void OpenEditor()
        {
            CloseMenus();
            EditorWindow.Open();
        }

        private static void OpenSettings()
        {
            CloseMenus();
            EditorWindow.OpenSettings();
        }

        /// <summary>
        /// Closes Options and, in a run, the Escape menu behind it. The toolkit's windows sit on the store's own
        /// layer, under those menus, so they would open hidden if the menus stayed up.
        /// </summary>
        private static void CloseMenus()
        {
            try
            {
                if (GameOptionUIManager.Instance != null) GameOptionUIManager.Instance.CloseUI();
                if (StoreUIManager.Instance == null) return;
                var escape = UnityEngine.Object.FindObjectOfType<EscapeUIManager>();
                if (escape != null && escape.menuPanel != null && escape.menuPanel.activeSelf) escape.CloseEscapeMenu();
            }
            catch (Exception e)
            {
                ModEntry.Log?.Warning("Could not close the game's menus: " + e.Message);
            }
        }

        private static void Unbind()
        {
            ModEntry.SetHotkey(KeyCode.None);
            // Rebuild the Options window so the key button shows the change.
            var options = GameOptionUIManager.Instance;
            if (options == null) return;
            options.CloseUI();
            options.OpenUI();
        }
    }
}
