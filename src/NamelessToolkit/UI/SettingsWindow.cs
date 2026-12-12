using System;
using System.Collections.Generic;
using System.Globalization;
using NamelessToolkit.Game;
using UnityEngine;

namespace NamelessToolkit.UI
{
    /// <summary>
    /// One settings screen for the whole mod. It opens from three places and every copy reads and writes the
    /// same values, so a change takes effect at once wherever it was made:
    /// the toolkit's Settings button (Ctrl+M, main menu or run), the gear in the Mods screen (GearPatch),
    /// and the All settings button in the game's Options, Nameless Toolkit section (OptionsPatch).
    /// The hotkey is also in that Options section, saved in the same place.
    /// </summary>
    internal static partial class EditorWindow
    {
        internal const string SettingsId = ModEntry.ModId + ".settings";
        private const string CaptureId = ModEntry.ModId + ":settings_capture";

        private static bool capturingKey;
        private static string captureNote = "";

        internal static bool CapturingKey => capturingKey;

        internal static void OpenSettings()
        {
            if (CustomUIManager.Instance == null) { ModEntry.Log.Warning("The game's UI isn't ready, so settings can't open yet."); return; }
            bool inRun = Game.InRun;

            var b = Win(SettingsId, "Nameless Toolkit settings")
                .Sized(SettingsId, 560, 640).SetDraggable(true).SetCloseOnEscape(!capturingKey)
                .OnClose(StopKeyCapture);
            b.BeginScrollFlexible(420);

            // Editing
            b.AddHeader("Editing")
             .AddToggle("Allow Potentially Unsafe Value Edits", UnsafeEdits.Enabled, OnUnsafeToggled)
             .WithTooltip("Lets the editor windows go past the safe ranges, up to what each value's type can hold. Asks first.")
             .AddLabel(UnsafeEdits.Enabled
                ? "On until you restart the game or untick it."
                : "Asks you to confirm first, and turns itself off every time the game starts.");

            // Display
            b.AddSeparator().AddHeader("Display");
            var scaleNames = new List<string>();
            int scaleIndex = 0;
            for (int i = 0; i < UiScaleChoices.Length; i++)
            {
                scaleNames.Add(Mathf.RoundToInt(UiScaleChoices[i] * 100f).ToString(CultureInfo.InvariantCulture) + "%");
                if (Mathf.Abs(UiScaleChoices[i] - UiScale) < 0.01f) scaleIndex = i;
            }
            b.BeginRow().AddLabel("Window size").AddFlexibleSpace()
                .AddDropdown(scaleNames, scaleIndex, k => { UiScale = UiScaleChoices[k]; RescaleOpenWindows(); })
             .End()
             .AddLabel("Scales every toolkit window, text included. Windows shrink to fit if they would leave the screen.");
            var textNames = new List<string>();
            int textIndex = 0;
            for (int i = 0; i < TextSize.Choices.Length; i++)
            {
                textNames.Add(Mathf.RoundToInt(TextSize.Choices[i] * 100f).ToString(CultureInfo.InvariantCulture) + "%");
                if (Mathf.Abs(TextSize.Choices[i] - TextSize.Scale) < 0.01f) textIndex = i;
            }
            b.BeginRow().AddLabel("Text size").AddFlexibleSpace()
                .AddDropdown(textNames, textIndex, k => { TextSize.Scale = TextSize.Choices[k]; RescaleOpenWindows(); })
             .End()
             .AddLabel("Makes the text in toolkit windows bigger than the game's in-run text, without changing the window size.");

            // Hotkey
            b.AddSeparator().AddHeader("Hotkey");
            if (capturingKey)
            {
                b.AddWarning("Press the key you want. Escape cancels.");
                if (captureNote.Length > 0) b.AddLabel(captureNote);
                b.AddButton("Cancel", () => { StopKeyCapture(); OpenSettings(); });
            }
            else
            {
                b.AddLabel("Key to open the toolkit: " + (ModEntry.Hotkey == KeyCode.None ? "none (use the Open editor button in Options)" : ModEntry.HotkeyName()))
                 .BeginRow()
                    .AddButton("Change key", StartKeyCapture)
                    .AddButton("Unbind", () => { ModEntry.SetHotkey(KeyCode.None); RefreshOpenWindows(); })
                    .AddButton("Reset to Ctrl+M", () => { ModEntry.SetHotkey(KeyCode.M); ModEntry.SetHotkeyCtrl(true); RefreshOpenWindows(); })
                 .End()
                 .AddToggle("Hold Ctrl with that key", ModEntry.HotkeyNeedsCtrl, v => { ModEntry.SetHotkeyCtrl(v); RefreshOpenWindows(); });
            }

            // Sections added by other mods (the Extras add-on's AI helper).
            AddSections(b, atBottom: false);

            // Toolkit
            b.AddSeparator().AddHeader("Toolkit menu")
             .AddToggle("Show the hotkey line in the toolkit menu", ModEntry.Config.ShowHotkeyHint.Value, v => { ModEntry.Config.ShowHotkeyHint.Set(v); RefreshOpenWindows(); });

            // Sections other mods asked to keep last (the Extras add-on's Delete all game data).
            AddSections(b, atBottom: true);
            b.End();

            b.AddSeparator()
             .BeginRow()
                .AddButton("Open toolkit", Open)
                .AddButton("Close", () => CustomUIManager.Instance.CloseWindow(SettingsId))
             .End();
            if (!inRun) b.AddLabel("The editors need a loaded save. Settings work anywhere.");
            b.Show();
        }

