namespace NamelessToolkit
{
    /// <summary>
    /// Settings kept in the game's own mod config file (persistentDataPath/ModConfigs/dev.namelessnanashi.NamelessToolkit.json).
    /// The game only shows a mod's gear button when the mod has at least one entry here; the gear opens the
    /// toolkit's full settings screen (GearPatch). The AI helper's settings live in the Extras add-on.
    /// </summary>
    public sealed class ToolkitConfig
    {
        public readonly ConfigEntry<bool> ShowHotkeyHint;

        public ToolkitConfig(ModConfig c)
        {
            ShowHotkeyHint = c.Define("show_hotkey_hint", true, "Toolkit", () => "Show the hotkey line in the toolkit menu");
        }
    }
}
