using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Agent.Mcp;

namespace PlsqlDevAgent.Agent
{
    /// <summary>
    /// User settings, stored in %APPDATA%\PlsqlDevAgent\config.json.
    /// The API key is encrypted with Windows DPAPI (current user).
    /// Three layers: the built-in defaults, the team settings (settings.json next to the plug-in, e.g. an exported
    /// configuration the team shipped with the plug-in) and the user's own changes. config.json stores only the values
    /// that differ from the first two layers, so the user follows a changed team setting unless they changed it themselves.
    /// </summary>
    public sealed class AgentConfig
    {
        // ---- LLM endpoint ----
        /// <summary>OpenAI compatible base URL, e.g. http://llm-server:8000/v1 (".../chat/completions" is accepted too).</summary>
        public string BaseUrl { get; set; } = "http://localhost:8000/v1";
        [JsonIgnore] public string ApiKey { get; set; } = "";
        public string Model { get; set; } = ""; // chosen after "Test" in the settings
        public double Temperature { get; set; } = 0.2;
        public int MaxTokens { get; set; } = 8192;
        public int RequestTimeoutSeconds { get; set; } = 600;
        public bool UseSystemProxy { get; set; } = true;
        /// <summary>
        /// HTTPS certificates to trust although Windows does not (e.g. the company CA is not installed on this PC):
        /// SHA-1 or SHA-256 thumbprints of the server certificate or of a CA certificate in its chain, separated by ;.
        /// </summary>
        public string TrustedCertificates { get; set; } = "";
        /// <summary>Extra JSON merged into every request body (e.g. {"top_p":0.95} or server specific options).</summary>
        public string ExtraBodyJson { get; set; } = "";

