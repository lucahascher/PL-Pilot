using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Agent.Tools;

namespace PlsqlDevAgent.Agent
{
    /// <summary>
    /// @-mentions in the prompt: "@EMP_API", "@SCOTT.EMP" or "@sql/pkg_orders.pkb" attach the object's source /
    /// description or the file's content to the message, so the model does not have to look them up; "@server:name"
    /// attaches a resource of an MCP server.
    /// </summary>
    public static class Mentions
    {
        // A path needs at least one slash; everything else is an (OWNER.)NAME or a file name in the workspace root.
        private static readonly Regex MentionRegex = new Regex(
            @"(?<![\w@])@(?<m>(?:[\w.\-]+[/\\])+[\w.\-]+|[A-Za-z][\w$#]*(?:\.[A-Za-z][\w$#]*)?)",
            RegexOptions.Compiled);

        public static List<string> Parse(string text) =>
            MentionRegex.Matches(text ?? "").Cast<Match>().Select(m => m.Groups["m"].Value.TrimEnd('.')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // "@server:reference": a resource of an MCP server (only for configured servers; otherwise "@name" as before)
        private static readonly Regex McpMentionRegex = new Regex(@"(?<![\w@])@(?<s>[A-Za-z][A-Za-z0-9_-]{0,23}):(?<r>[^\s]+)", RegexOptions.Compiled);

        /// <summary>The "@server:reference" mentions of configured MCP servers, and the text without them.</summary>
        public static List<(string Server, string Reference)> ParseMcp(string text, Func<string, bool> isServer, out string rest)
        {
            var list = new List<(string, string)>();
            var sb = new StringBuilder(text ?? "");
            foreach (var m in McpMentionRegex.Matches(text ?? "").Cast<Match>().Reverse()) // from the end: earlier indexes stay valid
            {
                if (!isServer(m.Groups["s"].Value)) continue;
                var reference = m.Groups["r"].Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '"', '\'');
                if (reference.Length == 0) continue;
                list.Insert(0, (m.Groups["s"].Value, reference));
                sb.Remove(m.Index, m.Length).Insert(m.Index, " ");
            }
            rest = sb.ToString();
            return list.Distinct().ToList();
        }

