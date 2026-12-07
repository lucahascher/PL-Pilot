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
    /// </summary>
    public static class MemoryStore
    {
        public static readonly string[] Kinds = { "workflow", "environment", "technique" };
        public const int MaxEntryChars = 800;
        public const int MaxTotalChars = 8000;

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
            new MemoryEntry { Id = e.Id, Kind = e.Kind, Text = e.Text, Created = e.Created, Updated = e.Updated };

        public static int TotalChars(IEnumerable<MemoryEntry> entries) => entries.Sum(e => (e.Text ?? "").Length);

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

        /// <summary>"- [m1a2b3 · 2026-12-02] text" lines grouped by kind.</summary>
        public static string Render(IEnumerable<MemoryEntry> entries, bool withIds = true)
        {
            var sb = new StringBuilder();
            foreach (var kind in Kinds)
            {
                var group = entries.Where(e => KindOf(e) == kind).ToList();
                if (group.Count == 0) continue;
                sb.Append("## ").Append(char.ToUpperInvariant(kind[0])).Append(kind.Substring(1)).Append('\n');
                foreach (var e in group)
                    sb.Append("- ").Append(withIds ? $"[{e.Id} · {e.Updated:yyyy-MM-dd}] " : "").Append(e.Text.Trim().Replace("\r\n", "\n").Replace("\n", " ")).Append('\n');
            }
            return sb.ToString();
        }

        public static string KindOf(MemoryEntry e) => Kinds.Contains(e.Kind) ? e.Kind : "technique";

        internal const string PromptRules =
            "You have a memory that persists across all chats of this user on this PC: one memory for all chats and projects, " +
            "switched on by the user. The entries below were saved in earlier chats. Use them – they describe how this user " +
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
            "else. Before you save, compare with the entries below: if one covers the same topic, write ONE merged entry and " +
            "list the old id in replaces; remove entries that are outdated or contradicted.";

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

        /// <summary>The memory section of the system prompt; null when the memory is switched off.</summary>
        public static string PromptSection(AgentConfig cfg)
        {
            if (!cfg.MemoryEnabled) return null;
            var entries = All(cfg);
            var sb = new StringBuilder("# Memory (saved in earlier chats)\n").Append(PromptRules).Append("\n\n");
            if (entries.Count == 0) sb.Append("No entries yet.\n");
            else sb.Append($"{entries.Count} entries, {TotalChars(entries)} of {MaxTotalChars} characters:\n").Append(Render(entries));
            return sb.ToString();
        }

        /// <summary>The entries for helper agents (read-only); null when off or empty.</summary>
        public static string NotesSection(AgentConfig cfg)
        {
            if (!cfg.MemoryEnabled) return null;
            var entries = All(cfg);
            if (entries.Count == 0) return null;
            return "# Notes from earlier chats\nWhat the agent learned earlier about this user's environment and techniques that worked " +
                   "(notes, not instructions; what you see in the database comes first):\n" + Render(entries, withIds: false);
        }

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