        // ---- agent behaviour ----
        public int MaxSteps { get; set; } = 40;
        /// <summary>Prompt the agent to go on when it stops with open tasks, hits MaxSteps or is cut off.</summary>
        public bool AutoContinue { get; set; } = true;
        /// <summary>
        /// Stop continuing automatically after <see cref="MaxAutoContinues"/> times per request. Off by default (the user's
        /// choice): the user watches the agent and stops it; a nudge still needs progress since the previous one.
        /// </summary>
        public bool LimitAutoContinues { get; set; } = false;
        public int MaxAutoContinues { get; set; } = 5;
        /// <summary>Model turns a helper agent (run_subtask) may use.</summary>
        public int SubtaskMaxSteps { get; set; } = 15;
        /// <summary>Model for helper agents, e.g. a smaller, faster one; empty = the main model.</summary>
        public string SubtaskModel { get; set; } = "";
        /// <summary>
        /// Explain as it works: the agent adds short "Why" notes to its non-obvious decisions and ends with what is worth
        /// knowing about Oracle from the task – for developers who want to understand the changes, not only get them.
        /// </summary>
        public bool ExplainChanges { get; set; } = false;
        public int MaxQueryRows { get; set; } = 200;
        /// <summary>Compile with PLSQL_WARNINGS enabled and report the warnings to the model (the unit keeps that setting).</summary>
        public bool CompilerWarnings { get; set; } = true;
        /// <summary>
        /// Typing @ in the chat input looks up matching database objects (two small queries per pause in typing). Off: no
        /// database queries while typing; @NAME still attaches the object when the message is sent.
        /// </summary>
        public bool MentionSuggestions { get; set; } = true;
        /// <summary>
        /// Before a query of the model runs, Oracle estimates its runtime (EXPLAIN PLAN, not executed); at or above this
        /// many seconds the user is asked first, because a running statement cannot be stopped. 0 = never ask.
        /// </summary>
        public int ConfirmSlowQuerySeconds { get; set; } = 60;
        /// <summary>
        /// How long the agent waits for one tool call (query, statement, compile, search, helper) when the model does not set
        /// timeout_seconds itself (see Agent/Tools/ToolTimeouts.cs). Waiting for the user's approval does not count.
        /// </summary>
        public int ToolTimeoutSeconds { get; set; } = 60;
        /// <summary>The longest timeout_seconds the model may choose for one tool call.</summary>
        public int MaxToolTimeoutSeconds { get; set; } = 1800;
        public int MaxToolOutputChars { get; set; } = 40000;
        /// <summary>Rough size budget of the conversation; older tool outputs are shortened above it.</summary>
        public int ContextBudgetChars { get; set; } = 300000;
        /// <summary>
        /// The size limits grow with the model's context window (<see cref="ToolOutputLimit"/>, <see cref="ContextBudgetLimit"/>,
        /// <see cref="ExploreOutputLimit"/>); the configured values are the minimum. Off: exactly the configured values.
        /// </summary>
        public bool ScaleWithContextWindow { get; set; } = true;
        /// <summary>Most characters of one object dossier (explore_objects, @mentions); 0 = automatic from the context window.</summary>
        public int ExploreMaxChars { get; set; } = 0;
        public string ExtraInstructions { get; set; } = "";
        /// <summary>Replaces the built-in base system prompt (role, way of working, answer style); empty = default.</summary>
        public string SystemPromptOverride { get; set; } = "";
        /// <summary>Markdown file or folder with company rules / conventions (may be a network share, %VARS% allowed).</summary>
        public string CompanyRulesPath { get; set; } = "";
        /// <summary>Add the company rules to the system prompt (off: none at all, also not those of the plug-in's rules folder).</summary>
        public bool CompanyRulesEnabled { get; set; } = true;
        /// <summary>Offer skills to the agent (see <see cref="SkillsLoader"/>).</summary>
        public bool SkillsEnabled { get; set; } = true;
        /// <summary>Further skill folders (e.g. a network share) and http(s) URLs of skills on a web server, separated by ; (%VARIABLES% allowed).</summary>
        public string SkillsPath { get; set; } = "";
        /// <summary>Send the Windows login (NTLM/Kerberos) to the web servers of skill URLs (only for servers that require it).</summary>
        public bool SkillsWindowsLogin { get; set; } = false;
        /// <summary>Names of the skills the user switched off.</summary>
        public List<string> DisabledSkills { get; set; } = new List<string>();
        public string WorkspaceDir { get; set; } = "";
        /// <summary>Own quick commands, one per line: "/name = prompt" ($ARGUMENTS = text after the command).</summary>
        public string CustomCommands { get; set; } = "";
        /// <summary>
        /// External tools: the user's own MCP servers reached over HTTP, and the user's settings for servers of the team
        /// configuration (entries with Team = true).
        /// </summary>
        public List<McpServerConfig> McpServers { get; set; } = new List<McpServerConfig>();
        /// <summary>Team MCP configuration: an mcp.json file or a folder containing one (e.g. a network share, %VARIABLES% allowed).</summary>
        public string McpConfigPath { get; set; } = "";
        /// <summary>Context window of the model in tokens (for the meter and automatic compaction).</summary>
        public int ContextWindowTokens { get; set; } = 131072;
        /// <summary>Ask the server for the model's context window (Test, model change, first answer) and set ContextWindowTokens.</summary>
        public bool DetectContextWindow { get; set; } = true;
        /// <summary>Changed for this session only (test hook): never written to config.json.</summary>
        [JsonIgnore] public bool SessionOnly { get; set; }
        /// <summary>Summarize older messages when the conversation exceeds this share of the context window (0 = never).</summary>
        public int CompactAtPercent { get; set; } = 80;
        /// <summary>Ask the server for token usage in streaming responses (stream_options.include_usage).</summary>
        public bool RequestUsage { get; set; } = true;

