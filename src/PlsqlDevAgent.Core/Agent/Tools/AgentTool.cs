using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Ide;

namespace PlsqlDevAgent.Agent.Tools
{
    public abstract class AgentTool
    {
        public abstract string Name { get; }
        public abstract string Description { get; }
        public abstract JObject Parameters { get; }

        /// <summary>Changes something (editor, database, files). Hidden in read-only mode.</summary>
        public virtual bool Mutating => false;

        /// <summary>
        /// Runs statements that change the database (DDL, DML, compiles). Not offered while the agent has no database session
        /// of its own (it would share the user's transaction), see <see cref="GuardState.SharedSession"/>.
        /// </summary>
        public virtual bool ChangesDatabase => false;

        /// <summary>Only offered when a workspace folder is configured.</summary>
        public virtual bool NeedsWorkspace => false;

        /// <summary>One line shown in the chat for this call.</summary>
        public virtual string Summarize(JObject args) => "";

        /// <summary>Most characters of this tool's result in the conversation (longer results are cut).</summary>
        public virtual int OutputLimit(AgentConfig cfg) => cfg.ToolOutputLimit;

        public abstract Task<string> ExecuteAsync(JObject args, ToolContext ctx);

        public JObject ToOpenAiTool() => new JObject
        {
            ["type"] = "function",
            ["function"] = new JObject
            {
                ["name"] = Name,
                ["description"] = Description,
                ["parameters"] = Parameters,
            },
        };

        // ---- schema helpers ----

        protected static JObject Schema(params Param[] ps)
        {
            var props = new JObject();
            var required = new JArray();
            foreach (var p in ps)
            {
                var prop = new JObject { ["type"] = p.Type, ["description"] = p.Description };
                if (p.Enum != null) prop["enum"] = new JArray(p.Enum);
                props[p.Name] = prop;
                if (p.Required) required.Add(p.Name);
            }
            var schema = new JObject { ["type"] = "object", ["properties"] = props };
            if (required.Count > 0) schema["required"] = required;
            return schema;
        }

        protected sealed class Param
        {
            public string Name, Type, Description;
            public bool Required;
            public string[] Enum;
        }

        protected static Param Req(string name, string type, string description, params string[] enumValues) =>
            new Param { Name = name, Type = type, Description = description, Required = true, Enum = enumValues.Length > 0 ? enumValues : null };

        protected static Param Opt(string name, string type, string description, params string[] enumValues) =>
            new Param { Name = name, Type = type, Description = description, Required = false, Enum = enumValues.Length > 0 ? enumValues : null };

        // ---- argument helpers ----

        protected static string Str(JObject args, string name, string def = null)
        {
            var t = args?[name];
            if (t == null || t.Type == JTokenType.Null) return def;
            return t.Type == JTokenType.String ? (string)t : t.ToString();
        }

        protected static string ReqStr(JObject args, string name)
        {
            var v = Str(args, name);
            if (v == null) throw new ToolArgumentException($"Missing required argument '{name}'.");
            return v;
        }

        protected static int Int(JObject args, string name, int def)
        {
            var t = args?[name];
            if (t == null || t.Type == JTokenType.Null) return def;
            return int.TryParse(t.ToString(), out var v) ? v : def;
        }

        protected static bool Bool(JObject args, string name, bool def)
        {
            var t = args?[name];
            if (t == null || t.Type == JTokenType.Null) return def;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            return bool.TryParse(t.ToString(), out var v) ? v : def;
        }
    }

    public sealed class ToolContext
    {
        private IIde _ide;
        private DbaViewsIde _dbaIde;
        private SerialSqlIde _serialIde;

        /// <summary>
        /// The IDE for tools. With the setting "Use DBA views" its queries read the DBA_ dictionary views instead of
        /// the ALL_ views (this covers the plug-in's own lookups and the model's queries alike); with "No parallel
        /// execution" every query and DML statement runs serially (NO_PARALLEL, PARALLEL hints removed).
        /// </summary>
        public IIde Ide
        {
            get
            {
                if (_ide == null || Config == null) return _ide;
                var ide = _ide;
                if (Config.UseDbaViews)
                {
                    if (_dbaIde == null || !_dbaIde.Wraps(ide)) _dbaIde = new DbaViewsIde(ide);
                    ide = _dbaIde;
                }
                if (Config.DisableParallel)
                {
                    if (_serialIde == null || !_serialIde.Wraps(ide)) _serialIde = new SerialSqlIde(ide);
                    ide = _serialIde;
                }
                return ide;
            }
            set => _ide = value;
        }

