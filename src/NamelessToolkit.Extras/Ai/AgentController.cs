using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NamelessToolkit.Game;

namespace NamelessToolkit.Extras.Ai
{
    /// <summary>
    /// A choice the game is waiting on, raised by a Harmony patch on the method that shows it to the player
    /// (see Game/DecisionPoints.cs). FallbackOption -1 leaves the choice to the player when the model gives
    /// no usable answer.
    /// </summary>
    public interface IDecisionPoint
    {
        string Kind { get; }          // e.g. "customer_sale", "haggle", "night_purchase"
        string Describe();            // what the model should know about this choice
        IReadOnlyList<string> Options { get; }
        void Choose(int option);      // applies the choice through the game's own code path
        int FallbackOption { get; }   // what a safe default policy would pick
    }

    /// <summary>
    /// Two modes:
    ///  - Assistant: the player types a request ("give me 20 of every gun part"), the model answers with
    ///    tool calls, write calls wait for the player's OK unless they turned confirmation off.
    ///  - Autoplay: at each IDecisionPoint the model picks an option toward the player's goal. It does not
    ///    drag items or play the minigames; it only answers choices the game already reduces to options.
    /// Every request is one coroutine on the game's loader (ModHelper.StartCoroutine), so it stops with the mod.
    /// </summary>
    public sealed class AgentController
    {
        private readonly AiClient client;
        private readonly AgentTools tools;
        private readonly IGameBridge game;
        private readonly ModLog log;
        private readonly Func<bool> confirmWrites;
        private readonly Func<int> maxStepsPerRequest;

        public readonly List<AiMessage> History = new List<AiMessage>();
        public event Action<string> OnTranscript;                                     // text for the chat window
        public event Action<IReadOnlyList<string>, Action<bool>> OnConfirmRequest;     // UI lists every change, Allow all / Deny
        public bool Busy { get; private set; }

        public string DescribeCall(AiToolCall call) => tools.Describe(call);

        /// <summary>Adds a line to the AI helper's transcript.</summary>
        public void Transcript(string line) => OnTranscript?.Invoke(line);

        public string AutoplayGoal;
        public bool AutoplayEnabled;

        public AgentController(AiClient client, AgentTools tools, IGameBridge game, ModLog log, Func<bool> confirmWrites, Func<int> maxSteps)
        {
            this.client = client; this.tools = tools; this.game = game; this.log = log;
            this.confirmWrites = confirmWrites; this.maxStepsPerRequest = maxSteps;
        }

        private const string AssistantSystem =
            "You are an editing assistant inside the single-player game Probably Stolen. " +
            "You change the player's save only through the tools you are given. Look up ids with the list tools; never guess an id. " +
            "Keep values inside the limits the tools report. " +
            "When the player asks for several changes, look up every id first, then send all the changes together, either as several tool calls in one reply or with make_changes, " +
            "so the player approves them with one prompt. Answer briefly and say exactly what you changed.";

        public void Ask(string userText)
        {
            if (Busy) { OnTranscript?.Invoke("Still working on the previous request."); return; }
            History.Add(new AiMessage { Role = "user", Content = userText });
            ModHelper.StartCoroutine(ExtrasEntry.ModId, RunLoop(AssistantSystem, tools.Specs(true)));
        }