        private static void AddSections(CustomUIBuilder b, bool atBottom)
        {
            foreach (var section in ToolkitApi.SettingsSections)
            {
                if (section.AtBottom != atBottom) continue;
                b.AddSeparator();
                try { section.Build(b); }
                catch (Exception e) { b.AddWarning("This section failed to load: " + e.Message); ModEntry.Log.Warning("A settings section failed: " + e); }
            }
        }

        private static void RescaleOpenWindows()
        {
            RefreshOpenWindows();
            if (IsOpen(ItemsId)) OpenItems();
            if (IsOpen(MaxStorageId)) OpenMaxedStorage();
        }

        private static void NumberRow(CustomUIBuilder b, string label, int value, int min, int max, Action<int> set)
        {
            b.BeginRow().AddLabel(label).AddFlexibleSpace()
                .AddInput(value.ToString(CultureInfo.InvariantCulture), value.ToString(CultureInfo.InvariantCulture), v =>
                {
                    if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                        set(Mathf.Clamp(n, min, max));
                    OpenSettings();
                })
             .End();
        }

        // ---------------- Key capture ----------------

        private static void StartKeyCapture()
        {
            capturingKey = true;
            captureNote = "";
            KeyBindHelper.StartCapture(CaptureId); // also pauses the game's own hotkeys while you choose
            OpenSettings();
        }

        private static void StopKeyCapture()
        {
            if (!capturingKey) return;
            capturingKey = false;
            if (KeyBindHelper.CapturingOptionId == CaptureId) KeyBindHelper.StopCapture();
        }

        /// <summary>Called every frame by HotkeyPoll while a key is being chosen.</summary>
        internal static void PollKeyCapture()
        {
            if (!capturingKey) return;
            if (KeyBindHelper.CapturingOptionId != CaptureId) { capturingKey = false; return; } // something else took over
            KeyBindHelper.CaptureResult r = KeyBindHelper.PollCapture(out KeyCode key);
            if (r == KeyBindHelper.CaptureResult.None) return;
            if (r == KeyBindHelper.CaptureResult.Key)
            {
                if (key == KeyCode.LeftControl || key == KeyCode.RightControl)
                {
                    captureNote = "Ctrl is set with the Hold Ctrl option. Press the other key.";
                    OpenSettings();
                    return;
                }
                if (KeyBindHelper.IsReserved(key))
                {
                    captureNote = "The game keeps " + key + " for itself. Pick another key.";
                    OpenSettings();
                    return;
                }
                ModEntry.SetHotkey(key);
            }
            StopKeyCapture();
            RefreshOpenWindows();
        }
    }
}
