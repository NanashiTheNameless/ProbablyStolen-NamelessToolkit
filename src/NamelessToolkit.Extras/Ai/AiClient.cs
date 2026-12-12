using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine.Networking;

namespace NamelessToolkit.Extras.Ai
{
    /// <summary>The wire format a request uses. Services that share a format share an entry.</summary>
    public enum AiProvider { OpenAICompatible, Anthropic, Gemini, AzureOpenAI, OllamaNative }

    public sealed class AiMessage
    {
        public string Role;        // "user", "assistant", "tool"
        public string Content;     // text
        public string ToolCallId;  // for role "tool"
        public List<AiToolCall> ToolCalls = new List<AiToolCall>(); // for role "assistant"
        public JArray GeminiParts; // Gemini only: the model's own parts, sent back unchanged (keeps thought signatures)
        public JArray ResponsesItems; // OpenAI Responses API only: the model's own output items, sent back unchanged (keeps its reasoning)
    }

    public sealed class AiToolCall
    {
        public string Id;
        public string Name;
        public JObject Arguments;
    }

    public sealed class AiToolSpec
    {
        public string Name;
        public string Description;
        public JObject Parameters; // JSON Schema
    }

    public sealed class AiResult
    {
        public bool Ok;
        public string Error;
        public AiMessage Message;
    }

    /// <summary>
    /// Bring-your-own-model client. One request per call, driven as a coroutine (no threads, no Task.Run,
    /// which the game's mod scanner refuses). Needs the "network" capability.
    ///
    /// OpenAICompatible covers OpenAI, OpenRouter, Groq, Mistral, DeepSeek, xAI, Together, Fireworks, LM Studio,
    /// llama.cpp server, vLLM and most self-hosted gateways (POST {baseUrl}/chat/completions).
    /// Anthropic: POST {baseUrl}/v1/messages. Gemini: POST {baseUrl}/models/{model}:generateContent.
    /// Azure OpenAI: POST {resource}/openai/deployments/{deployment}/chat/completions. Ollama: POST {baseUrl}/api/chat.
    ///
    /// Known risk to test: Unity may refuse plain http:// URLs depending on the game's player settings,
    /// which would block a local model on http://localhost. Workaround: an https reverse proxy in front.
    /// </summary>
    public sealed class AiClient
    {
        private readonly Func<AiSettings> settings;

        public AiClient(Func<AiSettings> settings) { this.settings = settings; }

        public IEnumerator Complete(string system, List<AiMessage> history, List<AiToolSpec> tools, Action<AiResult> done)
        {
            AiSettings s = settings();
            if (string.IsNullOrWhiteSpace(s.BaseUrl) || string.IsNullOrWhiteSpace(s.Model))
            {
                done(new AiResult { Ok = false, Error = "Set the AI endpoint and model in the mod's settings first." });
                yield break;
            }

            bool chatStyle = s.Provider == AiProvider.OpenAICompatible || s.Provider == AiProvider.AzureOpenAI;
            bool responses = chatStyle && UsesResponses(s);
            string status = null, text = null; long code = 0;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                string url; JObject body;
                Build(s, responses, system, history, tools, out url, out body);
                yield return Send(s, url, body, (c, st, t) => { code = c; status = st; text = t; });

                // OpenAI's reasoning models (gpt-5 and later, o-series) refuse function tools on /chat/completions
                // and ask for /v1/responses. Switch once, and keep using it for this address until the game restarts.
                if (status != null && chatStyle && !responses && attempt == 0 && AsksForResponses(text))
                {
                    responsesHosts.Add(HostKey(s));
                    responses = true;
                    continue;
                }
                break;
            }

            if (status != null)
            {
                done(new AiResult { Ok = false, Error = $"{code} {status}: {Trim(text)}" });
                yield break;
            }

