using NamelessToolkit.Extras.Ai;

namespace NamelessToolkit.Extras
{
    /// <summary>
    /// The AI helper's settings, saved by the game in persistentDataPath/ModConfigs/dev.namelessnanashi.NamelessToolkit.Extras.json.
    /// The API key is stored there in plain text: anyone with access to that file can read it.
    /// They are edited in the toolkit's settings screen (AI helper section).
    /// </summary>
    public sealed class ExtrasConfig
    {
        public readonly ConfigEntry<string> Service;
        public readonly ConfigEntry<string> Provider;
        public readonly ConfigEntry<string> BaseUrl;
        public readonly ConfigEntry<string> Model;
        public readonly ConfigEntry<string> ApiKey;
        public readonly ConfigEntry<int> MaxTokens;
        public readonly ConfigEntry<int> MaxSteps;
        public readonly ConfigEntry<bool> ConfirmAiWrites;
        public readonly ConfigEntry<bool> AiEnabled;
        public readonly ConfigEntry<int> AutoplayCallsPerDay;
        public readonly ConfigEntry<int> AutoplayBuyPercent;
        public readonly ConfigEntry<int> AutoplaySellPercent;
        public readonly ConfigEntry<int> AutoplayCashReserve;
        public readonly ConfigEntry<string> AutoplayFights;
        public readonly ConfigEntry<string> AutoplayTrades;
        public readonly ConfigEntry<int> AutoplayHaggleRisk;

        public ExtrasConfig(ModConfig c)
        {
            AiEnabled = c.Define("ai_enabled", false, "AI helper", () => "Enable the AI helper",
                tooltip: () => "Off by default. When on, requests go to the endpoint below and may cost money on paid APIs.");
            Service = c.Define("ai_service", CustomService, "AI helper", () => "Service",
                choices: ServiceNames(),
                tooltip: () => "Pick a service to use its usual address and format. Custom endpoint uses the API style and URL you set.");
            Provider = c.Define("ai_provider", "OpenAI-compatible", "AI helper", () => "API style (custom endpoint)",
                choices: StyleNames);
            BaseUrl = c.Define("ai_base_url", "", "AI helper", () => "Endpoint base URL",
                tooltip: () => "Empty uses the service's usual address. A custom endpoint needs its URL here.");
            Model = c.Define("ai_model", "", "AI helper", () => "Model name");
            ApiKey = c.Define("ai_api_key", "", "AI helper", () => "API key",
                tooltip: () => "Stored in plain text in the game's ModConfigs folder. Leave empty for a local model without a key.");
            MaxTokens = c.Define("ai_max_tokens", 1024, "AI helper", () => "Max tokens per answer", min: 128, max: 8192);
            MaxSteps = c.Define("ai_max_steps", 8, "AI helper", () => "Max tool steps per request", min: 1, max: 32);
            ConfirmAiWrites = c.Define("ai_confirm_writes", true, "AI helper", () => "Ask before the AI changes the save");
            AutoplayCallsPerDay = c.Define("autoplay_calls_per_day", 30, "Autoplay", () => "AI answers per in-game day",
                min: 0, max: 500, tooltip: () => "Autoplay asks the AI only for dialogue and choice windows. After this many in a day it leaves the rest to you. 0 means no limit.");
            AutoplayBuyPercent = c.Define("autoplay_buy_percent", 60, "Autoplay", () => "Buy when the price is at most this % of the item's value",
                min: 5, max: 150);
            AutoplaySellPercent = c.Define("autoplay_sell_percent", 90, "Autoplay", () => "Sell when the offer is at least this % of the item's value",
                min: 10, max: 300);
            AutoplayCashReserve = c.Define("autoplay_cash_reserve", 500, "Autoplay", () => "Credits autoplay keeps back when buying",
                min: 0, max: 1000000);
            AutoplayTrades = c.Define("autoplay_trades", Autoplay.Trader.FixedRules, "Autoplay", () => "Trade decisions",
                choices: Autoplay.Trader.Modes,
                tooltip: () => "Fixed rules: no AI answers; buys and sells by the limits below, judged against your stock and today's market. AI decides: the AI picks each haggle and what to buy or sell, using answers from the daily limit; past the limit the fixed rules take over.");
            AutoplayHaggleRisk = c.Define("autoplay_haggle_risk", 15, "Autoplay", () => "Highest walk-out chance to accept when haggling (%)",
                min: 0, max: 100, tooltip: () => "The game shows the chance a customer walks out when you haggle. Fixed rules never haggle past this. 0 turns haggling off.");
            AutoplayFights = c.Define("autoplay_fights", Autoplay.AugWatch.PauseForMe, "Autoplay", () => "Shootouts and the magnifier",
                choices: Autoplay.AugWatch.Modes,
                tooltip: () => "Pause for me: autoplay waits whenever the shotgun or the magnifier is out. Mod aims and inspects: autoplay looks each customer over and shoots only when a sign you could see shows they're an aug.");
        }