        private IEnumerator RunLoop(string system, List<AiToolSpec> specs)
        {
            Busy = true;
            try
            {
                for (int step = 0; step < Math.Max(1, maxStepsPerRequest()); step++)
                {
                    AiResult res = null;
                    yield return Guarded(client.Complete(system, History, specs, r => res = r),
                        e => res = new AiResult { Ok = false, Error = e.Message });
                    if (res == null || !res.Ok) { OnTranscript?.Invoke("AI error: " + (res?.Error ?? "no answer")); yield break; }

                    History.Add(res.Message);
                    if (!string.IsNullOrEmpty(res.Message.Content)) OnTranscript?.Invoke(res.Message.Content);
                    if (res.Message.ToolCalls.Count == 0) yield break;

                    // Every change in this reply goes to the player as one list, approved or declined together.
                    bool? allowed = true;
                    var writes = res.Message.ToolCalls.Where(c => tools.IsWrite(c.Name)).ToList();
                    if (writes.Count > 0 && confirmWrites())
                    {
                        var lines = writes.SelectMany(c => tools.DescribeLines(c)).ToList();
                        allowed = null;
                        if (OnConfirmRequest == null) allowed = false;
                        else OnConfirmRequest(lines, ok => allowed = ok);
                        while (allowed == null) yield return null;
                    }

                    foreach (var call in res.Message.ToolCalls)
                    {
                        string output = tools.IsWrite(call.Name) && !allowed.Value
                            ? "error: the player declined these changes"
                            : tools.Execute(call);
                        OnTranscript?.Invoke($"> {tools.Describe(call)} => {output}");
                        History.Add(new AiMessage { Role = "tool", ToolCallId = call.Id, Content = output });
                    }
                }
                OnTranscript?.Invoke("Stopped after the step limit.");
            }
            finally { Busy = false; }
        }

        // ---------------- Autoplay ----------------

        private const string AutoplaySystem =
            "You play the single-player shop game Probably Stolen for the player toward their goal. " +
            "At each decision you get the state and a numbered list of options. Reply with only the option number. " +
            "Weigh profit against risk: arrest, confiscation and unpaid rent end the run.";

        /// <summary>Called by a decision-point patch. Picks via the model, falls back to the safe default on any error.</summary>
        public void Decide(IDecisionPoint point)
        {
            if (!AutoplayEnabled) return;
            int day = CurrentDay();
            if (day != callsDay) { callsDay = day; CallsToday = 0; capNoticeShown = false; }
            int cap = callsPerDay != null ? callsPerDay() : 0;
            if (cap > 0 && CallsToday >= cap)
            {
                if (!capNoticeShown)
                {
                    capNoticeShown = true;
                    string msg = $"Autoplay used today's {cap} AI answers, so it left a {point.Kind} choice to you. It goes on tomorrow, or raise the limit in Settings.";
                    OnTranscript?.Invoke(msg);
                    log.Warning(msg);
                }
                return;
            }
            CallsToday++;
            Deciding++;
            ModHelper.StartCoroutine(ExtrasEntry.ModId, DecideRoutine(point));
        }

        private const string TradeSystem =
            "You run the counter in the single-player shop game Probably Stolen for the player toward their goal. " +
            "You see only what the player sees: names, asking prices, the value the game shows, how many the player already owns, and the odds the game shows for haggling. " +
            "Answer in the exact format the question asks for, with nothing else.";

        /// <summary>
        /// One question about a trade, counted against the daily AI limit like any autoplay choice. Returns false
        /// (and asks nothing) when autoplay is off or the day's limit is used up, so the caller falls back to its
        /// fixed rules. onAnswer gets null when the model gave no usable answer.
        /// </summary>
        public bool TryAskTrade(string question, Action<string> onAnswer)
        {
            if (!AutoplayEnabled) return false;
            int day = CurrentDay();
            if (day != callsDay) { callsDay = day; CallsToday = 0; capNoticeShown = false; }
            int cap = callsPerDay != null ? callsPerDay() : 0;
            if (cap > 0 && CallsToday >= cap)
            {
                if (!capNoticeShown)
                {
                    capNoticeShown = true;
                    OnTranscript?.Invoke($"Autoplay used today's {cap} AI answers, so trades follow the fixed rules until tomorrow.");
                }
                return false;
            }
            CallsToday++;
            Deciding++;
            ModHelper.StartCoroutine(ExtrasEntry.ModId, TradeRoutine(question, onAnswer));
            return true;
        }

