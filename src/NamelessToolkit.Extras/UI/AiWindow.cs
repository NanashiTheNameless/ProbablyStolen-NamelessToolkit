using System;
using System.Collections.Generic;
using System.Linq;

namespace NamelessToolkit.Extras.UI
{
    /// <summary>The AI helper window: chat with the model, autoplay goal and switch, and the Allow / Deny prompt.</summary>
    internal static class AiWindow
    {
        internal const string AiId = ExtrasEntry.ModId + ".ai";
        internal const string ConfirmId = ExtrasEntry.ModId + ".ai_confirm";

        private static readonly List<string> transcript = new List<string>();
        private static string chatInput = "";
        private static bool wired;

        internal static void Register()
        {
            Wire();
            ToolkitApi.AddMenuButton(ExtrasEntry.ModId, "AI helper", Open);
            ToolkitApi.Refresh -= OnRefresh;
            ToolkitApi.Refresh += OnRefresh;
        }

        internal static void Unregister()
        {
            ToolkitApi.Refresh -= OnRefresh;
            ToolkitApi.Close(AiId);
            ToolkitApi.Close(ConfirmId);
        }

        private static void OnRefresh() { if (ToolkitApi.IsOpen(AiId)) Open(); }

        internal static void Open()
        {
            var c = ExtrasEntry.Config;
            var agent = ExtrasEntry.Agent;
            var b = ToolkitApi.Window(AiId, "AI helper", 560, 560);
            if (!c.AiEnabled.Value)
                b.AddWarning("The AI helper is off. Turn it on and set the service in Settings.");
            b.AddButton("Settings", ToolkitApi.OpenSettings);
            if (!ToolkitApi.InRun)
                b.AddWarning("No save is loaded, so the AI can't see or change a run yet. Autoplay waits for a run.");
            b.BeginScrollFlexible(300);
            foreach (string line in transcript.Skip(Math.Max(0, transcript.Count - 60))) b.AddLabel(line);
            b.End()
             .BeginRow()
                .AddInput("Ask the AI to look at or change something", chatInput, v => chatInput = v ?? "")
                .AddButton("Send", () =>
                {
                    if (string.IsNullOrWhiteSpace(chatInput)) return;
                    if (agent == null || !c.AiEnabled.Value) { transcript.Add("The AI helper is off. Turn it on in Settings first."); Open(); return; }
                    if (agent.Busy) { transcript.Add("Still working on the previous request. Your text is kept; send it again when this one finishes."); Open(); return; }
                    transcript.Add("You: " + chatInput);
                    agent.Ask(chatInput);
                    chatInput = "";
                    Open();
                })
             .End()
             .AddHeader("Autoplay")
             .AddLabel("Autoplay runs the shop day: opens up, serves each customer, buys and sells inside your limits in Settings, closes, sleeps and starts the next day. The AI answers dialogue and choice windows, up to your daily limit. Shootouts and the magnifier follow your choice in Settings: autoplay waits for you, or looks customers over and shoots only at a sign of an aug you could see. It doesn't go out after hours yet.")
             .AddInput("Goal, for example: reach 50,000 credits by day 30", agent?.AutoplayGoal ?? "", v => { if (agent != null) agent.AutoplayGoal = v; })
             .AddToggle("Let the AI answer decisions", agent != null && agent.AutoplayEnabled,
                 v => { if (agent != null) agent.AutoplayEnabled = v && c.AiEnabled.Value; })
             .AddButton("Clear transcript", () => { transcript.Clear(); Open(); })
             .Show();
        }

        private static void Wire()
        {
            if (wired || ExtrasEntry.Agent == null) return;
            wired = true;
            ExtrasEntry.Agent.OnTranscript += line =>
            {
                transcript.Add(line);
                if (transcript.Count > 500) transcript.RemoveRange(0, transcript.Count - 500);
                if (ToolkitApi.IsOpen(AiId)) Open();
            };
            ExtrasEntry.Agent.OnConfirmRequest += (lines, answer) =>
            {
                bool answered = false;
                Action<bool> once = ok => { if (answered) return; answered = true; ToolkitApi.Close(ConfirmId); answer(ok); };
                int n = lines.Count;
                string title = n == 1 ? "Allow this change?" : $"Allow these {n} changes?";
                float h = Math.Min(620f, 200f + 34f * n);
                var b = ToolkitApi.Dialog(ConfirmId, title, 560, h)
                    .OnClose(() => once(false)); // closing the window counts as Deny
                if (n > 1) b.AddLabel("The AI wants to make all of these. Allow applies every one; Deny applies none.");
                b.BeginScrollFlexible(Math.Min(400f, 34f * n + 10f));
                for (int i = 0; i < n; i++) b.AddLabel(n > 1 ? $"{i + 1}. {lines[i]}" : lines[i]);
                b.End();
                b.BeginRow()
                        .AddButton(n > 1 ? "Allow all " + n : "Allow", () => once(true))
                        .AddButton("Deny", () => once(false))
                    .End()
                    .Show();
            };
        }
    }
}
