using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace NamelessToolkit.Extras.Wipe
{
    /// <summary>
    /// Deletes the game's own data in its save folder (Application.persistentDataPath):
    ///  - every run: save_N.es3, the earlier days kept for it (save_N_dayD_STAMP.es3), and any damaged copies
    ///    the game set aside (save_*.es3.corrupt-*);
    ///  - the save list saves_index.es3 (slots, previews, run count, total play time, last custom difficulty);
    ///  - every key in the game's settings file (volumes, resolution, language, key bindings, gameplay options),
    ///    except the keys that hold which mods are approved and their load order, so mods stay on.
    /// It does not touch Steam achievements, other mods' settings (ModConfigs, ModData), logs, or anything
    /// outside the save folder. Only runs on the main menu, so no run is open to be saved again afterwards.
    /// </summary>
    internal static class DataWipe
    {
        private const string IndexFile = "saves_index.es3";

        // Settings keys that hold the Mods screen's approvals and order. Kept so the mods stay enabled.
        private static readonly HashSet<string> KeepKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "modOrder", "modTrustStore", "modTrust", "modTrustMac", "workshopOwners", "modUiWarningAcceptedVersion",
        };

        internal sealed class Summary
        {
            public List<string> Runs = new List<string>();
            public int RunFiles;
            public int HistoryFiles;
            public int DamagedFiles;
            public bool HasIndex;
            public int RunCount;
            public float PlayTimeSeconds;
            public int SettingKeys;
            public string Folder;
        }

        internal static Summary Survey()
        {
            var s = new Summary { Folder = Application.persistentDataPath };
            foreach (string path in SaveFolderFiles())
            {
                string name = Path.GetFileName(path);
                if (name.IndexOf(".corrupt-", StringComparison.Ordinal) >= 0) s.DamagedFiles++;
                else if (SaveFiles.IsHistoryStem(Path.GetFileNameWithoutExtension(name), out _)) s.HistoryFiles++;
                else s.RunFiles++;
            }
            s.HasIndex = File.Exists(Path.Combine(s.Folder, IndexFile));
            if (s.HasIndex)
            {
                try
                {
                    s.RunCount = SaveFiles.IndexLoad("totalRunCount", 0);
                    s.PlayTimeSeconds = SaveFiles.IndexLoad("totalPlayTimeSeconds", 0f);
                    foreach (int id in SaveFiles.IndexLoad("activeSaveSlotId", new List<int>()))
                    {
                        SavePreviewData p = SaveFiles.IndexLoad<SavePreviewData>("preview_" + id, null);
                        if (p == null) { s.Runs.Add("Slot " + id); continue; }
                        string name = !string.IsNullOrEmpty(p.customName) ? p.customName : (p.startName ?? ("Slot " + id));
                        s.Runs.Add(name + ", day " + p.dayCount + ", " + p.credit + " credits");
                    }
                }
                catch (Exception e) { ExtrasEntry.Log?.Warning("Could not read the save list: " + e.Message); }
            }
            try
            {
                foreach (string key in ES3.GetKeys()) if (!KeepKeys.Contains(key)) s.SettingKeys++;
            }
            catch (Exception e) { ExtrasEntry.Log?.Warning("Could not read the settings file: " + e.Message); }
            return s;
        }

        /// <summary>Deletes everything listed above. Returns a line per problem; empty means all went.</summary>
        internal static List<string> Run()
        {
            var problems = new List<string>();
            if (ToolkitApi.InRun) { problems.Add("A run is open. Go back to the main menu first."); return problems; }

            foreach (string path in SaveFolderFiles()) TryDelete(path, problems);
            TryDelete(Path.Combine(Application.persistentDataPath, IndexFile), problems);

            try
            {
                foreach (string key in ES3.GetKeys())
                    if (!KeepKeys.Contains(key)) ES3.DeleteKey(key);
            }
            catch (Exception e) { problems.Add("Settings: " + e.Message); }

            try { SaveUIManager.InvalidateCache(); } catch { }
            ExtrasEntry.Log?.Log("Delete all game data finished" + (problems.Count == 0 ? "." : " with " + problems.Count + " problem(s)."));
            return problems;
        }

        private static IEnumerable<string> SaveFolderFiles()
        {
            string dir = Application.persistentDataPath;
            if (!System.IO.Directory.Exists(dir)) yield break;
            foreach (string path in System.IO.Directory.GetFiles(dir, "save_*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(path);
                if (name.EndsWith(".es3", StringComparison.OrdinalIgnoreCase) || name.IndexOf(".es3.corrupt-", StringComparison.OrdinalIgnoreCase) >= 0)
                    yield return path;
            }
            // Damaged copies of the save list that the game set aside.
            foreach (string path in System.IO.Directory.GetFiles(dir, IndexFile + ".corrupt-*", SearchOption.TopDirectoryOnly))
                yield return path;
        }

        private static void TryDelete(string path, List<string> problems)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception e) { problems.Add(Path.GetFileName(path) + ": " + e.Message); }
        }
    }
}