        private IEnumerator TradeRoutine(string question, Action<string> onAnswer)
        {
            string answer = null;
            try
            {
                var msgs = new List<AiMessage> { new AiMessage { Role = "user", Content = $"Goal: {AutoplayGoal}\n{question}" } };
                AiResult res = null;
                yield return Guarded(client.Complete(TradeSystem, msgs, null, r => res = r),
                    e => res = new AiResult { Ok = false, Error = e.Message });
                if (res != null && res.Ok) answer = (res.Message.Content ?? "").Trim();
                else log.Warning("Autoplay trade question failed: " + (res?.Error ?? "no answer"));
            }
            finally
            {
                Deciding = Math.Max(0, Deciding - 1);
                try { onAnswer?.Invoke(AutoplayEnabled ? answer : null); } catch (Exception e) { log.Warning("Autoplay trade answer failed: " + e.Message); }
            }
        }

        /// <summary>Choices the model is still answering. The day loop waits while this is above zero.</summary>
        public int Deciding { get; private set; }
        public int CallsToday { get; private set; }
        private int callsDay = -1;
        private bool capNoticeShown;
        internal Func<int> callsPerDay;

        private static int CurrentDay()
        {
            try { return StoreStation.Instance != null ? StoreStation.Instance.dayCounter : -1; } catch { return -1; }
        }

        private IEnumerator DecideRoutine(IDecisionPoint point)
        {
            try { yield return Guarded(DecideInner(point), e => log.Warning("Autoplay decision failed: " + e.Message)); }
            finally { Deciding = Math.Max(0, Deciding - 1); }
        }

        /// <summary>
        /// Runs a coroutine and every coroutine it yields, one step at a time, so an error anywhere inside (a
        /// bad address, an answer that can't be read) is caught and reported instead of stopping the caller,
        /// which would leave Busy or Deciding set for good. Whatever is left open is disposed.
        /// </summary>
        private static IEnumerator Guarded(IEnumerator routine, Action<Exception> onError)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(routine);
            try
            {
                while (stack.Count > 0)
                {
                    object cur;
                    try
                    {
                        if (!stack.Peek().MoveNext()) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                        cur = stack.Peek().Current;
                    }
                    catch (Exception e) { onError?.Invoke(e); yield break; }
                    if (cur is IEnumerator nested) { stack.Push(nested); continue; }
                    yield return cur;
                }
            }
            finally
            {
                while (stack.Count > 0) { try { (stack.Pop() as IDisposable)?.Dispose(); } catch { } }
            }
        }

        private IEnumerator DecideInner(IDecisionPoint point)
        {
            var snapshot = Newtonsoft.Json.JsonConvert.SerializeObject(game.Snapshot());
            var opts = new System.Text.StringBuilder();
            for (int i = 0; i < point.Options.Count; i++) opts.AppendLine($"{i}: {point.Options[i]}");
            var msgs = new List<AiMessage> { new AiMessage { Role = "user", Content =
                $"Goal: {AutoplayGoal}\nState: {snapshot}\nDecision ({point.Kind}): {point.Describe()}\nOptions:\n{opts}" } };

            AiResult res = null;
            yield return client.Complete(AutoplaySystem, msgs, null, r => res = r);

            if (!AutoplayEnabled) yield break; // turned off while the model was answering

            int choice = point.FallbackOption;
            if (res != null && res.Ok && int.TryParse((res.Message.Content ?? "").Trim().Split(' ', '\n')[0].Trim('.', ':'), out int n)
                && n >= 0 && n < point.Options.Count) choice = n;
            else if (choice >= 0) log.Warning($"Autoplay used the fallback for {point.Kind}: {res?.Error ?? "unreadable answer"}");

            if (choice < 0 || choice >= point.Options.Count)
            {
                OnTranscript?.Invoke($"Autoplay left a {point.Kind} choice to you: {res?.Error ?? "no usable answer"}");
                yield break;
            }
            OnTranscript?.Invoke($"Autoplay ({point.Kind}) chose: {point.Options[choice]}");
            point.Choose(choice);
        }
    }
}