        /// <summary>The DBA views decorator of <see cref="Ide"/> (setting "Use DBA views"), or null.</summary>
        internal DbaViewsIde DbaViewsIde
        {
            get
            {
                var _ = Ide; // creates it when needed
                return Config != null && Config.UseDbaViews ? _dbaIde : null;
            }
        }

        /// <summary>
        /// Setting "No parallel execution": the statement as the agent runs it (NO_PARALLEL, without PARALLEL hints). For SQL
        /// that tools embed in PL/SQL blocks or EXPLAIN PLAN, which the decorator does not rewrite.
        /// </summary>
        public string Serial(string sql) => Config != null && Config.DisableParallel ? SerialSql.Rewrite(sql) : sql;

        public AgentConfig Config;
        public CancellationToken Cancellation;
        public Func<ApprovalRequest, Task<ApprovalResult>> RequestApproval;

        /// <summary>
        /// Shows a change that runs without asking (true: because of a setting "Auto Approve …"), so the user still sees
        /// what each step changes; null: not shown (helper agents, self-tests).
        /// </summary>
        public Action<ApprovalRequest, bool> ShowApprovedAutomatically;

        /// <summary>Timeout of the current tool call in seconds (<see cref="ToolTimeouts"/>); 0: none.</summary>
        public int TimeoutSeconds;

        /// <summary>Extra information for the chat UI about the current tool call (undo id, backups); set by tools.</summary>
        public JObject UiMeta;

        /// <summary>Current production guard state (null = no guard, e.g. in tests).</summary>
        public Func<GuardState> Guard;

        /// <summary>
        /// The agent runs in plan mode: nothing may be changed, not even temporarily. Shared with the copies of the tool calls
        /// (<see cref="ForCall"/>), so a switch of the user during the request reaches calls that are already running.
        /// </summary>
        public bool PlanMode
        {
            get => _planMode.Value;
            set => _planMode.Value = value;
        }

        private sealed class PlanModeHolder { public volatile bool Value; }
        private PlanModeHolder _planMode = new PlanModeHolder();

        /// <summary>
        /// Why a statement that changes data must not run now (plan mode, read-only or protected connection);
        /// null if it may run (with the user's approval).
        /// </summary>
        public string ChangeBlockedReason()
        {
            if (PlanMode) return "the agent is in PLAN MODE";
            var guard = Guard?.Invoke();
            return guard != null && guard.ReadOnly ? "the agent is " + guard.Describe() : null;
        }

        /// <summary>
        /// Like <see cref="ChangeBlockedReason"/> for statements in the database (also temporary ones that are rolled back):
        /// also refused while the agent shares the user's session, where a rollback would undo the user's own changes.
        /// </summary>
        public string DatabaseChangeBlockedReason()
        {
            if (PlanMode) return "the agent is in PLAN MODE";
            var guard = Guard?.Invoke();
            return guard != null && (guard.ReadOnly || guard.DatabaseChangesOff) ? "the agent is " + guard.Describe() : null;
        }

        /// <summary>Stores the agent's task list (update_tasks).</summary>
        public Action<JArray> SetTasks;

        /// <summary>Runs a helper agent with a fresh context and returns its report (run_subtask).</summary>
        public Func<string, Task<string>> RunSubtask;

        /// <summary>Shows a progress line under the tool call in the chat (e.g. messages of a slow MCP server); may be null.</summary>
        public Action<string> Progress;

        /// <summary>The MCP servers of the session (resources for @server:… mentions); may be null.</summary>
        public PlsqlDevAgent.Agent.Mcp.McpManager Mcp;

        /// <summary>Tool call this context belongs to (see <see cref="ForCall"/>).</summary>
        public string CallId;

        /// <summary>Records a change for rewinding (null: not recorded, e.g. actions of the user or helper agents).</summary>
        public Action<ChangeRecord> RecordChange;

        /// <summary>Remembers a change of this tool call so the user can rewind it.</summary>
        public void Changed(ChangeRecord change)
        {
            if (RecordChange == null) return;
            change.CallId = CallId;
            RecordChange(change);
            if (change.Kind != ChangeRecord.NotUndoable) AddUiMeta("rewind", true);
        }

        /// <summary>"USER@DB" of the agent's connection (key for backups).</summary>
        public string ConnectionLabel
        {
            get
            {
                var c = Ide.GetContext();
                return c.Connected ? $"{c.User}@{c.Database}".ToUpperInvariant() : "";
            }
        }

        public void AddUiMeta(string key, JToken value)
        {
            if (UiMeta == null) UiMeta = new JObject();
            if (UiMeta[key] is JArray arr && value is JObject) arr.Add(value);
            else UiMeta[key] = value is JObject ? new JArray(value) : value;
        }

