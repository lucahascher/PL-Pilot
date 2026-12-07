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
            "remember. Only what makes future work faster. One topic per entry, short and self-contained. " +
            "If an entry on the same topic exists, write ONE merged entry (keep what is still valid from the old one) and list " +
            "the old id in replaces. List wrong or outdated entries in remove; to forget something, pass only remove. Never save " +
            "passwords or other secrets, personal data or table contents.";

        public override JObject Parameters => JObject.Parse(@"{
  ""type"": ""object"",
  ""properties"": {
    ""memory"": { ""type"": ""string"", ""description"": ""The entry: one topic, self-contained, at most " + MemoryStore.MaxEntryChars + @" characters. Omit it to only remove entries."" },
    ""kind"": { ""type"": ""string"", ""enum"": [""workflow"", ""environment"", ""technique""], ""description"": ""workflow = how the user works and wants things done; environment = facts about their databases, schemas, tools and processes; technique = a way to solve a problem that took effort to find."" },
    ""replaces"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Ids of existing entries this entry merges or updates; they are deleted."" },
    ""remove"": { ""type"": ""array"", ""items"": { ""type"": ""string"" }, ""description"": ""Ids of entries that are wrong, outdated or that the user wants forgotten."" }
  }
}");

        public override string Summarize(JObject args)
        {
            var text = (Str(args, "memory") ?? "").Trim().Replace("\n", " ");
            var parts = new List<string>();
            if (text.Length > 0) parts.Add(text.Length > 70 ? text.Substring(0, 70) + "…" : text);
            var replaces = Ids(args, "replaces");
            var remove = Ids(args, "remove");
            if (replaces.Count > 0) parts.Add(L.T("replaces {0}", string.Join(", ", replaces)));
            if (remove.Count > 0) parts.Add(L.T("removes {0}", string.Join(", ", remove)));
            return string.Join(" · ", parts);
        }

        /// <summary>Ids from an array or from a string (some local models send "m1, m2" or a JSON array as text).</summary>
        private static List<string> Ids(JObject args, string name)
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
            var kind = (Str(args, "kind") ?? "").Trim().ToLowerInvariant();
            var replaces = Ids(args, "replaces");
            var remove = Ids(args, "remove");
            if (text.Length == 0 && replaces.Count + remove.Count == 0) return "Error: pass memory (the entry to save) or remove (ids of entries to delete).";
            if (text.Length == 0 && replaces.Count > 0) return "Error: replaces needs memory, the merged entry that takes the place of the old ones. To only delete entries, use remove.";
            if (text.Length > 0 && !MemoryStore.Kinds.Contains(kind)) return "Error: kind must be workflow, environment or technique.";
            if (text.Length > MemoryStore.MaxEntryChars)
                return $"Not saved: the entry has {text.Length} characters, at most {MemoryStore.MaxEntryChars} are allowed. Keep only what a future chat needs, or split it into separate topics.";
            if (MemoryStore.LooksLikeSecret(text))
                return "Not saved: the entry looks like it contains a password, key or token. Never save secrets; save the entry without it.";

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
                        return ($"This is already saved as {same.Id}; its date was renewed.", true);
                    }
                    int total = MemoryStore.TotalChars(kept) + text.Length;
                    if (total > MemoryStore.MaxTotalChars)
                        return ($"Not saved: the memory is full ({total} of {MemoryStore.MaxTotalChars} characters with this entry). Make room first: " +
                                "merge entries on the same topic into one (save_memory with memory = the merged text and replaces = their ids) " +
                                $"and remove outdated ones, then save this entry again. The entries now:\n{Listing(list)}", false);
                    var created = dropped.Count > 0 ? dropped.Min(e => e.Created) : DateTime.Now;
                    added = new MemoryEntry { Id = MemoryStore.NewId(list), Kind = kind, Text = text, Created = created, Updated = DateTime.Now };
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
                result.Append($" The memory has {list.Count} entr{(list.Count == 1 ? "y" : "ies")} ({chars} of {MemoryStore.MaxTotalChars} characters).");
                // consolidating is part of saving: entries that look like the same topic are pointed out right away
                var similar = added == null ? new List<MemoryEntry>() : list.Where(e => e != added && MemoryStore.Similar(e.Text, added.Text)).ToList();
                if (similar.Count > 0)
                    result.Append('\n').Append(SameTopicMarker).Append(":\n").Append(Listing(similar))
                          .Append($"If they are, merge them now into ONE entry: save_memory with memory = the merged text and replaces = [{added.Id}, " +
                                  $"{string.Join(", ", similar.Select(e => e.Id))}]. If they are different topics, leave them.");
                else
                {
                    if (chars > MemoryStore.MaxTotalChars * 3 / 4)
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

        private static string Listing(IEnumerable<MemoryEntry> entries) =>
            string.Concat(entries.Select(e => $"- [{e.Id} · {MemoryStore.KindOf(e)} · {e.Text.Length} chars] {e.Text.Replace("\n", " ")}\n"));
    }
}