        /// <summary>Builds the attachment block for the LLM and a list of chips for the UI.</summary>
        /// <param name="status">The status line (text, detail) while the mentions are read – a dossier of several objects can
        /// take a while on a slow database; may be null.</param>
        public static async Task<(string Text, JArray Items)> ResolveAsync(string text, ToolContext ctx, Action<string, string> status = null)
        {
            var mcp = new List<(string Server, string Reference)>();
            if (ctx.Mcp != null)
            {
                mcp = ParseMcp(text, ctx.Mcp.IsServer, out var rest);
                text = rest;
            }
            var mentions = Parse(text);
            var items = new JArray();
            if (mentions.Count == 0 && mcp.Count == 0) return ("", items);

            var sb = new StringBuilder("\n\n<attachments>\n");
            int budget = ctx.Config.ToolOutputLimit * 3;
            foreach (var (server, reference) in mcp.Take(10))
            {
                var label = server + ":" + reference;
                status?.Invoke(Util.L.T("Reading {0} from the external tool {1} (MCP)", "@" + label, server), null);
                try
                {
                    var (uri, content) = await ctx.Mcp.ReadMentionAsync(server, reference, ctx.Cancellation).ConfigureAwait(false);
                    content = Db.Truncate(content.Replace("\r\n", "\n").TrimEnd(), Math.Max(2000, Math.Min(ctx.Config.ToolOutputLimit, budget)));
                    budget -= content.Length;
                    items.Add(new JObject { ["label"] = label, ["ok"] = true, ["detail"] = Util.L.T("{0}, {1} lines", Util.L.T("MCP resource"), content.Split('\n').Length) });
                    sb.Append($"<attachment name=\"{label}\" kind=\"MCP resource\">\n{Mcp.McpTool.WrapExternal(server, "resource", uri, content)}\n</attachment>\n");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    var message = ex.GetBaseException().Message;
                    Util.Log.Warn($"Resolving @{label} failed: {message}");
                    items.Add(new JObject { ["label"] = "@" + label, ["ok"] = false, ["detail"] = message.Length > 120 ? message.Substring(0, 117) + "…" : message });
                    sb.Append($"<attachment name=\"{label}\">(could not be read: {message})</attachment>\n");
                }
            }
            // database objects all go into one dossier (shared budget, related objects described once)
            Dossier dossier = null;
            var objects = new List<Db.ObjRef>();
            var lookup = Util.L.T("Looking up the @-mentioned objects");
            foreach (var mention in mentions.Take(10))
            {
                string kind = null, label = mention, content = null;
                status?.Invoke(lookup, "@" + mention);
                try
                {
                    var file = ResolveFile(ctx, mention);
                    if (file != null)
                    {
                        kind = "file";
                        label = Workspace.Relative(ctx, file);
                        content = TextFile.Read(file, out _);
                    }
                    else if (ctx.Ide.GetContext().Connected)
                    {
                        dossier = dossier ?? new Dossier(ctx, ctx.DossierLimit, 1);
                        var obj = dossier.Add(mention); // also PACKAGE.PROCEDURE and synonyms
                        if (obj != null)
                        {
                            objects.Add(obj);
                            items.Add(new JObject { ["label"] = $"{obj.Owner}.{obj.Name}", ["ok"] = true, ["detail"] = Util.L.T("{0}, dossier", obj.Type.ToLowerInvariant()) });
                            continue;
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Util.Log.Warn($"Resolving @{mention} failed: {ex.Message}");
                }

                if (content == null)
                {
                    items.Add(new JObject { ["label"] = "@" + mention, ["ok"] = false, ["detail"] = Util.L.T("not found") });
                    sb.Append($"<attachment name=\"{mention}\">(could not be resolved: no such file or database object)</attachment>\n");
                    continue;
                }
                content = Db.Truncate(content, Math.Max(2000, Math.Min(ctx.Config.ToolOutputLimit, budget)));
                budget -= content.Length;
                int lines = content.Split('\n').Length;
                items.Add(new JObject { ["label"] = label, ["ok"] = true, ["detail"] = Util.L.T("{0}, {1} lines", kind.ToLowerInvariant(), lines) });
                sb.Append($"<attachment name=\"{label}\" kind=\"{kind}\">\n{content.Replace("\r\n", "\n").TrimEnd()}\n</attachment>\n");
            }
            if (objects.Count > 0)
            {
                var names = string.Join(", ", objects.Select(o => $"{o.Owner}.{o.Name}"));
                if (status != null)
                {
                    // what is read right now: on a slow database each part can take seconds
                    var reading = Util.L.T("Reading the @-mentioned objects from the database");
                    var shown = objects.Count <= 3 ? names : string.Join(", ", objects.Take(3).Select(o => o.Name)) + " " + Util.L.T("and {0} more", objects.Count - 3);
                    status(reading, shown);
                    dossier.OnStep = part => status(reading, shown + " · " + Util.L.T(part));
                }
                string content;
                try { content = await Task.Run(() => dossier.Build(), ctx.Cancellation).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Util.Log.Warn($"Dossier of @{names} failed: {ex.Message}");
                    content = $"(the dossier could not be built: {ex.GetBaseException().Message}; use explore_objects)";
                }
                sb.Append($"<attachment name=\"{names}\" kind=\"object dossier\">\n{content.Replace("\r\n", "\n").TrimEnd()}\n</attachment>\n");
            }
            sb.Append("</attachments>");
            return (sb.ToString(), items);
        }

        /// <summary>
        /// The text the user selected in the editor (shown above the input box, "Lines 12–30 selected") goes with the message
        /// as an attachment: added to <paramref name="attachText"/> (the block of the @-mentions, or a new one) and as a chip
        /// for the UI. A very large selection is only named with its lines (the model reads what it needs).
        /// </summary>
        public static string AttachSelection(string attachText, JArray items, Ide.EditorSelection sel, int maxChars)
        {
            if (sel == null || string.IsNullOrWhiteSpace(sel.Text)) return attachText;
            var text = sel.Text.Replace("\r\n", "\n").TrimEnd('\n');
            bool hasLines = sel.StartLine > 0;
            var lines = !hasLines ? $"{sel.LineCount} lines" : sel.EndLine > sel.StartLine ? $"lines {sel.StartLine}-{sel.EndLine}" : $"line {sel.StartLine}";
            var body = text.Length <= maxChars ? text
                : $"(a large selection: {sel.LineCount} lines, {text.Length:N0} characters – read the part you need with get_editor_text" +
                  (hasLines ? $" start_line={sel.StartLine} end_line={sel.EndLine})" : ")");
            var block = $"<attachment name=\"selection in the {sel.WindowName}, {lines}\" kind=\"selection\">\n{body}\n</attachment>\n";
            items.Add(new JObject
            {
                ["label"] = !hasLines ? Util.L.T("{0} lines", sel.LineCount) : sel.EndLine > sel.StartLine ? Util.L.T("Lines {0}–{1}", sel.StartLine, sel.EndLine) : Util.L.T("Line {0}", sel.StartLine),
                ["ok"] = true,
                ["detail"] = Util.L.T("selection in {0}", sel.WindowNameUi),
            });
            int end = (attachText ?? "").LastIndexOf("</attachments>", StringComparison.Ordinal);
            return end < 0 ? "\n\n<attachments>\n" + block + "</attachments>" : attachText.Insert(end, block);
        }

        private static string ResolveFile(ToolContext ctx, string mention)
        {
            if (!ctx.Config.HasWorkspace) return null;
            try
            {
                var full = Workspace.Resolve(ctx, mention);
                return File.Exists(full) ? full : null;
            }
            catch { return null; }
        }

        /// <summary>Autocomplete for the input box.</summary>
        public static JArray Suggest(string query, ToolContext ctx)
        {
            var items = new JArray();
            query = (query ?? "").Trim();
            // resources of MCP servers ("@server:…"), from the server's list in memory: no network access
            var mcp = ctx.Mcp?.SuggestMentions(query) ?? new JArray();
            int colon = query.IndexOf(':');
            if (colon > 0 && ctx.Mcp != null && ctx.Mcp.IsServer(query.Substring(0, colon))) return mcp;
            foreach (var item in mcp) items.Add(item);
            try
            {
                // setting off: no database traffic while the user types (workspace files are still suggested)
                if (ctx.Config.MentionSuggestions && !query.Contains("/") && !query.Contains("\\") && ctx.Ide.GetContext().Connected)
                {
                    string owner = null, prefix = query;
                    if (query.Contains('.')) { owner = SqlUtil.Ident(query.Split('.')[0]); prefix = query.Split('.')[1]; }
                    var sql = "select owner, object_name, object_type from (select owner, object_name, object_type from all_objects " +
                              $"where owner = {SqlUtil.Lit(owner ?? ctx.CurrentSchema)} and object_name like {SqlUtil.Lit(prefix.ToUpperInvariant().Replace("_", "\\_") + "%")} escape '\\' " +
                              "and object_type in ('TABLE','VIEW','PACKAGE','PROCEDURE','FUNCTION','TRIGGER','TYPE','SEQUENCE','MATERIALIZED VIEW','SYNONYM') " +
                              "order by object_name, object_type) where rownum <= 15";
                    foreach (var r in ctx.Ide.Query(sql, 15).Rows)
                        items.Add(new JObject { ["label"] = owner != null ? $"{r[0]}.{r[1]}" : r[1], ["detail"] = r[2].ToLowerInvariant(), ["insert"] = owner != null ? $"{r[0]}.{r[1]}" : r[1] });
                }
            }
            catch (Exception ex) { Util.Log.Warn("Mention suggestions (database) failed: " + ex.Message); }

            try
            {
                if (ctx.Config.HasWorkspace)
                {
                    var root = Workspace.Root(ctx);
                    foreach (var f in Workspace.EnumerateFiles(root, "*", true)
                                 .Select(f => Workspace.Relative(ctx, f).Replace('\\', '/'))
                                 .Where(f => !f.StartsWith(".") && f.IndexOf(query.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) >= 0)
                                 .Take(10))
                        items.Add(new JObject { ["label"] = f, ["detail"] = "file", ["insert"] = f });
                }
            }
            catch (Exception ex) { Util.Log.Warn("Mention suggestions (files) failed: " + ex.Message); }
            return items;
        }
    }
}
