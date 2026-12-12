using NamelessToolkit.Game;
using NamelessToolkit.UI;
using UnityEngine;

namespace NamelessToolkit
{
    public class ModEntry : IMod
    {
        // Must match <ID> in manifest.xml exactly (the game compares IDs case-sensitively). Init checks it.
        public const string ModId = "dev.namelessnanashi.NamelessToolkit";

        // Hotkey settings keep the key names from before the ID change, so a chosen key carries over.
        private const string PrefsPrefix = "nameless_toolkit";

        internal static ModLog Log;
        internal static ToolkitConfig Config;
        internal static IGameBridge Game;

        internal const string OptionSection = "toolkit";
        internal const string OpenEditorOption = "open_editor";

        // Ctrl+M by default. Both parts can be changed in Options, Nameless Toolkit section.
        // M is unused by the game; Ctrl alone is its "quick move to inventory" modifier, which only acts on a click.
        internal static KeyCode Hotkey = KeyCode.M;
        internal static bool HotkeyNeedsCtrl = true;
        private GameObject hotkeyHost;

        public void Init(ModManifest manifest)
        {
            Log = new ModLog(manifest);
            if (manifest.ID != ModId)
                Log.Error("manifest.xml says the ID is '" + manifest.ID + "' but the code expects '" + ModId + "'. Some features will fail until they match.");
            Config = new ToolkitConfig(ModHelper.GetConfig(manifest.ID));
            Game = new GameBridge(Log);
            Hotkey = (KeyCode)PlayerPrefs.GetInt(PrefsPrefix + ".hotkey", (int)KeyCode.M);
            HotkeyNeedsCtrl = PlayerPrefs.GetInt(PrefsPrefix + ".hotkey_ctrl", 1) != 0;
        }

        public void OnEnable()
        {
            // Each step is guarded on its own, so one failure can't stop the hotkey or the Options section.
            Step("hotkey", StartHotkey);
            Step("Options section", AddOptions);
            Step("debug menu entry", () => ModHelper.AddDebugFunction(ModId, ModHelper.DEBUG_CATEGORY_SPECIAL, "Nameless Toolkit", EditorWindow.Open, tall: true));
            Step("game hooks", () => ModHook.OnGameLoadedNormal += OnGameLoaded);
            Log.Log("Enabled. In a loaded save, open it"
                + (Hotkey != KeyCode.None ? " with " + HotkeyName() + " or" : "") + " from Options, Nameless Toolkit. Its settings are in the gear on the Mods screen.");
        }

        private void Step(string what, System.Action action)
        {
            try { action(); }
            catch (System.Exception e) { Log.Error("Could not set up the " + what + ": " + e); }
        }

        private void StartHotkey()
        {
            // Our own MonoBehaviour: destroyed with the mod, so polling input here needs no capability.
            // HotkeyUpdatePatch polls too, in case this object doesn't run.
            hotkeyHost = new GameObject("NamelessToolkit.Hotkeys");
            Object.DontDestroyOnLoad(hotkeyHost);
            hotkeyHost.AddComponent<HotkeyListener>();
        }

        private void AddOptions()
        {
            // Our own section in the game's Options window (Escape, Options during a run). OptionsPatch adds
            // the "Open editor" and "Unbind" buttons under this key binding.
            ModHelper.AddGameOptionSection(ModId, OptionSection, () => "Nameless Toolkit");
            ModHelper.AddGameOptionKeyBind(ModId, OptionSection, OpenEditorOption,
                () => "Key to open the editor", () => Hotkey, SetHotkey,
                () => "Ctrl+M by default. The Open editor button below works without any key.");
            ModHelper.AddGameOptionToggle(ModId, OptionSection, "open_editor_ctrl",
                () => "Hold Ctrl with that key", () => HotkeyNeedsCtrl,
                SetHotkeyCtrl);
        }

        public void OnDisable()
        {
            Step("game hooks", () => ModHook.OnGameLoadedNormal -= OnGameLoaded);
            Step("debug menu entry", () => ModHelper.RemoveDebugFunctions(ModId));
            Step("Options section", () => ModHelper.RemoveGameOptions(ModId));
            if (hotkeyHost != null) Object.Destroy(hotkeyHost);
        }

        internal static string HotkeyName() => (HotkeyNeedsCtrl ? "Ctrl+" : "") + Hotkey;

        internal static void SetHotkey(KeyCode k)
        {
            Hotkey = k;
            PlayerPrefs.SetInt(PrefsPrefix + ".hotkey", (int)k);
            PlayerPrefs.Save();
        }

        internal static void SetHotkeyCtrl(bool v)
        {
            HotkeyNeedsCtrl = v;
            PlayerPrefs.SetInt(PrefsPrefix + ".hotkey_ctrl", v ? 1 : 0);
            PlayerPrefs.Save();
        }

        private void OnGameLoaded()
        {
            // Lists are read on demand, so nothing to cache here. Hook point for decision-point patches later.
        }
    }

    /// <summary>
    /// Checks the hotkey once per frame. Two callers drive it so it keeps working if either one stops:
    /// our own MonoBehaviour and a Harmony postfix on the game's CustomUIManager.Update, which runs in
    /// every scene (main menu and run). The frame check stops a double toggle when both run.
    /// </summary>
    internal static class HotkeyPoll
    {
        private static int lastFrame = -1;
        private static bool announced;

        internal static void Poll(string source)
        {
            int frame = Time.frameCount;
            if (frame == lastFrame) return;
            lastFrame = frame;
            EditorWindow.ProcessDeferred();
            if (!announced)
            {
                announced = true;
                ModEntry.Log?.Log("Hotkey check is running (" + source + "). Key: "
                    + (ModEntry.Hotkey == KeyCode.None ? "none" : ModEntry.HotkeyName()) + ".");
            }
            ToolkitApi.RaiseTick();
            if (EditorWindow.CapturingKey) { EditorWindow.PollKeyCapture(); return; }
            if (KeyBindHelper.SuppressHotkeys) return; // the player is choosing a key in Options
            if (ModEntry.Hotkey == KeyCode.None || !Input.GetKeyDown(ModEntry.Hotkey)) return;
            if (ModEntry.HotkeyNeedsCtrl && !Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl)) return;
            try
            {
                ModEntry.Log?.Log(ModEntry.HotkeyName() + " pressed, toggling the toolkit.");
                EditorWindow.Toggle();
            }
            catch (System.Exception e)
            {
                ModEntry.Log?.Error("The toolkit failed to open: " + e);
            }
        }
    }

    internal sealed class HotkeyListener : MonoBehaviour
    {
        private void Update() => HotkeyPoll.Poll("own object");
    }

    [HarmonyLib.HarmonyPatch(typeof(CustomUIManager), "Update")]
    internal static class HotkeyUpdatePatch
    {
        private static void Postfix()
        {
            try { HotkeyPoll.Poll("game UI"); }
            catch (System.Exception e) { ModEntry.Log?.Error("Hotkey check failed: " + e.Message); }
        }
    }
}