        public const string CustomService = "Custom endpoint";

        /// <summary>API styles a custom endpoint can use, in the order the settings show them.</summary>
        public static readonly string[] StyleNames = { "OpenAI-compatible", "Anthropic", "Google Gemini", "Azure OpenAI", "Ollama (native)" };
        private static readonly AiProvider[] StyleValues = { AiProvider.OpenAICompatible, AiProvider.Anthropic, AiProvider.Gemini, AiProvider.AzureOpenAI, AiProvider.OllamaNative };

        public sealed class ServiceInfo
        {
            public string Name; public AiProvider Style; public string Url; public bool MaxCompletionTokens; public string UrlHint;
        }

        /// <summary>Known services: their API style and usual base URL. A base URL the player typed wins.</summary>
        public static readonly ServiceInfo[] Services =
        {
            new ServiceInfo { Name = CustomService },
            new ServiceInfo { Name = "OpenAI", Style = AiProvider.OpenAICompatible, Url = "https://api.openai.com/v1", MaxCompletionTokens = true },
            new ServiceInfo { Name = "Anthropic", Style = AiProvider.Anthropic, Url = "https://api.anthropic.com" },
            new ServiceInfo { Name = "Google Gemini", Style = AiProvider.Gemini, Url = "https://generativelanguage.googleapis.com/v1beta" },
            new ServiceInfo { Name = "Azure OpenAI", Style = AiProvider.AzureOpenAI, UrlHint = "https://YOUR-RESOURCE.openai.azure.com (model name = deployment name)" },
            new ServiceInfo { Name = "OpenRouter", Style = AiProvider.OpenAICompatible, Url = "https://openrouter.ai/api/v1" },
            new ServiceInfo { Name = "Groq", Style = AiProvider.OpenAICompatible, Url = "https://api.groq.com/openai/v1" },
            new ServiceInfo { Name = "Mistral", Style = AiProvider.OpenAICompatible, Url = "https://api.mistral.ai/v1" },
            new ServiceInfo { Name = "DeepSeek", Style = AiProvider.OpenAICompatible, Url = "https://api.deepseek.com/v1" },
            new ServiceInfo { Name = "xAI", Style = AiProvider.OpenAICompatible, Url = "https://api.x.ai/v1" },
            new ServiceInfo { Name = "Together AI", Style = AiProvider.OpenAICompatible, Url = "https://api.together.xyz/v1" },
            new ServiceInfo { Name = "Fireworks AI", Style = AiProvider.OpenAICompatible, Url = "https://api.fireworks.ai/inference/v1" },
            new ServiceInfo { Name = "Ollama (local)", Style = AiProvider.OllamaNative, Url = "http://localhost:11434" },
            new ServiceInfo { Name = "LM Studio (local)", Style = AiProvider.OpenAICompatible, Url = "http://localhost:1234/v1" },
        };

        public static string[] ServiceNames()
        {
            var n = new string[Services.Length];
            for (int i = 0; i < n.Length; i++) n[i] = Services[i].Name;
            return n;
        }

        public static ServiceInfo FindService(string name)
        {
            foreach (var s in Services) if (s.Name == name) return s;
            return Services[0];
        }

        /// <summary>True when the URL is empty or is one of the known services' usual URLs (so it can follow the service).</summary>
        public static bool IsDefaultUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return true;
            foreach (var s in Services) if (s.Url != null && string.Equals(s.Url, url.Trim().TrimEnd('/'), System.StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public AiProvider CustomStyle()
        {
            int i = System.Array.IndexOf(StyleNames, Provider.Value);
            return i < 0 ? AiProvider.OpenAICompatible : StyleValues[i];
        }

        public AiSettings ToAiSettings()
        {
            ServiceInfo svc = FindService(Service.Value);
            bool custom = svc.Name == CustomService;
            string url = BaseUrl.Value;
            if (!custom && string.IsNullOrWhiteSpace(url)) url = svc.Url ?? "";
            return new AiSettings
            {
                Provider = custom ? CustomStyle() : svc.Style,
                BaseUrl = url,
                Model = Model.Value,
                ApiKey = ApiKey.Value,
                MaxTokens = MaxTokens.Value,
                UseMaxCompletionTokens = svc.MaxCompletionTokens,
            };
        }
    }
}
