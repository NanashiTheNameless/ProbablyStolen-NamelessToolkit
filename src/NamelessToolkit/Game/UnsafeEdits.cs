using System;

namespace NamelessToolkit.Game
{
    /// <summary>
    /// "Allow Potentially Unsafe Value Edits". Off by default and never saved: it resets every time the game
    /// starts, so a forgotten switch cannot carry over into a later session.
    ///
    /// When on, edits made from the editor windows may go past the mod's safe ranges, up to what each value's
    /// type can hold (int, long, float, double). Edits made by the AI helper always keep the safe ranges:
    /// AgentTools runs every tool inside Suspend().
    ///
    /// Read-only fields stay read-only either way.
    /// </summary>
    public static class UnsafeEdits
    {
        private static bool enabled;
        private static int suspendDepth;

        /// <summary>True when the player turned the option on and the current caller is not the AI helper.</summary>
        public static bool Active => enabled && suspendDepth == 0;

        /// <summary>The player's switch itself, for the UI.</summary>
        public static bool Enabled => enabled;

        public static void Enable() { enabled = true; }

        public static void Disable() { enabled = false; }

        /// <summary>Forces safe ranges for the duration of the using block (the game runs on one thread).</summary>
        public static IDisposable Suspend()
        {
            suspendDepth++;
            return new Resume();
        }

        private sealed class Resume : IDisposable
        {
            private bool done;
            public void Dispose()
            {
                if (done) return;
                done = true;
                suspendDepth--;
            }
        }

        // No save backup here on purpose: the game's copy function (SaveFiles.DuplicateSlot) counts as the
        // "files" capability, which would make the player approve file access for the whole mod. The game
        // already keeps earlier days of each run (Options, "Saved days per run", default 3), and edits only
        // reach the disk when the game next saves.

        /// <summary>How many earlier days the game keeps for this run (Options, "Saved days per run").</summary>
        public static int SavedDaysPerRun
        {
            get
            {
                try { return EmporiumOption.SaveHistoryDays; }
                catch (Exception) { return 0; }
            }
        }
    }
}
