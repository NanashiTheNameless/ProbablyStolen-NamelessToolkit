using System;
using System.Collections.Generic;
using NamelessToolkit.Game;
using NamelessToolkit.UI;
using UnityEngine;

namespace NamelessToolkit
{
    /// <summary>
    /// What add-on mods can use. An add-on lists dev.namelessnanashi.NamelessToolkit under &lt;Prerequisites&gt;
    /// in its manifest, references NamelessToolkit.dll, and calls these from its own OnEnable / OnDisable.
    /// The toolkit itself needs no permissions; anything that does (network, files) lives in the add-on, so the
    /// Mods screen shows the permission on the add-on that uses it.
    /// </summary>
    public static class ToolkitApi
    {
        public const string ToolkitModId = ModEntry.ModId;

        public sealed class MenuButton { public string Owner; public string Label; public Action Open; public bool NeedsRun; }
        public sealed class SettingsSection { public string Owner; public Action<CustomUIBuilder> Build; public bool AtBottom; }

        private static readonly List<MenuButton> buttons = new List<MenuButton>();
        private static readonly List<SettingsSection> sections = new List<SettingsSection>();
        private static readonly List<string> windowIds = new List<string>();

        internal static IReadOnlyList<MenuButton> MenuButtons => buttons;
        internal static IReadOnlyList<SettingsSection> SettingsSections => sections;
        internal static IReadOnlyList<string> WindowIds => windowIds;

        /// <summary>Reads and writes the running game. Null until the toolkit has started.</summary>
        public static IGameBridge Game => ModEntry.Game;

        /// <summary>True while a save is loaded.</summary>
        public static bool InRun => ModEntry.Game != null && ModEntry.Game.InRun;

        /// <summary>Runs once per frame while the toolkit is enabled, on the game's main thread.</summary>
        public static event Action Tick;

        /// <summary>Runs when the toolkit rebuilds its open windows (for example after a window or text size change).</summary>
        public static event Action Refresh;

        /// <summary>Adds a button to the toolkit menu, above Settings.</summary>
        public static void AddMenuButton(string ownerModId, string label, Action open, bool needsRun = false)
        {
            buttons.Add(new MenuButton { Owner = ownerModId, Label = label, Open = open, NeedsRun = needsRun });
            RefreshMenu();
        }

        /// <summary>Adds a section to the toolkit's settings screen. Build adds rows to the screen's scroll list.</summary>
        public static void AddSettingsSection(string ownerModId, Action<CustomUIBuilder> build)
        {
            sections.Add(new SettingsSection { Owner = ownerModId, Build = build });
        }

        /// <summary>
        /// Adds a section at the very bottom of the toolkit's settings screen, below the toolkit's own settings.
        /// For actions that can't be undone, so they sit apart from everyday settings.
        /// </summary>
        public static void AddSettingsSectionAtBottom(string ownerModId, Action<CustomUIBuilder> build)
        {
            sections.Add(new SettingsSection { Owner = ownerModId, Build = build, AtBottom = true });
        }

        /// <summary>Removes everything an add-on registered. Call from its OnDisable.</summary>
        public static void RemoveAll(string ownerModId)
        {
            buttons.RemoveAll(b => b.Owner == ownerModId);
            sections.RemoveAll(s => s.Owner == ownerModId);
            windowIds.RemoveAll(id => id.StartsWith(ownerModId + ".", StringComparison.Ordinal));
            RefreshMenu();
        }

        /// <summary>
        /// Opens (or rebuilds in place) a window in the toolkit's style: the game's frame, draggable, placed
        /// beside the menu, scaled by the Window size setting, closed by Close all. Width and height are in the
        /// game's 1920x1080 units. A window without a scrolling list shrinks to its contents.
        /// </summary>
        public static CustomUIBuilder Window(string id, string title, float width, float height)
        {
            Track(id);
            return EditorWindow.StyledWindow(id, title, width, height).SetDraggable(true).SetCloseOnEscape(true);
        }

        /// <summary>A centred confirmation-style window in the toolkit's style.</summary>
        public static CustomUIBuilder Dialog(string id, string title, float width, float height)
        {
            Track(id);
            return EditorWindow.StyledWindow(id, title, width, height).Center().SetCloseOnEscape(true);
        }

        public static bool IsOpen(string id) => EditorWindow.IsOpen(id);

        public static void Close(string id) { if (CustomUIManager.Instance != null) CustomUIManager.Instance.CloseWindow(id); }

        public static void OpenSettings() => EditorWindow.OpenSettings();

        public static void OpenMenu() => EditorWindow.Open();

        /// <summary>Rebuilds the toolkit menu if it is open.</summary>
        public static void RefreshMenu()
        {
            try { if (EditorWindow.IsOpen(EditorWindow.MainWindowId)) EditorWindow.Open(); }
            catch (Exception e) { ModEntry.Log?.Warning("Could not refresh the menu: " + e.Message); }
        }

        /// <summary>Runs an action on the next frame, outside the UI event that asked for it.</summary>
        public static void RunNextFrame(Action action) => EditorWindow.QueueNextFrame(action);

        /// <summary>True when Enter (or keypad Enter) is held, for search boxes that run on Enter.</summary>
        public static bool EnterHeld => Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter);

        private static void Track(string id) { if (!windowIds.Contains(id)) windowIds.Add(id); }

        internal static void RaiseTick()
        {
            Action t = Tick;
            if (t == null) return;
            try { t(); } catch (Exception e) { ModEntry.Log?.Warning("An add-on's frame update failed: " + e.Message); }
        }

        internal static void RaiseRefresh()
        {
            Action r = Refresh;
            if (r == null) return;
            try { r(); } catch (Exception e) { ModEntry.Log?.Warning("An add-on's window refresh failed: " + e.Message); }
        }
    }
}