            AiResult result;
            try
            {
                JObject json = JObject.Parse(text);
                if (responses) result = ParseResponses(json);
                else switch (s.Provider)
                {
                    case AiProvider.Anthropic: result = ParseAnthropic(json); break;
                    case AiProvider.Gemini: result = ParseGemini(json); break;
                    case AiProvider.OllamaNative: result = ParseOllama(json); break;
                    default: result = ParseOpenAI(json); break;
                }
            }
            catch (Exception e)
            {
                result = new AiResult { Ok = false, Error = "Could not read the model's answer: " + e.Message };
            }
            done(result);
        }

        // Addresses that answered "use /v1/responses" this session.
        private static readonly HashSet<string> responsesHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string HostKey(AiSettings s) => (s.BaseUrl ?? "").Trim().TrimEnd('/') + "|" + (s.Model ?? "").Trim();

        /// <summary>OpenAI's own API always goes through /v1/responses, which takes tools with every model.</summary>
        private static bool UsesResponses(AiSettings s)
        {
            if (responsesHosts.Contains(HostKey(s))) return true;
            if (s.Provider != AiProvider.OpenAICompatible) return false;
            try { return new Uri(s.BaseUrl.Trim()).Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        private static bool AsksForResponses(string error)
        {
            if (string.IsNullOrEmpty(error)) return false;
            return error.IndexOf("/v1/responses", StringComparison.OrdinalIgnoreCase) >= 0
                || error.IndexOf("reasoning_effort", StringComparison.OrdinalIgnoreCase) >= 0
                || error.IndexOf("Responses API", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void Build(AiSettings s, bool responses, string system, List<AiMessage> history, List<AiToolSpec> tools, out string url, out JObject body)
        {
            if (responses)
            {
                url = s.Provider == AiProvider.AzureOpenAI ? AzureV1Base(s) + "/responses" : s.BaseUrl.TrimEnd('/') + "/responses";
                body = BuildResponses(s, system, history, tools);
                return;
            }
            switch (s.Provider)
            {
                case AiProvider.Anthropic:
                    url = s.BaseUrl.TrimEnd('/') + "/v1/messages";
                    body = BuildAnthropic(s, system, history, tools);
                    break;
                case AiProvider.Gemini:
                    url = s.BaseUrl.TrimEnd('/') + "/models/" + UnityWebRequest.EscapeURL(s.Model) + ":generateContent";
                    body = BuildGemini(s, system, history, tools);
                    break;
                case AiProvider.OllamaNative:
                    url = s.BaseUrl.TrimEnd('/') + "/api/chat";
                    body = BuildOllama(s, system, history, tools);
                    break;
                case AiProvider.AzureOpenAI:
                    url = AzureUrl(s);
                    body = BuildOpenAI(s, system, history, tools);
                    break;
                default:
                    url = s.BaseUrl.TrimEnd('/') + "/chat/completions";
                    body = BuildOpenAI(s, system, history, tools);
                    break;
            }
        }

        /// <summary>Sends one request. On failure, status is the error and text is the server's answer.</summary>
        private static IEnumerator Send(AiSettings s, string url, JObject body, Action<long, string, string> done)
        {
            using (var req = new UnityWebRequest(url, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None)));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = Math.Max(5, s.TimeoutSeconds);
                req.SetRequestHeader("Content-Type", "application/json");
                bool hasKey = !string.IsNullOrEmpty(s.ApiKey);
                switch (s.Provider)
                {
                    case AiProvider.Anthropic:
                        if (hasKey) req.SetRequestHeader("x-api-key", s.ApiKey);
                        req.SetRequestHeader("anthropic-version", "2023-06-01");
                        break;
                    case AiProvider.Gemini:
                        if (hasKey) req.SetRequestHeader("x-goog-api-key", s.ApiKey);
                        break;
                    case AiProvider.AzureOpenAI:
                        if (hasKey) req.SetRequestHeader("api-key", s.ApiKey);
                        break;
                    default:
                        if (hasKey) req.SetRequestHeader("Authorization", "Bearer " + s.ApiKey);
                        break;
                }

                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success) done(req.responseCode, req.error ?? "request failed", req.downloadHandler?.text);
                else done(req.responseCode, null, req.downloadHandler.text);
            }
        }

        // ---------- OpenAI Responses API ----------
        // Stateless: store is off, and the model's reasoning comes back encrypted and is sent back with the
        // next request, so nothing from the game is kept on OpenAI's side between requests.

        private static JObject BuildResponses(AiSettings s, string system, List<AiMessage> history, List<AiToolSpec> tools)
        {
            var input = new JArray();
            foreach (var m in history)
            {
                if (m.Role == "tool")
                    input.Add(new JObject { ["type"] = "function_call_output", ["call_id"] = m.ToolCallId, ["output"] = m.Content ?? "" });
                else if (m.Role == "assistant" && m.ResponsesItems != null)
                    foreach (var it in m.ResponsesItems) input.Add(it.DeepClone());
                else if (m.Role == "assistant")
                {
                    if (!string.IsNullOrEmpty(m.Content)) input.Add(new JObject { ["role"] = "assistant", ["content"] = m.Content });
                    foreach (var c in m.ToolCalls)
                        input.Add(new JObject
                        {
                            ["type"] = "function_call", ["call_id"] = c.Id, ["name"] = c.Name,
                            ["arguments"] = (c.Arguments ?? new JObject()).ToString(Newtonsoft.Json.Formatting.None)
                        });
                }
                else input.Add(new JObject { ["role"] = m.Role, ["content"] = m.Content ?? "" });
            }
            var body = new JObject
            {
                ["model"] = s.Model,
                ["instructions"] = system,
                ["input"] = input,
                ["store"] = false,
                ["include"] = new JArray { "reasoning.encrypted_content" },
                // Reasoning counts toward this limit, so a small setting would leave no room for the answer.
                ["max_output_tokens"] = Math.Max(s.MaxTokens, 4096),
            };
            if (tools != null && tools.Count > 0)
            {
                var arr = new JArray();
                foreach (var t in tools)
                    arr.Add(new JObject { ["type"] = "function", ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Parameters, ["strict"] = false });
                body["tools"] = arr;
            }
            return body;
        }

        private static AiResult ParseResponses(JObject json)
        {
            if (json["error"] is JObject err && err.HasValues)
                return new AiResult { Ok = false, Error = (string)err["message"] ?? err.ToString() };
            var outMsg = new AiMessage { Role = "assistant", ResponsesItems = new JArray() };
            var text = new StringBuilder();
            if (json["output"] is JArray items)
                foreach (var it in items)
                {
                    string type = (string)it["type"];
                    if (type == "message")
                    {
                        if (it["content"] is JArray parts)
                            foreach (var p in parts)
                                if ((string)p["type"] == "output_text") text.Append((string)p["text"]);
                        outMsg.ResponsesItems.Add(it.DeepClone());
                    }
                    else if (type == "function_call")
                    {
                        outMsg.ToolCalls.Add(new AiToolCall { Id = (string)it["call_id"], Name = (string)it["name"], Arguments = SafeObj((string)it["arguments"]) });
                        outMsg.ResponsesItems.Add(it.DeepClone());
                    }
                    else if (type == "reasoning") outMsg.ResponsesItems.Add(it.DeepClone());
                }
            outMsg.Content = text.ToString();
            if (outMsg.Content.Length == 0 && outMsg.ToolCalls.Count == 0 && (string)json["status"] == "incomplete")
                return new AiResult { Ok = false, Error = "The model stopped before answering (" + ((string)json["incomplete_details"]?["reason"] ?? "incomplete") + "). Raise Max tokens in Settings." };
            return new AiResult { Ok = true, Message = outMsg };
        }

        private static string Trim(string s) => s == null ? "" : (s.Length > 400 ? s.Substring(0, 400) : s);

        // ---------- OpenAI-compatible ----------

        private static JObject BuildOpenAI(AiSettings s, string system, List<AiMessage> history, List<AiToolSpec> tools)
        {
            var msgs = new JArray { new JObject { ["role"] = "system", ["content"] = system } };
            foreach (var m in history)
            {
                if (m.Role == "tool")
                {
                    msgs.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Content ?? "" });
                }
                else if (m.Role == "assistant" && m.ToolCalls.Count > 0)
                {
                    var calls = new JArray();
                    foreach (var c in m.ToolCalls)
                        calls.Add(new JObject
                        {
                            ["id"] = c.Id, ["type"] = "function",
                            ["function"] = new JObject { ["name"] = c.Name, ["arguments"] = c.Arguments.ToString(Newtonsoft.Json.Formatting.None) }
                        });
                    msgs.Add(new JObject { ["role"] = "assistant", ["content"] = m.Content, ["tool_calls"] = calls });
                }
                else msgs.Add(new JObject { ["role"] = m.Role, ["content"] = m.Content ?? "" });
            }
            var body = new JObject { ["model"] = s.Model, ["messages"] = msgs };
            // OpenAI's newer models (and Azure's) refuse max_tokens and take max_completion_tokens instead;
            // most other OpenAI-compatible servers only know max_tokens.
            body[s.UseMaxCompletionTokens || s.Provider == AiProvider.AzureOpenAI ? "max_completion_tokens" : "max_tokens"] = s.MaxTokens;
            if (tools != null && tools.Count > 0) body["tools"] = OpenAITools(tools);
            return body;
        }

        private static AiResult ParseOpenAI(JObject json)
        {
            var msg = json["choices"]?[0]?["message"] as JObject;
            if (msg == null) return new AiResult { Ok = false, Error = "Empty answer." };
            var outMsg = new AiMessage { Role = "assistant", Content = (string)msg["content"] };
            if (msg["tool_calls"] is JArray calls)
                foreach (var c in calls)
                {
                    string args = (string)c["function"]?["arguments"] ?? "{}";
                    outMsg.ToolCalls.Add(new AiToolCall { Id = (string)c["id"], Name = (string)c["function"]?["name"], Arguments = SafeObj(args) });
                }
            return new AiResult { Ok = true, Message = outMsg };
        }

        // ---------- Anthropic ----------

        private static JObject BuildAnthropic(AiSettings s, string system, List<AiMessage> history, List<AiToolSpec> tools)
        {
            var msgs = new JArray();
            foreach (var m in history)
            {
                if (m.Role == "tool")
                {
                    msgs.Add(new JObject
                    {
                        ["role"] = "user",
                        ["content"] = new JArray { new JObject { ["type"] = "tool_result", ["tool_use_id"] = m.ToolCallId, ["content"] = m.Content ?? "" } }
                    });
                }
                else if (m.Role == "assistant" && m.ToolCalls.Count > 0)
                {
                    var content = new JArray();
                    if (!string.IsNullOrEmpty(m.Content)) content.Add(new JObject { ["type"] = "text", ["text"] = m.Content });
                    foreach (var c in m.ToolCalls)
                        content.Add(new JObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = c.Arguments });
                    msgs.Add(new JObject { ["role"] = "assistant", ["content"] = content });
                }
                else msgs.Add(new JObject { ["role"] = m.Role, ["content"] = m.Content ?? "" });
            }
            var body = new JObject { ["model"] = s.Model, ["system"] = system, ["messages"] = msgs, ["max_tokens"] = s.MaxTokens };
            if (tools != null && tools.Count > 0)
            {
                var arr = new JArray();
                foreach (var t in tools)
                    arr.Add(new JObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = t.Parameters });
                body["tools"] = arr;
            }
            return body;
        }

        private static AiResult ParseAnthropic(JObject json)
        {
            var outMsg = new AiMessage { Role = "assistant" };
            var text = new StringBuilder();
            if (json["content"] is JArray blocks)
                foreach (var b in blocks)
                {
                    string type = (string)b["type"];
                    if (type == "text") text.Append((string)b["text"]);
                    else if (type == "tool_use")
                        outMsg.ToolCalls.Add(new AiToolCall { Id = (string)b["id"], Name = (string)b["name"], Arguments = b["input"] as JObject ?? new JObject() });
                }
            outMsg.Content = text.ToString();
            return new AiResult { Ok = true, Message = outMsg };
        }

        private static JArray OpenAITools(List<AiToolSpec> tools)
        {
            var arr = new JArray();
            foreach (var t in tools)
                arr.Add(new JObject { ["type"] = "function", ["function"] = new JObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Parameters } });
            return arr;
        }

        // ---------- Azure OpenAI ----------
        // Base URL is the resource, for example https://NAME.openai.azure.com, and the model field is the
        // deployment name. A base URL that already ends in /openai/v1 uses Azure's newer v1 route instead.

        private const string AzureApiVersion = "2024-10-21";

        /// <summary>Azure's v1 route (resource/openai/v1), which is where Azure serves the Responses API.</summary>
        private static string AzureV1Base(AiSettings s)
        {
            string b = s.BaseUrl.TrimEnd('/');
            return b.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase) ? b : b + "/openai/v1";
        }

        private static string AzureUrl(AiSettings s)
        {
            string b = s.BaseUrl.TrimEnd('/');
            if (b.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase)) return b + "/chat/completions";
            return b + "/openai/deployments/" + UnityWebRequest.EscapeURL(s.Model) + "/chat/completions?api-version=" + AzureApiVersion;
        }

        // ---------- Google Gemini (generateContent) ----------

        private static JObject BuildGemini(AiSettings s, string system, List<AiMessage> history, List<AiToolSpec> tools)
        {
            var contents = new JArray();
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            JArray pendingResponses = null;
            foreach (var m in history)
            {
                if (m.Role == "tool")
                {
                    if (pendingResponses == null) pendingResponses = new JArray();
                    string name = m.ToolCallId != null && names.TryGetValue(m.ToolCallId, out var n) ? n : "tool";
                    pendingResponses.Add(new JObject
                    {
                        ["functionResponse"] = new JObject { ["name"] = name, ["response"] = new JObject { ["result"] = m.Content ?? "" } }
                    });
                    continue;
                }
                if (pendingResponses != null) { contents.Add(new JObject { ["role"] = "user", ["parts"] = pendingResponses }); pendingResponses = null; }
                if (m.Role == "assistant")
                {
                    foreach (var c in m.ToolCalls) if (c.Id != null) names[c.Id] = c.Name;
                    JArray parts = m.GeminiParts;
                    if (parts == null)
                    {
                        parts = new JArray();
                        if (!string.IsNullOrEmpty(m.Content)) parts.Add(new JObject { ["text"] = m.Content });
                        foreach (var c in m.ToolCalls) parts.Add(new JObject { ["functionCall"] = new JObject { ["name"] = c.Name, ["args"] = c.Arguments ?? new JObject() } });
                        if (parts.Count == 0) parts.Add(new JObject { ["text"] = "" });
                    }
                    contents.Add(new JObject { ["role"] = "model", ["parts"] = parts });
                }
                else contents.Add(new JObject { ["role"] = "user", ["parts"] = new JArray { new JObject { ["text"] = m.Content ?? "" } } });
            }
            if (pendingResponses != null) contents.Add(new JObject { ["role"] = "user", ["parts"] = pendingResponses });

            var body = new JObject
            {
                ["contents"] = contents,
                ["generationConfig"] = new JObject { ["maxOutputTokens"] = s.MaxTokens },
            };
            if (!string.IsNullOrEmpty(system)) body["systemInstruction"] = new JObject { ["parts"] = new JArray { new JObject { ["text"] = system } } };
            if (tools != null && tools.Count > 0)
            {
                var decls = new JArray();
                foreach (var t in tools)
                {
                    var d = new JObject { ["name"] = t.Name, ["description"] = t.Description };
                    // Gemini refuses an object schema with no properties, so a tool without arguments sends none.
                    if (t.Parameters?["properties"] is JObject props && props.Count > 0) d["parameters"] = t.Parameters;
                    decls.Add(d);
                }
                body["tools"] = new JArray { new JObject { ["functionDeclarations"] = decls } };
            }
            return body;
        }

        private static AiResult ParseGemini(JObject json)
        {
            var parts = json["candidates"]?[0]?["content"]?["parts"] as JArray;
            if (parts == null)
            {
                string why = (string)json["promptFeedback"]?["blockReason"] ?? (string)json["candidates"]?[0]?["finishReason"];
                return new AiResult { Ok = false, Error = "Empty answer" + (why != null ? " (" + why + ")." : ".") };
            }
            var outMsg = new AiMessage { Role = "assistant", GeminiParts = parts };
            var text = new StringBuilder();
            int i = 0;
            foreach (var p in parts)
            {
                bool thought = p["thought"]?.Type == JTokenType.Boolean && (bool)p["thought"];
                if (p["text"] != null && !thought) text.Append((string)p["text"]);
                if (p["functionCall"] is JObject fc)
                    outMsg.ToolCalls.Add(new AiToolCall
                    {
                        Id = (string)fc["id"] ?? ("call_" + (i++)),
                        Name = (string)fc["name"],
                        Arguments = fc["args"] as JObject ?? new JObject(),
                    });
            }
            outMsg.Content = text.ToString();
            return new AiResult { Ok = true, Message = outMsg };
        }

        // ---------- Ollama's own /api/chat ----------

        private static JObject BuildOllama(AiSettings s, string system, List<AiMessage> history, List<AiToolSpec> tools)
        {
            var msgs = new JArray { new JObject { ["role"] = "system", ["content"] = system ?? "" } };
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in history)
            {
                if (m.Role == "tool")
                {
                    var t = new JObject { ["role"] = "tool", ["content"] = m.Content ?? "" };
                    if (m.ToolCallId != null && names.TryGetValue(m.ToolCallId, out var n)) t["tool_name"] = n;
                    msgs.Add(t);
                }
                else if (m.Role == "assistant" && m.ToolCalls.Count > 0)
                {
                    var calls = new JArray();
                    foreach (var c in m.ToolCalls)
                    {
                        if (c.Id != null) names[c.Id] = c.Name;
                        calls.Add(new JObject { ["function"] = new JObject { ["name"] = c.Name, ["arguments"] = c.Arguments ?? new JObject() } });
                    }
                    msgs.Add(new JObject { ["role"] = "assistant", ["content"] = m.Content ?? "", ["tool_calls"] = calls });
                }
                else msgs.Add(new JObject { ["role"] = m.Role, ["content"] = m.Content ?? "" });
            }
            var body = new JObject
            {
                ["model"] = s.Model, ["messages"] = msgs, ["stream"] = false,
                ["options"] = new JObject { ["num_predict"] = s.MaxTokens },
            };
            if (tools != null && tools.Count > 0) body["tools"] = OpenAITools(tools);
            return body;
        }

        private static AiResult ParseOllama(JObject json)
        {
            var msg = json["message"] as JObject;
            if (msg == null) return new AiResult { Ok = false, Error = (string)json["error"] ?? "Empty answer." };
            var outMsg = new AiMessage { Role = "assistant", Content = (string)msg["content"] };
            if (msg["tool_calls"] is JArray calls)
            {
                int i = 0;
                foreach (var c in calls)
                {
                    JToken args = c["function"]?["arguments"];
                    outMsg.ToolCalls.Add(new AiToolCall
                    {
                        Id = (string)c["id"] ?? ("call_" + (i++)),
                        Name = (string)c["function"]?["name"],
                        Arguments = args as JObject ?? SafeObj(args?.Type == JTokenType.String ? (string)args : null),
                    });
                }
            }
            return new AiResult { Ok = true, Message = outMsg };
        }

        private static JObject SafeObj(string s)
        {
            try { return JObject.Parse(string.IsNullOrWhiteSpace(s) ? "{}" : s); }
            catch { return new JObject(); }
        }
    }

    public sealed class AiSettings
    {
        public AiProvider Provider;
        public string BaseUrl;
        public string Model;
        public string ApiKey;
        public int MaxTokens = 1024;
        public bool UseMaxCompletionTokens;
        public int TimeoutSeconds = 60;
    }
}
