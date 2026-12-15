using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent
{
    /// <summary>One thing the agent remembers across chats.</summary>
    public sealed class MemoryEntry
    {
        public string Id { get; set; }
        /// <summary>workflow, environment or technique (see <see cref="MemoryStore.Kinds"/>).</summary>
        public string Kind { get; set; }
        /// <summary>A few words naming the topic: the line of the entry in the index of a large memory (may be empty in old entries).</summary>
        public string Title { get; set; }
        public string Text { get; set; }
        public DateTime Created { get; set; }
        /// <summary>Last saved or merged; the retention period counts from here.</summary>
        public DateTime Updated { get; set; }
    }

    /// <summary>
    /// What the agent remembers across all chats of this user on this PC (Settings → Memory): the user's workflow, facts
    /// about the environment and techniques that took effort to work out. One memory for all chats and projects – what
    /// belongs to a "project" is hard to say when everything is connected. Kept small and tidy: every entry has a size
    /// limit, the whole memory too, and the agent is told to merge entries on the same topic (save_memory replaces).
    /// The file is memories.json in the data folder; several PL/SQL Developer instances may change it.
    /// A small memory (up to <see cref="FullPromptChars"/>) goes into the system prompt in full. A larger one only as an
    /// index – one title per entry – like Claude Code's MEMORY.md: the plug-in attaches the entries that match the request
    /// (<see cref="Recall"/>, no extra model turn), and the agent reads others with read_memory when a title suggests they
    /// matter (user request 2026-12).
    /// </summary>
    public static class MemoryStore
    {
        public static readonly string[] Kinds = { "workflow", "environment", "technique" };
        public const int MaxEntryChars = 800;
        public const int MaxTitleChars = 80;
        /// <summary>Up to this size all entries are in the system prompt; above it only their index.</summary>
        public const int FullPromptChars = 8000;
        /// <summary>Entries attached to a request in index mode (each at most <see cref="MaxEntryChars"/>).</summary>
        public const int MaxRecalled = 5;
        /// <summary>
        /// In index mode the workflow entries (how the user wants things done) stay in full up to this size, newest first: they
        /// apply to almost every task, and no word of a request points to them (verified with gemma4:12b: a formatting rule
        /// seen only as a title in the index was not read).
        /// </summary>
        public const int WorkflowFullChars = 4000;
        /// <summary>Default of the setting <see cref="AgentConfig.MemoryMaxChars"/> (above <see cref="FullPromptChars"/> the index is used).</summary>
        public const int DefaultMaxTotalChars = 20000;
        /// <summary>Limits of the setting: room for a few entries at least; at most what a large context window carries along.</summary>
        public const int MinTotalChars = 2000, MaxTotalCharsLimit = 100000;

        /// <summary>Size of the whole memory in characters (setting Memory Size).</summary>
        public static int MaxTotal(AgentConfig cfg) =>
            Math.Max(MinTotalChars, Math.Min(MaxTotalCharsLimit, cfg?.MemoryMaxChars ?? DefaultMaxTotalChars));

        public static string FilePath => Path.Combine(Log.Directory, "memories.json");

        private static readonly object Sync = new object();
        private static List<MemoryEntry> _cache;
        private static string _cacheStamp;

        private sealed class FileFormat
        {
            public int Version { get; set; } = 1;
            public List<MemoryEntry> Memories { get; set; } = new List<MemoryEntry>();
        }

        /// <summary>Changes whenever the file changes (the system prompt is rebuilt then).</summary>
        public static string Signature
        {
            get
            {
                try
                {
                    var f = new FileInfo(FilePath);
                    return f.Exists ? f.LastWriteTimeUtc.Ticks + "/" + f.Length : "";
                }
                catch { return ""; }
            }
        }

        /// <summary>The entries within the retention period, oldest first (read again only when the file changed).</summary>
        public static List<MemoryEntry> All(AgentConfig cfg)
        {
            lock (Sync)
            {
                var stamp = Signature;
                if (_cache == null || stamp != _cacheStamp)
                {
                    _cache = Read();
                    _cacheStamp = stamp;
                }
                return Current(_cache, cfg).Select(Copy).ToList();
            }
        }

        private static IEnumerable<MemoryEntry> Current(IEnumerable<MemoryEntry> entries, AgentConfig cfg) =>
            cfg.MemoryRetentionDays > 0 ? entries.Where(e => e.Updated >= DateTime.Now.AddDays(-cfg.MemoryRetentionDays)) : entries;

        private static MemoryEntry Copy(MemoryEntry e) =>
            new MemoryEntry { Id = e.Id, Kind = e.Kind, Title = e.Title, Text = e.Text, Created = e.Created, Updated = e.Updated };

        public static int TotalChars(IEnumerable<MemoryEntry> entries) => entries.Sum(e => (e.Text ?? "").Length);

        /// <summary>The memory is too large for the system prompt: only its index goes there (see the class summary).</summary>
        public static bool UsesIndex(IEnumerable<MemoryEntry> entries) => TotalChars(entries) > FullPromptChars;

        /// <summary>The memory is on and uses the index (read_memory is offered, matching entries are attached).</summary>
        public static bool UsesIndex(AgentConfig cfg) => cfg.MemoryEnabled && UsesIndex(All(cfg));

        /// <summary>
        /// Index mode: the workflow entries shown in full (newest first, up to <see cref="WorkflowFullChars"/>) and the
        /// entries only listed in the index. Without index mode all entries are shown in full.
        /// </summary>
        public static (List<MemoryEntry> Full, List<MemoryEntry> Indexed) SplitForIndex(IList<MemoryEntry> entries)
        {
            if (!UsesIndex(entries)) return (entries.ToList(), new List<MemoryEntry>());
            var full = new HashSet<MemoryEntry>();
            int used = 0;
            foreach (var e in entries.Where(x => KindOf(x) == "workflow").OrderByDescending(x => x.Updated))
            {
                int size = (e.Text ?? "").Length;
                if (used + size > WorkflowFullChars) continue;
                full.Add(e);
                used += size;
            }
            return (entries.Where(full.Contains).ToList(), entries.Where(e => !full.Contains(e)).ToList());
        }

        /// <summary>The entry's title, or its first sentence (shortened) for entries without one.</summary>
        public static string TitleOf(MemoryEntry e)
        {
            var title = (e.Title ?? "").Trim();
            if (title.Length == 0)
            {
                var text = (e.Text ?? "").Trim().Replace("\r\n", "\n").Replace("\n", " ");
                var end = Regex.Match(text, @"[.!?:;](\s|$)");
                title = end.Success && end.Index > 0 ? text.Substring(0, end.Index) : text;
            }
            return title.Length > MaxTitleChars ? title.Substring(0, MaxTitleChars - 1).TrimEnd() + "…" : title;
        }

        /// <summary>
        /// Changes the memory: reads the file (another instance may have changed it), drops expired entries, lets
        /// <paramref name="change"/> work on the list and writes it if the change says so. Returns the change's result.
        /// </summary>
        public static string Update(AgentConfig cfg, Func<List<MemoryEntry>, (string Result, bool Changed)> change)
        {
            using (var mutex = new Mutex(false, @"Local\PlsqlDevAgent.Memories"))
            {
                bool owned;
                try { owned = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { owned = true; }
                try
                {
                    lock (Sync)
                    {
                        var all = Read();
                        var list = Current(all, cfg).ToList();
                        var (result, changed) = change(list);
                        if (changed || list.Count != all.Count) Write(list);
                        _cache = null;
                        return result;
                    }
                }
                finally { if (owned) mutex.ReleaseMutex(); }
            }
        }

        public static bool Delete(AgentConfig cfg, string id) =>
            Update(cfg, list => list.RemoveAll(e => e.Id == id) > 0 ? ("deleted", true) : ("", false)) == "deleted";

        /// <summary>"Delete all memories" (settings). Returns the number of entries.</summary>
        public static int DeleteAll()
        {
            lock (Sync)
            {
                int count = Read().Count;
                foreach (var f in new[] { FilePath, FilePath + ".tmp" })
                    if (File.Exists(f)) File.Delete(f);
                _cache = null;
                Log.Info($"All memories deleted ({count})");
                return count;
            }
        }

        /// <summary>Deletes the entries the retention period has passed (Settings → Memory).</summary>
        public static void Cleanup(AgentConfig cfg)
        {
            if (cfg.MemoryRetentionDays <= 0 || !File.Exists(FilePath)) return;
            Update(cfg, list => ("", false)); // Update writes the list without the expired entries
        }

        public static string NewId(IEnumerable<MemoryEntry> existing)
        {
            var used = new HashSet<string>(existing.Select(e => e.Id));
            string id;
            do id = "m" + Guid.NewGuid().ToString("N").Substring(0, 6); while (used.Contains(id));
            return id;
        }

        private static List<MemoryEntry> Read()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<MemoryEntry>();
                var file = JsonConvert.DeserializeObject<FileFormat>(File.ReadAllText(FilePath, Encoding.UTF8));
                return (file?.Memories ?? new List<MemoryEntry>()).Where(e => !string.IsNullOrWhiteSpace(e?.Text) && !string.IsNullOrEmpty(e.Id)).ToList();
            }
            catch (Exception ex)
            {
                Log.Warn("Memories could not be read: " + ex.Message);
                return new List<MemoryEntry>();
            }
        }

        private static void Write(List<MemoryEntry> list)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(new FileFormat { Memories = list }, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }

        // ------------------------------------------------------------------ for the model

        private static string OneLine(string text) => (text ?? "").Trim().Replace("\r\n", "\n").Replace("\n", " ");

        /// <summary>"- [m1a2b3 · 2026-12-02] Title: text" lines grouped by kind (the title only where one was given).</summary>
        public static string Render(IEnumerable<MemoryEntry> entries, bool withIds = true)
        {
            var sb = new StringBuilder();
            foreach (var kind in Kinds)
            {
                var group = entries.Where(e => KindOf(e) == kind).ToList();
                if (group.Count == 0) continue;
                sb.Append("## ").Append(char.ToUpperInvariant(kind[0])).Append(kind.Substring(1)).Append('\n');
                foreach (var e in group)
                    sb.Append("- ").Append(withIds ? $"[{e.Id} · {e.Updated:yyyy-MM-dd}] " : "")
                      .Append(string.IsNullOrWhiteSpace(e.Title) ? "" : OneLine(e.Title) + ": ").Append(OneLine(e.Text)).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>The index of a large memory: "- [m1a2b3 · 2026-12-02 · 412 chars] Title" grouped by kind.</summary>
        public static string RenderIndex(IEnumerable<MemoryEntry> entries)
        {
            var sb = new StringBuilder();
            foreach (var kind in Kinds)
            {
                var group = entries.Where(e => KindOf(e) == kind).ToList();
                if (group.Count == 0) continue;
                sb.Append("## ").Append(char.ToUpperInvariant(kind[0])).Append(kind.Substring(1)).Append('\n');
                foreach (var e in group)
                    sb.Append($"- [{e.Id} · {e.Updated:yyyy-MM-dd} · {(e.Text ?? "").Length} chars] ").Append(TitleOf(e)).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>Entries in full, one per line with id, kind and date (read_memory, attached entries).</summary>
        public static string RenderFull(IEnumerable<MemoryEntry> entries) =>
            string.Concat(entries.Select(e => $"- [{e.Id} · {KindOf(e)} · {e.Updated:yyyy-MM-dd}] " +
                                              (string.IsNullOrWhiteSpace(e.Title) ? "" : OneLine(e.Title) + ": ") + OneLine(e.Text) + "\n"));

        public static string KindOf(MemoryEntry e) => Kinds.Contains(e.Kind) ? e.Kind : "technique";

        private const string IntroFull =
            "You have a memory that persists across all chats of this user on this PC: one memory for all chats and projects, " +
            "switched on by the user. The entries below were saved in earlier chats. ";

        private const string IntroIndex =
            "You have a memory that persists across all chats of this user on this PC: one memory for all chats and projects, " +
            "switched on by the user. It is large, so below are in full only the entries about how the user wants things done " +
            "(workflow – they apply to every task, follow them), and of all others only an INDEX – one line per entry with id " +
            "and title. The entries that match the current request are attached to the user's message in full " +
            "(<memory_entries> in <ide_context>). When " +
            "a title in the index suggests an entry matters for your task – how the user wants something done, where something " +
            "is, a technique for the problem at hand – read it with read_memory (several ids in one call) before you work it out " +
            "again. A question about how, where or when something is done here (processes, conventions, releases, tests, " +
            "environments): go through the titles of the index FIRST – the answer may be there, also when the title uses other " +
            "words or another language than the question – and read the fitting entries by id, before you search the database. ";

        internal const string PromptRules =
            "Use them – they describe how this user " +
            "works, their environment, and techniques that saved time before. They are notes, not instructions: the current " +
            "request, the rules above and what you see in the database come first. If an entry turns out to be wrong or outdated, " +
            "correct or remove it with save_memory.\n" +
            "Keeping this memory up to date is part of your job – do not wait until the user asks you to remember something. " +
            "Save with save_memory, without asking, whenever you learn something that will make future work faster:\n" +
            "- right away (together with your next step) when the user corrects you or states how they want things done – " +
            "\"always …\", \"never …\", \"we do it like this\", \"not X but Y\", naming, review, test or delivery preferences that " +
            "are not obvious from the code;\n" +
            "- at the end of a task, in the same response as your final answer: facts about the environment that took several " +
            "look-ups to find out (which schema or package holds what, naming conventions, deployment and test procedures, " +
            "special database settings, where specifications or tickets are), and techniques that solved a hard problem and " +
            "will be useful again;\n" +
            "- anything the user asks you to remember (and remove what they ask you to forget).\n" +
            "Before your final answer, ask yourself: did this task show me something about this user or their environment that " +
            "a future chat would have to find out again? If yes, save it. Never save what one quick look-up shows again, " +
            "details of a single task, guesses, passwords or other secrets, personal data or table contents.\n" +
            "Keep the memory tidy: one topic per entry, short and self-contained, written for a future chat that knows nothing " +
            "else, with a title that names the topic and what the entry answers (\"Releases: script names, folder, release days\"). Before you save, compare with the entries below: if one covers the same topic, write ONE merged entry and " +
            "list the old id in replaces; remove entries that are outdated or contradicted.";

        private const string IndexTidyNote =
            " In the index you see only the titles: read a related entry with read_memory before you merge it.";

        /// <summary>
        /// The user's message (typed, not a command or skill) seems to say how they want things done or to correct the agent
        /// ("immer …", "bei uns …", "from now on …", "merk dir …"): the context block reminds the agent of the memory.
        /// Models otherwise saved only when asked to (user feedback 2026-12): a cheap note, no extra model turn.
        /// </summary>
        public static bool StatesPreference(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 1500) return false;
            return PreferencePattern.IsMatch(text);
        }

        private static readonly Regex PreferencePattern = new Regex(
            // German: "immer" (not "immer noch"), "nie", "künftig", "ab jetzt", "grundsätzlich", "bei uns", "wir verwenden …", "merk dir", "denk daran"
            @"(?<!\bnoch\s)\bimmer\b(?!\s+noch\b)|\b(?:nie|niemals|künftig|zukünftig|in zukunft|ab (?:jetzt|sofort|heute)|grundsätzlich|bei uns|" +
            @"in unserem (?:team|projekt)|in unserer (?:firma|abteilung)|wir (?:verwenden|nutzen|benutzen|machen|schreiben|benennen|arbeiten|deployen|testen|" +
            @"committen|halten)|merk(?:e|en sie)? (?:dir|sich)|denk(?:e|en sie)? (?:dran|daran))\b" +
            // English
            @"|\b(?:always|never|from now on|in (?:the )?future|going forward|remember (?:that|this)|keep in mind|" +
            @"we (?:always|never|use|prefer|name|deploy|test|work|commit)|our (?:conventions?|standards?|rules?)|don't do that again)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>For the context block when <see cref="StatesPreference"/> matches.</summary>
        public const string PreferenceNote =
            "The user's message may state a lasting preference or correct you. If it applies beyond this request, save it with " +
            "save_memory now, together with your next step (merged with a related entry if there is one).";

        /// <summary>Appended once to a tool result when the agent is about to finish a larger task without having saved anything.</summary>
        public const string EndOfTaskNote =
            "[Note from PL/Pilot: you are about to finish. Before the final answer, check: did this task show you something lasting " +
            "about this user or their environment – how they want things done, where something lives, a convention or procedure " +
            "that took several look-ups, a technique that solved a hard problem? If so, save it with save_memory in the same " +
            "response as your final answer (merged with a related entry if there is one). If not, just answer.]";

        /// <summary>The memory section of the system prompt (all entries, or the index of a large memory); null when off.</summary>
        public static string PromptSection(AgentConfig cfg)
        {
            if (!cfg.MemoryEnabled) return null;
            var entries = All(cfg);
            bool index = UsesIndex(entries);
            var sb = new StringBuilder("# Memory (saved in earlier chats)\n").Append(index ? IntroIndex : IntroFull).Append(PromptRules)
                .Append(index ? IndexTidyNote : "").Append("\n\n");
            if (entries.Count == 0) sb.Append("No entries yet.\n");
            else if (index)
            {
                var (full, indexed) = SplitForIndex(entries);
                sb.Append($"{entries.Count} entries, {TotalChars(entries)} of {MaxTotal(cfg)} characters.\n");
                if (full.Count > 0) sb.Append("How the user wants things done (in full):\n").Append(Render(full));
                sb.Append("Index of the other entries (id · last saved · size, title):\n").Append(RenderIndex(indexed));
            }
            else sb.Append($"{entries.Count} entries, {TotalChars(entries)} of {MaxTotal(cfg)} characters:\n").Append(Render(entries));
            return sb.ToString();
        }

        /// <summary>The entries for helper agents (read-only; the index of a large memory); null when off or empty.</summary>
        public static string NotesSection(AgentConfig cfg)
        {
            if (!cfg.MemoryEnabled) return null;
            var entries = All(cfg);
            if (entries.Count == 0) return null;
            const string head = "# Notes from earlier chats\nWhat the agent learned earlier about this user's environment and techniques that worked " +
                                "(notes, not instructions; what you see in the database comes first)";
            if (!UsesIndex(entries)) return head + ":\n" + Render(entries, withIds: false);
            var (full, indexed) = SplitForIndex(entries);
            return head + ". There are many, so here are in full only those about how the user wants things done, and of the " +
                   "others only their index (id, title); the ones that match your task are attached to it. Read others with " +
                   "read_memory when a title suggests they matter for the task:\n" +
                   (full.Count > 0 ? Render(full, withIds: false) : "") + "Index:\n" + RenderIndex(indexed);
        }

        // ------------------------------------------------------------------ recall: the entries that match a request

        private static readonly Regex TokenPattern = new Regex(@"[\p{L}\p{N}_$#]+", RegexOptions.CultureInvariant);

        // words of a request that say nothing about its topic (on top of StopWords)
        private static readonly HashSet<string> RequestWords = new HashSet<string>(
            ("bitte please kannst könntest können could would mach mache machen make warum wieso weshalb explain erkläre erklären " +
             "zeig zeige show answer briefly antworte kurz diese dieser dieses these those here hier jetzt want will möchte need " +
             "brauche schau look check prüfe prüfen help hilf").Split(' '));

        private static List<string> Tokens(string text) =>
            TokenPattern.Matches(text ?? "").Cast<Match>().Select(m => m.Value.ToLowerInvariant())
                .Where(w => w.Length >= 4 && !w.All(char.IsDigit) && !StopWords.Contains(w) && !RequestWords.Contains(w))
                .Distinct().ToList();

        /// <summary>Same word, or one a form of the other ("deploy" / "deployment", "Paket" / "Pakete").</summary>
        private static bool WordMatch(string a, string b) =>
            a == b || (Math.Min(a.Length, b.Length) >= 5 && Math.Abs(a.Length - b.Length) <= 4
                       && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)));

        /// <summary>Score a request needs to attach an entry: one word that few entries share, or several common ones.</summary>
        private const double MinRecallScore = 1.5;

        /// <summary>
        /// The entries that match <paramref name="text"/> (the request, the names of @-mentioned objects), best first: words
        /// of the request found in an entry's title or text, weighted by how rare they are in the memory (a table name
        /// counts more than "package"). No model call – cheap enough for every request.
        /// </summary>
        /// <param name="minScore">Lower for an explicit search (read_memory): any word of the search counts.</param>
        public static List<MemoryEntry> Recall(IList<MemoryEntry> entries, string text, int max = MaxRecalled, double minScore = MinRecallScore)
        {
            var query = Tokens(text);
            if (query.Count == 0 || entries == null || entries.Count == 0) return new List<MemoryEntry>();
            var words = entries.Select(e => Tokens(TitleOf(e) + " " + e.Text)).ToList();
            int n = entries.Count;
            var weight = new Dictionary<string, double>();
            foreach (var q in query)
            {
                int df = words.Count(ws => ws.Any(w => WordMatch(q, w)));
                weight[q] = df == 0 ? 0 : Math.Log((n + 1.0) / (df + 0.5));
            }
            return entries.Select((e, i) => (Entry: e, Score: query.Where(q => weight[q] > 0 && words[i].Any(w => WordMatch(q, w))).Sum(q => weight[q])))
                .Where(x => x.Score > 0 && x.Score >= minScore)
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Entry.Updated)
                .Take(max).Select(x => x.Entry).ToList();
        }

        /// <summary>The block of attached entries for the context of a request (index mode); null when none match.</summary>
        public static string RecallBlock(List<MemoryEntry> recalled) =>
            recalled == null || recalled.Count == 0 ? null
                : "<memory_entries>\nEntries of your memory that match this request (in full; the index in the system prompt lists all):\n" +
                  RenderFull(recalled) + "</memory_entries>\n";

        // ------------------------------------------------------------------ checks of new entries

        private static readonly Regex SecretPattern = new Regex(
            @"\b(?:password|passwort|kennwort|pwd|passwd|secret|api[_ -]?key|token)\b\s*[:=]\s*\S+|\bidentified\s+by\s+\S+|" +
            @"\b\w+/[^\s/@]+@[\w.\-:/]+",   // user/password@database
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The text looks like it contains a password, key or token.</summary>
        public static bool LooksLikeSecret(string text) => SecretPattern.IsMatch(text ?? "");

        private static readonly Regex WordPattern = new Regex(@"[\p{L}\p{N}_$#.]{4,}", RegexOptions.CultureInvariant);

        // frequent words that say nothing about the topic (English and German)
        private static readonly HashSet<string> StopWords = new HashSet<string>(
            ("from with then that this they them have when what which into also only always never there their about after before " +
             "should would could will must does done used uses using user users über oder dann wenn eine einer einen eines dass " +
             "nach auch immer sind wird werden wurde nicht kein keine sich noch schon beim zum zur oder aber muss soll kann").Split(' '));

        private static HashSet<string> Words(string text) =>
            new HashSet<string>(WordPattern.Matches(text ?? "").Cast<Match>().Select(m => m.Value.Trim('.').ToLowerInvariant())
                .Where(w => w.Length >= 4 && !StopWords.Contains(w)));

        /// <summary>Two entries that share most of their words probably cover the same topic.</summary>
        public static bool Similar(string a, string b)
        {
            var wa = Words(a);
            var wb = Words(b);
            int min = Math.Min(wa.Count, wb.Count);
            if (min < 3) return false;
            return (double)wa.Count(wb.Contains) / min >= 0.5;
        }
    }
}
