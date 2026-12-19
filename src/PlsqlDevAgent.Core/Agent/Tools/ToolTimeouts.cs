using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Agent.Mcp;
using PlsqlDevAgent.Ide;

namespace PlsqlDevAgent.Agent.Tools
{
    /// <summary>
    /// Every tool call waits a limited time. The model sets the limit per call from the runtime it expects
    /// (<c>timeout_seconds</c> on the tools that can take long: queries, statements, compiles, searches, unit tests, helpers);
    /// otherwise the setting <see cref="AgentConfig.ToolTimeoutSeconds"/> applies, never more than
    /// <see cref="AgentConfig.MaxToolTimeoutSeconds"/>. Waiting for the user (approvals, questions) does not count.
    /// A database statement cannot be interrupted from a plug-in: after a timeout the agent stops waiting and the statement
    /// finishes in the background in the agent's session (the next statement waits for it) – the model is told so.
    /// </summary>
    public static class ToolTimeouts
    {
        public const string ParameterName = "timeout_seconds";

        /// <summary>Smallest timeout the model can choose (a few seconds would only produce failures).</summary>
        public const int MinSeconds = 5;

        /// <summary>Tools whose calls can take long: they offer <see cref="ParameterName"/> to the model.</summary>
        public static readonly HashSet<string> LongRunning = new HashSet<string>(StringComparer.Ordinal)
        {
            "run_query", "execute_sql", "measure_sql", "explain_plan", "search_source", "explore_objects", "list_objects",
            "find_dependencies", "compile_plsql", "edit_object_source", "recompile_invalid", "run_unit_tests", RunSubtaskTool.ToolName,
            "search_files",
        };

        /// <summary>
        /// Calls without a timeout: they wait for the user (ask_user) or only keep books; MCP tools have the timeout of their
        /// server (settings, MCP).
        /// </summary>
        public static bool Applies(AgentTool tool) =>
            tool != null && !(tool is McpTool) && tool.Name != AskUserTool.ToolName && tool.Name != "update_tasks"
            && tool.Name != SaveMemoryTool.ToolName && tool.Name != ReadMemoryTool.ToolName && tool.Name != LoadSkillTool.ToolName;

        public static int MaxSeconds(AgentConfig cfg) => Math.Max(10, cfg.MaxToolTimeoutSeconds);

        public static int DefaultSeconds(AgentConfig cfg) => Math.Max(10, Math.Min(MaxSeconds(cfg), cfg.ToolTimeoutSeconds));

        /// <summary>
        /// The timeout of one call: the model's timeout_seconds (within the limits) or the default. A helper agent
        /// (run_subtask) gets the longest timeout by default: it makes several slow model requests (each limited by the
        /// server timeout) and is bounded by its step limit.
        /// </summary>
        public static int Seconds(JObject args, AgentConfig cfg, string toolName = null)
        {
            int fallback = toolName == RunSubtaskTool.ToolName ? MaxSeconds(cfg) : DefaultSeconds(cfg);
            var t = args?[ParameterName];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            if (!double.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0 || double.IsNaN(v))
                return fallback;
            return (int)Math.Max(MinSeconds, Math.Min(MaxSeconds(cfg), Math.Ceiling(v)));
        }

        /// <summary>
        /// The tool's schema for the model; long-running tools get <see cref="ParameterName"/>, the built-in tools that change
        /// something get <see cref="ChangeReason.ParameterName"/>.
        /// </summary>
        public static JObject Schema(AgentTool tool, AgentConfig cfg)
        {
            var o = tool.ToOpenAiTool();
            bool timeout = LongRunning.Contains(tool.Name), reason = ChangeReason.Applies(tool);
            if (!timeout && !reason) return o;
            o = (JObject)o.DeepClone(); // a tool may hand out a shared parameters object
            if (!(o["function"]?["parameters"] is JObject parameters)) return o;
            if (!(parameters["properties"] is JObject props)) parameters["properties"] = props = new JObject();
            if (reason) props[ChangeReason.ParameterName] = ChangeReason.Schema();
            if (timeout)
                props[ParameterName] = new JObject
                {
                    ["type"] = "integer",
                    ["description"] = $"Seconds to wait for this call, set from the runtime you expect (default {Seconds(null, cfg, tool.Name)}, at most {MaxSeconds(cfg)}).",
                };
            return o;
        }

        /// <summary>For the system prompt: how to choose timeouts.</summary>
        public static string PromptRule(AgentConfig cfg) =>
            "- Calls that can take long (queries and statements, compile, explore_objects / search_source over large schemas, unit tests, " +
            $"run_subtask) accept {ParameterName}. Set it from the runtime you expect, with a margin: the table sizes (dossiers, " +
            "describe_object statistics), Oracle's estimate (explain_plan) and the run times of earlier calls in this chat – e.g. 30 for " +
            $"dictionary look-ups, several minutes for a full scan of a large table. Without it a call waits {DefaultSeconds(cfg)} s " +
            $"(at most {MaxSeconds(cfg)} s). After a timeout the database statement keeps running in your session (the next statement " +
            "waits for it): do not repeat it unchanged – make it cheaper or ask the user.";

        /// <summary>For the model: its call timed out.</summary>
        public static string Message(string toolName, int seconds, bool statementStillRunning, AgentConfig cfg) =>
            $"Error: timed out – {toolName} did not finish within {seconds} s ({ParameterName}), so the agent stopped waiting for it. " +
            (statementStillRunning
                ? "Its database statement keeps running in your session until Oracle finishes it (a plug-in cannot interrupt it), " +
                  "and your next database call waits for it. "
                : "It may still finish in the background. ") +
            "Do not repeat it unchanged: make it cheaper (selective filters, fewer rows, objects or schemas; check explain_plan " +
            $"first), or – if the full result is needed and worth the wait – ask the user, then call it with a larger {ParameterName} " +
            $"(at most {MaxSeconds(cfg)}).";