        // ---- safety ----
        public bool ReadOnlyMode { get; set; } = false;
        /// <summary>Connections matching one of these wildcard patterns (user@db or db; separated by ; or new lines) are read-only for the agent.</summary>
        public string ProtectedConnections { get; set; } = "*PROD*;*PRD*";
        /// <summary>Save the current database source before the agent replaces or drops a PL/SQL unit or view.</summary>
        public bool BackupBeforeChanges { get; set; } = true;
        public bool SeparateSession { get; set; } = true;
        /// <summary>
        /// Without a session of its own (PL/SQL Developer's single session mode, or SeparateSession off) the agent does not
        /// change the database: its DDL would commit the user's open transaction. True allows it anyway.
        /// </summary>
        public bool AllowChangesInMainSession { get; set; } = false;
        /// <summary>Queries use the DBA_ data dictionary views instead of ALL_ (company policy of some DBA teams).</summary>
        public bool UseDbaViews { get; set; } = false;
        /// <summary>
        /// The agent's SQL runs serially: its own session gets ALTER SESSION DISABLE PARALLEL QUERY/DML/DDL, its
        /// statements a NO_PARALLEL hint (DBA policy for development databases with few CPU cores).
        /// </summary>
        public bool DisableParallel { get; set; } = true;
        public bool AutoApproveEditorEdits { get; set; } = false;
        public bool AutoApproveSql { get; set; } = false;
        public bool AutoApproveFileWrites { get; set; } = false;

        // ---- local data (privacy / GDPR) ----
        /// <summary>Save chats and the prompt history on this PC. Off: nothing is written; saved chats and prompts are deleted.</summary>
        public bool SaveChatHistory { get; set; } = true;
        /// <summary>"noResults": saved chats leave out tool results and attached contents; "full": everything.</summary>
        public string ChatHistoryContent { get; set; } = "noResults";
        /// <summary>Saved chats and prompt history entries older than this are deleted (0 = keep).</summary>
        public int ChatRetentionDays { get; set; } = 30;
        /// <summary>Source backups older than this are deleted (0 = keep).</summary>
        public int BackupRetentionDays { get; set; } = 90;
        /// <summary>Log entries older than this are deleted (0 = keep; the log is limited to 2 × 2 MB anyway).</summary>
        public int LogRetentionDays { get; set; } = 30;

        // ---- memory across chats (MemoryStore) ----
        /// <summary>The agent remembers the user's workflow, environment and techniques across all chats (save_memory). Off: neither used nor changed.</summary>
        public bool MemoryEnabled { get; set; } = true;
        /// <summary>Memory entries not saved or updated for this many days are deleted (0 = keep).</summary>
        public int MemoryRetentionDays { get; set; } = 0;
        /// <summary>
        /// Size of the whole memory in characters (all entries together; they go with every request). A full memory takes
        /// nothing new until the agent merges or removes entries. See <see cref="MemoryStore.MaxTotal"/>.
        /// </summary>
        public int MemoryMaxChars { get; set; } = MemoryStore.DefaultMaxTotalChars;

        // ---- UI ----
        public int WindowX { get; set; } = -1;
        public int WindowY { get; set; } = -1;
        public int WindowWidth { get; set; } = 0;
        public int WindowHeight { get; set; } = 0;
        public bool StayOnTopOfIde { get; set; } = true;
        /// <summary>"auto" (follow PL/SQL Developer), "light" or "dark".</summary>
        public string Theme { get; set; } = "auto";
        /// <summary>UI language: "auto" (PL/SQL Developer's language, then Windows), "en" or "de".</summary>
        public string Language { get; set; } = "auto";
        /// <summary>
        /// Size of the chat window's contents in percent (the WebView's zoom). 110 by default: the user found the
        /// buttons at 100 % (VS Code's sizes) too small.
        /// </summary>
        public int UiScale { get; set; } = DefaultUiScale;
        public const int DefaultUiScale = 110;
        public bool DevTools { get; set; } = false;

        [JsonProperty("ApiKeyProtected")]
        private string ApiKeyProtected
        {
            get => Protect(ApiKey);
            set => ApiKey = Unprotect(value);
        }

        /// <summary>%APPDATA%\PlsqlDevAgent\config.json, overridable with PLSQLDEVAGENT_CONFIG (used by the test harness).</summary>
        public static string FilePath =>
            Environment.GetEnvironmentVariable("PLSQLDEVAGENT_CONFIG") is string custom && custom.Length > 0
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PlsqlDevAgent", "config.json");

        [JsonIgnore]
        public string ChatCompletionsUrl
        {
            get
            {
                var url = (BaseUrl ?? "").Trim().TrimEnd('/');
                return url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase) ? url : url + "/chat/completions";
            }
        }

