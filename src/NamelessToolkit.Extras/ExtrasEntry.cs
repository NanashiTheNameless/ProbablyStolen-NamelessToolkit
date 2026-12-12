using NamelessToolkit.Extras.Ai;
using NamelessToolkit.Extras.UI;

namespace NamelessToolkit.Extras
{
    /// <summary>
    /// Add-on to Nameless Toolkit. Holds the parts that need permissions, so the toolkit itself needs none:
    /// the AI helper and autoplay (network) and the delete-all-game-data button (files), plus the Steam achievement unlocks, which change the player's Steam account.
    /// It plugs into the toolkit through ToolkitApi: a menu button for each part and a section in the
    /// toolkit's settings screen.
    /// </summary>
    public class ExtrasEntry : IMod
    {
        // Must match <ID> in manifest.xml exactly.
        public const string ModId = "dev.namelessnanashi.NamelessToolkit.Extras";

        internal static ModLog Log;
        internal static ExtrasConfig Config;
        internal static AgentController Agent;

        public void Init(ModManifest manifest)
        {
            Log = new ModLog(manifest);
            if (manifest.ID != ModId)
                Log.Error("manifest.xml says the ID is '" + manifest.ID + "' but the code expects '" + ModId + "'. Some features will fail until they match.");
            Config = new ExtrasConfig(ModHelper.GetConfig(manifest.ID));
        }

        public void OnEnable()
        {
            // The toolkit starts first (it is listed under Prerequisites), so its game bridge exists by now.
            if (ToolkitApi.Game == null) { Log.Error("Nameless Toolkit isn't running, so the extras can't start. Enable Nameless Toolkit too."); return; }
            if (Agent == null)
            {
                var client = new AiClient(() => Config.ToAiSettings());
                Agent = new AgentController(client, new AgentTools(ToolkitApi.Game), ToolkitApi.Game, Log,
                    confirmWrites: () => Config.ConfirmAiWrites.Value,
                    maxSteps: () => Config.MaxSteps.Value);
                Agent.callsPerDay = () => Config.AutoplayCallsPerDay.Value;
            }
            Step(() => AiWindow.Register());
            Step(() => AchievementsWindow.Register());
            Step(() => WipeWindow.Register());
            Step(() => ToolkitApi.AddSettingsSection(ModId, AiSettingsSection.Build));
            Step(() => { ToolkitApi.Tick -= Autoplay.DayLoop.Tick; ToolkitApi.Tick += Autoplay.DayLoop.Tick; });
            Log.Log("Enabled. The AI helper and Achievements are in the Nameless Toolkit menu. Delete all game data is at the bottom of its settings.");
        }

        public void OnDisable()
        {
            if (Agent != null) Agent.AutoplayEnabled = false;
            Step(() => ToolkitApi.Tick -= Autoplay.DayLoop.Tick);
            Step(() => ToolkitApi.RemoveAll(ModId));
            Step(() => AiWindow.Unregister());
            Step(() => AchievementsWindow.Unregister());
        }

        private static void Step(System.Action a)
        {
            try { a(); }
            catch (System.Exception e) { Log?.Error("Setup step failed: " + e); }
        }
    }
}
