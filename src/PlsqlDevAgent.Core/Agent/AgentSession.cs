using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Agent.Mcp;
using PlsqlDevAgent.Agent.Tools;
using PlsqlDevAgent.Ide;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent
{
    /// <summary>Callbacks from the agent to the chat UI. Implementations must be thread safe.</summary>
    public interface IAgentUi
    {
        void AssistantStart(string messageId);
        void AssistantDelta(string messageId, string text);
        void ReasoningDelta(string messageId, string text);
        /// <summary>The model is writing the arguments of a tool call: where it writes to (null: not known yet) and how many characters so far.</summary>
        void ToolCallWriting(string messageId, string toolName, string target, int chars);
        void AssistantEnd(string messageId);
        void ToolStart(string callId, string toolName, string summary, string argumentsJson);
        void ToolEnd(string callId, bool ok, string result, JObject meta);
        Task<ApprovalResult> RequestApproval(string callId, ApprovalRequest request, CancellationToken ct);
        /// <summary>
        /// A change that runs without asking ("Always Allow" in this chat, or bySetting: a setting "Auto Approve …"): shown
        /// like a decided approval card, so the user still sees what each step changes.
        /// </summary>
        void ApprovedAutomatically(string callId, ApprovalRequest request, bool bySetting);
        /// <summary>Shows a question with answer buttons (and a text field) and returns the user's answer.</summary>
        Task<string> AskUser(string callId, string question, string[] options, CancellationToken ct);
        void Attachments(JArray items);
        void ContextUsage(int tokens, int window, bool estimated);
        void Compacted(string summary, int tokensBefore, int tokensAfter);
        void Tasks(JArray tasks);
        void SubtaskStep(string parentCallId, string text);
        void Error(string message);
        void Notice(string message);
        /// <summary>
        /// The status line of the running request: what the plug-in itself is doing (text, e.g. reading the @-mentioned objects
        /// from the database), so a slow database or MCP server is not taken for a slow model. text null: only the detail of
        /// the current activity (e.g. while the model reads large attachments).
        /// </summary>
        void Status(string text, string detail);
        void Busy(bool busy);
        /// <summary>Queued messages of the user were handed to the model in the running request (after a step).</summary>
        void QueuedDelivered(IReadOnlyList<QueuedMessage> items);
        /// <summary>
        /// What the request changed, at its end: {kind ("file", "editor", "db", "data", "sql", "more"), label, what} – files
        /// also {path, created, open: not open in the IDE, so the card offers to open it}.
        /// </summary>
        void FilesChanged(JArray files);
    }

    /// <summary>A message the user sent while the agent was working; it waits until the current step has finished.</summary>
    public sealed class QueuedMessage
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public bool PlanMode { get; set; }
        /// <summary>A slash command (own command, skill, MCP prompt): runs as a request of its own after the current one.</summary>
        public bool IsCommand { get; set; }
    }

    /// <summary>How the last run ended (the chat window decides what happens with messages still queued).</summary>
    public enum RunOutcome { Completed, Stopped, Failed }

    /// <summary>One conversation with the LLM, including the tool calling loop.</summary>
    public sealed class AgentSession : IDisposable
    {
        private const string SummaryPrefix = "[Summary of the earlier conversation – older messages were compacted to save context]";
        private const string AutoContinuePrefix = "[auto-continue]";
        /// <summary>Start of the plug-in's notes to the model (also as user messages of their own within a request).</summary>
        private const string NotePrefix = "[Note from PL/Pilot:";

        private readonly IIde _ide;
        private readonly IAgentUi _ui;
        private readonly OpenAiClient _client = new OpenAiClient();
        private readonly JArray _history = new JArray();
        private readonly HashSet<string> _alwaysAllow = new HashSet<string>();
        private readonly ConcurrentQueue<string> _notes = new ConcurrentQueue<string>();
        private readonly ToolContext _ctx;
        private CancellationTokenSource _cts;
        private string _systemPrompt;
        private int _busy;
        private double _tokensPerChar = 1 / 3.5;   // calibrated from the server's usage numbers
        private JArray _tasks = new JArray();
        private bool _lastPlanMode;
        /// <summary>The mode of the running request; the user can switch it while the agent works (<see cref="SetMode"/>).</summary>
        private volatile bool _livePlanMode;
        /// <summary>The current request is a message the user typed (see <see cref="Send"/>).</summary>
        private volatile bool _typedRequest;
        /// <summary>The text the user had selected in the editor when sending the current request (attached to it), or null.</summary>
        private volatile EditorSelection _requestSelection;

        public AgentConfig Config { get; private set; }
        public ConnectionGuard Guard { get; } = new ConnectionGuard();
        /// <summary>External tools (MCP servers) of this session.</summary>
        public McpManager Mcp { get; } = new McpManager();
        /// <summary>The MCP tools and prompt section of the current request.</summary>
        private McpSnapshot _mcp = McpSnapshot.Empty;
        public bool IsBusy => _busy != 0;
        public int MessageCount => _history.Count;

        public AgentSession(IIde ide, IAgentUi ui, AgentConfig config)
        {
            _ide = ide;
            _ui = ui;
            Config = config;
            // tool calls get their own copy with the call id (ExecuteToolAsync); these are the defaults outside a call
            _ctx = new ToolContext { Ide = ide, Config = config, RequestApproval = r => ApproveAsync(r, null), Guard = CurrentGuard, Mcp = Mcp };
            _ctx.ShowApprovedAutomatically = (r, bySetting) => _ui.ApprovedAutomatically(null, r, bySetting);
            _ctx.SetTasks = SetTasks;
            _ctx.WindowExcluded = IsWindowExcluded;
            _ctx.ChangeTarget = new ToolContext.ChangeTargetHolder();
            _ctx.EditorBinding = new ToolContext.EditorWindowHolder();
            _ctx.RunSubtask = task => RunSubtaskAsync(task, null, _ctx.Cancellation);
            _ctx.RecordChange = change =>
            {
                change.Checkpoint = _checkpoint;
                Journal?.Add(change);
            };
            Mcp.Configure(config); // connects in the background
        }

        /// <summary>Changes of the current chat, for rewinding (set by the chat window when the chat changes).</summary>
        public ChangeJournal Journal { get; set; }

        /// <summary>The user message the agent is working on (its changes are recorded under it).</summary>
        public string CurrentCheckpoint => _checkpoint;
        private string _checkpoint;
        /// <summary>Content of the history message of each checkpoint (to cut the conversation off there; saved with the chat).</summary>
        private Dictionary<string, string> _checkpointMessages = new Dictionary<string, string>();

        public Dictionary<string, string> ExportCheckpoints() => new Dictionary<string, string>(_checkpointMessages);

        private int CheckpointIndex(string checkpoint)
        {
            if (checkpoint == null || !_checkpointMessages.TryGetValue(checkpoint, out var content)) return -1;
            for (int i = _history.Count - 1; i >= 0; i--)
                if ((string)_history[i]["role"] == "user" && (string)_history[i]["content"] == content) return i;
            return -1; // compacted away
        }

        /// <summary>The conversation still contains this user message (not compacted away).</summary>
        public bool CanTruncateAt(string checkpoint) => CheckpointIndex(checkpoint) >= 0;

        /// <summary>Removes the user message of <paramref name="checkpoint"/> and everything after it from the conversation.</summary>
        public bool TruncateAt(string checkpoint)
        {
            if (IsBusy) return false;
            int idx = CheckpointIndex(checkpoint);
            if (idx < 0) return false;
            while (_history.Count > idx) _history.RemoveAt(_history.Count - 1);
            RestoreTasksFromHistory();
            _ui.ContextUsage(EstimateTokens(), Config.ContextWindowTokens, true);
            return true;
        }

        public JArray CurrentTasks => (JArray)_tasks.DeepClone();

        /// <summary>
        /// Editor windows the user crossed out above the input (by <see cref="IdeContext.WindowKey"/>): not part of the
        /// requests, the editor tools refuse them. Kept for the whole PL/SQL Developer session, also in new chats.
        /// </summary>
        private readonly HashSet<string> _excludedWindows = new HashSet<string>();

        /// <summary>Where changes of objects with local source files go in this chat ("database", "local", "both"), or null (not asked yet).</summary>
        public string ChangeTarget => _ctx.ChangeTarget.Value;

        /// <summary>The user wants to be asked again (clicked the choice above the input).</summary>
        public void ResetChangeTarget()
        {
            _ctx.ChangeTarget.Value = null;
            Log.Info("Choice for objects with local files reset: the user is asked again");
        }

        public bool IsWindowExcluded(IdeContext c)
        {
            var key = c?.WindowKey;
            if (key == null) return false;
            lock (_excludedWindows) return _excludedWindows.Contains(key);
        }

        public void SetWindowExcluded(string key, bool excluded)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (_excludedWindows)
            {
                if (excluded) _excludedWindows.Add(key);
                else _excludedWindows.Remove(key);
            }
            Log.Info($"Active window {(excluded ? "excluded from" : "included in")} the chat: {key}");
        }

        /// <summary>The agent wrote its task list (update_tasks): it belongs to the running request from now on.</summary>
        private void SetTasks(JArray tasks)
        {
            _tasks = (JArray)tasks.DeepClone();
            _tasksCurrent = true;
            _ui.Tasks(CurrentTasks);
        }

        private List<string> OpenTasks() =>
            _tasks.Where(t => (string)t["status"] != "completed").Select(t => (string)t["content"]).ToList();

        /// <summary>
        /// The task list belongs to the running request: the agent wrote it in this request, or the request continues the
        /// earlier work ("continue", Execute plan). Open tasks of an earlier request (stopped, planned, or one that ended with
        /// open tasks) do not make the agent go on by itself in a request about something else.
        /// </summary>
        private volatile bool _tasksCurrent;

        /// <summary>The open tasks the agent is continued with (see <see cref="_tasksCurrent"/>).</summary>
        private List<string> CurrentOpenTasks() => _tasksCurrent ? OpenTasks() : new List<string>();

        /// <summary>Open tasks of the last request's own task list (not of an earlier one it did not work on).</summary>
        public int OpenTasksOfLastRequest => CurrentOpenTasks().Count;

        /// <summary>
        /// The message asks the agent to go on with the earlier work: "continue", "weiter", "mach weiter, aber …", the Execute plan
        /// and Continue buttons. A message that only starts with such a word ("Weiter unten …") does not count.
        /// </summary>
        public static bool IsContinuation(string text)
        {
            var t = (text ?? "").Trim();
            return t.Length > 0 && t.Length <= 300 && ContinuationPattern.IsMatch(t);
        }

        private static readonly Regex ContinuationPattern = new Regex(
            @"^\W*(?:please\s+|bitte\s+)?(?:continue|go\s+on|carry\s+on|keep\s+going|proceed|resume|weiter|mach(?:e|en)?\s+(?:bitte\s+)?weiter|weitermachen|fortfahren|fahre?\s+(?:bitte\s+)?fort|" +
            @"continue\s+where\s+you\s+(?:stopped|left\s+off)|execute\s+the\s+plan|führe?\s+den\s+plan\s+aus|plan\s+ausführen|mach(?:e)?\s+dort\s+weiter)" +
            @"(?:\s*$|\s*[.,!;:]|\s+(?:bitte|please|with|mit|and|und|but|aber|from|ab|where|wo)\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public void UpdateConfig(AgentConfig config)
        {
            Config = config;
            _ctx.Config = config;
            _systemPrompt = null; // rebuilt with the next message
            Mcp.Configure(config);
        }

        /// <summary>The MCP section of the system prompt with the servers connected now (prompt preview).</summary>
        public string McpPromptSection => Mcp.Current().PromptSection;

        /// <summary>Built-in tools and the tools of the connected MCP servers.</summary>
        private IEnumerable<AgentTool> AllTools() => ToolRegistry.All().Concat(_mcp.Tools);

        public void OnConnectionChanged()
        {
            // an open approval card was shown for the old connection: it must not run in the new one (its statements would
            // be refused anyway, see IdeCancellation.ConnectionPin – the card goes away and the model learns why)
            CancelApprovals(IsDatabaseApproval, "the database connection changed while the approval was open (PL/SQL Developer is now connected " +
                                                "to another database or session). Tell the user and ask whether the change should be made in the new connection.");
            _ctx.ResetSchemaCache();
            lock (_databaseLock)
            {
                _databaseGeneration++;
                _database = null;
                _databaseLoaded = false;
            }
            _systemPrompt = null; // the next model call gets the facts of the new database
        }

        private readonly object _databaseLock = new object();
        private DatabaseInfo _database;
        private bool _databaseLoaded;
        private int _databaseGeneration;

        /// <summary>
        /// Version, NLS settings and character set of the connected database for the system prompt; read once per
        /// connection (null if not connected or not readable). <paramref name="load"/> = false never queries the
        /// database (callers on the UI thread).
        /// </summary>
        public DatabaseInfo Database(bool load = true)
        {
            int generation;
            lock (_databaseLock)
            {
                if (_databaseLoaded || !load) return _database;
                generation = _databaseGeneration;
            }
            DatabaseInfo info = null;
            try
            {
                if (_ide.GetContext().Connected) info = DatabaseInfo.Load(_ide);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Warn("Database facts for the system prompt could not be read: " + ex.Message); }
            lock (_databaseLock)
            {
                if (generation != _databaseGeneration) return info; // the connection changed meanwhile: do not cache
                _database = info;
                _databaseLoaded = true;
                return info;
            }
        }

        /// <summary>
        /// The production guard, plus: without a database session of its own the agent may not change the database (its
        /// DDL would commit the user's open transaction, a rollback would undo the user's changes) unless the setting
        /// "Database changes in the main session" allows it.
        /// </summary>
        public GuardState CurrentGuard()
        {
            var state = EvaluateGuard();
            try
            {
                if (!Config.AllowChangesInMainSession && !state.ReadOnly && !_ide.UsesOwnSession && _ide.GetContext().Connected)
                    state.SharedSession = true;
            }
            catch (Exception ex) { Log.Warn("Session check: " + ex.Message); }
            state.LocalFilesOnly = _ctx.ChangeTarget?.Value == LocalChanges.Local;
            return state;
        }

        private GuardState EvaluateGuard()
        {
            try { return Guard.Evaluate(Config, _ide.GetContext(), _ide.DatabaseIdentity); }
            catch (Exception ex)
            {
                // fail closed: if the connection cannot be checked, it could be a protected one
                Log.Warn("Production guard: the connection could not be checked (" + ex.Message + "); treated as read-only");
                if (Config.ReadOnlyMode) return new GuardState { Mode = GuardMode.ReadOnlySetting };
                if (string.IsNullOrWhiteSpace(Config.ProtectedConnections)) return new GuardState { Mode = GuardMode.Normal };
                return new GuardState { Mode = GuardMode.Protected, Connection = "(unknown connection)", Pattern = "(the connection could not be checked)" };
            }
        }

        /// <summary>Information for the model, sent with the next user message (e.g. "the user reverted your edit").</summary>
        public void AddNote(string note) => _notes.Enqueue(note);

        // ------------------------------------------------------------------ messages sent while the agent works

        /// <summary>
        /// Start of the user message that carries queued messages into a running request. Such a message belongs to the
        /// request it was sent in: it is no checkpoint, Retry and compaction go back to the request before it.
        /// </summary>
        public const string QueuedPrefix = "[Message from the user, sent while you were working";

        // a real model (gemma4:31b) read "Also tell me X" as the new task and dropped the original question from its answer
        internal const string QueuedHeader = QueuedPrefix + ". It arrived after your last step and belongs to the current request: " +
            "the user's original request still applies unless this message changes or cancels it, so your final answer must cover " +
            "both. If it corrects you or asks you to stop or do something else, follow it instead of your plan (and update the " +
            "task list).]";

        private readonly List<QueuedMessage> _queue = new List<QueuedMessage>();

        /// <summary>Waits until the current step of the running request has finished (any thread).</summary>
        public QueuedMessage Enqueue(string text, bool planMode, bool isCommand)
        {
            var item = new QueuedMessage { Id = "q" + Guid.NewGuid().ToString("N").Substring(0, 10), Text = text, PlanMode = planMode, IsCommand = isCommand };
            lock (_queue) _queue.Add(item);
            Log.Info($"Message queued while the agent works ({text.Length} chars{(isCommand ? ", command" : "")})");
            return item;
        }

        /// <summary>Removes a queued message; null if it was already handed to the model.</summary>
        public QueuedMessage RemoveQueued(string id)
        {
            lock (_queue)
            {
                var item = _queue.FirstOrDefault(q => q.Id == id);
                if (item != null) _queue.Remove(item);
                return item;
            }
        }

        public List<QueuedMessage> QueuedMessages() { lock (_queue) return _queue.ToList(); }

        public bool HasQueuedMessages { get { lock (_queue) return _queue.Count > 0; } }

        /// <summary>
        /// Takes the messages that go to the model together: the plain messages at the front of the queue, or a command at
        /// the front alone (<paramref name="commands"/> = false: none then; a command never joins a running request).
        /// </summary>
        public List<QueuedMessage> TakeQueued(bool commands)
        {
            lock (_queue)
            {
                var taken = _queue.Count > 0 && _queue[0].IsCommand
                    ? (commands ? new List<QueuedMessage> { _queue[0] } : new List<QueuedMessage>())
                    : _queue.TakeWhile(q => !q.IsCommand).ToList();
                _queue.RemoveRange(0, taken.Count);
                return taken;
            }
        }

        public List<QueuedMessage> TakeAllQueued()
        {
            lock (_queue)
            {
                var all = _queue.ToList();
                _queue.Clear();
                return all;
            }
        }

        /// <summary>
        /// Hands the plain messages the user queued during the last step to the model, as a user message after the tool
        /// results (with their @mentions resolved). True if there were some.
        /// </summary>
        private async Task<bool> DeliverQueuedAsync()
        {
            var items = TakeQueued(commands: false);
            if (items.Count == 0) return false;
            var text = string.Join("\n\n", items.Select(q => q.Text.Trim()));
            _ui.QueuedDelivered(items);
            var (attachText, attachItems) = await Mentions.ResolveAsync(text, _ctx).ConfigureAwait(false);
            if (attachItems.Count > 0) _ui.Attachments(attachItems);
            _history.Add(new JObject { ["role"] = "user", ["content"] = QueuedHeader + "\n\n" + text + attachText });
            Log.Info($"{items.Count} queued message(s) handed to the model after the step");
            return true;
        }

        /// <summary>How the last run ended (set before the agent reports that it is idle).</summary>
        public RunOutcome LastOutcome { get; private set; }

        /// <summary>A tool context for actions the user triggers in the UI (restore backup …), approvals are implicit.</summary>
        public ToolContext UserActionContext() => new ToolContext
        {
            Ide = _ide, Config = Config, Guard = CurrentGuard, Mcp = Mcp,
            RequestApproval = r => Task.FromResult(ApprovalResult.Yes()),
        };

        public void Reset()
        {
            Cancel();
            _history.Clear();
            _alwaysAllow.Clear();
            while (_notes.TryDequeue(out _)) { }
            TakeAllQueued();
            _systemPrompt = null;
            _ctx.ResetSchemaCache();
            _tasks = new JArray();
            _tasksCurrent = false;
            _ctx.ChangeTarget.Value = null; // asked again in the next chat
            _ui.Tasks(new JArray());
            _ui.ContextUsage(0, Config.ContextWindowTokens, true);
            _checkpoint = null;
            _checkpointMessages = new Dictionary<string, string>();
            Mcp.Configure(Config); // a new chat picks up a changed team MCP configuration (unchanged servers stay connected)
        }

        public JArray ExportHistory() => (JArray)_history.DeepClone();

        public void ImportHistory(JArray history, Dictionary<string, string> checkpoints = null)
        {
            Reset();
            foreach (var m in history ?? new JArray()) _history.Add(m.DeepClone());
            if (checkpoints != null) _checkpointMessages = new Dictionary<string, string>(checkpoints);
            RestoreTasksFromHistory();
            _ui.ContextUsage(EstimateTokens(), Config.ContextWindowTokens, true);
        }

        /// <summary>
        /// The task list as of the last update_tasks call in the history (empty if there is none) – or as of a compaction
        /// of the steps of a request, which keeps the list in its summary block. It belongs to no request yet.
        /// </summary>
        private void RestoreTasksFromHistory()
        {
            JArray tasks = null;
            foreach (var m in _history.OfType<JObject>())
            {
                if (m["tool_calls"] is JArray calls)
                {
                    var call = calls.LastOrDefault(c => (string)c["function"]?["name"] == "update_tasks");
                    if (call == null) continue;
                    try { tasks = UpdateTasksTool.Normalize(JObject.Parse((string)call["function"]["arguments"]), out _) ?? tasks; }
                    catch { }
                }
                else if ((string)m["role"] == "user" && Regex.Match((string)m["content"] ?? "", @"<compacted_progress>[\s\S]*?^" + Regex.Escape(CompactedTasksLabel) + @" (\[.*\])\s*$",
                             RegexOptions.Multiline) is Match saved && saved.Success)
                {
                    try { tasks = UpdateTasksTool.Normalize(new JObject { ["tasks"] = JArray.Parse(saved.Groups[1].Value) }, out _) ?? tasks; }
                    catch { }
                }
            }
            SetTasks(tasks ?? new JArray());
            _tasksCurrent = false;
        }

        public void Cancel()
        {
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// Starts processing a user message in the background. Returns false if the agent is busy.
        /// <paramref name="checkpoint"/>: id of the user message for rewinding (null = keep the current one, e.g. retry).
        /// <paramref name="expand"/>: produces the message text first (the prompt of an MCP server, /server:prompt);
        /// the agent is busy (and can be stopped) meanwhile.
        /// </summary>
        /// <param name="selection">Text selected in the editor that goes with the message (see <see cref="Mentions.AttachSelection"/>).</param>
        /// <param name="typed">The text is what the user typed (not a command, skill or server prompt): it is checked for
        /// preferences the agent should keep in its memory.</param>
        public bool Send(string userText, bool planMode = false, string checkpoint = null, Func<CancellationToken, Task<string>> expand = null, bool typed = true,
                         EditorSelection selection = null)
        {
            if (IsBusy) return false;
            _typedRequest = typed && expand == null;
            _requestSelection = selection;
            if (checkpoint != null)
            {
                _checkpoint = checkpoint;
                Journal?.StartCheckpoint(checkpoint);
            }
            if (!Start(async ct => await RunAsync(expand == null ? userText : await expand(ct).ConfigureAwait(false), planMode, ct).ConfigureAwait(false))) return false;
            _lastPlanMode = planMode;
            return true;
        }

        /// <summary>
        /// The user switched between Agent and Plan mode while the agent works: the running request follows from its next
        /// step. Plan mode withdraws the open approval cards and refuses further changes; Agent mode offers the changing
        /// tools again. Without a running request the mode simply goes with the next message.
        /// </summary>
        public void SetMode(bool planMode)
        {
            if (!IsBusy || _livePlanMode == planMode) return;
            _livePlanMode = planMode;
            _lastPlanMode = planMode;
            _ctx.PlanMode = planMode; // tools that check it while they run (measure_sql with DML)
            Log.Info("Mode switched during the request: " + (planMode ? "plan" : "agent"));
            if (planMode)
            {
                CancelApprovals(IsChangeApproval, PlanModeSwitchedReason);
                _ui.Notice(L.T("Plan mode: the agent makes no further changes in this request and finishes with a plan."));
            }
            else _ui.Notice(L.T("Agent mode: from its next step the agent may carry out changes (each one needs your approval)."));
        }

        /// <summary>
        /// Removes the last answer (everything after the last user message) and asks again. The task list goes back to the
        /// state before the request, and the model is told what the discarded attempt changed and is still in place (its
        /// edits, compiled objects, uncommitted statements are not undone) – so it does not, e.g., insert the same rows again.
        /// </summary>
        public bool Retry()
        {
            if (IsBusy) return false;
            int idx = LastUserIndex();
            if (idx < 0) return false;
            var text = StripInjectedBlocks((string)_history[idx]["content"]);
            while (_history.Count > idx) _history.RemoveAt(_history.Count - 1);
            RestoreTasksFromHistory();
            if (ChangesStillInPlace(_checkpoint) is string changes)
                AddNote("The user discarded your earlier attempt at this request (Retry), but its changes were not undone and are still in place: " +
                        changes + ". Take them into account: do not repeat them blindly.");
            return Send(text, _lastPlanMode, selection: _requestSelection); // the same request: the same selection
        }

        /// <summary>The recorded changes of a request that are not undone, oldest first ("…; …"), or null if there are none.</summary>
        private string ChangesStillInPlace(string checkpoint)
        {
            var journal = Journal;
            var start = journal?.StartOfCheckpoint(checkpoint);
            if (start == null) return null;
            var open = journal.OpenFrom(start.Value).Where(r => r.Checkpoint == checkpoint).OrderBy(r => r.Seq).ToList();
            if (open.Count == 0) return null;
            return string.Join("; ", open.Select(r => DescribeChange(r)).Distinct());
        }

        /// <summary>One change for the model ("compiled PACKAGE BODY SCOTT.EMP_API", "uncommitted: update emp …").</summary>
        private static string DescribeChange(ChangeRecord r)
        {
            switch (r.Kind)
            {
                case ChangeRecord.Editor: return "edited the editor window " + r.Label;
                case ChangeRecord.File: return (r.Before == null ? "created the file " : "changed the file ") + (r.Path ?? r.Label);
                case ChangeRecord.Database: return (r.After == null ? "dropped " : "compiled ") + r.Label;
                case ChangeRecord.Data: return "uncommitted data change: " + r.Label;
                default: return "executed: " + r.Label;
            }
        }

        /// <summary>Summarizes the whole conversation now (/compact).</summary>
        public bool CompactNow() => Start(async ct =>
        {
            if (_history.Count < 2) { _ui.Notice(L.T("Nothing to compact yet.")); return; }
            await CompactAsync(_history.Count, ct).ConfigureAwait(false);
        });

        private bool Start(Func<CancellationToken, Task> work)
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _ctx.Cancellation = ct;
            _ui.Busy(true);
            Task.Run(async () =>
            {
                // database calls of this run stop waiting as soon as the user stops the agent
                IdeCancellation.Current = ct;
                var watch = MainThread.Watch(); // logs when PL/SQL Developer stops responding while the agent works
                var outcome = RunOutcome.Failed;
                try
                {
                    await work(ct).ConfigureAwait(false);
                    outcome = RunOutcome.Completed;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    outcome = RunOutcome.Stopped;
                    Log.Info("Agent run cancelled by the user");
                    CloseDanglingToolCalls("Cancelled by the user.");
                    bool sqlStillRunning;
                    try { sqlStillRunning = _ide.IsExecutingSql; } catch { sqlStillRunning = false; }
                    _ui.Notice(sqlStillRunning
                        ? L.T("Stopped. The last database statement is still running in the agent's session (it cannot be interrupted from a plug-in); the agent's next database access waits until it has finished.") + CancelHint()
                        : L.T("Stopped."));
                }
                catch (LlmException ex)
                {
                    CloseDanglingToolCalls("Not executed.");
                    _ui.Error(ex.Message);
                }
                catch (McpException ex) // e.g. the prompt of a /server:prompt command could not be filled in
                {
                    CloseDanglingToolCalls("Not executed.");
                    _ui.Error(ex.Message);
                }
                catch (CommandException ex) // e.g. /skill: no skill of that name
                {
                    CloseDanglingToolCalls("Not executed.");
                    _ui.Error(ex.Message);
                }
                catch (Exception ex)
                {
                    Log.Error("Agent run failed", ex);
                    CloseDanglingToolCalls("Not executed.");
                    _ui.Error(ex.GetBaseException().Message);
                }
                finally
                {
                    watch.Dispose();
                    LastOutcome = outcome;
                    Interlocked.Exchange(ref _busy, 0);
                    _ui.Busy(false);
                }
            });
            return true;
        }

        /// <summary>The status line: what the plug-in does before the model's turn (see <see cref="IAgentUi.Status"/>).</summary>
        private void Status(string text, string detail = null)
        {
            try { _ui.Status(text, detail); }
            catch (Exception ex) { Log.Warn("Status line: " + ex.Message); }
        }

        /// <summary>The schema the user works in: the session's schema when the current request started.</summary>
        private string _userSchema;

        /// <summary>The user was told once that the agent shares PL/SQL Developer's main session (its SQL blocks the IDE).</summary>
        private bool _sharedSessionNoticeShown;

        /// <summary>
        /// One user request. The agent starts in the schema the user works in; if something it ran may have switched
        /// the session to another schema, the session is switched back at the end, also after an error or Stop.
        /// </summary>
        private async Task RunAsync(string userText, bool planMode, CancellationToken ct)
        {
            // without a session of its own the agent shares the session of the user's windows: they may have switched its schema
            if (!_ide.UsesOwnSession) _ctx.ResetSchemaCache();
            _userSchema = null; // read for the context block of the request
            _requestCompactedAt = -1;
            int changes = _ctx.SessionChanges, generation = DatabaseGeneration;
            var checkpoint = _checkpoint;
            _livePlanMode = planMode;
            try
            {
                await RunTurnsAsync(userText, planMode, ct).ConfigureAwait(false);
            }
            finally
            {
                _livePlanMode = false;
                ReturnToUserSchema(_userSchema, changes, generation, ct.IsCancellationRequested);
                // not after Stop: reading the open windows needs the IDE's main thread, which may still run a statement
                if (!ct.IsCancellationRequested) ReportChangedFiles(checkpoint);
            }
        }

        /// <summary>Most entries of the end-of-request summary; the rest is counted.</summary>
        internal const int MaxSummaryItems = 12;

        /// <summary>
        /// What this request changed, at its end: files it created or changed that are not open in PL/SQL Developer get an
        /// Open button (user request 2026-12: new files of a plan were easy to miss); with two or more changes the card lists
        /// all of them – compiled and dropped objects, uncommitted data changes, edited editor windows, executed statements – so
        /// the user can see the whole effect of a long task in one place. Undone changes do not count.
        /// </summary>
        private void ReportChangedFiles(string checkpoint)
        {
            try
            {
                var journal = Journal;
                var start = journal?.StartOfCheckpoint(checkpoint);
                if (start == null) return;
                // oldest first: the first change of a file tells whether the request created it; the user's own Insert buttons
                // (no tool call) are not the agent's changes
                var changes = journal.OpenFrom(start.Value).Where(c => c.CallId != null && (c.Kind != ChangeRecord.File || !string.IsNullOrEmpty(c.Path)))
                    .OrderBy(c => c.Seq).ToList();
                if (changes.Count == 0) return;
                var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in _ide.GetOpenFiles())
                    try { open.Add(System.IO.Path.GetFullPath(f)); } catch { }
                var items = new JArray();
                bool fileToOpen = false;
                var pendingTxn = _ide.PendingTransaction;
                // one entry per file, window or object (compiled three times is one change), in the order of the first change
                foreach (var g in changes.GroupBy(c => c.Kind == ChangeRecord.File ? "file|" + System.IO.Path.GetFullPath(c.Path)
                                                       : c.Kind == ChangeRecord.Data || c.Kind == ChangeRecord.NotUndoable ? c.Kind + "|" + c.Seq
                                                       : c.Kind + "|" + c.Label, StringComparer.OrdinalIgnoreCase))
                {
                    var first = g.First();
                    var last = g.Last();
                    if (first.Kind == ChangeRecord.File)
                    {
                        var path = System.IO.Path.GetFullPath(first.Path);
                        if (!System.IO.File.Exists(path)) continue;
                        bool notOpen = !open.Contains(path);
                        fileToOpen |= notOpen;
                        items.Add(new JObject
                        {
                            ["kind"] = "file", ["path"] = path, ["label"] = first.Label ?? System.IO.Path.GetFileName(path), ["created"] = first.Before == null,
                            ["open"] = notOpen, ["what"] = first.Before == null ? L.T("new file") : L.T("file changed"),
                        });
                        continue;
                    }
                    var item = new JObject
                    {
                        ["kind"] = first.Kind, ["label"] = first.Label ?? "",
                        ["what"] = first.Kind == ChangeRecord.Editor ? L.T("editor window edited")
                                 : first.Kind == ChangeRecord.Database ? (last.After == null ? L.T("dropped") : first.Before == null ? L.T("created") : L.T("compiled"))
                                 : first.Kind == ChangeRecord.Data ? DataState(first.TransactionId, pendingTxn)
                                 : L.T("executed"),
                    };
                    // still uncommitted: the card offers Commit / Rollback (user report 2026-12-22: "uncommitted" and no way to
                    // commit – the notice above the input was easy to miss, or the row was wrong because a later DDL had committed)
                    if (first.Kind == ChangeRecord.Data && first.TransactionId != null)
                    {
                        item["txn"] = first.TransactionId;
                        item["pending"] = first.TransactionId == pendingTxn;
                    }
                    items.Add(item);
                }
                // a single change is on its card already – unless it is a file to open
                if (items.Count == 0 || (items.Count < 2 && !fileToOpen)) return;
                var shown = new JArray(items.Take(MaxSummaryItems));
                if (items.Count > MaxSummaryItems) shown.Add(new JObject { ["kind"] = "more", ["label"] = L.T("… and {0} more", items.Count - MaxSummaryItems) });
                _ui.FilesChanged(shown);
            }
            catch (Exception ex) { Log.Warn("Listing the changes of the request failed: " + ex.Message); }
        }

        /// <summary>A data change in the summary: uncommitted while its transaction is open, else how the transaction ended.</summary>
        internal static string DataState(string transaction, string pendingTransaction)
        {
            if (transaction == null || transaction == pendingTransaction) return L.T("uncommitted");
            switch (ChangeJournal.OutcomeOf(transaction))
            {
                case ChangeJournal.RolledBack: return L.T("rolled back");
                case ChangeJournal.SessionClosed: return L.T("session closed – check");
                default: return L.T("committed");
            }
        }

        private int DatabaseGeneration { get { lock (_databaseLock) return _databaseGeneration; } }

        /// <summary>
        /// Switches the session back to <paramref name="schema"/> if a statement of this run may have changed it
        /// (execute_sql with ALTER SESSION or PL/SQL, unit tests). After Stop that statement may still be running: the
        /// switch then waits for it in the background, as one statement, so a new request cannot read the schema
        /// in between (the session runs statements strictly one after another).
        /// </summary>
        private void ReturnToUserSchema(string schema, int changesAtStart, int generation, bool stopped)
        {
            if (string.IsNullOrEmpty(schema) || _ctx.SessionChanges == changesAtStart) return;
            if (stopped)
            {
                Task.Run(() =>
                {
                    IdeCancellation.Current = CancellationToken.None; // the request was stopped, switching back is not
                    SwitchBackToSchema(schema, generation, checkFirst: false);
                });
                return;
            }
            var previous = IdeCancellation.Current;
            IdeCancellation.Current = CancellationToken.None; // a Stop click now must not leave the session in the other schema
            try { SwitchBackToSchema(schema, generation, checkFirst: true); }
            finally { IdeCancellation.Current = previous; }
        }

        private void SwitchBackToSchema(string schema, int generation, bool checkFirst)
        {
            try
            {
                if (generation != DatabaseGeneration) return; // another connection or session: it starts in the user's schema
                var current = checkFirst ? _ctx.QueryCurrentSchema() : null;
                if (current == schema) return;
                var res = _ide.Execute("alter session set current_schema = \"" + schema.Replace("\"", "") + "\"");
                _ctx.ResetSchemaCache();
                if (!res.Ok)
                {
                    Log.Warn($"Could not switch the session back to schema {schema}: {res.ErrorMessage}");
                    _ui.Error(L.T("Could not switch the session back to schema {0}, the schema you work in: {1}", schema, (res.ErrorMessage ?? "").Trim()));
                    return;
                }
                Log.Info($"Session switched back to the user's schema {schema}" + (current != null ? $" (was {current})" : " (after Stop)"));
                if (current == null) return;
                _ui.Notice(L.T("Switched the session back from schema {0} to {1}, the schema you work in.", current, schema));
                _notes.Enqueue($"At the end of your last turn the plug-in switched the session back from schema {current} to the user's schema {schema}.");
            }
            catch (Exception ex) { Log.Warn($"Switching the session back to schema {schema} failed: {ex.Message}"); }
        }

        private async Task RunTurnsAsync(string userText, bool planMode, CancellationToken ct)
        {
            // external tools: the list only changes with the settings or the servers, so the prompt cache keeps working
            var mcp = await Mcp.SnapshotAsync(ct, names => Status(names == null
                ? L.T("Reading the settings of the external tools (MCP)")
                : L.T("Connecting to the external tools (MCP): {0}", names))).ConfigureAwait(false);
            foreach (var n in mcp.Notices) _ui.Notice(n);
            if (mcp.Signature != _mcp.Signature) _systemPrompt = null;
            _mcp = mcp;
            // the memory is part of the system prompt: changed since the last request (by the agent, another chat or the
            // settings) → rebuilt once; within a request the prompt stays as it is (the save_memory result has the change)
            var memory = Config.MemoryEnabled ? MemoryStore.Signature : "off";
            if (memory != _memorySignature) _systemPrompt = null;
            _memorySignature = memory;
            // a large memory is in the system prompt only as an index: read_memory is offered, matching entries are attached
            _memoryIndex = MemoryStore.UsesIndex(Config);
            var guard = CurrentGuard();
            // skills: read from their folders once per request (load_skill is only offered when there are some)
            _hasSkills = SkillsLoader.Available(Config).Count > 0;
            var tools = AvailableTools(guard, planMode);
            var toolSchemas = new JArray(tools.Select(t => ToolTimeouts.Schema(t, Config)));
            _ctx.PlanMode = planMode; // read-only tools that could change data (measure_sql with DML) check it
            var notes = new List<string>();
            while (_notes.TryDequeue(out var n)) notes.Add(n);
            // open tasks of an earlier request: continued only when this message asks for it ("continue", Execute plan);
            // otherwise the agent is told about them but not driven back to them (user report: a quick question after Stop
            // made the agent resume the stopped work)
            bool continuesEarlierWork = IsContinuation(userText);
            var earlierOpen = OpenTasks();
            _tasksCurrent = continuesEarlierWork && earlierOpen.Count > 0;
            if (earlierOpen.Count > 0)
            {
                int done = _tasks.Count - earlierOpen.Count;
                notes.Add(continuesEarlierWork
                    ? $"Your task list ({done}/{_tasks.Count} completed) is still open: {string.Join("; ", earlierOpen)}. Continue with it."
                    : $"The task list of an earlier request still has open tasks ({string.Join("; ", earlierOpen)}). This message is a new request: " +
                      "work on it and do not continue those tasks unless it asks for that. When you plan this request, replace the list with update_tasks.");
            }
            // user report (0.16.0): the model planned its first request with a task list, later ones no more – the finished
            // list ("All tasks are completed") looked like the end of it, and the rule is far back in the system prompt
            else if (_tasks.Count > 0 && !continuesEarlierWork)
                notes.Add(NewRequestTasksNote);
            if (LocalChanges.Describe(_ctx.ChangeTarget.Value) is string target)
                notes.Add($"Changes of objects that also have local source files go to: {target} (the user's choice in this chat).");
            // small models follow a note in the message better than a rule deep in the system prompt (gemma4:12b explained
            // well but without the "Worth knowing" part)
            if (Config.ExplainChanges)
                notes.Add("Explain as you work is on: add a short \"Why:\" before each decision that is not obvious, and end your final " +
                          "answer with a short \"Worth knowing\" section (heading in the user's language, e.g. \"Wissenswert\").");
            // models tend to save memories only when asked: a correction or a "we always …" in the message is pointed out
            if (Config.MemoryEnabled && _typedRequest && MemoryStore.StatesPreference(userText)) notes.Add(MemoryStore.PreferenceNote);
            string contextBlock;
            try
            {
                // the first statement of a connection logs the agent's session on: can take a moment on a remote database
                Status(L.T("Reading the editor and the database connection"));
                var ideCtx = _ide.GetContext();
                // the editor tools work on this window for the whole request, also when the user activates another one
                _ctx.BindEditorWindow(ideCtx);
                _userSchema = ideCtx.Connected ? _ctx.CurrentSchema : null;
                // known after the first statement: without a session of its own the agent shares the user's transaction
                if (ideCtx.Connected && !_ide.UsesOwnSession && !_sharedSessionNoticeShown)
                {
                    _sharedSessionNoticeShown = true;
                    _ui.Notice(Config.AllowChangesInMainSession
                        ? L.T("PL/Pilot works in PL/SQL Developer's main session here (no session of its own) and the setting \"Database changes in the main session\" is on: a DDL statement of the agent (compile, CREATE, ALTER, DROP) also commits your own open changes. Commit or roll back your work before the agent changes the database. While a statement runs, the IDE does not react.")
                        : Config.SeparateSession
                        ? L.T("PL/Pilot has no database session of its own here (PL/SQL Developer's session mode), so its SQL runs in your main session on PL/SQL Developer's main thread. It reads the database but does not change it, because a DDL statement there would commit your open changes and a rollback would undo them; editor and file edits work as usual. While a statement runs, the IDE does not react. To let the agent compile and change the database, set Preferences > Oracle > Connection > Session mode to \"Multi session\" or \"Dual session\" and keep the PL/Pilot setting \"Separate session\" on.")
                        : L.T("The PL/Pilot setting \"Separate session\" is off, so the agent's SQL runs in PL/SQL Developer's main session on its main thread. It reads the database but does not change it, because a DDL statement there would commit your open changes and a rollback would undo them; editor and file edits work as usual. While a statement runs, the IDE does not react. Turn the setting on (Settings, Safety) to let the agent compile and change the database."));
                }
                // the first statement of a connection sets the session up: only now it is known whether it is the agent's own
                if (ideCtx.Connected && !guard.ReadOnly && CurrentGuard() is GuardState current && current.SharedSession != guard.SharedSession)
                {
                    guard = current;
                    tools = AvailableTools(guard, planMode);
                    toolSchemas = new JArray(tools.Select(t => ToolTimeouts.Schema(t, Config)));
                }
                contextBlock = SystemPrompt.ContextBlock(ideCtx, _userSchema, guard, notes, planMode, IsWindowExcluded(ideCtx));
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read IDE context: " + ex.Message);
                contextBlock = "";
            }

            // @-mentioned objects are read from the database before the model gets the message (a dossier per request: on a
            // slow database this takes a while, and it is not the model the user waits for)
            var (attachText, attachItems) = await Mentions.ResolveAsync(userText, _ctx, Status).ConfigureAwait(false);
            // the text the user had selected in the editor when sending (the chip above the input box)
            attachText = Mentions.AttachSelection(attachText, attachItems, _requestSelection, Config.ToolOutputLimit);
            contextBlock = AttachRecalledMemory(contextBlock, userText, attachItems);
            if (attachItems.Count > 0) _ui.Attachments(attachItems);
            int attachedTokens = (int)(attachText.Length * _tokensPerChar);
            var userMessage = new JObject { ["role"] = "user", ["content"] = contextBlock + userText + attachText };
            _history.Add(userMessage);
            if (_checkpoint != null) _checkpointMessages[_checkpoint] = (string)userMessage["content"];

            int continues = 0, stepsInRound = 0, lookupTurns = 0, focusNudges = 0, rawToolCalls = 0, turnsSinceTasks = 0, toolCallsInRequest = 0, toolTurns = 0;
            bool progressSinceNudge = true, memoryTouched = false, memoryNoted = false, permissionNudged = false, planNoted = false;
            for (int step = 0; ; step++, stepsInRound++)
            {
                if (stepsInRound >= Config.MaxSteps)
                {
                    if (Config.AutoContinue && !planMode && MayContinue(continues))
                    {
                        continues++;
                        stepsInRound = 0;
                        _ui.Notice(L.T("Reached {0} steps, continuing automatically ({1}).", Config.MaxSteps, ContinueCount(continues)));
                    }
                    else
                    {
                        _ui.Notice(L.T("Stopped after {0} steps. Send \"continue\" to let the agent go on.", step));
                        break;
                    }
                }
                ct.ThrowIfCancellationRequested();
                // the user switched Agent / Plan while the agent worked: other tools from now on, and the model is told
                if (_livePlanMode != planMode)
                {
                    planMode = _livePlanMode;
                    _ctx.PlanMode = planMode;
                    guard = CurrentGuard();
                    tools = AvailableTools(guard, planMode);
                    toolSchemas = new JArray(tools.Select(t => ToolTimeouts.Schema(t, Config)));
                    AddNoteToNewestMessage(ModeSwitchNote(planMode));
                }
                // the user answered the question before a database change with "local files only" (or reset the choice above
                // the input) during this request: the database tools go away (come back) from the next turn on
                else if (guard.LocalFilesOnly != (_ctx.ChangeTarget.Value == LocalChanges.Local))
                {
                    guard = CurrentGuard();
                    tools = AvailableTools(guard, planMode);
                    toolSchemas = new JArray(tools.Select(t => ToolTimeouts.Schema(t, Config)));
                    Log.Info(guard.LocalFilesOnly ? "Local files only: database tools are off for this chat" : "Choice reset: database tools are offered again");
                }
                await MaybeCompactAsync(ct).ConfigureAwait(false);

                var messageId = "m" + Guid.NewGuid().ToString("N").Substring(0, 10);
                // rebuilt after a connection change (other database version / NLS settings)
                if (_systemPrompt == null)
                {
                    bool loaded;
                    lock (_databaseLock) loaded = _databaseLoaded;
                    if (!loaded) Status(L.T("Reading the database version and settings"));
                    _systemPrompt = SystemPrompt.Build(Config, Config.HasWorkspace, Database(), _mcp.PromptSection);
                }
                var messages = BuildMessages();
                int sentChars = CharCount(messages);
                _ui.AssistantStart(messageId);
                // a large first message (attached objects) takes the model a while to read: say so in the status line
                if (step == 0 && attachedTokens >= 2000)
                    Status(null, L.T("it first reads the attachments (about {0} tokens)", attachedTokens.ToString("N0", L.Culture)));
                AssistantTurn turn;
                try
                {
                    turn = await _client.StreamChatAsync(Config, messages, toolSchemas, new Sink(_ui, messageId, () => _ctx.EditorBinding?.Value?.NameUi), ct,
                        onRetry: _ui.Notice).ConfigureAwait(false);
                }
                catch (LlmException ex) when (ex.InvalidToolCall && ++rawToolCalls <= 2)
                {
                    // the model wrote a tool call the server could not parse (Ollama answers HTTP 500, seen with gemma4:12b and a
                    // large edit_object_source): the same request would produce the same call – the model is told and sends it again
                    var name = ex.ToolName ?? "a tool";
                    Log.Warn($"The server rejected a tool call of the model ({name}): {ex.ServerError}");
                    _ui.Notice(L.T("The model wrote a call of {0} with arguments the server could not read; it was asked to send it again.", name));
                    _history.Add(new JObject { ["role"] = "assistant", ["content"] = $"[call of {name} with invalid JSON arguments – rejected by the server, not executed]" });
                    _history.Add(new JObject { ["role"] = "user", ["content"] = InvalidToolCallNote(name, ex.ServerError) });
                    continue;
                }
                finally
                {
                    _ui.AssistantEnd(messageId);
                }
                Log.Info($"LLM turn {step + 1}: {turn.Content.Length} chars, {turn.Reasoning.Length} reasoning chars, " +
                         $"tools [{string.Join(", ", turn.ToolCalls.Select(c => c.Name))}], finish={turn.FinishReason ?? "-"}" +
                         PromptCacheInfo(turn.Usage) +
                         (turn.Usage != null ? $", usage {turn.Usage.ToString(Formatting.None)}" : ""));
                ReportUsage(turn, sentChars);

                // a tool call the model wrote as template text (the server did not turn it into a call, typically because
                // the output limit cut it off): not an answer – keep only the text before it and tell the model
                bool cutOff = turn.FinishReason == "length";
                // the connection broke off in the middle of the answer (after part of it was shown, so it was not simply sent
                // again): like a cut-off, the text is incomplete and a tool call being written is not executed
                bool interrupted = turn.FinishReason == OpenAiClient.Interrupted;
                bool truncated = cutOff || interrupted;
                if (turn.RawToolCallAt >= 0 && turn.ToolCalls.Count == 0)
                {
                    int at = OpenAiClient.RawToolCallIndex(turn.Content);
                    var kept = (at >= 0 ? turn.Content.Substring(0, at) : turn.Content).TrimEnd();
                    _history.Add(new JObject { ["role"] = "assistant", ["content"] = (kept.Length > 0 ? kept + "\n" : "") + "[tool call written as plain text, not executed]" });
                    Log.Warn($"The model wrote a tool call as plain text ({turn.Content.Length - Math.Max(0, at)} chars, finish={turn.FinishReason ?? "-"})");
                    _ui.Notice(cutOff
                        ? L.T("The model's answer reached the max tokens limit ({0}) in the middle of a tool call. The call was not executed; the model was asked to send smaller steps (Settings, Max tokens).", Config.MaxTokens)
                        : L.T("The server returned a tool call as plain text instead of executing it ({0}); it was hidden and the model was asked to repeat it properly.", Config.Model));
                    if (++rawToolCalls > 2) break;
                    _history.Add(new JObject { ["role"] = "user", ["content"] = cutOff ? CutOffToolCallNote(Config.MaxTokens)
                        : "[Note from PL/Pilot: your last tool call arrived as plain text in your answer, so it was NOT executed. Call the tool again through the normal tool calling mechanism.]" });
                    continue;
                }

                if (turn.FinishReason == "repetition")
                {
                    // the model is stuck repeating itself: keep one copy and stop, continuing would only repeat the loop
                    _history.Add(new JObject { ["role"] = "assistant", ["content"] = turn.Content ?? "" });
                    _ui.Notice(L.T("The model kept repeating the same text and was stopped. Rephrase the request, split it into smaller steps or use a larger model."));
                    break;
                }

                var assistant = new JObject { ["role"] = "assistant" };
                if (turn.ToolCalls.Count > 0)
                {
                    // ids must be unique in the conversation (UI, "Undo from here"); some servers repeat ids like "call_0"
                    var usedIds = new HashSet<string>(_history.Where(m => m["tool_calls"] is JArray)
                        .SelectMany(m => (JArray)m["tool_calls"]).Select(c => (string)c["id"]));
                    int n = 0;
                    foreach (var call in turn.ToolCalls)
                        if (string.IsNullOrEmpty(call.Id) || !usedIds.Add(call.Id)) usedIds.Add(call.Id = $"call_{messageId}_{n++}");
                    assistant["content"] = string.IsNullOrEmpty(turn.Content) ? null : turn.Content;
                    assistant["tool_calls"] = new JArray(turn.ToolCalls.Select(c => new JObject
                    {
                        ["id"] = c.Id,
                        ["type"] = "function",
                        ["function"] = new JObject { ["name"] = c.Name, ["arguments"] = string.IsNullOrWhiteSpace(c.Arguments) ? "{}" : c.Arguments },
                    }));
                }
                else
                {
                    assistant["content"] = turn.Content ?? "";
                }
                _history.Add(assistant);

                if (turn.ToolCalls.Count == 0)
                {
                    // Self-prompting: keep the agent going while its task list has open items (or it was cut off),
                    // but only if it made progress since the last nudge, so it cannot loop without doing anything.
                    var open = CurrentOpenTasks();
                    // "I start by reading the ticket." – and no tool call: the model announced its next step and forgot the call
                    bool announced = !truncated && open.Count == 0 && AnnouncesNextStep(turn.Content);
                    // the user sent a message meanwhile: the model handed the turn back, so that message is the next request
                    // (the chat window sends it when this run has ended) – no self-prompting in between
                    bool userWaiting = HasQueuedMessages;
                    // open tasks, and the answer ends with a question to the user in its text (instead of ask_user)
                    bool askedUser = !truncated && open.Count > 0 && EndsWithQuestion(turn.Content);
                    // "Soll ich diese Löschung durchführen?" – asking permission for the change (and often hiding a choice in it)
                    // once per request: asked again after the nudge, the question stands (and a model that repeats its whole
                    // work before asking again – seen with the scripted demo – would otherwise loop up to the auto-continue limit)
                    bool asksPermission = !truncated && open.Count == 0 && !guard.ReadOnly && !permissionNudged && AsksPermission(turn.Content);
                    // the limit was reached while the model was still thinking: its thinking is not sent back, so "continue where
                    // you stopped" only made it think the same again (seen with gemma4:12b: two cut-offs of ~25,000 characters)
                    bool cutWhileThinking = cutOff && string.IsNullOrWhiteSpace(turn.Content) && turn.Reasoning.Length > 0;
                    if (Config.AutoContinue && !planMode && !userWaiting && MayContinue(continues) && progressSinceNudge && (open.Count > 0 || truncated || announced || asksPermission))
                    {
                        continues++;
                        progressSinceNudge = false;
                        if (asksPermission && !cutWhileThinking && !announced) permissionNudged = true;
                        var nudge = interrupted
                            ? $"{AutoContinuePrefix} The connection to the model broke off while you were answering, so your last answer is " +
                              "incomplete (a tool call you were writing was not executed). Continue exactly where you stopped."
                            : cutWhileThinking
                            ? $"{AutoContinuePrefix} Your thinking reached the output limit (max_tokens, {Config.MaxTokens} tokens) before you " +
                              "answered or called a tool, and it is lost. Do not think it all through again: decide on the next step from " +
                              "what you know, keep your reasoning short, and act now (a tool call or the answer)."
                            : cutOff
                            ? $"{AutoContinuePrefix} Your answer was cut off by the length limit. Continue exactly where you stopped."
                            : announced
                            ? $"{AutoContinuePrefix} You announced your next step but did not call a tool, so nothing happened. " +
                              "Call the tool now. If you are already finished, give the final answer instead."
                            : asksPermission
                            ? $"{AutoContinuePrefix} You ended by asking whether to carry out the change. Do not ask for permission: every change " +
                              "is shown to the user for approval before it runs. First check your proposal for a choice only the user can make " +
                              "(for example which of differing duplicate rows to keep, or which of several objects to change) – ask that with " +
                              "ask_user (2–4 options, your recommendation first). Then, if the user's request asks for this change, carry it out " +
                              "now with the tool. If the request only asked to show or explain something, end now without asking."
                            : askedUser
                            ? $"{AutoContinuePrefix} You ended with a question, but these tasks are still open:\n- {string.Join("\n- ", open)}\n" +
                              "If it is a real decision only the user can make, ask it now with ask_user (2–4 options, your recommendation " +
                              "first) – the user answers with a click and you continue. Otherwise do not ask: continue with the open tasks."
                            : $"{AutoContinuePrefix} You stopped, but these tasks are still open:\n- {string.Join("\n- ", open)}\n" +
                              "Continue working on them now and update the task list as you go. If you need a decision from the user, ask " +
                              "it with ask_user; if you are blocked, say exactly what you need, and if a task is no longer needed, mark it completed.";
                        _history.Add(new JObject { ["role"] = "user", ["content"] = nudge });
                        _ui.Notice(interrupted
                            ? L.T("The connection to the model broke off during the answer ({0}); continuing automatically ({1}).", turn.InterruptReason, ContinueCount(continues))
                            : cutWhileThinking
                            ? L.T("The model was still thinking when it reached the answer length limit (Settings, Max Tokens: {0}); continuing automatically and asking it to think less ({1}).", Config.MaxTokens.ToString("N0", L.Culture), ContinueCount(continues))
                            : cutOff
                            ? L.T("The answer was cut off at the answer length limit (Settings, Max Tokens: {0}), continuing automatically ({1}).", Config.MaxTokens.ToString("N0", L.Culture), ContinueCount(continues))
                            : announced
                            ? L.T("The model announced a step but did not run it, continuing automatically ({0}).", ContinueCount(continues))
                            : asksPermission
                            ? L.T("The agent asked whether to carry out the change; continuing automatically – the change is shown to you for approval ({0}).", ContinueCount(continues))
                            : L.T("{0} open task(s), continuing automatically ({1}).", open.Count, ContinueCount(continues)));
                        continue;
                    }
                    if (interrupted)
                        _ui.Notice(L.T("The connection to the model broke off during the answer ({0}), so it is incomplete. Send \"continue\" to let the agent go on.", turn.InterruptReason));
                    else if (cutOff)
                        _ui.Notice(L.T("The answer was cut off at the answer length limit (Settings, Max Tokens: {0}). The model's thinking counts too: raise the limit if your server allows it, or set 0 to let the server decide.", Config.MaxTokens.ToString("N0", L.Culture)));
                    else if (string.IsNullOrWhiteSpace(turn.Content))
                        _ui.Notice(L.T("The model returned an empty answer."));
                    else if (open.Count > 0 && !planMode && Config.AutoContinue && !userWaiting)
                        _ui.Notice(L.T("The agent stopped with {0} open task(s). Send \"continue\" to let it go on.", open.Count));
                    break;
                }

                // a tool call cut off by the output limit is not executed: no progress (otherwise "I will do X" + another
                // cut-off call could be continued again and again, each time at the cost of a full max_tokens answer)
                if (!truncated) progressSinceNudge = true;
                var calls = turn.ToolCalls;
                var truncation = cutOff ? "length" : interrupted ? OpenAiClient.Interrupted : null;
                for (int i = 0; i < calls.Count;)
                {
                    ct.ThrowIfCancellationRequested();
                    // consecutive run_subtask calls are independent research jobs and read-only MCP lookups are plain HTTP
                    // requests: run them in parallel
                    int batchEnd = i;
                    while (batchEnd < calls.Count && CanRunInParallel(calls[batchEnd], tools)) batchEnd++;
                    var batch = calls.Skip(i).Take(Math.Max(1, batchEnd - i)).ToList();
                    var results = batch.Count == 1
                        ? new[] { await ExecuteToolAsync(batch[0], tools, truncation).ConfigureAwait(false) }
                        : await Task.WhenAll(batch.Select(c => ExecuteToolAsync(c, tools, truncation))).ConfigureAwait(false);
                    for (int k = 0; k < batch.Count; k++)
                        _history.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = batch[k].Id, ["content"] = results[k] });
                    i += batch.Count;
                }

                // the model wrote its final answer and ticked off the last task (or saved what it learned) in the same
                // response: the request is done. Another model turn would only repeat the answer (the tool result cannot stop
                // several local models from it) – unless saving the memory asks for a follow-up (merge similar entries)
                if (IsFinalBookkeeping(calls) && (turn.Content ?? "").Trim().Length >= FinalAnswerMinChars)
                {
                    Log.Info("Final answer together with the completed task list / saved memory: request finished");
                    break;
                }

                // a model that only looks things up turn after turn (search, think, search again) is reminded to focus on
                // the result; the note goes into the newest tool result, so the conversation structure and the prompt
                // cache stay as they are
                bool progress = calls.Any(c => c.Name == "update_tasks" || tools.FirstOrDefault(t => t.Name == c.Name)?.Mutating == true);
                lookupTurns = progress ? 0 : lookupTurns + 1;
                if (lookupTurns >= FocusNudgeAfterTurns && focusNudges < MaxFocusNudges && _history.Last is JObject lastTool && (string)lastTool["role"] == "tool")
                {
                    lastTool["content"] = (string)lastTool["content"] + "\n\n" + FocusNote(lookupTurns, planMode);
                    Log.Info($"Focus note after {lookupTurns} lookup turns in a row");
                    _ui.Notice(L.T("The agent has looked things up {0} times in a row without a result: reminded it to focus on the task.", lookupTurns));
                    lookupTurns = 0;
                    focusNudges++;
                }

                // the task list is what the user watches: models tend to tick everything off only at the very end. After a
                // change, or a few turns without an update, the newest tool result reminds the model – it can update the list
                // together with its next step, so this costs no extra model turn
                bool tasksUpdated = calls.Any(c => c.Name == "update_tasks");
                bool changed = calls.Any(c => tools.FirstOrDefault(t => t.Name == c.Name)?.Mutating == true);
                turnsSinceTasks = tasksUpdated ? 0 : turnsSinceTasks + 1;
                if (!tasksUpdated && (changed || turnsSinceTasks >= TaskNoteAfterTurns) && CurrentOpenTasks().Count > 0
                    && _history.Last is JObject newest && (string)newest["role"] == "tool")
                {
                    newest["content"] = (string)newest["content"] + "\n\n" + TaskNote(_tasks);
                    Log.Info($"Task list note ({(changed ? "after a change" : $"{turnsSinceTasks} turns without an update")})");
                    turnsSinceTasks = 0;
                }

                // a request that turns out to take several steps but has no task list of its own: once, the newest tool result
                // suggests one (like Claude Code's reminder; user report 0.16.0: after the first request the model planned no
                // more). Not in plan mode – there the list is the plan at the end
                toolTurns++;
                if (!planMode && !planNoted && !_tasksCurrent && toolTurns >= PlanNoteAfterTurns
                    && _history.Last is JObject newestStep && (string)newestStep["role"] == "tool")
                {
                    newestStep["content"] = (string)newestStep["content"] + "\n\n" + PlanNote(toolTurns);
                    planNoted = true;
                    Log.Info($"Plan note after {toolTurns} turns without a task list");
                }

                // the memory: models save only when asked unless reminded. Once per larger request, when its task list is (almost)
                // done and nothing was saved, the newest tool result reminds the model to save what it learned together with the
                // final answer – it comes in the next turn anyway, so this costs no extra model turn
                toolCallsInRequest += calls.Count;
                if (calls.Any(c => c.Name == SaveMemoryTool.ToolName)) memoryTouched = true;
                if (!memoryNoted && !memoryTouched && Config.MemoryEnabled && !planMode && toolCallsInRequest >= MemoryNoteMinToolCalls
                    && tasksUpdated && _tasks.Count > 0 && OpenTasks().Count <= 1
                    && _history.Last is JObject newestResult && (string)newestResult["role"] == "tool")
                {
                    newestResult["content"] = (string)newestResult["content"] + "\n\n" + MemoryStore.EndOfTaskNote;
                    memoryNoted = true;
                    Log.Info($"Memory note at the end of the task list ({toolCallsInRequest} tool calls, nothing saved yet)");
                }

                // messages the user typed during this step: the model reads them before its next step (like a new
                // request, but without ending this one); a message can change the direction, so the focus counter restarts
                ct.ThrowIfCancellationRequested();
                if (await DeliverQueuedAsync().ConfigureAwait(false))
                {
                    lookupTurns = 0;
                    progressSinceNudge = true;
                }
            }
        }

        /// <summary>
        /// A short answer whose last sentence announces what the agent does next ("Ich lese zuerst das Ticket.", "Let me
        /// check the table.") – sent without a tool call, it means the model forgot the call. Questions to the user and
        /// long answers (summaries) never count.
        /// </summary>
        public static bool AnnouncesNextStep(string content)
        {
            var text = (content ?? "").Trim();
            if (text.Length == 0 || text.Length > 600 || text.EndsWith("?")) return false;
            var last = Regex.Split(text, @"(?<=[.!:])\s+").LastOrDefault(s => s.Trim().Length > 0) ?? text;
            return NextStepPattern.IsMatch(last) && !NotAStepPattern.IsMatch(last);
        }

        /// <summary>
        /// The answer ends by asking permission to carry out the change it proposes ("Soll ich diese Löschung durchführen?",
        /// "Shall I run this?") – every change is shown for approval anyway. Offers of something extra ("Soll ich auch einen
        /// Index anlegen?") and questions about other things do not count.
        /// </summary>
        public static bool AsksPermission(string content)
        {
            var text = (content ?? "").TrimEnd();
            var line = text.Substring(text.LastIndexOf('\n') + 1).Trim().Trim('*', '_', ' ');
            if (!line.EndsWith("?")) return false;
            var sentence = Regex.Split(line, @"(?<=[.!:])\s+").LastOrDefault(s => s.Trim().Length > 0) ?? line;
            return PermissionPattern.IsMatch(sentence.Trim());
        }

        private static readonly Regex PermissionPattern = new Regex(
            // "Soll ich diese Löschung durchführen?", "Soll ich das so anlegen?", "Möchten Sie, dass ich es ausführe?", "Soll ich fortfahren?"
            @"^(?:soll(?:en)?\s+(?:ich|wir)|darf\s+ich|(?:möchten|wollen)\s+sie,?\s+dass\s+ich)\s+(?:" +
            @"(?:das|dies|diese[nmrs]?|den|die|es|sie|ihn|so)\b[^?]*\b(?:ausführen|durchführen|anwenden|umsetzen|einspielen|übernehmen|vornehmen|" +
            @"anlegen|erstellen|löschen|ändern|kompilieren|machen|ausführe|durchführe|anwende|umsetze|einspiele|übernehme|vornehme|anlege|" +
            @"erstelle|lösche|ändere|kompiliere|mache)|(?:jetzt\s+|nun\s+)?(?:fortfahren|loslegen|weitermachen|beginnen))\b[^?]*\?$" +
            // "Shall I run this?", "Do you want me to apply these changes?", "Should I go ahead?"
            @"|^(?:(?:shall|should)\s+(?:i|we)|(?:do|would)\s+you\s+(?:want|like)\s+me\s+to|(?:may|can)\s+i)\s+(?:go\s+ahead|proceed|" +
            @"(?:run|execute|apply|perform|carry\s+out|make|create|delete|compile)\s+(?:this|these|that|those|it|them|the)\b)[^?]*\?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// A question whether to carry out the plan ("Soll ich den Plan jetzt umsetzen?", "Shall I implement these changes?",
        /// "Soll ich fortfahren?") – in plan mode the Execute plan button does that.
        /// </summary>
        public static bool AsksToExecutePlan(string question)
        {
            var text = (question ?? "").Trim();
            return text.Length > 0 && (PlanExecutionPattern.IsMatch(text) || AsksPermission(text));
        }

        private static readonly Regex PlanExecutionPattern = new Regex(
            @"\b(?:execute|carry\s+out|implement|run|apply|start|begin|proceed\s+with|go\s+ahead\s+with)\b[^?.]{0,40}\b(?:plan|changes|steps|tasks)\b" +
            @"|\b(?:plan|änderungen|schritte|aufgaben)\b[^?.]{0,60}\b(?:ausführen|ausführe|umsetzen|umsetze|durchführen|durchführe|starten|starte|beginnen|anwenden|implementieren|angehen)\b" +
            @"|\b(?:agent-?modus|agent\s+mode)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The answer ends with a question to the user (its last line, ignoring closing markdown).</summary>
        public static bool EndsWithQuestion(string content)
        {
            var text = (content ?? "").TrimEnd();
            var last = text.Substring(text.LastIndexOf('\n') + 1).TrimEnd('*', '_', ' ', ')', '"', '“', '”', '»');
            return last.EndsWith("?");
        }

        private static readonly Regex NextStepPattern = new Regex(
            // "Ich lese zuerst …", "Wir werden …"
            @"^\W*(?:ich|wir)\s+(?:werde|werden|beginne|beginnen|starte|starten|lese|lesen|prüfe|prüfen|schaue|sehe|hole|" +
            @"analysiere|öffne|suche|rufe|frage|untersuche|ändere|passe|kompiliere|teste)\b" +
            // "Zuerst prüfe ich …", "Als Nächstes kompiliere ich …" (inverted word order)
            @"|^\W*(?:zuerst|zunächst|als (?:erstes|nächstes)|jetzt|nun|dann|anschließend)\s+\w+\s+(?:ich|wir)\b" +
            // "Let me check …", "First, I will …", "I'll start by …"
            @"|^\W*(?:(?:first|now|next|then)\W+)?(?:i will|i'll|i am going to|i'm going to|let me|i start|i begin)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // closing phrases that only look like a next step
        private static readonly Regex NotAStepPattern = new Regex(@"\blet me know\b|\bgerne\b|\bfalls\b|\bif you\b|\bwenn sie\b|\bwenn du\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Text length from which an answer sent with the last update_tasks counts as the final answer.</summary>
        public const int FinalAnswerMinChars = 200;

        /// <summary>
        /// The calls of a response are only bookkeeping at the end of a request: update_tasks that leaves no task open and/or
        /// save_memory that saved without asking for a follow-up.
        /// </summary>
        private bool IsFinalBookkeeping(List<ToolCall> calls)
        {
            if (calls.Count == 0 || !calls.All(c => c.Name == "update_tasks" || c.Name == SaveMemoryTool.ToolName)) return false;
            if (CurrentOpenTasks().Count > 0) return false;
            if (calls.Any(c => c.Name == "update_tasks") && _tasks.Count == 0) return false;
            var ids = new HashSet<string>(calls.Where(c => c.Name == SaveMemoryTool.ToolName).Select(c => c.Id));
            return _history.Where(m => (string)m["role"] == "tool" && ids.Contains((string)m["tool_call_id"]))
                .All(m => SaveMemoryTool.IsFinished((string)m["content"]));
        }

        /// <summary>Model turns without update_tasks (and without a change) before the task list note.</summary>
        public const int TaskNoteAfterTurns = 3;

        /// <summary>Model turns with tool calls in a request without its own task list before the plan note.</summary>
        public const int PlanNoteAfterTurns = 3;

        /// <summary>For a new request after one whose task list is finished: plan this one with a new list.</summary>
        public const string NewRequestTasksNote =
            "The task list of an earlier request is completed. This message is a new request: if it takes 3 or more steps, plan it " +
            "first with a new task list (update_tasks replaces the old one).";

        internal static string PlanNote(int turns) =>
            $"[Note from PL/Pilot: this request has taken {turns} steps so far without a task list. If more than two steps remain, " +
            "write your plan with update_tasks in your next response, together with your next tool call (the steps done as completed, " +
            "then the open ones) – the user follows your progress there. If the task is almost done, ignore this note.]";

        /// <summary>Tool calls of a request from which the end of its task list gets the memory note (smaller ones rarely teach much).</summary>
        public const int MemoryNoteMinToolCalls = 5;

        internal static string TaskNote(JArray tasks)
        {
            int done = tasks.Count(t => (string)t["status"] == "completed");
            var current = tasks.FirstOrDefault(t => (string)t["status"] == "in_progress");
            return $"[Note from PL/Pilot: the user watches your task list; it shows {done}/{tasks.Count} completed" +
                   (current != null ? $", in progress: \"{current["content"]}\"" : "") +
                   ". If what you just did finished a task, mark it completed and set the next one in_progress with update_tasks – " +
                   "in the same response as your next tool call, not at the end.]";
        }

        /// <summary>For the model: its tool call was cut off by the output limit, and how to avoid large arguments.</summary>
        internal static string CutOffToolCallNote(int maxTokens) =>
            $"[Note from PL/Pilot: your output reached the max_tokens limit ({maxTokens} tokens) while you were writing a tool call, so " +
            "the call was cut off and NOT executed. Never put large texts into tool arguments: change units that already exist in " +
            "the database with edit_object_source (only the changed lines, any unit size), compile the editor text with compile_plsql " +
            "from_editor=true and project files with compile_plsql file=...; write large new code in several smaller steps " +
            "(e.g. edit_editor per subprogram). Continue now with such a smaller step.]";

        /// <summary>For the model: the server could not parse its last tool call.</summary>
        internal static string InvalidToolCallNote(string tool, string serverError) =>
            $"[Note from PL/Pilot: the server could not parse the arguments of your last call of {tool} ({serverError}), so it was NOT " +
            "executed. Send it again with valid JSON arguments: inside strings escape double quotes, backslashes and line breaks " +
            "(\\\", \\\\, \\n). For a long change use several smaller calls (e.g. edit_object_source with fewer, shorter edits).]";

        /// <summary>Model turns in a row with only lookups (no change, no task progress) before the focus note.</summary>
        public const int FocusNudgeAfterTurns = 10;
        private const int MaxFocusNudges = 2;

        /// <summary>For the model: the user switched the mode while it worked.</summary>
        internal static string ModeSwitchNote(bool planMode) => planMode
            ? "[Note from PL/Pilot: the user switched to PLAN MODE while you were working. From now on change nothing: no edits, no " +
              "statements that change data, no compiles, no file writes – those tools are no longer available. Finish investigating and " +
              "present your plan (record it with update_tasks); the user carries it out with the Execute plan button.]"
            : "[Note from PL/Pilot: the user switched to AGENT MODE while you were working. You may now carry out the changes yourself " +
              "(each one is shown to the user for approval) instead of only planning them.]";

        /// <summary>
        /// Adds a note for the model to the newest tool result or user message (the conversation structure and the prompt cache
        /// stay as they are); after an answer of the model it becomes a user message of its own.
        /// </summary>
        private void AddNoteToNewestMessage(string note)
        {
            if (_history.Last is JObject last && ((string)last["role"] == "tool" || (string)last["role"] == "user"))
                last["content"] = (string)last["content"] + "\n\n" + note;
            else
                _history.Add(new JObject { ["role"] = "user", ["content"] = note });
        }

        internal static string FocusNote(int turns, bool planMode) =>
            $"[Note from PL/Pilot: {turns} investigation steps in a row without a change or a result. Stop and check: what exactly " +
            $"is still missing to {(planMode ? "present the plan" : "complete the task")}? If you know enough, act now" +
            (planMode ? " and present the plan." : " (make the change, compile, or answer).") +
            " Otherwise get only that missing piece – all of it in one step – and do not read anything you already have.]";

        private List<AgentTool> AvailableTools(GuardState guard, bool planMode) => AllTools()
            .Where(t => !((guard.ReadOnly || planMode) && t.Mutating) && !(guard.DatabaseChangesOff && t.ChangesDatabase))
            .Where(t => !t.NeedsWorkspace || Config.HasWorkspace)
            .Where(t => t.Name != LoadSkillTool.ToolName || _hasSkills)
            .Where(t => t.Name != SaveMemoryTool.ToolName || Config.MemoryEnabled)
            .Where(t => t.Name != ReadMemoryTool.ToolName || _memoryIndex)
            .ToList();

        /// <summary>The user has skills the agent may use (set at the start of each request).</summary>
        private bool _hasSkills;

        /// <summary>The memory is large: the system prompt has only its index (set at the start of each request).</summary>
        private bool _memoryIndex;

        /// <summary>
        /// A large memory: the entries that match the request (its words and the @-mentioned objects) go into the context
        /// block in full – no extra model turn – and a chip shows them; the agent reads others with read_memory.
        /// </summary>
        private string AttachRecalledMemory(string contextBlock, string text, JArray attachItems)
        {
            if (!_memoryIndex) return contextBlock;
            try
            {
                var names = string.Join(" ", attachItems.Select(i => (string)i["label"]));
                // the workflow entries are in the system prompt in full already
                var recalled = MemoryStore.Recall(MemoryStore.SplitForIndex(MemoryStore.All(Config)).Indexed, text + " " + names);
                if (!(MemoryStore.RecallBlock(recalled) is string block)) return contextBlock;
                Log.Info("Memory entries attached to the request: " + string.Join(", ", recalled.Select(e => e.Id)));
                attachItems.Add(new JObject
                {
                    ["label"] = L.T("Memory"), ["ok"] = true,
                    ["detail"] = recalled.Count == 1 ? L.T("1 entry") : L.T("{0} entries", recalled.Count),
                    ["tip"] = string.Join("\n", recalled.Select(MemoryStore.TitleOf)),
                });
                int end = contextBlock.LastIndexOf("</ide_context>", StringComparison.Ordinal);
                return end >= 0 ? contextBlock.Insert(end, block) : block + "\n" + contextBlock;
            }
            catch (Exception ex)
            {
                Log.Warn("Memory entries could not be attached: " + ex.Message);
                return contextBlock;
            }
        }

        /// <summary>State of the memory file the system prompt was built with (<see cref="MemoryStore.Signature"/>).</summary>
        private string _memorySignature;

        private static bool CanRunInParallel(ToolCall call, List<AgentTool> tools) =>
            call.Name == RunSubtaskTool.ToolName || tools.FirstOrDefault(t => t.Name == call.Name) is McpTool m && m.CanRunInParallel;

        /// <summary>
        /// A helper agent for run_subtask: own fresh conversation, read-only tools, no approvals, returns its final report.
        /// Its tool calls are shown as indented lines under the parent tool call.
        /// </summary>
        private async Task<string> RunSubtaskAsync(string task, string parentCallId, CancellationToken ct)
        {
            var tools = AllTools()
                .Where(t => !t.Mutating && t.Name != "run_subtask" && t.Name != "update_tasks" && t.Name != AskUserTool.ToolName && t.Name != LoadSkillTool.ToolName
                            && t.Name != SaveMemoryTool.ToolName) // helpers read the memory (their prompt), only the agent changes it
                .Where(t => !t.NeedsWorkspace || Config.HasWorkspace)
                .Where(t => t.Name != ReadMemoryTool.ToolName || _memoryIndex)
                .ToList();
            var schemas = new JArray(tools.Select(t => ToolTimeouts.Schema(t, Config)));
            // shares the schema cache with the agent and the other helpers that run in parallel
            var subCtx = _ctx.ForHelper(ct, r => Task.FromResult(new ApprovalResult { Approved = false, Feedback = "Helper agents are read-only." }));
            if (parentCallId != null) subCtx.Progress = text => _ui.SubtaskStep(parentCallId, text);
            string context = "";
            try
            {
                var c = _ide.GetContext();
                context = SystemPrompt.ContextBlock(c, c.Connected ? _ctx.CurrentSchema : null, null, null, windowExcluded: IsWindowExcluded(c));
            }
            catch { }
            // a large memory: the helper gets the entries that match its task (its prompt has only the index)
            context = AttachRecalledMemory(context, task, new JArray());
            var messages = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = SystemPrompt.BuildSubtask(Config, Database(), _mcp.PromptSection) },
                new JObject { ["role"] = "user", ["content"] = context + "Task: " + task },
            };
            // optionally a smaller / faster model for the research
            var cfg = Config;
            bool ownModel = !string.IsNullOrWhiteSpace(Config.SubtaskModel);
            if (ownModel)
            {
                cfg = Config.Clone();
                cfg.Model = Config.SubtaskModel.Trim();
                subCtx.DossierCharsOverride = Config.ToolOutputLimit;
            }
            Log.Info($"Sub-task started ({cfg.Model}): " + (task.Length > 200 ? task.Substring(0, 200) : task));
            var watch = System.Diagnostics.Stopwatch.StartNew();

            int rawToolCalls = 0;
            bool thinkingNudged = false;
            Action<string> onRetry = parentCallId == null ? (Action<string>)_ui.Notice : text => _ui.SubtaskStep(parentCallId, text);
            for (int step = 0; step < Math.Max(1, Config.SubtaskMaxSteps); step++)
            {
                ct.ThrowIfCancellationRequested();
                AssistantTurn turn;
                try { turn = await _client.StreamChatAsync(cfg, messages, schemas, null, ct, onRetry).ConfigureAwait(false); }
                catch (LlmException ex) when (ex.InvalidToolCall && rawToolCalls++ < 2)
                {
                    var name = ex.ToolName ?? "a tool";
                    messages.Add(new JObject { ["role"] = "assistant", ["content"] = $"[call of {name} with invalid JSON arguments – rejected by the server, not executed]" });
                    messages.Add(new JObject { ["role"] = "user", ["content"] = InvalidToolCallNote(name, ex.ServerError) });
                    continue;
                }
                var assistant = new JObject { ["role"] = "assistant", ["content"] = string.IsNullOrEmpty(turn.Content) && turn.ToolCalls.Count > 0 ? null : turn.Content ?? "" };
                if (turn.ToolCalls.Count == 0)
                {
                    // like the agent: a tool call written as template text was not executed, and thinking cut off at the output
                    // limit is lost – the helper is told once (twice for the text calls) instead of returning that as its report
                    if (turn.RawToolCallAt >= 0 && rawToolCalls++ < 2)
                    {
                        int at = OpenAiClient.RawToolCallIndex(turn.Content);
                        messages.Add(new JObject { ["role"] = "assistant", ["content"] = (at >= 0 ? turn.Content.Substring(0, at) : turn.Content).TrimEnd() + "\n[tool call written as plain text, not executed]" });
                        messages.Add(new JObject { ["role"] = "user", ["content"] = "[Note: your last tool call arrived as plain text, so it was NOT executed. Call the tool through the normal " +
                                                                                    "tool calling mechanism; keep its arguments short.]" });
                        continue;
                    }
                    if (turn.FinishReason == "length" && string.IsNullOrWhiteSpace(turn.Content) && turn.Reasoning.Length > 0 && !thinkingNudged)
                    {
                        thinkingNudged = true;
                        messages.Add(new JObject { ["role"] = "assistant", ["content"] = "" });
                        messages.Add(new JObject { ["role"] = "user", ["content"] = "[Note: your thinking reached the output limit before you answered, and it is lost. " +
                                                                                    "Keep your reasoning short and act now: a tool call or your report.]" });
                        continue;
                    }
                    Log.Info($"Sub-task finished after {step + 1} turn(s) in {watch.Elapsed.TotalSeconds:0.0} s ({turn.FinishReason ?? "-"})");
                    if (string.IsNullOrWhiteSpace(turn.Content)) return "(the helper returned an empty report)";
                    return turn.FinishReason == "length" || turn.FinishReason == OpenAiClient.Interrupted
                        ? turn.Content + "\n\n[the report broke off here" + (turn.FinishReason == "length" ? " at the output limit]" : ": the connection to the model was lost]")
                        : turn.Content;
                }
                int n = 0;
                foreach (var call in turn.ToolCalls) if (string.IsNullOrEmpty(call.Id)) call.Id = $"sub_{step}_{n++}";
                assistant["tool_calls"] = new JArray(turn.ToolCalls.Select(c => new JObject
                {
                    ["id"] = c.Id, ["type"] = "function",
                    ["function"] = new JObject { ["name"] = c.Name, ["arguments"] = string.IsNullOrWhiteSpace(c.Arguments) ? "{}" : c.Arguments },
                }));
                messages.Add(assistant);

                foreach (var call in turn.ToolCalls)
                {
                    string result;
                    var tool = tools.FirstOrDefault(t => t.Name == call.Name);
                    try
                    {
                        var args = string.IsNullOrWhiteSpace(call.Arguments) ? new JObject() : JObject.Parse(call.Arguments);
                        string summary = "";
                        try { summary = tool?.Summarize(args) ?? ""; } catch { }
                        _ui.SubtaskStep(parentCallId, $"{call.Name} {summary}".Trim());
                        if (!_ide.UsesOwnSession) subCtx.ResetSchemaCache(); // the user's windows may have switched the shared session's schema
                        if (tool == null) result = $"Error: unknown tool '{call.Name}'.";
                        else
                        {
                            int seconds = ToolTimeouts.Applies(tool) ? ToolTimeouts.Seconds(args, Config, tool.Name) : 0;
                            args.Remove(ToolTimeouts.ParameterName);
                            using (var timer = new ToolTimer(seconds, ct))
                            {
                                var callCtx = subCtx.ForCall(subCtx.CallId);
                                callCtx.Cancellation = timer.Token;
                                callCtx.TimeoutSeconds = seconds;
                                try { result = await timer.RunAsync(() => tool.ExecuteAsync(args, callCtx)).ConfigureAwait(false); }
                                catch (OperationCanceledException) when (timer.TimedOut)
                                {
                                    bool sqlRunning;
                                    try { sqlRunning = _ide.IsExecutingSql; } catch { sqlRunning = false; }
                                    Log.Warn($"Helper tool {call.Name} timed out after {seconds} s");
                                    result = ToolTimeouts.Message(call.Name, seconds, sqlRunning, Config);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { result = "Error: " + ex.GetBaseException().Message; }
                    // a helper model of its own may have a smaller context window than the main model: no large dossiers
                    int limit = tool == null ? Config.ToolOutputLimit : ownModel ? Math.Min(tool.OutputLimit(Config), Config.ToolOutputLimit) : tool.OutputLimit(Config);
                    messages.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = Db.Truncate(result ?? "", limit) });
                }
            }

            // step limit reached: ask for the report without tools
            messages.Add(new JObject { ["role"] = "user", ["content"] = "Stop investigating now and write your report with what you found so far." });
            var final = await _client.StreamChatAsync(cfg, messages, null, null, ct, onRetry).ConfigureAwait(false);
            Log.Info($"Sub-task reached the step limit, report after {watch.Elapsed.TotalSeconds:0.0} s");
            return string.IsNullOrWhiteSpace(final.Content) ? "(the helper ran out of steps without a report)" : final.Content;
        }

        /// <param name="truncation">The model's answer did not end normally: "length" (output limit) or
        /// <see cref="OpenAiClient.Interrupted"/> (the connection broke off) – arguments that are not valid JSON were cut off.</param>
        private async Task<string> ExecuteToolAsync(ToolCall call, List<AgentTool> tools, string truncation = null)
        {
            JObject args;
            bool cutOff = truncation == "length", interrupted = truncation == OpenAiClient.Interrupted;
            try
            {
                args = string.IsNullOrWhiteSpace(call.Arguments) ? new JObject() : JObject.Parse(call.Arguments);
            }
            catch (JsonException ex)
            {
                // only the beginning of broken arguments is shown (they can hold a whole package)
                var shown = call.Arguments ?? "";
                if (shown.Length > 1500) shown = shown.Substring(0, 1500) + $"\n… ({shown.Length:N0} characters)";
                _ui.ToolStart(call.Id, call.Name, cutOff ? L.T("cut off at the output limit") : interrupted ? L.T("the connection broke off") : "", shown);
                string msg;
                if (cutOff)
                {
                    msg = "Error: " + CutOffToolCallNote(Config.MaxTokens);
                    Log.Warn($"Tool call {call.Name} cut off at max_tokens ({call.Arguments?.Length ?? 0} chars of arguments)");
                    _ui.Notice(L.T("The model's answer reached the max tokens limit ({0}) in the middle of a tool call. The call was not executed; the model was asked to send smaller steps (Settings, Max tokens).", Config.MaxTokens));
                }
                else if (interrupted)
                {
                    msg = "Error: the connection to the model broke off while you were writing this tool call, so it was NOT executed. Send it again.";
                    Log.Warn($"Tool call {call.Name} broken off with the connection ({call.Arguments?.Length ?? 0} chars of arguments)");
                }
                else msg = "Error: the tool arguments are not valid JSON (" + ex.Message + "). Send valid JSON.";
                _ui.ToolEnd(call.Id, false, msg, null);
                return msg;
            }

            var tool = tools.FirstOrDefault(t => t.Name == call.Name);
            // why the change is needed (shown on the approval card); a parameter of the built-in tools that change something
            string reason = null;
            if (tool != null && ChangeReason.Applies(tool))
            {
                reason = ChangeReason.From(args);
                args.Remove(ChangeReason.ParameterName);
            }
            string summary = "";
            try { summary = tool?.Summarize(args) ?? ""; } catch { }
            // the editor tools work on the request's window, which need not be the active one: the tool line names it
            try
            {
                bool onEditor = WriteTargets.EditorTools.Contains(call.Name) || (call.Name == "compile_plsql" && (bool?)args["from_editor"] == true);
                if (onEditor && _ctx.EditorBinding?.Value?.NameUi is string window)
                    summary = call.Name == "compile_plsql" || string.IsNullOrEmpty(summary) ? window : summary + " · " + window;
            }
            catch { }
            _ui.ToolStart(call.Id, call.Name, summary, args.ToString(Formatting.Indented));

            if (tool == null)
            {
                var hidden = AllTools().FirstOrDefault(t => t.Name == call.Name && t.Mutating);
                var msg = hidden == null
                    ? $"Error: unknown tool '{call.Name}'. Available tools: {string.Join(", ", tools.Select(t => t.Name))}."
                    : hidden.ChangesDatabase && !_livePlanMode && CurrentGuard() is GuardState g && g.LocalFilesOnly && !g.ReadOnly
                    ? $"Error: '{call.Name}' is not available now. " + LocalChanges.LocalOnlyRefusal
                    : $"Error: '{call.Name}' is not available now (plan mode, read-only connection, or no database session of its own for database changes). Describe the change instead.";
                _ui.ToolEnd(call.Id, false, msg, null);
                return msg;
            }

            // the session the checks below are made for (read first: a connection change after the guard check must not slip
            // in between – the statements of this call then refuse to run)
            int checkedEpoch = _ide.SessionEpoch;
            if (tool.Mutating)
            {
                // the user may have switched to plan mode while this response was written
                if (_livePlanMode)
                {
                    var msg = "Error: not executed, " + PlanModeSwitchedReason;
                    _ui.ToolEnd(call.Id, false, msg, null);
                    return msg;
                }
                // the guard may have changed during the run (connection switched, user locked it)
                var guard = CurrentGuard();
                if (guard.ReadOnly || (guard.DatabaseChangesOff && tool.ChangesDatabase))
                {
                    var msg = guard.ReadOnly
                        ? $"Error: not executed, the agent is {guard.Describe()}. Explain the change to the user instead."
                        : guard.SharedSession
                        ? $"Error: not executed, the agent is {guard.Describe()}. Explain the change to the user instead (editor and file edits are still possible)."
                        : "Error: not executed. " + LocalChanges.LocalOnlyRefusal;
                    _ui.ToolEnd(call.Id, false, msg, null);
                    return msg;
                }
            }

            string result;
            bool ok = true;
            // own context per call: calls may run in parallel (helper agents), each with its call id and UI metadata
            var callCtx = _ctx.ForCall(call.Id);
            callCtx.ChangeReason = reason;
            var requestCt = callCtx.Cancellation;
            // the call's timeout: chosen by the model (timeout_seconds) or the setting; waiting for the user does not count
            int timeoutSeconds = ToolTimeouts.Applies(tool) ? ToolTimeouts.Seconds(args, Config, tool.Name) : 0;
            args.Remove(ToolTimeouts.ParameterName);
            using (var timer = new ToolTimer(timeoutSeconds, requestCt))
            using (TrackRunningCall(call.Id, call.Name, timer))
            {
                callCtx.Cancellation = timer.Token;
                callCtx.TimeoutSeconds = timeoutSeconds;
                // a call that ran out of time or was skipped may go on in the background: it must not ask the user any more
                callCtx.RequestApproval = r => timer.TimedOut || timer.Skipped
                    ? Task.FromResult(new ApprovalResult { Approved = false, Feedback = timer.Skipped ? "The user had skipped this step." : "The tool call had already timed out." })
                    : timer.WhilePaused(() => ApproveAsync(r, call.Id));
                callCtx.ShowApprovedAutomatically = (r, bySetting) => _ui.ApprovedAutomatically(call.Id, r, bySetting);
                callCtx.RunSubtask = task => RunSubtaskAsync(task, call.Id, timer.Token);
                callCtx.Progress = text => _ui.SubtaskStep(call.Id, text);
                callCtx.AskUser = (question, options) => timer.TimedOut || timer.Skipped ? Task.FromResult<string>(null)
                    : timer.WhilePaused(() => _ui.AskUser(call.Id, question, options, requestCt));
                if (!_ide.UsesOwnSession) callCtx.ResetSchemaCache(); // the user's windows share the session and may have switched the schema
                // a change runs only in the session it was checked (and later approved) for: after a connection change its
                // statements are refused, also one that waited for the SQL thread
                IdeCancellation.ConnectionPin = tool.Mutating ? checkedEpoch : (int?)null;
                try
                {
                    result = await timer.RunAsync(() => tool.ExecuteAsync(args, callCtx)).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timer.Skipped)
                {
                    // the user's Skip button: only this call ends, the request goes on with the model
                    bool sqlRunning;
                    try { sqlRunning = _ide.IsExecutingSql; } catch { sqlRunning = false; }
                    Log.Info($"Tool {call.Name} skipped by the user" + (sqlRunning ? " (its statement keeps running in the agent's session)" : ""));
                    result = Db.Truncate(ToolTimeouts.SkippedMessage(call.Name, sqlRunning), tool.OutputLimit(Config));
                    if (sqlRunning)
                        _ui.Notice(L.T("{0} was skipped. Its database statement keeps running in the agent's session until Oracle finishes it; the agent's next database access waits for it.", call.Name) + CancelHint());
                    var meta = callCtx.UiMeta ?? new JObject();
                    meta["skipped"] = true;
                    _ui.ToolEnd(call.Id, false, result, meta);
                    return result;
                }
                catch (OperationCanceledException) when (timer.TimedOut)
                {
                    bool sqlRunning;
                    try { sqlRunning = _ide.IsExecutingSql; } catch { sqlRunning = false; }
                    Log.Warn($"Tool {call.Name} timed out after {timeoutSeconds} s" + (sqlRunning ? " (its statement keeps running in the agent's session)" : ""));
                    result = ToolTimeouts.Message(call.Name, timeoutSeconds, sqlRunning, Config);
                    if (sqlRunning)
                        _ui.Notice(L.T("{0} did not finish within {1} s, so the agent stopped waiting. The database statement keeps running in the agent's session until Oracle finishes it; the agent's next database access waits for it.", call.Name, timeoutSeconds) + CancelHint());
                    result = Db.Truncate(result, tool.OutputLimit(Config));
                    _ui.ToolEnd(call.Id, false, result, callCtx.UiMeta);
                    return result;
                }
                catch (OperationCanceledException)
                {
                    _ui.ToolEnd(call.Id, false, "Cancelled.", callCtx.UiMeta);
                    throw;
                }
                catch (Exception ex) when (ex is ToolArgumentException || ex is OracleSqlException || ex is IdeException || ex is TimeoutException || ex is McpException)
                {
                    ok = false;
                    result = "Error: " + ex.Message;
                }
                catch (Exception ex)
                {
                    Log.Error($"Tool {call.Name} failed", ex);
                    ok = false;
                    result = "Error: " + ex.GetBaseException().Message;
                }

                // the time ran out while the tool was ending (it may have reported the cancellation as a normal result)
                if (timer.TimedOut)
                    result = (result ?? "") + $"\n\n[Note from PL/Pilot: this call reached its timeout of {timeoutSeconds} s ({ToolTimeouts.ParameterName}); " +
                             "a cancelled or incomplete result above is due to that.]";
                else if (timer.Skipped)
                    result = (result ?? "") + "\n\n[Note from PL/Pilot: the user skipped this call while it was ending; a cancelled or incomplete result above is due to that.]";
                result = Db.Truncate(result ?? "", tool.OutputLimit(Config));
                _ui.ToolEnd(call.Id, ok, result, callCtx.UiMeta);
                return result;
            }
        }

        /// <summary>
        /// For the notices about a statement that keeps running: how a user with the ALTER SYSTEM privilege stops it
        /// ("" if the agent's session is not known). From Oracle 18c CANCEL SQL stops only the statement and the session
        /// stays usable; before, only KILL SESSION exists.
        /// </summary>
        private string CancelHint()
        {
            string id;
            try { id = _ide.SessionSidSerial; } catch { id = null; }
            if (string.IsNullOrEmpty(id)) return "";
            int major = Database(load: false)?.Major ?? 0;
            return major > 0 && major < 18
                ? " " + L.T("To end it, a user with the ALTER SYSTEM privilege can run {0} (this also ends the agent's session).", $"ALTER SYSTEM KILL SESSION '{id}';")
                : " " + L.T("To stop it, a user with the ALTER SYSTEM privilege can run {0}", $"ALTER SYSTEM CANCEL SQL '{id}';");
        }

        // ------------------------------------------------------------------ skipping a running step

        private readonly ConcurrentDictionary<string, RunningCall> _runningCalls = new ConcurrentDictionary<string, RunningCall>();

        /// <summary>A tool call that runs now: the Skip button on its line can end it.</summary>
        private sealed class RunningCall : IDisposable
        {
            public string Id, Tool;
            public ToolTimer Timer;
            public ConcurrentDictionary<string, RunningCall> Owner;
            public void Dispose() => Owner.TryRemove(Id, out _);
        }

        private IDisposable TrackRunningCall(string id, string tool, ToolTimer timer)
        {
            var running = new RunningCall { Id = id, Tool = tool, Timer = timer, Owner = _runningCalls };
            _runningCalls[id] = running;
            return running;
        }

        /// <summary>
        /// The user skips a running step: the agent stops waiting for this tool call only (an approval card of it is
        /// withdrawn), the model is told and the request goes on. A database statement cannot be interrupted from a plug-in:
        /// it finishes in the background. False: the call has ended already or cannot be skipped (a question to the user).
        /// </summary>
        public bool SkipTool(string callId)
        {
            if (callId == null || !_runningCalls.TryGetValue(callId, out var running) || running.Tool == AskUserTool.ToolName) return false;
            Log.Info($"The user skips {running.Tool} ({callId})");
            foreach (var open in _openApprovals.Keys)
            {
                if (open.CallId != callId) continue;
                open.Reason = "the user skipped this step.";
                try { open.Cancel.Cancel(); }
                catch (ObjectDisposedException) { } // answered meanwhile
            }
            running.Timer.Skip();
            return true;
        }

        private async Task<ApprovalResult> ApproveAsync(ApprovalRequest request, string callId)
        {
            bool alwaysAsk = request.AlwaysAsk || request.Category.EndsWith("-destructive");
            if (!alwaysAsk && _alwaysAllow.Contains(request.Category))
            {
                if (StillAllowed(request) is string blockedNow) return ApprovalResult.NotExecuted(blockedNow);
                // the change is still shown (not the question before a slow query: nothing changes there)
                if (IsChangeApproval(request.Category)) _ui.ApprovedAutomatically(callId, request, false);
                return ApprovalResult.Yes();
            }
            var open = new OpenApproval { Category = request.Category, CallId = callId };
            _openApprovals[open] = true;
            ApprovalResult result;
            try
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(_ctx.Cancellation, open.Cancel.Token))
                {
                    try { result = await _ui.RequestApproval(callId, request, linked.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (open.Reason != null && !_ctx.Cancellation.IsCancellationRequested)
                    {
                        Log.Info($"Approval ({request.Category}) withdrawn: {open.Reason}");
                        return ApprovalResult.NotExecuted(open.Reason);
                    }
                }
            }
            finally
            {
                _openApprovals.TryRemove(open, out _);
                open.Cancel.Dispose();
            }
            // what was true when the card appeared may have changed while it was open: the connection, the guard, the mode
            if (result.Approved && (open.Reason ?? StillAllowed(request)) is string blocked)
            {
                Log.Info($"Approved ({request.Category}), but not executed: {blocked}");
                return ApprovalResult.NotExecuted(blocked);
            }
            if (result.Approved && result.AlwaysForSession && !alwaysAsk)
                _alwaysAllow.Add(request.Category);
            return result;
        }

        /// <summary>An approval card that is open right now (see <see cref="CancelApprovals"/>).</summary>
        private sealed class OpenApproval
        {
            public string Category;
            /// <summary>The tool call that asks (null outside a call).</summary>
            public string CallId;
            public readonly CancellationTokenSource Cancel = new CancellationTokenSource();
            /// <summary>Why the card was withdrawn (null: it was not).</summary>
            public volatile string Reason;
        }

        private readonly ConcurrentDictionary<OpenApproval, bool> _openApprovals = new ConcurrentDictionary<OpenApproval, bool>();

        /// <summary>Withdraws the open approval cards of these categories: the waiting tool call gets "not executed" with the reason.</summary>
        private void CancelApprovals(Func<string, bool> which, string reason)
        {
            foreach (var open in _openApprovals.Keys)
            {
                if (!which(open.Category)) continue;
                open.Reason = reason;
                try { open.Cancel.Cancel(); }
                catch (ObjectDisposedException) { } // answered meanwhile
            }
        }

        /// <summary>Approvals of statements in the database (not editor, file or MCP changes).</summary>
        private static bool IsDatabaseApproval(string category) =>
            category.StartsWith("sql") || category == "slow-query" || category == "test";

        /// <summary>Approvals of changes (everything except the question before a slow query).</summary>
        private static bool IsChangeApproval(string category) => category != "slow-query";

        /// <summary>Why an approved change must not run any more (the user switched to plan mode, the connection became read-only); null: it may.</summary>
        private string StillAllowed(ApprovalRequest request)
        {
            if (!IsChangeApproval(request.Category)) return null;
            if (IsBusy && _livePlanMode) return PlanModeSwitchedReason;
            var guard = CurrentGuard();
            if (guard.ReadOnly) return $"the agent is now {guard.Describe()}. Explain the change to the user instead.";
            if (guard.SharedSession && IsDatabaseApproval(request.Category)) return $"the agent is now {guard.Describe()}.";
            if (guard.LocalFilesOnly && IsDatabaseApproval(request.Category)) return LocalChanges.LocalOnlyRefusal;
            return null;
        }

        /// <summary>Whether the agent may be continued automatically once more (no limit unless "Limit automatic continuations" is on).</summary>
        private bool MayContinue(int continues) => !Config.LimitAutoContinues || continues < Config.MaxAutoContinues;

        /// <summary>The count in the auto-continue notices: "2/5" with a limit, else "2".</summary>
        private string ContinueCount(int continues) =>
            Config.LimitAutoContinues ? continues + "/" + Config.MaxAutoContinues : continues.ToString(L.Culture);

        private const string PlanModeSwitchedReason =
            "the user switched to PLAN MODE while you were working. Change nothing from now on; finish investigating and present your plan.";

        // ------------------------------------------------------------------ context size

        private static int CharCount(JArray messages) =>
            messages.Sum(m => ((string)m["content"] ?? "").Length + (m["tool_calls"]?.ToString(Formatting.None).Length ?? 0));

        private int EstimateTokens() => (int)(CharCount(BuildMessages()) * _tokensPerChar) + 2000; // + tool schemas

        private readonly HashSet<string> _contextChecked = new HashSet<string>();

        /// <summary>
        /// After the model's first answer (now the server has loaded it, e.g. Ollama with its real context size):
        /// asks the server once per server and model and corrects the setting "Context Window" (saved, with a notice).
        /// </summary>
        private void CheckContextWindowOnce()
        {
            var cfg = Config;
            if (!cfg.DetectContextWindow) return;
            var key = cfg.BaseUrl + "|" + cfg.Model;
            lock (_contextChecked) if (!_contextChecked.Add(key)) return;
            Task.Run(async () =>
            {
                try
                {
                    ContextWindowInfo info;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                        info = await ContextWindowDetector.DetectAsync(_client, cfg, cfg.Model, cts.Token).ConfigureAwait(false);
                    var value = info.SettingFor(cfg.ContextWindowTokens);
                    if (value == null || !ReferenceEquals(cfg, Config)) return; // unchanged, or the settings were changed meanwhile
                    int before = cfg.ContextWindowTokens;
                    cfg.ContextWindowTokens = value.Value;
                    if (!cfg.SessionOnly) cfg.Save();
                    Log.Info($"Context window of {cfg.Model}: {before} -> {value} tokens ({info.Source})");
                    // the model first, the server only as the source: "Ollama, model loaded reports …" read as if Ollama were the model
                    _ui.Notice(L.T("Context window for {0} set to {1:N0} tokens (was {2:N0}). Source: {3}.", cfg.Model, value.Value, before, L.T(info.Source)));
                    _ui.ContextUsage(EstimateTokens(), cfg.ContextWindowTokens, true);
                }
                catch (Exception ex) { Log.Warn("Context window check failed: " + ex.Message); }
            });
        }

        /// <summary>
        /// ", prompt cache 6768/6818 tokens (99 %)" if the server reports how much of the prompt it took from its prompt
        /// cache (OpenAI style prompt_tokens_details.cached_tokens, DeepSeek prompt_cache_hit_tokens), else "".
        /// </summary>
        internal static string PromptCacheInfo(JObject usage)
        {
            if (usage == null) return "";
            var cached = (int?)(usage["prompt_tokens_details"] as JObject)?["cached_tokens"] ?? (int?)usage["prompt_cache_hit_tokens"];
            var prompt = (int?)usage["prompt_tokens"] ?? 0;
            if (cached == null || prompt <= 0) return "";
            return $", prompt cache {cached}/{prompt} tokens ({100L * cached.Value / prompt} %)";
        }

        private void ReportUsage(AssistantTurn turn, int sentChars)
        {
            CheckContextWindowOnce();
            int prompt = (int?)turn.Usage?["prompt_tokens"] ?? 0;
            int completion = (int?)turn.Usage?["completion_tokens"] ?? 0;
            if (prompt > 0 && sentChars > 0)
            {
                _tokensPerChar = Math.Max(0.1, Math.Min(1.0, (double)prompt / sentChars));
                _ui.ContextUsage(prompt + completion, Config.ContextWindowTokens, false);
            }
            else
            {
                _ui.ContextUsage((int)((sentChars + turn.Content.Length) * _tokensPerChar) + 2000, Config.ContextWindowTokens, true);
            }
        }

        /// <summary>
        /// Before each model turn: above <see cref="AgentConfig.CompactAtPercent"/> of the context window the earlier requests
        /// are summarized; if the current request alone is still too large (a long task), the earlier steps of the request
        /// itself are summarized too – otherwise a long task would grow past the window, and a server that silently drops the
        /// beginning of the conversation would drop the system prompt.
        /// </summary>
        private async Task MaybeCompactAsync(CancellationToken ct)
        {
            if (Config.CompactAtPercent <= 0 || Config.ContextWindowTokens <= 0) return;
            int threshold = (int)((long)Config.ContextWindowTokens * Config.CompactAtPercent / 100);
            if (EstimateTokens() < threshold) return;
            int keepFrom = LastUserIndex();
            if (keepFrom >= 2)
            {
                await CompactAsync(keepFrom, ct).ConfigureAwait(false);
                if (EstimateTokens() < threshold) return;
                keepFrom = LastUserIndex();
            }
            if (keepFrom >= 0) await CompactRequestAsync(keepFrom, ct).ConfigureAwait(false);
        }

        /// <summary>Most characters of a transcript the model summarizes: half the context window (the summary must fit as well).</summary>
        private int TranscriptLimit => (int)Math.Max(20000, Math.Min(int.MaxValue / 2, Config.ContextWindowTokens * 2.8 * 0.5));

        /// <summary>A transcript cut to <see cref="TranscriptLimit"/>: its beginning and its end, the middle left out.</summary>
        private string FitTranscript(string transcript)
        {
            int limit = TranscriptLimit;
            if (transcript.Length <= limit) return transcript;
            int head = limit / 3, tail = limit - head;
            return transcript.Substring(0, head) + "\n\n[… " + (transcript.Length - head - tail) +
                   " characters of the middle left out …]\n\n" + transcript.Substring(transcript.Length - tail);
        }

        /// <summary>Replaces messages [0, keepFrom) with an LLM written summary.</summary>
        private async Task CompactAsync(int keepFrom, CancellationToken ct)
        {
            int before = EstimateTokens();
            _ui.Notice(L.T("Compacting the conversation…"));
            Status(L.T("The model summarizes the earlier conversation"));
            var transcript = FitTranscript(RenderTranscript(_history.Take(keepFrom).Cast<JObject>().ToList()));
            var messages = new JArray
            {
                new JObject
                {
                    ["role"] = "system",
                    ["content"] = "You summarize a conversation between a user and an AI coding agent that works inside PL/SQL Developer " +
                                  "(Oracle). The summary replaces the conversation, so the agent must be able to continue seamlessly. Include: " +
                                  "the user's goals and requests, decisions and preferences, the database objects and files involved (exact names), " +
                                  "changes already made (editor edits, compiled objects, executed statements, backups) and their current state, " +
                                  "problems found, and open tasks / next steps. Keep exact identifiers; include code only when essential. " +
                                  "Write in the language of the user; at most about 600 words.",
                },
                new JObject { ["role"] = "user", ["content"] = "Conversation to summarize:\n\n" + transcript },
            };
            var cfg = Config.Clone();
            cfg.MaxTokens = Math.Min(Math.Max(cfg.MaxTokens, 1500), 4000);
            var turn = await _client.StreamChatAsync(cfg, messages, null, null, ct, onRetry: _ui.Notice).ConfigureAwait(false);
            var summary = (turn.Content ?? "").Trim();
            if (summary.Length == 0) throw new LlmException("Compaction failed: the model returned an empty summary.");

            var kept = _history.Skip(keepFrom).Select(m => m.DeepClone()).ToList();
            _requestCompactedAt = -1; // the positions change
            _history.Clear();
            _history.Add(new JObject { ["role"] = "user", ["content"] = SummaryPrefix + "\n\n" + summary });
            _history.Add(new JObject { ["role"] = "assistant", ["content"] = "Understood. I have the context of our earlier conversation and will continue from there." });
            foreach (var m in kept) _history.Add(m);
            int after = EstimateTokens();
            Log.Info($"Compacted conversation: ~{before} -> ~{after} tokens");
            _ui.Compacted(summary, before, after);
            _ui.ContextUsage(after, Config.ContextWindowTokens, true);
        }

        /// <summary>The instruction for <see cref="SuggestChatTitleAsync"/>.</summary>
        internal const string ChatTitlePrompt =
            "You name a chat between a user and PL/Pilot, an AI agent in PL/SQL Developer (Oracle), for the user's list of saved chats. " +
            "Reply with the name only: 3 to 7 words that say what the chat is about – what was asked or done – with the exact names of " +
            "the main database objects or files. Write it in the language of the user's request. No quotes, no Markdown, no final period.";

        /// <summary>
        /// A short name for the chat (0.16.0), written by the model from the chat's first request – <paramref name="material"/>:
        /// the request, the tools used, the answer. A call of its own outside the conversation (no tools, nothing shown, not
        /// counted as context); null when the model gave no usable name.
        /// </summary>
        public async Task<string> SuggestChatTitleAsync(string material, CancellationToken ct)
        {
            var messages = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = ChatTitlePrompt },
                new JObject { ["role"] = "user", ["content"] = material },
            };
            var cfg = Config.Clone();
            // a few words – the limit leaves a thinking model room for its thoughts
            cfg.MaxTokens = cfg.MaxTokens > 0 ? Math.Min(cfg.MaxTokens, 1500) : 1500;
            var turn = await _client.StreamChatAsync(cfg, messages, null, null, ct).ConfigureAwait(false);
            return ChatStore.CleanTitle(turn.Content, fromModel: true);
        }

        /// <summary>Steps (an answer of the model with its tool results) at the end of a request that stay when its earlier steps are compacted.</summary>
        internal const int KeepRecentSteps = 2;

        /// <summary>Fewest characters of earlier steps of a request that are worth summarizing (the summary itself has up to ~3,500).</summary>
        internal const int MinCompactChars = 8000;

        /// <summary>Line of the compacted-steps block that keeps the task list (read again by <see cref="RestoreTasksFromHistory"/>).</summary>
        internal const string CompactedTasksLabel = "Task list at that point:";

        /// <summary>Size of the conversation when the steps of the current request were last compacted (-1: not in this request).</summary>
        private int _requestCompactedAt = -1;

        /// <summary>
        /// Summarizes the earlier steps of the current request – everything after its user message except the last
        /// <see cref="KeepRecentSteps"/> steps – into a &lt;compacted_progress&gt; block at the end of that message (with the task
        /// list). A later compaction merges the earlier summary into the new one. The request text itself stays, so Retry and
        /// rewind still find it.
        /// </summary>
        private async Task CompactRequestAsync(int requestIndex, CancellationToken ct)
        {
            // not again right after the last one: if the request message and the recent steps alone are this large, another
            // summary every step would only cost a model turn each time
            if (_requestCompactedAt >= 0 && _history.Count - _requestCompactedAt < 6) return;
            // the kept part starts with an answer of the model, so every tool result stays together with its call
            int from = requestIndex + 1, tailStart = -1, steps = 0;
            for (int i = _history.Count - 1; i >= from; i--)
                if ((string)_history[i]["role"] == "assistant" && ++steps == KeepRecentSteps) { tailStart = i; break; }
            if (tailStart < 0 || tailStart - from < 3) return; // too little to gain
            // a summary has up to ~3,500 characters: steps smaller than about twice that are not worth one (seen with gemma4:12b
            // and a tiny window: four small look-ups were "compacted" into a summary larger than they were)
            if (CharCount(new JArray(_history.Skip(from).Take(tailStart - from))) < MinCompactChars) return;

            int before = EstimateTokens();
            _ui.Notice(L.T("Compacting the earlier steps of this request…"));
            Status(L.T("The model summarizes the earlier steps of this request"));
            var requestMessage = (JObject)_history[requestIndex];
            var oldContent = (string)requestMessage["content"] ?? "";
            var earlier = CompactedProgress.Match(oldContent);
            var request = StripInjectedBlocks(oldContent);
            if (request.Length > 6000) request = request.Substring(0, 6000) + " …";
            var transcript = FitTranscript(RenderTranscript(_history.Skip(from).Take(tailStart - from).Cast<JObject>().ToList()));
            var messages = new JArray
            {
                new JObject
                {
                    ["role"] = "system",
                    ["content"] = "You summarize the progress of an AI coding agent that works inside PL/SQL Developer (Oracle) on the user's CURRENT " +
                                  "request. The summary replaces the agent's earlier steps of this request, so the agent must be able to continue the work " +
                                  "seamlessly. Include: what was established (exact object names, columns, line numbers, values, error messages), every " +
                                  "change made (editor edits, compiled objects, executed statements, written files, backups) and whether it was verified, " +
                                  "what failed and why, the user's decisions (answers to questions, rejected changes with their feedback, messages the user " +
                                  "sent during the work) and what remains to be done. Keep exact identifiers; include code only when essential. Write in " +
                                  "English, at most about 500 words.",
                },
                new JObject
                {
                    ["role"] = "user",
                    ["content"] = "The user's request:\n" + request +
                                  (earlier.Success ? "\n\nSummary of even earlier steps of this request (merge it into your summary):\n" + earlier.Groups["text"].Value.Trim() : "") +
                                  "\n\nThe steps to summarize:\n\n" + transcript,
                },
            };
            var cfg = Config.Clone();
            cfg.MaxTokens = Math.Min(Math.Max(cfg.MaxTokens, 1500), 4000);
            var turn = await _client.StreamChatAsync(cfg, messages, null, null, ct, onRetry: _ui.Notice).ConfigureAwait(false);
            var summary = (turn.Content ?? "").Trim();
            if (summary.Length == 0) { Log.Warn("Compacting the steps of the request failed: empty summary"); return; }

            var block = "\n\n<compacted_progress>\n" + CompactedHeader + "\n" + summary +
                        (_tasks.Count > 0 ? "\n" + CompactedTasksLabel + " " + _tasks.ToString(Formatting.None) : "") + "\n</compacted_progress>";
            var newContent = (earlier.Success ? oldContent.Substring(0, earlier.Index) : oldContent.TrimEnd()) + block;
            requestMessage["content"] = newContent;
            for (int i = tailStart - 1; i >= from; i--) _history.RemoveAt(i);
            // rewinding with "edit the message" finds the request by its content
            foreach (var key in _checkpointMessages.Where(kv => kv.Value == oldContent).Select(kv => kv.Key).ToList()) _checkpointMessages[key] = newContent;
            _requestCompactedAt = _history.Count;
            int after = EstimateTokens();
            Log.Info($"Compacted the steps of the current request: ~{before} -> ~{after} tokens ({tailStart - from} messages)");
            _ui.Compacted(summary, before, after);
            _ui.ContextUsage(after, Config.ContextWindowTokens, true);
        }

        private const string CompactedHeader = "[Your earlier steps of this request were compacted to save context. Progress so far:]";

        /// <summary>The compacted-steps block at the end of a request's message.</summary>
        private static readonly Regex CompactedProgress = new Regex(
            @"\s*<compacted_progress>\s*(?:" + Regex.Escape(CompactedHeader) + @")?(?<text>[\s\S]*?)(?:\n" + Regex.Escape(CompactedTasksLabel) + @"[^\n]*)?\s*</compacted_progress>\s*$");

        private static string RenderTranscript(List<JObject> messages)
        {
            int toolLimit = messages.Sum(m => ((string)m["content"] ?? "").Length) > 150000 ? 400 : 1500;
            var sb = new StringBuilder();
            foreach (var m in messages)
            {
                var role = (string)m["role"];
                var content = (string)m["content"] ?? "";
                if (role == "tool")
                {
                    sb.Append("TOOL RESULT: ").Append(content.Length > toolLimit ? content.Substring(0, toolLimit) + " …" : content).Append("\n\n");
                    continue;
                }
                sb.Append(role == "user" ? "USER: " : "ASSISTANT: ").Append(content).Append('\n');
                if (m["tool_calls"] is JArray calls)
                {
                    foreach (var c in calls)
                    {
                        var args = (string)c["function"]?["arguments"] ?? "";
                        sb.Append("  [called ").Append((string)c["function"]?["name"]).Append(' ')
                          .Append(args.Length > 600 ? args.Substring(0, 600) + " …" : args).Append("]\n");
                    }
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>
        /// Over the budget, old tool outputs are shortened down to this share of it in one go. Changing an early message
        /// makes the LLM server process everything after it again (its prompt cache only reuses an unchanged
        /// beginning): shortening just below the budget would do that on almost every step, this only every few steps.
        /// </summary>
        internal const int ShortenToPercent = 70;

        /// <summary>System prompt + history; shortens old tool outputs when the conversation gets too large.</summary>
        private JArray BuildMessages()
        {
            long total = _history.Sum(m => ((string)m["content"] ?? "").Length + (m["tool_calls"]?.ToString().Length ?? 0));
            long budget = Config.ContextBudgetLimit;
            if (total > budget)
            {
                int protectedTail = 8;
                long target = budget * ShortenToPercent / 100;
                for (int i = 0; i < _history.Count - protectedTail && total > target; i++)
                {
                    var m = (JObject)_history[i];
                    // the arguments of older calls too: a whole package written with set_editor_text / write_file / compile_plsql
                    if (m["tool_calls"] is JArray calls)
                    {
                        long was = calls.ToString().Length;
                        foreach (var c in calls.OfType<JObject>())
                            if (c["function"] is JObject fn && (string)fn["arguments"] is string a && a.Length > 2000 && ShortenArguments(a) is string shorter)
                                fn["arguments"] = shorter;
                        total -= was - calls.ToString().Length;
                        continue;
                    }
                    if ((string)m["role"] != "tool") continue;
                    var content = (string)m["content"] ?? "";
                    if (content.Length <= 600) continue;
                    var shortened = content.Substring(0, 400) + "\n... [older tool output removed to save context; call the tool again if needed]";
                    total -= content.Length - shortened.Length;
                    m["content"] = shortened;
                }
            }

            // may run on the UI thread (token estimate): never reads the database here
            var messages = new JArray { new JObject { ["role"] = "system", ["content"] = _systemPrompt ?? SystemPrompt.Build(Config, Config.HasWorkspace, Database(load: false), _mcp.PromptSection, cachedSkills: true) } };
            foreach (var m in _history) messages.Add(m.DeepClone());
            return messages;
        }

        /// <summary>
        /// Tool call arguments with their long texts shortened (still valid JSON, so the server accepts the conversation);
        /// null if they are no JSON object or nothing is long.
        /// </summary>
        internal static string ShortenArguments(string arguments)
        {
            JObject args;
            try { args = JObject.Parse(arguments); }
            catch (JsonException) { return null; }
            bool changed = false;
            foreach (var p in args.Properties().ToList())
            {
                if (p.Value.Type != JTokenType.String) continue;
                var s = (string)p.Value;
                if (s.Length <= 600) continue;
                p.Value = s.Substring(0, 300) + $" … [{s.Length} characters, shortened to save context]";
                changed = true;
            }
            return changed ? args.ToString(Formatting.None) : null;
        }

        private int LastUserIndex()
        {
            for (int i = _history.Count - 1; i >= 0; i--)
            {
                if ((string)_history[i]["role"] != "user") continue;
                var c = (string)_history[i]["content"] ?? "";
                // self-prompts and notes of the plug-in (a tool call to repeat, a mode switch) are not user requests, and
                // messages queued during a request belong to that request
                if (c.StartsWith(AutoContinuePrefix) || c.StartsWith(QueuedPrefix) || c.StartsWith(NotePrefix)) continue;
                return c.StartsWith(SummaryPrefix) ? -1 : i;
            }
            return -1;
        }

        /// <summary>The user's own text of a stored user message (without context block and attachments).</summary>
        private static string StripInjectedBlocks(string content)
        {
            var s = Regex.Replace(content ?? "", @"^<ide_context>[\s\S]*?</ide_context>\s*", "");
            s = CompactedProgress.Replace(s, "");
            s = Regex.Replace(s, @"\s*<attachments>[\s\S]*</attachments>\s*$", "");
            return s;
        }

        /// <summary>After a cancel/error every tool_call must still get a tool response, or the next request is invalid.</summary>
        private void CloseDanglingToolCalls(string text)
        {
            for (int i = _history.Count - 1; i >= 0; i--)
            {
                var m = (JObject)_history[i];
                if ((string)m["role"] != "assistant") continue;
                if (!(m["tool_calls"] is JArray calls)) return;
                var answered = new HashSet<string>(_history.Skip(i + 1).Where(x => (string)x["role"] == "tool").Select(x => (string)x["tool_call_id"]));
                foreach (var c in calls)
                {
                    var id = (string)c["id"];
                    if (!answered.Contains(id)) _history.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = text });
                }
                return;
            }
        }

        public void Dispose()
        {
            Cancel();
            _client.Dispose();
            Mcp.Dispose();
        }

        private sealed class Sink : IStreamSink
        {
            private readonly IAgentUi _ui;
            private readonly string _id;
            private readonly Func<string> _editorWindow;
            private int _lastIndex = -1, _lastTick;
            private string _lastTarget;

            /// <param name="editorWindow">Name of the request's editor window for the user (null: not bound yet).</param>
            public Sink(IAgentUi ui, string id, Func<string> editorWindow = null) { _ui = ui; _id = id; _editorWindow = editorWindow; }
            public void OnContent(string delta) => _ui.AssistantDelta(_id, delta);
            public void OnReasoning(string delta) => _ui.ReasoningDelta(_id, delta);
            public void OnToolCallStarted(int index, string name) { }

            /// <summary>Where the call writes to and how much is written so far – a few times per second, and when the target becomes known.</summary>
            public void OnToolCallArguments(int index, string name, string arguments)
            {
                int now = Environment.TickCount, chars = arguments?.Length ?? 0;
                bool sameCall = index == _lastIndex, due = !sameCall || unchecked(now - _lastTick) >= 300;
                // once known, the target stays (a large argument is not scanned again for every chunk)
                string target = sameCall ? _lastTarget : null;
                if (target == null && (due || chars < 4096))
                {
                    try { target = WriteTargets.FromPartialArguments(name, arguments, _editorWindow?.Invoke()); }
                    catch { target = null; }
                }
                if (!due && target == _lastTarget) return;
                _lastIndex = index;
                _lastTarget = target;
                _lastTick = now;
                _ui.ToolCallWriting(_id, name, target, chars);
            }
        }
    }
}