        /// <summary>For the model: the user skipped its call (the Skip button on the running step).</summary>
        public static string SkippedMessage(string toolName, bool statementStillRunning) =>
            $"Skipped – the user stopped waiting for {toolName} (it took too long for them); its result is not available. " +
            (statementStillRunning
                ? "Its database statement keeps running in your session until Oracle finishes it (a plug-in cannot interrupt it), " +
                  "and your next database call waits for it. "
                : "It may still finish in the background. ") +
            "Do not repeat it unchanged. Go on without its result if you can, or get what you need in a cheaper way (selective " +
            "filters, fewer rows, objects or schemas); if you cannot do without it, ask the user.";
    }

    /// <summary>
    /// The timeout of one tool call: a cancellation token that fires after the given time, paused while the call waits for
    /// the user. <see cref="RunAsync"/> also stops waiting for tools that block without looking at the token (e.g. SQL on
    /// PL/SQL Developer's main thread).
    /// </summary>
    public sealed class ToolTimer : IDisposable
    {
        private readonly CancellationToken _outer;
        private readonly CancellationTokenSource _timeout;
        private readonly CancellationTokenSource _linked;
        /// <summary>The user's Skip button: stops waiting for this call only, the request goes on.</summary>
        private readonly CancellationTokenSource _skip = new CancellationTokenSource();
        private readonly TimeSpan _limit;
        private readonly Stopwatch _running = new Stopwatch();
        private readonly object _lock = new object();
        private int _paused;
        private bool _disposed;

        /// <param name="seconds">0: no timeout (the token is the request's).</param>
        public ToolTimer(int seconds, CancellationToken outer)
        {
            _outer = outer;
            Seconds = seconds;
            if (seconds <= 0)
            {
                _linked = CancellationTokenSource.CreateLinkedTokenSource(outer, _skip.Token);
                return;
            }
            _limit = TimeSpan.FromSeconds(seconds);
            _timeout = new CancellationTokenSource();
            _linked = CancellationTokenSource.CreateLinkedTokenSource(outer, _timeout.Token, _skip.Token);
            _running.Start();
            _timeout.CancelAfter(_limit);
        }

        public int Seconds { get; }

        /// <summary>Cancelled by the request (Stop), the timeout or the user's Skip.</summary>
        public CancellationToken Token => _linked.Token;

        /// <summary>The call ran out of time (not stopped or skipped by the user).</summary>
        public bool TimedOut => _timeout != null && _timeout.IsCancellationRequested && !_outer.IsCancellationRequested && !Skipped;

        /// <summary>The user skipped the call (not the whole request).</summary>
        public bool Skipped => _skip.IsCancellationRequested && !_outer.IsCancellationRequested;

        /// <summary>Stops waiting for the call (the Skip button); a no-op once the call has ended.</summary>
        public void Skip()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _skip.Cancel();
            }
        }

        /// <summary>Time the call has used so far (without the pauses).</summary>
        public TimeSpan Elapsed => _running.Elapsed;

        /// <summary>Runs <paramref name="wait"/> (the user decides something) without counting its time.</summary>
        public async Task<T> WhilePaused<T>(Func<Task<T>> wait)
        {
            Pause();
            try { return await wait().ConfigureAwait(false); }
            finally { Resume(); }
        }

        private void Pause()
        {
            if (_timeout == null) return;
            lock (_lock)
            {
                if (_disposed || _paused++ > 0 || _timeout.IsCancellationRequested) return;
                _running.Stop();
                _timeout.CancelAfter(Timeout.Infinite);
            }
        }

        private void Resume()
        {
            if (_timeout == null) return;
            lock (_lock)
            {
                if (_disposed || --_paused > 0 || _timeout.IsCancellationRequested) return;
                _running.Start();
                var rest = _limit - _running.Elapsed;
                _timeout.CancelAfter(rest > TimeSpan.FromMilliseconds(1) ? rest : TimeSpan.FromMilliseconds(1));
            }
        }

        /// <summary>
        /// Runs the tool on a pool thread; its database calls use <see cref="Token"/> and wait without their own limit (the
        /// timer decides). Throws <see cref="OperationCanceledException"/> when the time is up or the user skips the call,
        /// also when the tool blocks without looking at the token; the tool may then still finish in the background.
        /// </summary>
        public async Task<string> RunAsync(Func<Task<string>> work)
        {
            var token = Token;
            bool limited = _timeout != null;
            var task = Task.Run(() =>
            {
                IdeCancellation.Current = token;
                if (limited) IdeCancellation.WaitLimit = Timeout.InfiniteTimeSpan; // the timer is the limit, without the pauses
                return work();
            });
            var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (_skip.Token.Register(() => stopped.TrySetResult(true)))
            using (limited ? _timeout.Token.Register(() => stopped.TrySetResult(true)) : default(CancellationTokenRegistration))
            {
                if (await Task.WhenAny(task, stopped.Task).ConfigureAwait(false) != task)
                {
                    // a tool that does not look at the token (e.g. blocked on the IDE's main thread): it is left to finish alone
                    _ = task.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw new OperationCanceledException(Skipped ? "The user skipped the tool call." : "The tool call timed out.");
                }
            }
            // a call that finished returns its result, even if the time ran out at that moment: reporting a timeout for a
            // change that was made could make the model repeat it
            return await task.ConfigureAwait(false);
        }

        public void Dispose()
        {
            lock (_lock) _disposed = true;
            _linked.Dispose();
            _timeout?.Dispose();
            _skip.Dispose();
        }
    }
}
