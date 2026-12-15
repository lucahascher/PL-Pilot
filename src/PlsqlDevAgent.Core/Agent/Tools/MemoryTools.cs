using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent.Tools
{
    /// <summary>
    /// Saves, merges and removes entries of the memory across chats (<see cref="MemoryStore"/>). Consolidating is part of
    /// saving: the model names the entries a new one replaces, similar entries are pointed out in the result, and a full
    /// memory takes nothing new until it has been tidied up.
    /// </summary>
    public sealed class SaveMemoryTool : AgentTool
    {
        public const string ToolName = "save_memory";
        public override string Name => ToolName;
        public override string Description =>
            "Saves what you learned for future chats of this user, or tidies up the memory (# Memory in the system prompt lists " +
            "the saved entries with their ids). Save on your own, without being asked: right away when the user corrects you or " +
            "states a preference, and at the end of a task (in the same response as your final answer) for facts about the " +
            "environment that took effort to find and techniques that solved a hard problem – plus what the user asks you to " +
            "remember. Only what makes future work faster. One topic per entry, short and self-contained, with a title of a few " +
            "words that names the topic (a large memory is shown as an index of the titles). " +
            "If an entry on the same topic exists, write ONE merged entry (keep what is still valid from the old one) and list " +
            "the old id in replaces. List wrong or outdated entries in remove; to forget something, pass only remove. Never save " +
            "passwords or other secrets, personal data or table contents.";

        public override JObject Parameters => JObject.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""title"": { ""type"": ""string"", ""description"": ""The topic and what the entry answers, at most " + MemoryStore.MaxTitleChars + @" characters, e.g. \""Releases: script names, folder, release days\"". In a large memory a future chat sees only the titles and decides by them what to read – name the facts it holds."" },
    ""memory"": { ""type"": ""string"", ""description"": ""The entry: one topic, self-contained, at most " + MemoryStore.MaxEntryChars + @" characters. Omit it to only remove entries."" },
    ""kind"": { ""type"": ""string"", ""enum"": [""workflow"", ""environment"", ""technique""], ""description"": ""workflow = how the user works and wants things done; environment = facts about their databases, schemas, tools and processes; technique = a way to solve a problem that took effort to find."" },
    ""replaces"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Ids of existing entries this entry merges or updates; they are deleted."" },
    ""remove"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Ids of entries that are wrong, outdated or that the user wants forgotten."" }
  }
}");

        public override string Summarize(JObject args)
        {
            var title = (Str(args, "title") ?? "").Trim();
            var text = (title.Length > 0 ? title : (Str(args, "memory") ?? "").Trim()).Replace("\n", " ");
            var parts = new List<string>();
            if (text.Length > 0) parts.Add(text.Length > 70 ? text.Substring(0, 70) + "…" : text);
            var replaces = Ids(args, "replaces");
            var remove = Ids(args, "remove");
            if (replaces.Count > 0) parts.Add(L.T("replaces {0}", string.Join(", ", replaces)));
            if (remove.Count > 0) parts.Add(L.T("removes {0}", string.Join(", ", remove)));
            return string.Join(" · ", parts);
        }

        /// <summary>Ids from an array or from a string (some local models send "m1, m2" or a JSON array as text).</summary>
        internal static List<string> Ids(JObject args, string name)
        {
            var t = args?[name];
            if (t == null || t.Type == JTokenType.Null) return new List<string>();
            IEnumerable<string> raw = t is JArray a ? a.Select(x => (string)x) : ((string)t ?? "").Split(new[] { ',', ';', ' ', '[', ']', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries);
            return raw.Select(s => (s ?? "").Trim().Trim('[', ']')).Where(s => s.Length > 0).Distinct().ToList();
        }

        public override Task<string> ExecuteAsync(JObject args, ToolContext ctx) => Task.Run(() => Save(args, ctx.Config));

        private static string Save(JObject args, AgentConfig cfg)
        {
            if (!cfg.MemoryEnabled) return "The memory is switched off by the user: nothing was saved.";
            var text = (Str(args, "memory") ?? "").Trim();
            var title = (Str(args, "title") ?? "").Trim().Replace("\r\n", " ").Replace("\n", " ");
            if (title.Length > MemoryStore.MaxTitleChars) title = title.Substring(0, MemoryStore.MaxTitleChars - 1).TrimEnd() + "…";
            var kind = (Str(args, "kind") ?? "").Trim().ToLowerInvariant();
            var replaces = Ids(args, "replaces");
            var remove = Ids(args, "remove");
            if (text.Length == 0 && replaces.Count + remove.Count == 0) return "Error: pass memory (the entry to save) or remove (ids of entries to delete).";
            if (text.Length == 0 && replaces.Count > 0) return "Error: replaces needs memory, the merged entry that takes the place of the old ones. To only delete entries, use remove.";
            if (text.Length > 0 && !MemoryStore.Kinds.Contains(kind)) return "Error: kind must be workflow, environment or technique.";
            if (text.Length > MemoryStore.MaxEntryChars)
                return $"Not saved: the entry has {text.Length} characters, at most {MemoryStore.MaxEntryChars} are allowed. Keep only what a future chat needs, or split it into separate topics.";
            if (MemoryStore.LooksLikeSecret(text) || MemoryStore.LooksLikeSecret(title))
                return "Not saved: the entry looks like it contains a password, key or token. Never save secrets; save the entry without it.";
            int max = MemoryStore.MaxTotal(cfg);

            return MemoryStore.Update(cfg, list =>
            {
                var unknown = replaces.Concat(remove).Where(id => list.All(e => e.Id != id)).ToList();
                if (unknown.Count > 0)
                    return ($"Error: no entry with the id {string.Join(", ", unknown)}; nothing was changed. The entries now:\n{Listing(list)}", false);

                var dropped = list.Where(e => replaces.Contains(e.Id) || remove.Contains(e.Id)).ToList();
                var kept = list.Except(dropped).ToList();
                MemoryEntry added = null;
                if (text.Length > 0)
                {
                    var same = kept.FirstOrDefault(e => string.Equals(Normalize(e.Text), Normalize(text), StringComparison.OrdinalIgnoreCase));
                    if (same != null && dropped.Count == 0)
                    {
                        same.Updated = DateTime.Now;
                        if (title.Length > 0) same.Title = title;
                        return ($"This is already saved as {same.Id}; its date was renewed.", true);
                    }
                    int total = MemoryStore.TotalChars(kept) + text.Length;
                    if (total > max)
                        return ($"Not saved: the memory is full ({total} of {max} characters with this entry). Make room first: " +
                                "merge entries on the same topic into one (save_memory with memory = the merged text and replaces = their ids) " +
                                $"and remove outdated ones, then save this entry again. The entries now:\n{Listing(list)}", false);
                    var created = dropped.Count > 0 ? dropped.Min(e => e.Created) : DateTime.Now;
                    added = new MemoryEntry { Id = MemoryStore.NewId(list), Kind = kind, Title = title.Length > 0 ? title : null, Text = text, Created = created, Updated = DateTime.Now };
                    kept.Add(added);
                }
                list.Clear();
                list.AddRange(kept);

                var result = new System.Text.StringBuilder();
                if (added != null) result.Append($"Saved memory {added.Id} ({added.Kind}).");
                var replacedIds = dropped.Where(e => replaces.Contains(e.Id)).Select(e => e.Id).ToList();
                var removedIds = dropped.Where(e => remove.Contains(e.Id)).Select(e => e.Id).ToList();
                if (replacedIds.Count > 0) result.Append($" Replaced {string.Join(", ", replacedIds)}.");
                if (removedIds.Count > 0) result.Append($" Removed {string.Join(", ", removedIds)}.");
                int chars = MemoryStore.TotalChars(list);
                result.Append($" The memory has {list.Count} entr{(list.Count == 1 ? "y" : "ies")} ({chars} of {max} characters).");
                // consolidating is part of saving: entries that look like the same topic are pointed out right away
                var similar = added == null ? new List<MemoryEntry>() : list.Where(e => e != added && MemoryStore.Similar(e.Text, added.Text)).ToList();
                if (similar.Count > 0)
                    result.Append('\n').Append(SameTopicMarker).Append(":\n").Append(Listing(similar, alwaysFull: true))
                          .Append($"If they are, merge them now into ONE entry: save_memory with memory = the merged text and replaces = [{added.Id}, " +
                                  $"{string.Join(", ", similar.Select(e => e.Id))}]. If they are different topics, leave them.");
                else
                {
                    if (chars > max * 3 / 4)
                        result.Append(" The memory is getting full: next time merge related entries and remove outdated ones.");
                    // an answer sent together with save_memory would otherwise often be repeated in the next turn
                    result.Append(" If you have already answered the user in this response, end now without repeating the answer.");
                }
                Log.Info($"Memory changed: {(added != null ? "saved " + added.Id : "")} {(dropped.Count > 0 ? "dropped " + string.Join(",", dropped.Select(e => e.Id)) : "")} → {list.Count} entries, {chars} chars");
                return (result.ToString().Trim(), true);
            });
        }

        private const string SameTopicMarker = "These entries look like the same topic";

        /// <summary>The result of a call needs no further step (saved or removed, no similar entries to merge).</summary>
        public static bool IsFinished(string result) =>
            !string.IsNullOrEmpty(result) && !result.StartsWith("Error") && !result.StartsWith("Not saved") && !result.Contains(SameTopicMarker);

        private static string Normalize(string s) => string.Join(" ", (s ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');

        /// <summary>The entries for a result: in full, or – for a large memory – its index (the model reads what it needs).</summary>
        private static string Listing(List<MemoryEntry> entries, bool alwaysFull = false) =>
            !alwaysFull && MemoryStore.UsesIndex(entries)
                ? MemoryStore.RenderIndex(entries) + "(the index of the titles – read entries in full with read_memory)\n"
                : string.Concat(entries.Select(e => $"- [{e.Id} · {MemoryStore.KindOf(e)} · {e.Text.Length} chars] " +
                                                    (string.IsNullOrWhiteSpace(e.Title) ? "" : e.Title + ": ") + e.Text.Replace("\n", " ") + "\n"));
    }

    /// <summary>
    /// Reads entries of a large memory in full (<see cref="MemoryStore"/>: then the system prompt has only the index of
    /// their titles, and the entries that match a request are attached to it). By id, or searched by words.
    /// </summary>
    public sealed class ReadMemoryTool : AgentTool
    {
        public const string ToolName = "read_memory";
        public override string Name => ToolName;
        public override string Description =>
            "Reads entries of your memory in full. The memory is large, so the system prompt shows only its index (id and title " +
            "per entry), and the entries that match the request are already attached to the user's message. Read further " +
            "entries when their title suggests they matter for your task – before you work out again what an entry may already " +
            "say. Pass several ids in one call, or search the entries by words (query).";

        public override JObject Parameters => JObject.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""ids"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Ids from the index, e.g. [\""m1a2b3\"", \""m4c5d6\""]."" },
    ""query"": { ""type"": ""string"", ""description"": ""Words to search the entries for, e.g. a table name or a topic."" }
  }
}");

        public override string Summarize(JObject args)
        {
            var ids = SaveMemoryTool.Ids(args, "ids");
            var query = (Str(args, "query") ?? "").Trim();
            return string.Join(" · ", new[] { string.Join(", ", ids), query.Length > 0 ? "\"" + query + "\"" : "" }.Where(s => s.Length > 0));
        }

        public override Task<string> ExecuteAsync(JObject args, ToolContext ctx) => Task.Run(() => Read(args, ctx.Config));

        private static string Read(JObject args, AgentConfig cfg)
        {
            if (!cfg.MemoryEnabled) return "The memory is switched off by the user.";
            var entries = MemoryStore.All(cfg);
            var ids = SaveMemoryTool.Ids(args, "ids");
            var query = (Str(args, "query") ?? "").Trim();
            if (ids.Count == 0 && query.Length == 0) return "Error: pass ids (from the index of the memory) or query (words to search for).";
            var found = new List<MemoryEntry>();
            var unknown = new List<string>();
            foreach (var id in ids)
            {
                var e = entries.FirstOrDefault(x => x.Id == id);
                if (e == null) unknown.Add(id);
                else if (!found.Contains(e)) found.Add(e);
            }
            if (query.Length > 0)
                foreach (var e in MemoryStore.Recall(entries, query, 8, minScore: 0)) if (!found.Contains(e)) found.Add(e);
            var sb = new System.Text.StringBuilder(MemoryStore.RenderFull(found));
            if (unknown.Count > 0) sb.Append($"No entry with the id {string.Join(", ", unknown)}. ");
            if (found.Count == 0)
            {
                // a search finds words, not meanings (and not across languages: "Auslieferung" does not find "release"); the
                // titles let the model pick by meaning (real-model test with gemma4:12b: it searched in German and gave up)
                var (_, indexed) = MemoryStore.SplitForIndex(entries);
                sb.Append(query.Length > 0 ? $"No entry contains the words \"{query}\" (the search compares words, not meanings or languages). " : "")
                  .Append("The titles of the entries – read those that may fit your task by id:\n").Append(MemoryStore.RenderIndex(indexed.Count > 0 ? indexed : entries));
            }
            Log.Info($"Memory read: {string.Join(",", found.Select(e => e.Id))}" + (query.Length > 0 ? $" (query \"{query}\")" : ""));
            return sb.ToString().Trim();
        }
    }
}
