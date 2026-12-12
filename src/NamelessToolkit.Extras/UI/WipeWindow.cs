using System;
using System.Collections.Generic;
using System.Linq;
using NamelessToolkit.Extras.Wipe;
using UnityEngine;

namespace NamelessToolkit.Extras.UI
{
    /// <summary>
    /// Delete all game data, behind five confirmations. Each one names a different part of what will be lost,
    /// and any of them can be backed out of with Cancel or by closing the window. The counts are read again
    /// when the window opens; the delete itself only runs on the main menu.
    /// </summary>
    internal static class WipeWindow
    {
        private const string WipeId = ExtrasEntry.ModId + ".wipe";
        private const int Steps = 5;

        private static int step;
        private static DataWipe.Summary summary;
        private static List<string> result;
        private static bool rebuilding; // rebuilding the window closes the old one, which isn't a cancel

        internal static void Register()
        {
            // At the bottom of the toolkit's settings, away from the menu's everyday buttons.
            ToolkitApi.AddSettingsSectionAtBottom(ExtrasEntry.ModId, b => b
                .AddHeader("Delete all game data")
                .AddLabel("Deletes every saved run, the save list and the game's settings. It asks five times before anything is deleted, and it can't be undone.")
                .AddButton("Delete all game data", Start));
        }

        private static void Start()
        {
            step = 1;
            result = null;
            summary = DataWipe.Survey();
            Show();
        }

        private static void Cancel()
        {
            step = 0;
            ToolkitApi.Close(WipeId);
        }

        /// <summary>
        /// Moves on from the screen the button was on. A second click that lands before the next screen is drawn
        /// is ignored, so a double click can't skip a confirmation or run the delete without the last one.
        /// </summary>
        private static void Next(int from)
        {
            if (step != from) return;
            step++;
            if (step > Steps)
            {
                result = DataWipe.Run();
                step = Steps + 1;
            }
            ToolkitApi.RunNextFrame(Show);
        }

        private static void Show()
        {
            if (step <= 0) return;
            int shownStep = step;
            CustomUIBuilder b;
            rebuilding = true;
            try { b = ToolkitApi.Dialog(WipeId, step <= Steps ? "Delete all game data (" + step + " of " + Steps + ")" : "Delete all game data", 620, 400); }
            finally { rebuilding = false; }
            b.OnClose(() => { if (!rebuilding && step <= Steps) step = 0; });

            if (step > Steps) { Done(b); return; }

            if (ToolkitApi.InRun)
            {
                b.AddWarning("A run is open. Save and quit to the main menu first, then come back here.")
                 .AddButton("Close", Cancel).Show();
                step = 0;
                return;
            }

            var s = summary;
            switch (step)
            {
                case 1:
                    b.AddWarning("This deletes every run you have saved.");
                    if (s.Runs.Count == 0) b.AddLabel("The save list shows no runs right now" + (s.RunFiles > 0 ? ", but " + s.RunFiles + " save file(s) are in the folder and will be deleted too." : "."));
                    else
                    {
                        b.AddLabel(s.Runs.Count + " run(s) will be lost:");
                        foreach (string r in s.Runs.Take(8)) b.AddLabel("- " + r);
                        if (s.Runs.Count > 8) b.AddLabel("and " + (s.Runs.Count - 8) + " more.");
                    }
                    break;
                case 2:
                    b.AddWarning("This also deletes the earlier days the game keeps for each run.");
                    b.AddLabel(s.HistoryFiles + " earlier-day file(s) and " + s.DamagedFiles + " damaged copy(ies) the game set aside will be deleted, so no run can be loaded from an earlier day.");
                    break;
                case 3:
                    b.AddWarning("This also deletes the save list and its totals.");
                    b.AddLabel("Lost: the run count (" + s.RunCount + "), total play time (" + FormatTime(s.PlayTimeSeconds) + "), and the last custom difficulty you used.");
                    break;
                case 4:
                    b.AddWarning("This also resets the game's settings to their defaults.");
                    b.AddLabel(s.SettingKeys + " setting(s) go back to default: volumes, resolution and window mode, language, dialogue options, gameplay options and every key binding.");
                    b.AddLabel("Which mods are approved and their order are kept, so your mods stay on. Other mods' own settings are not touched.");
                    break;
                default:
                    b.AddWarning("Last check: this can't be undone.");
                    b.AddLabel("Everything on the four screens before this is deleted from " + s.Folder + ".");
                    b.AddLabel("Steam achievements are not touched. If Steam backs up this game's saves to the cloud on its own, Steam may put them back the next time it syncs.");
                    break;
            }

            b.BeginRow()
                .AddButton("Cancel", Cancel)
                .AddFlexibleSpace()
                .AddButton(step < Steps ? "I understand, continue" : "Delete everything now", () => Next(shownStep))
             .End()
             .Show();
        }

        private static void Done(CustomUIBuilder b)
        {
            if (result == null || result.Count == 0)
                b.AddLabel("All game data was deleted.");
            else
            {
                b.AddWarning("Most data was deleted, but " + result.Count + " item(s) could not be:");
                foreach (string p in result.Take(6)) b.AddLabel("- " + p);
            }
            b.AddLabel("The game still has your old settings in memory. Quit now so it starts fresh with the defaults.")
             .BeginRow()
                .AddButton("Quit the game", () => Application.Quit())
                .AddButton("Close", Cancel)
             .End()
             .Show();
        }

        private static string FormatTime(float seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return (int)t.TotalHours + " h " + t.Minutes + " min";
        }
    }
}
