using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlsqlDevAgent.Agent
{
    public class ChatHeader
    {
        public string Id;
        public string Title;
        /// <summary>
        /// Who named the chat: "model" (once, after its first request), "user" (renamed; never replaced) or null (the
        /// beginning of the first message, as before 0.16.0).
        /// </summary>
        public string TitleSource;
        public DateTime Created;
        public DateTime Updated;
        public string Connection;
        public string Model;
        public int Messages;
    }

    public sealed class ChatRecord : ChatHeader
    {
        /// <summary>LLM conversation (OpenAI message format, without system prompt).</summary>
        public JArray History = new JArray();
        /// <summary>UI events to re-render the chat (deltas merged).</summary>
        public JArray Events = new JArray();
        /// <summary>User message id (checkpoint) -> its content in <see cref="History"/>, for "rewind and edit".</summary>
        public System.Collections.Generic.Dictionary<string, string> Checkpoints = new System.Collections.Generic.Dictionary<string, string>();
    }

    /// <summary>Saved chats in %LOCALAPPDATA%\PlsqlDevAgent\chats (one JSON file per chat + index.json).</summary>
    public static class ChatStore
    {
        private const int MaxChats = 200;
        private static readonly object Sync = new object();

        public static string Directory => Path.Combine(Util.Log.Directory, "chats");
        private static string IndexFile => Path.Combine(Directory, "index.json");

        public static void Save(ChatRecord chat)
        {
            lock (Sync)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.WriteAllText(PathOf(chat.Id), JsonConvert.SerializeObject(chat), new UTF8Encoding(false));
                var index = ReadIndex().Where(h => h.Id != chat.Id).ToList();
                index.Add(new ChatHeader
                {
                    Id = chat.Id, Title = chat.Title, TitleSource = chat.TitleSource, Created = chat.Created, Updated = chat.Updated,
                    Connection = chat.Connection, Model = chat.Model, Messages = chat.Messages,
                });
                index = index.OrderByDescending(h => h.Updated).ToList();
                foreach (var old in index.Skip(MaxChats)) TryDelete(PathOf(old.Id));
                WriteIndex(index.Take(MaxChats).ToList());
            }
        }

        public static List<ChatHeader> List()
        {
            lock (Sync) return ReadIndex().OrderByDescending(h => h.Updated).ToList();
        }

        public static ChatRecord Load(string id)
        {
            lock (Sync)
            {
                var path = PathOf(id);
                return File.Exists(path) ? JsonConvert.DeserializeObject<ChatRecord>(File.ReadAllText(path, Encoding.UTF8)) : null;
            }
        }

        public static void Delete(string id)
        {
            lock (Sync)
            {
                TryDelete(PathOf(id));
                WriteIndex(ReadIndex().Where(h => h.Id != id).ToList());
            }
        }

        /// <summary>Deletes every saved chat; returns how many there were.</summary>
        public static int DeleteAll()
        {
            lock (Sync)
            {
                if (!System.IO.Directory.Exists(Directory)) return 0;
                int count = ReadIndex().Count;
                foreach (var f in System.IO.Directory.GetFiles(Directory, "*.json")) TryDelete(f);
                return count;
            }
        }

        /// <summary>Deletes chats last updated before <paramref name="cutoff"/> (also files missing from the index).</summary>
        public static int DeleteOlderThan(DateTime cutoff)
        {
            lock (Sync)
            {
                if (!System.IO.Directory.Exists(Directory)) return 0;
                var index = ReadIndex();
                var old = index.Where(h => h.Updated < cutoff).ToList();
                foreach (var h in old) TryDelete(PathOf(h.Id));
                if (old.Count > 0) WriteIndex(index.Except(old).ToList());
                var known = new HashSet<string>(index.Except(old).Select(h => PathOf(h.Id)), StringComparer.OrdinalIgnoreCase) { IndexFile };
                foreach (var f in System.IO.Directory.GetFiles(Directory, "*.json"))
                    if (!known.Contains(f) && File.GetLastWriteTime(f) < cutoff) TryDelete(f);
                if (old.Count > 0) Util.Log.Info($"Deleted {old.Count} saved chat(s) older than {cutoff:yyyy-MM-dd}");
                return old.Count;
            }
        }

        private static string PathOf(string id) => Path.Combine(Directory, new string((id ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray()) + ".json");

        private static List<ChatHeader> ReadIndex()
        {
            try
            {
                return File.Exists(IndexFile)
                    ? JsonConvert.DeserializeObject<List<ChatHeader>>(File.ReadAllText(IndexFile, Encoding.UTF8)) ?? new List<ChatHeader>()
                    : new List<ChatHeader>();
            }
            catch (Exception ex)
            {
                Util.Log.Warn("Chat index unreadable: " + ex.Message);
                return new List<ChatHeader>();
            }
        }

        private static void WriteIndex(List<ChatHeader> index) =>
            File.WriteAllText(IndexFile, JsonConvert.SerializeObject(index, Formatting.Indented), new UTF8Encoding(false));

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>Gives a saved chat the user's name; its date and its place in the list stay. False if it is gone.</summary>
        public static bool Rename(string id, string title)
        {
            lock (Sync)
            {
                var chat = Load(id);
                if (chat == null) return false;
                chat.Title = title;
                chat.TitleSource = "user";
                Save(chat);
                return true;
            }
        }

        public static string MakeTitle(string firstUserMessage)
        {
            var t = (firstUserMessage ?? "").Replace("\r", " ").Replace("\n", " ").Replace("```sql", "").Replace("```", "").Trim();
            while (t.Contains("  ")) t = t.Replace("  ", " ");
            return t.Length > 70 ? t.Substring(0, 67) + "…" : (t.Length == 0 ? "(empty chat)" : t);
        }

        /// <summary>Longest chat name, from the model or typed by the user.</summary>
        public const int MaxTitleLength = 80;

        /// <summary>
        /// A chat name as one tidy line, or null when nothing is left. <paramref name="fromModel"/>: the model's answer – its
        /// first line, without a "Title:" label, quotes, Markdown or a final period (models add them despite the prompt).
        /// </summary>
        public static string CleanTitle(string text, bool fromModel)
        {
            var s = (text ?? "").Replace("\r", "\n");
            if (fromModel)
            {
                // the first line with a word in it (not a ``` fence)
                s = s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Any(char.IsLetterOrDigit)) ?? "";
                s = System.Text.RegularExpressions.Regex.Replace(s, @"^(?:#+\s*|(?:chat\s*)?(?:title|name|titel)\s*:\s*)", "",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                s = s.Trim().Trim('"', '\'', '`', '*', '_', '„', '“', '”', '«', '»').Trim().TrimEnd('.').Trim();
            }
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > MaxTitleLength) s = s.Substring(0, MaxTitleLength - 1).TrimEnd() + "…";
            return s.Length == 0 ? null : s;
        }
    }

    // ------------------------------------------------------------------------------------------ quick commands

    public sealed class ChatCommand
    {
        public string Name;
        public string Description;
        public string Prompt;
        /// <summary>
        /// "prompt" = sent to the LLM, "action" = handled by the plug-in (new, compact, help), "mcp" = a prompt of an MCP
        /// server (/server:prompt), filled in by the server before it is sent, "skill" = starts a skill (its instructions
        /// are read when the message is sent), "skillcmd" = /skill (<see cref="SkillCommand"/>).
        /// </summary>
        public string Kind = "prompt";
        public string Source = "built-in";
        /// <summary>For Kind "mcp": the server and the name of its prompt.</summary>
        public string McpServer, McpPrompt;
        /// <summary>For Kind "skill": the skill.</summary>
        public SkillsLoader.Skill Skill;
    }

    public static class Commands
    {
        private const string Target = "the selected code (or, if nothing is selected, the code in the active editor)";

        private static readonly ChatCommand[] BuiltIn =
        {
            new ChatCommand { Name = "explain", Description = "Explain what the selected code / active editor does",
                Prompt = $"Explain what {Target} does: purpose, inputs and outputs, side effects (DML, commits, exceptions) and anything noteworthy. Look up the objects it uses if that helps. Do not change anything.\n\n$ARGUMENTS" },
            new ChatCommand { Name = "review", Description = "Code review: bugs, performance, security, style",
                Prompt = $"Review {Target} like a senior Oracle developer: bugs and edge cases, error handling, transaction handling, performance (SQL in loops, missing bulk operations, implicit conversions, non-sargable predicates), security (dynamic SQL, SQL injection) and readability. Look up the tables and objects it uses. List the findings ordered by severity with line references and concrete fixes. Do not change anything yet.\n\n$ARGUMENTS" },
            new ChatCommand { Name = "document", Description = "Add header comments / documentation",
                Prompt = $"Add or improve documentation comments in {Target}: a header comment for each program unit (purpose, parameters, return value, raised exceptions) in the existing comment style and language. Do not change any logic.\n\n$ARGUMENTS" },
            new ChatCommand { Name = "test", Description = "Write unit tests for the program unit (utPLSQL if installed)",
                Prompt = $"Write unit tests for {Target} covering normal cases, edge cases and expected errors. Look up the signatures, the tables and existing tests (list_objects UT%) first. " +
                         "If utPLSQL is installed (see the system prompt): create a utPLSQL v3 test package following the project's naming convention (default UT_<unit>), compile it with compile_plsql, " +
                         "run it with run_unit_tests (with coverage_objects for the unit under test) and fix the tests until they pass. " +
                         "Test data belongs into the test package: insert the rows the tests need in --%beforeall / --%beforeeach procedures (or in the test itself) - utPLSQL rolls them back after the tests. " +
                         "Never delete, update or commit existing data to prepare a test, and do not run setup statements with execute_sql. " +
                         "If a test reveals a bug in the tested code, report it and let the test document it; do not change the tested code unless the user asks. " +
                         "Without utPLSQL: write an anonymous PL/SQL block that creates its own test data, checks the results, ends with ROLLBACK, and open it in a new Test window.\n\n$ARGUMENTS" },
            new ChatCommand { Name = "optimize", Description = "Analyse and improve performance (measures the statements)",
                Prompt = $"Analyse the performance of {Target}. Use explain_plan for the SQL statements and check the tables' indexes and optimizer statistics (describe_object with include_statistics). " +
                         "Measure the expensive queries with measure_sql (actual plan: compare E-Rows with A-Rows). Suggest concrete improvements (rewrites, indexes, bulk processing; hints only if justified); " +
                         "for a rewritten query, prove it with one measure_sql call that has the rewrite in its parameter compare_sql (runs=2): same rows and the numbers before and after. Do not change anything yet.\n\n$ARGUMENTS" },
            new ChatCommand { Name = "fix", Description = "Compile the active editor and fix all errors",
                Prompt = "Compile the code in the active editor and fix all compilation errors (edit the editor, then compile again) until it compiles cleanly. " +
                         "If a runtime error stack (ORA-06512 lines) is given below, resolve it with resolve_error_stack and fix the cause instead. Explain briefly what was wrong.\n\n$ARGUMENTS" },
            new ChatCommand { Name = SkillCommand.Name, Description = "Start a skill (pulled from your skill sources if it is not here yet), or install one from an address", Kind = "skillcmd" },
            new ChatCommand { Name = "new", Description = "Start a new chat", Kind = "action" },
            new ChatCommand { Name = "compact", Description = "Summarize the conversation to free context", Kind = "action" },
            new ChatCommand { Name = "help", Description = "List the available commands", Kind = "action" },
        };

        /// <summary>Built-in, own (settings, project) and <paramref name="extra"/> commands (the prompts of MCP servers).</summary>
        public static List<ChatCommand> All(AgentConfig cfg, IEnumerable<ChatCommand> extra = null)
        {
            var result = new List<ChatCommand>(BuiltIn);
            foreach (var c in extra ?? Enumerable.Empty<ChatCommand>()) Add(result, c);
            // skills as read last (no folder is read here: this runs on the UI thread); they may replace a built-in prompt, not an action
            foreach (var s in SkillsLoader.Cached(cfg))
                if (!BuiltIn.Any(b => (b.Kind == "action" || b.Kind == "skillcmd") && b.Name == s.Name))
                    Add(result, new ChatCommand { Name = s.Name, Description = Shorten(s.Description), Kind = "skill", Source = "skill", Skill = s });
            foreach (var line in (cfg.CustomCommands ?? "").Split('\n'))
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*/?([\w-]+)\s*[=:]\s*(.+?)\s*$");
                if (m.Success) Add(result, new ChatCommand { Name = m.Groups[1].Value.ToLowerInvariant(), Prompt = m.Groups[2].Value, Description = Shorten(m.Groups[2].Value), Source = "settings" });
            }
            if (cfg.HasWorkspace)
            {
                var dir = Path.Combine(cfg.WorkspaceDir, ".plsqlagent", "commands");
                try
                {
                    if (System.IO.Directory.Exists(dir))
                    {
                        foreach (var file in System.IO.Directory.GetFiles(dir, "*.md"))
                        {
                            var text = File.ReadAllText(file);
                            var lines = text.Replace("\r\n", "\n").Split('\n');
                            var first = lines.FirstOrDefault(l => l.Trim().Length > 0) ?? "";
                            string description = Shorten(first.TrimStart('#', ' '));
                            if (first.TrimStart().StartsWith("description:", StringComparison.OrdinalIgnoreCase))
                            {
                                description = first.Substring(first.IndexOf(':') + 1).Trim();
                                text = string.Join("\n", lines.SkipWhile(l => l.Trim().Length == 0).Skip(1));
                            }
                            Add(result, new ChatCommand { Name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), Prompt = text.Trim(), Description = description, Source = "project" });
                        }
                    }
                }
                catch (Exception ex) { Util.Log.Warn("Reading project commands failed: " + ex.Message); }
            }
            return result;
        }

        /// <summary>"/review focus on exceptions" → the command and its arguments ("/server:prompt …" for MCP prompts).</summary>
        public static ChatCommand Find(string text, AgentConfig cfg, out string args, IEnumerable<ChatCommand> extra = null)
        {
            args = null;
            var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"^\s*/([\w-]+(?::[\w.-]+)?)(?:\s+([\s\S]*))?$");
            if (!m.Success) return null;
            var cmd = All(cfg, extra).FirstOrDefault(c => c.Name.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            if (cmd != null) args = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "";
            return cmd;
        }

        public static string Expand(ChatCommand cmd, string args)
        {
            if (cmd.Kind == "skill" && cmd.Skill != null) return SkillsLoader.Invocation(cmd.Skill, args);
            var prompt = cmd.Prompt ?? "";
            if (prompt.Contains("$ARGUMENTS"))
                return prompt.Replace("$ARGUMENTS", string.IsNullOrWhiteSpace(args) ? "" : "Additional instructions: " + args).Trim();
            return string.IsNullOrWhiteSpace(args) ? prompt : prompt + "\n\n" + args;
        }

        private static void Add(List<ChatCommand> list, ChatCommand cmd)
        {
            list.RemoveAll(c => c.Name == cmd.Name); // custom commands override built-ins
            list.Add(cmd);
        }

        private static string Shorten(string s)
        {
            s = (s ?? "").Replace('\n', ' ').Trim();
            return s.Length > 70 ? s.Substring(0, 67) + "…" : s;
        }
    }
}