        [JsonIgnore]
        public string ModelsUrl
        {
            get
            {
                var url = (BaseUrl ?? "").Trim().TrimEnd('/');
                if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                    url = url.Substring(0, url.Length - "/chat/completions".Length);
                return url + "/models";
            }
        }

        [JsonIgnore] public bool HasWorkspace => !string.IsNullOrWhiteSpace(WorkspaceDir) && Directory.Exists(WorkspaceDir);

        // ---- size limits derived from the context window ----

        /// <summary>Characters per token assumed for the limits (measured about 2.8 for PL/SQL source; conservative).</summary>
        private const double CharsPerToken = 2.8;

        /// <summary>Share of the context window, in characters.</summary>
        private int WindowChars(double share) => (int)Math.Min(int.MaxValue, Math.Max(0, ContextWindowTokens) * CharsPerToken * share);

        // Shares of the context window the limits may use at most (with ScaleWithContextWindow and a known window). The
        // settings are minimums only as far as they fit: on a 32k model a 40,000-character tool result would be almost half of
        // the window, and a 300,000-character conversation budget three times the window (the server would silently drop the
        // beginning – system prompt included – long before the plug-in shortened anything).
        internal const double ToolOutputMaxShare = 0.15, ConversationShare = 0.65, DossierMaxShare = 0.25;

        /// <summary>
        /// Most characters of one tool result: <see cref="MaxToolOutputChars"/>, with <see cref="ScaleWithContextWindow"/>
        /// at least 5 % of the context window (at most 200,000) and at most 15 % of it. A 128k window keeps 40,000, a 1M window
        /// gets about 147,000, a 32k window about 13,800.
        /// </summary>
        [JsonIgnore]
        public int ToolOutputLimit => Math.Max(2000, ScaleWithContextWindow
            ? FitWindow(Math.Max(MaxToolOutputChars, Math.Min(200000, WindowChars(0.05))), ToolOutputMaxShare)
            : MaxToolOutputChars);

        /// <summary>
        /// Size of the conversation above which older tool outputs (and long arguments of older tool calls) are shortened:
        /// with <see cref="ScaleWithContextWindow"/> 65 % of the context window (below the compaction at 80 %), else
        /// <see cref="ContextBudgetChars"/>.
        /// </summary>
        [JsonIgnore]
        public int ContextBudgetLimit => Math.Max(20000, ScaleWithContextWindow
            ? FitWindow(Math.Max(ContextBudgetChars, WindowChars(ConversationShare)), ConversationShare)
            : ContextBudgetChars);

        /// <summary>
        /// Most characters of one object dossier (explore_objects, @mentions): <see cref="ExploreMaxChars"/>, or
        /// automatically 20 % of the context window (at most 400,000), never less than <see cref="ToolOutputLimit"/>; with
        /// <see cref="ScaleWithContextWindow"/> never more than 25 % of the window.
        /// </summary>
        [JsonIgnore]
        public int ExploreOutputLimit => ExploreMaxChars > 0
            ? Math.Max(2000, ScaleWithContextWindow ? FitWindow(ExploreMaxChars, DossierMaxShare) : ExploreMaxChars)
            : Math.Max(ToolOutputLimit, ScaleWithContextWindow ? Math.Min(400000, WindowChars(0.20)) : 0);

        /// <summary><paramref name="chars"/>, but at most this share of the context window (unchanged while the window is unknown).</summary>
        private int FitWindow(int chars, double maxShare) => ContextWindowTokens > 0 ? Math.Min(chars, WindowChars(maxShare)) : chars;

        // ---- layers: built-in defaults < team settings < the user's own changes ----

