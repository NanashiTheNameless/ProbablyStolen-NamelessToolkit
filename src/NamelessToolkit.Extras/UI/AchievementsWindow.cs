using System;
using NamelessToolkit.Extras.Achievements;

namespace NamelessToolkit.Extras.UI
{
    /// <summary>Buttons that unlock the game's Steam achievements, one at a time or all, each after a confirmation.</summary>
    internal static class AchievementsWindow
    {
        private const string AchievementsId = ExtrasEntry.ModId + ".achievements";
        private const string AchConfirmId = ExtrasEntry.ModId + ".achievements_confirm";

        internal static void Register()
        {
            ToolkitApi.AddMenuButton(ExtrasEntry.ModId, "Achievements", Open);
            ToolkitApi.Refresh -= OnRefresh;
            ToolkitApi.Refresh += OnRefresh;
        }

        internal static void Unregister()
        {
            ToolkitApi.Refresh -= OnRefresh;
            ToolkitApi.Close(AchievementsId);
            ToolkitApi.Close(AchConfirmId);
        }

        private static void OnRefresh() { if (ToolkitApi.IsOpen(AchievementsId)) Open(); }

        private static void Open()
        {
            string blocked = Achievements.Achievements.BlockedReason();
            int total = Achievements.Achievements.All.Length;
            var b = ToolkitApi.Window(AchievementsId, "Achievements", 620, 820)
                .AddWarning("These unlock on your Steam account, not just in this save. They show on your Steam profile with today's date, and Steam has no button to take them back.")
                .AddLabel("The game's own unlock code is used, so already earned achievements are skipped. The mod can't read which ones you have; Steam shows that.");
            if (blocked != null) b.AddWarning(blocked);
            b.AddButton("Unlock all " + total, () => Confirm(null, "all " + total + " achievements"));
            if (blocked != null) b.Last.SetInteractable(false);
            b.BeginScrollFlexible(400);
            foreach (var a in Achievements.Achievements.All)
            {
                string id = a.id, name = a.name;
                b.BeginRow()
                    .AddLabel(name).WithTooltip(id)
                    .AddFlexibleSpace()
                    .AddButton("Unlock", () => Confirm(id, "the " + name + " achievement"));
                if (blocked != null) b.Last.SetInteractable(false);
                b.End();
            }
            b.End().Show();
        }

        private static void Confirm(string idOrNull, string what)
        {
            ToolkitApi.Dialog(AchConfirmId, "Unlock on Steam?", 560, 380)
                .AddHeader("Unlock " + what + "?")
                .AddLabel("This changes your Steam account: the unlock shows on your profile and in your friends' activity, with today's date. Steam doesn't let you lock achievements again yourself.")
                .BeginRow()
                    .AddButton("Unlock", () =>
                    {
                        ToolkitApi.Close(AchConfirmId);
                        string e;
                        if (idOrNull == null)
                        {
                            int n = Achievements.Achievements.UnlockAll(out e);
                            if (e != null) ExtrasEntry.Log.Warning(e);
                            else ExtrasEntry.Log.Log("Asked the game to unlock " + n + " achievements. Steam's overlay or profile shows the result.");
                        }
                        else if (!Achievements.Achievements.Unlock(idOrNull, out e)) ExtrasEntry.Log.Warning(e);
                    })
                    .AddButton("Cancel", () => ToolkitApi.Close(AchConfirmId))
                .End()
                .Show();
        }
    }
}