        /// <summary>
        /// Shared by the copies made with <see cref="ForCall"/> and <see cref="ForHelper"/>, which may run in parallel
        /// (helper agents): lock-free, a reset only means that the next reader asks the database again.
        /// </summary>
        private sealed class SchemaCache
        {
            public volatile string Value;
            public int SessionChanges;
        }
        private SchemaCache _schema = new SchemaCache();

        /// <summary>Current schema of the agent's database session (remembered until reset).</summary>
        public string CurrentSchema
        {
            get
            {
                var cached = _schema.Value;
                if (cached != null) return cached;
                cached = QueryCurrentSchema() ?? (Ide.GetContext().User ?? "").ToUpperInvariant();
                _schema.Value = cached;
                return cached;
            }
        }

        /// <summary>The current schema read from the session now (not remembered); null if it cannot be read.</summary>
        public string QueryCurrentSchema()
        {
            try
            {
                var r = Ide.Query("select sys_context('USERENV','CURRENT_SCHEMA') from dual", 1);
                return r.Rows.Count > 0 && !string.IsNullOrEmpty(r.Rows[0][0]) ? r.Rows[0][0] : null;
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        /// <summary>Forgets the remembered schema: the next <see cref="CurrentSchema"/> reads it from the session.</summary>
        public void ResetSchemaCache() => _schema.Value = null;

        /// <summary>
        /// A statement may have changed the state of the session (ALTER SESSION, SET ROLE, a PL/SQL block, CALL, a
        /// query with PL/SQL): the schema is read again, and the change is counted, so that the agent session switches
        /// back to the user's schema at the end of the run (<see cref="SessionChanges"/>).
        /// </summary>
        public void SessionMayHaveChanged()
        {
            Interlocked.Increment(ref _schema.SessionChanges);
            ResetSchemaCache();
        }

        /// <summary>How often <see cref="SessionMayHaveChanged"/> was called (in this context and its copies).</summary>
        public int SessionChanges => Volatile.Read(ref _schema.SessionChanges);

        /// <summary>Queries that are running right now, shared by this context and its copies (see <see cref="SharedQuery"/>).</summary>
        private System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<QueryResult>> _running =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<QueryResult>>();

        /// <summary>
        /// Runs a read-only query. If exactly the same query is already running or waiting in the agent's session for a
        /// parallel tool call (helper agents), it is not run a second time: both get that result, which is as current as
        /// the second run would be. Nothing is kept after the query has finished.
        /// </summary>
        public QueryResult SharedQuery(string sql, int maxRows, out bool shared)
        {
            var key = maxRows + "|" + sql;
            var mine = new Lazy<QueryResult>(() => Ide.Query(sql, maxRows), LazyThreadSafetyMode.ExecutionAndPublication);
            var entry = _running.GetOrAdd(key, mine);
            shared = !ReferenceEquals(entry, mine);
            try { return entry.Value; }
            finally
            {
                // only the caller that ran the query removes it (a later identical query runs again)
                if (!shared) ((ICollection<KeyValuePair<string, Lazy<QueryResult>>>)_running).Remove(new KeyValuePair<string, Lazy<QueryResult>>(key, mine));
            }
        }

        /// <summary>Exactly this query is running or waiting right now (for a parallel tool call).</summary>
        public bool IsQueryRunning(string sql, int maxRows) => _running.ContainsKey(maxRows + "|" + sql);

        /// <summary>The context of a helper agent (run_subtask): it cannot ask the user.</summary>
        public bool IsHelper;

        /// <summary>
        /// Where the user wants changes of objects that also have local source files: "database", "local", "both" or null
        /// (not asked yet in this chat). Shared by the copies of the context.
        /// </summary>
        public sealed class ChangeTargetHolder { public volatile string Value; }
        public ChangeTargetHolder ChangeTarget;

        /// <summary>Asks the user a question with answer buttons (ask_user); null where nobody can answer (helper agents).</summary>
        public Func<string, string[], Task<string>> AskUser;

        /// <summary>The user excluded this window from the chat (crossed out above the input); null: nothing is excluded.</summary>
        public Func<IdeContext, bool> WindowExcluded;

        /// <summary>The editor window of the current request; shared by the copies of the context (see <see cref="EditorWindow"/>).</summary>
        public sealed class EditorWindowHolder { public volatile EditorTarget Value; }
        public EditorWindowHolder EditorBinding;

        /// <summary>
        /// The editor window this request works on: the window that was active when the user sent it, or the one the agent
        /// opened since. The editor tools use it even when the user activates another window meanwhile. If no editor
        /// window was active at the start, the first editor tool binds the window that is active then.
        /// Null: no binding (e.g. tests without a session) – the tools then use the active window.
        /// </summary>
        public EditorTarget EditorWindow
        {
            get
            {
                var holder = EditorBinding;
                if (holder == null) return null;
                var bound = holder.Value;
                if (bound != null) return bound;
                bound = EditorTarget.From(Ide.GetContext());
                if (bound != null) holder.Value = bound;
                return bound;
            }
        }

        /// <summary>The editor tools work on this window from now on (e.g. a window the agent just opened).</summary>
        public void BindEditorWindow(IdeContext window)
        {
            if (EditorBinding != null) EditorBinding.Value = EditorTarget.From(window);
        }

        /// <summary>State of <see cref="EditorWindow"/> (throws <see cref="IdeException"/> if the user closed it).</summary>
        public IdeContext EditorContext(out EditorTarget window)
        {
            window = EditorWindow;
            return Ide.GetWindowContext(window);
        }

        /// <summary>
        /// Why the active editor window must not be read or changed now (the user excluded it from the chat), or null.
        /// Checked by the tools that read or change the active window.
        /// </summary>
        public string ExcludedWindowMessage(IdeContext c)
        {
            if (WindowExcluded == null || c == null || !WindowExcluded(c)) return null;
            return $"Not done: the user has excluded the active window ({c.WindowLabel}) from the chat, so it is not part of this " +
                   "request – do not read or change it. Work with the objects of the request instead (get_object_source, explore_objects). " +
                   "If you really need this window, ask the user to include it again (click its name above the chat input).";
        }

        /// <summary>Most characters of an object dossier in this context (null: <see cref="AgentConfig.ExploreOutputLimit"/>).</summary>
        public int? DossierCharsOverride;

        /// <summary>Most characters of an object dossier (explore_objects, @mentions).</summary>
        public int DossierLimit => DossierCharsOverride ?? Config.ExploreOutputLimit;

        /// <summary>
        /// A copy for one tool call with its own <see cref="UiMeta"/> (tool calls may run in parallel, e.g. helper
        /// agents); the schema cache is shared.
        /// </summary>
        public ToolContext ForCall(string callId)
        {
            var copy = (ToolContext)MemberwiseClone();
            copy.UiMeta = null;
            copy.CallId = callId;
            return copy;
        }

        /// <summary>
        /// A context for a helper agent (run_subtask): its own approvals, nothing recorded for rewinding, no task list
        /// and no further helpers. It shares the schema cache, so helpers that run in parallel do not each ask the
        /// database (their statements queue up in the one agent session), and it keeps plan mode and the guard.
        /// </summary>
        public ToolContext ForHelper(CancellationToken ct, Func<ApprovalRequest, Task<ApprovalResult>> requestApproval)
        {
            var copy = ForCall(CallId);
            copy.Cancellation = ct;
            copy.RequestApproval = requestApproval;
            copy.RecordChange = null;
            copy.SetTasks = null;
            copy.RunSubtask = null;
            copy.AskUser = null;
            copy.ShowApprovedAutomatically = null;
            copy.IsHelper = true;
            return copy;
        }

        /// <summary>Why the change of the current call is needed (the model's <see cref="Tools.ChangeReason"/>), or null.</summary>
        public string ChangeReason;

        public Task<ApprovalResult> ApproveAsync(ApprovalRequest request)
        {
            if (request.Reason == null) request.Reason = ChangeReason;
            return RequestApproval(request);
        }

        /// <summary>
        /// Asks the user, or, when a setting approves this kind of change without asking (<paramref name="bySetting"/>),
        /// only shows it (diff or statement, no buttons) and goes on.
        /// </summary>
        public Task<ApprovalResult> ApproveAsync(ApprovalRequest request, bool bySetting)
        {
            if (request.Reason == null) request.Reason = ChangeReason;
            if (!bySetting) return RequestApproval(request);
            ShowApprovedAutomatically?.Invoke(request, true);
            return Task.FromResult(ApprovalResult.Yes());
        }
    }

    public sealed class ApprovalRequest
    {
        /// <summary>
        /// What "Always Allow" covers for the rest of the chat: "editor", "file", "test", "mcp:server:tool", and for SQL a
        /// scope of the statement – "sql:compile:SCOTT.EMP_API", "sql:dml:EMP", "sql:ddl:EMP", "sql:plsql" (see
        /// <see cref="SqlUtil.ApprovalScope"/>); "…-destructive" always asks. The auto-approve settings go by the kind.
        /// </summary>
        public string Category;
        public string Title;
        /// <summary>Why the change is needed, in the model's words (shown above the change), or null.</summary>
        public string Reason;
        /// <summary>Main content shown to the user (SQL statement, file content…).</summary>
        public string Detail;
        public string DetailLanguage = "sql";
        /// <summary>Unified diff, if this is a modification.</summary>
        public string Diff;
        /// <summary>Optional texts for PL/SQL Developer's own difference viewer.</summary>
        public string DiffLeftCaption, DiffLeftText, DiffRightCaption, DiffRightText;
        /// <summary>Extra warning (e.g. destructive statement).</summary>
        public string Warning;
        /// <summary>Never approved automatically: not by "Always allow" for the chat and not by the auto-approve settings.</summary>
        public bool AlwaysAsk;
    }

    public sealed class ApprovalResult
    {
        public bool Approved;
        public bool AlwaysForSession;
        public string Feedback;
        /// <summary>Not rejected by the user, but withdrawn by PL/Pilot (connection changed, plan mode, read-only now): why.</summary>
        public string NotExecutedReason;

        public static ApprovalResult Yes() => new ApprovalResult { Approved = true };

        public static ApprovalResult NotExecuted(string reason) => new ApprovalResult { Approved = false, NotExecutedReason = reason };

        public string RejectionMessage =>
            NotExecutedReason != null ? "Not executed: " + NotExecutedReason :
            "The user REJECTED this action, it was not executed." +
            (string.IsNullOrWhiteSpace(Feedback) ? " Ask the user how to proceed if unclear." : " User feedback: " + Feedback);
    }

    public sealed class ToolArgumentException : Exception
    {
        public ToolArgumentException(string message) : base(message) { }
    }

    /// <summary>
    /// Why a change is needed, in the model's words: every built-in tool that changes something takes <c>reason</c>, and
    /// the approval card shows it above the diff or statement – the user sees why, not only what (MCP tools keep their own
    /// schema: a server's tool may have a parameter of that name).
    /// </summary>
    public static class ChangeReason
    {
        public const string ParameterName = "reason";

        /// <summary>Longest reason shown (a model that writes its whole plan there is cut).</summary>
        public const int MaxLength = 400;

        public static bool Applies(AgentTool tool) => tool != null && tool.Mutating && !(tool is Mcp.McpTool);

        public static JObject Schema() => new JObject
        {
            ["type"] = "string",
            ["description"] = "Why this change is needed – one short sentence in the user's language, shown to the user on the approval card " +
                              "(e.g. \"The loop reads every column of EMP but only prints ENAME.\").",
        };

        /// <summary>The reason given with the call (execute_sql's older parameter "purpose" counts as well), or null.</summary>
        public static string From(JObject args)
        {
            var t = args?[ParameterName];
            var text = t == null || t.Type == JTokenType.Null ? null : t.Type == JTokenType.String ? (string)t : t.ToString();
            if (string.IsNullOrWhiteSpace(text)) text = args?["purpose"]?.Type == JTokenType.String ? (string)args["purpose"] : null;
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            return text.Length > MaxLength ? text.Substring(0, MaxLength).TrimEnd() + " …" : text;
        }
    }

    public static class ToolRegistry
    {
        public static List<AgentTool> All() => new List<AgentTool>
        {
            // planning
            new UpdateTasksTool(),
            new RunSubtaskTool(),
            new AskUserTool(),
            new LoadSkillTool(),
            new SaveMemoryTool(),
            new ReadMemoryTool(),
            // IDE
            new GetIdeContextTool(),
            new GetEditorTextTool(),
            new GetSelectedTextTool(),
            new EditEditorTool(),
            new SetEditorTextTool(),
            new OpenNewWindowTool(),
            new OpenObjectTool(),
            // Database (read)
            new RunQueryTool(),
            new ListObjectsTool(),
            new ExploreObjectsTool(),
            new DescribeObjectTool(),
            new GetObjectSourceTool(),
            new SearchSourceTool(),
            new GetCompileErrorsTool(),
            new ExplainPlanTool(),
            new MeasureSqlTool(),
            new FindDependenciesTool(),
            new ResolveErrorStackTool(),
            new GetResultGridTool(),
            new ListBackupsTool(),
            // Database (write)
            new CompilePlsqlTool(),
            new EditObjectSourceTool(),
            new ExecuteSqlTool(),
            new RecompileInvalidTool(),
            new RunUnitTestsTool(),
            new RestoreBackupTool(),
            // Files
            new ListFilesTool(),
            new FindObjectFilesTool(),
            new ReadFileTool(),
            new SearchFilesTool(),
            new WriteFileTool(),
            new EditFileTool(),
            new OpenFileInIdeTool(),
        };
    }
}