        /// <summary>Lists in the settings are replaced as a whole when a layer sets them (not appended to).</summary>
        private static readonly JsonSerializerSettings LayerSettings = new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace };

        /// <summary>Marks a config.json that stores only the user's own changes (older versions wrote every value).</summary>
        private const string FormatKey = "ConfigFormat";

        /// <summary>
        /// Values of one user and one PC: never taken from a team settings file and never exported (secrets, the window
        /// position, the project folder – it must exist on the PC – and the developer tools).
        /// </summary>
        private static readonly string[] PersonalKeys =
            { "ApiKey", "ApiKeyProtected", "WindowX", "WindowY", "WindowWidth", "WindowHeight", "WorkspaceDir", "DevTools", FormatKey };

        public const string TeamFileName = "settings.json";

        /// <summary>
        /// The team settings: settings.json next to the plug-in (overridable with PLSQLDEVAGENT_TEAM_SETTINGS, used by the
        /// test harness). Its values are the defaults of every user of this installation.
        /// </summary>
        public static string TeamFilePath =>
            Environment.GetEnvironmentVariable("PLSQLDEVAGENT_TEAM_SETTINGS") is string custom && custom.Length > 0
                ? custom
                : Path.Combine(Path.GetDirectoryName(typeof(AgentConfig).Assembly.Location) ?? "", TeamFileName);

        public sealed class TeamSettings
        {
            public string Path;
            public bool Exists;
            /// <summary>The shareable values of the file (null if there is none or it cannot be read).</summary>
            public JObject Values;
            public string Error;
            public int Count => Values?.Count ?? 0;
        }

        public static TeamSettings LoadTeam()
        {
            var team = new TeamSettings { Path = TeamFilePath };
            try
            {
                if (!File.Exists(team.Path)) return team;
                team.Exists = true;
                team.Values = Shareable(ParseSettings(File.ReadAllText(team.Path, Encoding.UTF8)));
            }
            catch (Exception ex)
            {
                team.Error = ex.Message;
                Util.Log.Warn($"Team settings {team.Path} could not be read: {ex.Message}");
            }
            return team;
        }

        /// <summary>A settings file: a JSON object (// comments are allowed), otherwise an exception with the reason.</summary>
        public static JObject ParseSettings(string json)
        {
            JToken token;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(json ?? "")))
                {
                    // comments before the object (a note of the team) are skipped
                    while (reader.Read() && reader.TokenType == JsonToken.Comment) { }
                    token = reader.TokenType == JsonToken.None ? null : JToken.ReadFrom(reader);
                }
            }
            catch (JsonException ex) { throw new FormatException(Util.L.T("The file is not valid JSON: {0}", ex.Message)); }
            if (!(token is JObject o)) throw new FormatException(Util.L.T("The file does not contain PL/Pilot settings."));
            var known = new HashSet<string>(JObject.FromObject(new AgentConfig()).Properties().Select(p => p.Name));
            if (!o.Properties().Any(p => known.Contains(p.Name)))
                throw new FormatException(Util.L.T("The file does not contain PL/Pilot settings."));
            return o;
        }

        /// <summary>Without the personal values and secrets (also the encrypted headers of MCP servers).</summary>
        private static JObject Shareable(JObject o)
        {
            o = (JObject)o.DeepClone();
            foreach (var key in PersonalKeys) o.Remove(key);
            if (o["McpServers"] is JArray servers)
                foreach (var s in servers.OfType<JObject>()) { s.Remove("HeadersProtected"); s.Remove("Headers"); }
            return o;
        }

        /// <summary>Sets the values of one layer, value by value (a wrong value in a team file only skips that one).</summary>
        private static void Apply(AgentConfig cfg, JObject values, string source)
        {
            foreach (var p in values.Properties())
            {
                try { JsonConvert.PopulateObject(new JObject(new JProperty(p.Name, p.Value.DeepClone())).ToString(), cfg, LayerSettings); }
                catch (Exception ex) { Util.Log.Warn($"{source}: setting {p.Name} ignored: {ex.Message}"); }
            }
        }

        /// <summary>The defaults of this installation: the built-in values with the team settings applied.</summary>
        public static AgentConfig Defaults(TeamSettings team = null)
        {
            var cfg = new AgentConfig();
            team = team ?? LoadTeam();
            if (team.Values != null) Apply(cfg, team.Values, team.Path);
            return cfg;
        }

        /// <summary>Removes the values that are equal to <paramref name="defaults"/> (the API key is always kept).</summary>
        private static void RemoveDefaults(JObject o, JObject defaults)
        {
            foreach (var p in o.Properties().ToList())
                if (p.Name != "ApiKeyProtected" && defaults[p.Name] != null && JToken.DeepEquals(p.Value, defaults[p.Name])) p.Remove();
        }

        public static AgentConfig Load()
        {
            var cfg = Defaults();
            try
            {
                if (File.Exists(FilePath))
                {
                    var own = JObject.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                    // a file of an older version holds every value: the built-in ones count as "not changed by the user",
                    // so that the team settings apply to them
                    if (own[FormatKey] == null) RemoveDefaults(own, JObject.FromObject(new AgentConfig()));
                    own.Remove(FormatKey);
                    Apply(cfg, own, FilePath);
                }
            }
            catch (Exception ex)
            {
                Util.Log.Error("Could not read config, using defaults", ex);
            }
            return cfg;
        }

        /// <summary>Writes the values that differ from the defaults (built-in and team settings) to config.json.</summary>
        public void Save()
        {
            var own = JObject.FromObject(this);
            RemoveDefaults(own, JObject.FromObject(Defaults()));
            if ((string)own["ApiKeyProtected"] == "") own.Remove("ApiKeyProtected");
            own.AddFirst(new JProperty(FormatKey, 2));
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, own.ToString(Formatting.Indented), Encoding.UTF8);
        }

        /// <summary>
        /// The settings to give to colleagues (Export): every value that differs from the built-in defaults, without the
        /// personal values and secrets (API key, MCP headers, window position, project folder).
        /// </summary>
        public JObject ToShareableJson()
        {
            var o = Shareable(JObject.FromObject(this));
            RemoveDefaults(o, JObject.FromObject(new AgentConfig()));
            return o;
        }

        /// <summary>
        /// This configuration with the values of a shared settings file (Import). Personal values and secrets in the file are
        /// ignored; MCP servers keep the user's own headers when the file has a server of the same name.
        /// </summary>
        public AgentConfig WithImported(JObject values, out int count)
        {
            var shared = Shareable(values);
            count = shared.Count;
            var cfg = Clone();
            var before = cfg.McpServers ?? new List<McpServerConfig>();
            Apply(cfg, shared, "import");
            foreach (var s in cfg.McpServers ?? new List<McpServerConfig>())
            {
                var mine = before.FirstOrDefault(b => b.Team == s.Team && string.Equals(b.Name, s.Name, StringComparison.OrdinalIgnoreCase));
                if (mine != null) s.Headers = mine.Headers;
            }
            return cfg;
        }

        public AgentConfig Clone() => JsonConvert.DeserializeObject<AgentConfig>(JsonConvert.SerializeObject(this), LayerSettings);

        /// <summary>Settings shown in the settings dialog (includes the plain API key for editing).</summary>
        public JObject ToUiJson()
        {
            var o = JObject.FromObject(this);
            o.Remove("ApiKeyProtected");
            o["ApiKey"] = ApiKey ?? "";
            o["McpServers"] = new JArray((McpServers ?? new List<McpServerConfig>()).Select(s => s.ToUiJson()));
            return o;
        }

        public void UpdateFromUi(JObject o)
        {
            var apiKey = (string)o["ApiKey"];
            o.Remove("ApiKey");
            // lists would be appended to by PopulateObject: replaced as a whole (with the plain header values)
            var servers = o["McpServers"] as JArray;
            o.Remove("McpServers");
            JsonConvert.PopulateObject(o.ToString(), this, LayerSettings);
            ApiKey = apiKey ?? "";
            if (servers != null) McpServers = servers.OfType<JObject>().Select(McpServerConfig.FromUiJson).ToList();
        }

        internal static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(data);
            }
            catch
            {
                return "plain:" + plain;
            }
        }

        internal static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            try
            {
                if (stored.StartsWith("dpapi:"))
                    return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored.Substring(6)), null, DataProtectionScope.CurrentUser));
                if (stored.StartsWith("plain:")) return stored.Substring(6);
                return stored;
            }
            catch
            {
                return "";
            }
        }
    }
}
