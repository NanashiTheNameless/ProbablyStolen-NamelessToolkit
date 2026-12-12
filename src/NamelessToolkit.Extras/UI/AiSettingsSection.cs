using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace NamelessToolkit.Extras.UI
{
    /// <summary>The AI helper section of the toolkit's settings screen.</summary>
    internal static class AiSettingsSection
    {
        internal static void Build(CustomUIBuilder b)
        {
            ExtrasConfig c = ExtrasEntry.Config;
            b.AddHeader("AI helper (Extras add-on)")
             .AddToggle("Enable the AI helper", c.AiEnabled.Value, v => c.AiEnabled.Set(v))
             .WithTooltip("Off by default. When on, requests go to the endpoint below and may cost money on paid APIs.");

            var services = new List<string>(ExtrasConfig.ServiceNames());
            int serviceIndex = Math.Max(0, services.IndexOf(c.Service.Value));
            ExtrasConfig.ServiceInfo svc = ExtrasConfig.FindService(c.Service.Value);
            bool custom = svc.Name == ExtrasConfig.CustomService;
            b.BeginRow().AddLabel("Service").AddFlexibleSpace()
                .AddDropdown(services, serviceIndex, k =>
                {
                    var next = ExtrasConfig.FindService(services[k]);
                    c.Service.Set(next.Name);
                    // A URL that was only some service's usual address follows the new service; a typed one stays.
                    if (ExtrasConfig.IsDefaultUrl(c.BaseUrl.Value)) c.BaseUrl.Set(next.Url ?? "");
                    ToolkitApi.RunNextFrame(ToolkitApi.OpenSettings);
                })
             .End();
            if (custom)
            {
                var styles = new List<string>(ExtrasConfig.StyleNames);
                int styleIndex = Math.Max(0, styles.IndexOf(c.Provider.Value));
                b.BeginRow().AddLabel("API style").AddFlexibleSpace()
                    .AddDropdown(styles, styleIndex, k => c.Provider.Set(styles[k]))
                 .End();
            }
            string urlHint = svc.UrlHint ?? svc.Url ?? "The URL before /chat/completions, /v1/messages or /api/chat";
            b.AddLabel("Endpoint base URL" + (custom ? "" : " (empty uses the service's usual address)"))
             .AddInput(urlHint, c.BaseUrl.Value, v => c.BaseUrl.Set((v ?? "").Trim()))
             .WithTooltip("OpenAI-compatible: the URL before /chat/completions. Anthropic: https://api.anthropic.com. Gemini: https://generativelanguage.googleapis.com/v1beta. Azure: your resource URL, with the deployment as the model name. Ollama: http://localhost:11434")
             .AddLabel("Model name")
             .AddInput("Model name", c.Model.Value, v => c.Model.Set((v ?? "").Trim()))
             .AddLabel("API key (saved in plain text in the game's ModConfigs folder)")
             .AddInput(c.ApiKey.Value.Length > 0 ? "A key is saved. Type a new one to replace it." : "Leave empty for a local model without a key",
                "", v => { if (!string.IsNullOrEmpty(v)) c.ApiKey.Set(v.Trim()); })
             .BeginRow()
                .AddLabel(c.ApiKey.Value.Length > 0 ? "A key is saved." : "No key saved.")
                .AddFlexibleSpace()
                .AddButton("Clear key", () => { c.ApiKey.Set(""); ToolkitApi.OpenSettings(); })
             .End();
            NumberRow(b, "Max tokens per answer (128 to 8192)", c.MaxTokens.Value, 128, 8192, v => c.MaxTokens.Set(v));
            NumberRow(b, "Max tool steps per request (1 to 32)", c.MaxSteps.Value, 1, 32, v => c.MaxSteps.Set(v));
            b.AddToggle("Ask before the AI changes the save", c.ConfirmAiWrites.Value, v => c.ConfirmAiWrites.Set(v));

            b.AddHeader("Autoplay (Extras add-on)")
             .AddLabel("With Fixed rules, trades use these limits and cost no AI answers. With AI decides, the AI picks trades from the daily limit, and these limits take over once it is used up. Item value is the game's own value before your shop's markup.");
            NumberRow(b, "AI answers per in-game day (0 = no limit)", c.AutoplayCallsPerDay.Value, 0, 500, v => c.AutoplayCallsPerDay.Set(v));
            NumberRow(b, "Buy at most at this % of value", c.AutoplayBuyPercent.Value, 5, 150, v => c.AutoplayBuyPercent.Set(v));
            NumberRow(b, "Sell at least at this % of value", c.AutoplaySellPercent.Value, 10, 300, v => c.AutoplaySellPercent.Set(v));
            NumberRow(b, "Credits to keep back when buying", c.AutoplayCashReserve.Value, 0, 1000000, v => c.AutoplayCashReserve.Set(v));
            var tradeModes = new List<string>(Autoplay.Trader.Modes);
            b.BeginRow().AddLabel("Trade decisions").AddFlexibleSpace()
                .AddDropdown(tradeModes, Math.Max(0, tradeModes.IndexOf(c.AutoplayTrades.Value)), k => c.AutoplayTrades.Set(tradeModes[k]))
                .WithTooltip("Fixed rules: no AI answers. Buys below the buy limit of an item's lasting value (lower the more of it you own), sells duplicates first and into market spikes, and haggles only when the odds the game shows make it worth it. AI decides: the AI picks each haggle and what to buy or sell, from the same facts you see, using answers from the daily limit. Past the limit the fixed rules take over.")
             .End();
            NumberRow(b, "Highest walk-out chance when haggling (%, 0 = never haggle)", c.AutoplayHaggleRisk.Value, 0, 100, v => c.AutoplayHaggleRisk.Set(v));
            var fightModes = new List<string>(Autoplay.AugWatch.Modes);
            b.BeginRow().AddLabel("Shootouts and the magnifier").AddFlexibleSpace()
                .AddDropdown(fightModes, Math.Max(0, fightModes.IndexOf(c.AutoplayFights.Value)), k => c.AutoplayFights.Set(fightModes[k]))
                .WithTooltip("Pause for me: autoplay waits whenever the shotgun or the magnifier is out. Mod aims and inspects: autoplay looks each customer over with the magnifier (and your aug scanner, if you have one charged) and shoots only when a sign you could see shows they're an aug: frozen or shaking in place, aug parts on them, or the scanner's alarm.")
             .End();
        }

        private static void NumberRow(CustomUIBuilder b, string label, int value, int min, int max, Action<int> set)
        {
            b.BeginRow().AddLabel(label).AddFlexibleSpace()
                .AddInput(value.ToString(CultureInfo.InvariantCulture), value.ToString(CultureInfo.InvariantCulture), v =>
                {
                    if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                        set(Mathf.Clamp(n, min, max));
                    ToolkitApi.RunNextFrame(ToolkitApi.OpenSettings);
                })
             .End();
        }
    }
}
