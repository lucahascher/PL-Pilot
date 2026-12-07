using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent.Tools
{
    /// <summary>
    /// Where a tool call writes to – a file, an editor window, a database object, the memory – read from its arguments while
    /// the model is still writing them (incomplete JSON). The status line shows it, so the user sees where a long write goes
    /// before the call arrives (user request 2026-12).
    /// </summary>
    public static class WriteTargets
    {
        /// <summary>Tools that read or change the editor window of the request (named in the chat's tool line).</summary>
        public static readonly HashSet<string> EditorTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "edit_editor", "set_editor_text", "get_editor_text", "get_selected_text",
        };

        /// <param name="json">The arguments as far as the model has written them.</param>
        /// <param name="editorWindow">Name of the request's editor window for the user (null: unknown).</param>
        /// <returns>The target in the UI language, or null while it is not known (yet).</returns>
        public static string FromPartialArguments(string toolName, string json, string editorWindow)
        {
            json = json ?? "";
            switch (toolName)
            {
                case "write_file":
                case "edit_file":
                    return Value(json, "path", complete: true);
                case "edit_editor":
                case "set_editor_text":
                    return editorWindow ?? L.T("active editor");
                case "compile_plsql":
                {
                    if (Value(json, "file", complete: true) is string file) return file;
                    if (Regex.IsMatch(json, @"""from_editor""\s*:\s*true")) return editorWindow ?? L.T("active editor");
                    var source = Value(json, "source", complete: false);
                    return source == null ? null : UnitName(source);
                }
                case "edit_object_source":
                {
                    var name = Value(json, "name", complete: true);
                    if (name == null) return null;
                    var type = Value(json, "object_type", complete: true);
                    return string.IsNullOrWhiteSpace(type) ? name : type.ToUpperInvariant() + " " + name;
                }
                case "execute_sql":
                {
                    var sql = Value(json, "sql", complete: false);
                    return sql == null ? null : StatementTarget(sql);
                }
                case "open_new_window":
                    return L.T("new window");
                case "save_memory":
                    return L.T("memory");
                default:
                    return null;
            }
        }

        private static readonly Regex UnitPattern = new Regex(
            @"^\s*create\s+(?:or\s+replace\s+)?(?:(?:editionable|noneditionable)\s+)?(package\s+body|type\s+body|package|procedure|function|trigger|type|view)\s+" +
            @"((?:""[^""]+""|[\w$#]+)(?:\s*\.\s*(?:""[^""]+""|[\w$#]+))?)(?=[\s(])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"PACKAGE BODY EMP_API" from the beginning of a CREATE statement; null while the name is not complete.</summary>
        public static string UnitName(string source)
        {
            var m = UnitPattern.Match(source ?? "");
            if (!m.Success) return null;
            var type = Regex.Replace(m.Groups[1].Value, @"\s+", " ").ToUpperInvariant();
            var name = Regex.Replace(m.Groups[2].Value, @"\s+", "");
            return type + " " + (name.Contains("\"") ? name : name.ToUpperInvariant());
        }

        private static readonly Regex StatementPattern = new Regex(
            @"^\s*(insert\s+into|update|delete\s+from|delete|merge\s+into|truncate\s+table|drop\s+\w+|alter\s+\w+|comment\s+on\s+\w+|" +
            @"create\s+(?:or\s+replace\s+)?(?:(?:global\s+temporary|unique|bitmap|editionable|noneditionable|materialized)\s+)?\w+)\s+" +
            @"((?:""[^""]+""|[\w$#]+)(?:\s*\.\s*(?:""[^""]+""|[\w$#]+))?)(?=[\s(;,]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"UPDATE SCOTT.EMP", "CREATE TABLE T" or "PL/SQL block"; null while unknown.</summary>
        public static string StatementTarget(string sql)
        {
            var m = StatementPattern.Match(sql ?? "");
            if (m.Success)
            {
                var name = Regex.Replace(m.Groups[2].Value, @"\s+", "");
                return Regex.Replace(m.Groups[1].Value, @"\s+", " ").ToUpperInvariant() + " " + (name.Contains("\"") ? name : name.ToUpperInvariant());
            }
            return Regex.IsMatch(sql ?? "", @"^\s*(?:begin|declare)\b", RegexOptions.IgnoreCase) ? L.T("PL/SQL block") : null;
        }

        /// <summary>
        /// The string value of <paramref name="key"/> in (possibly incomplete) JSON, unescaped; null if the key is not there.
        /// <paramref name="complete"/>: only a value whose closing quote has arrived (a path that is still being written
        /// would show a wrong name).
        /// </summary>
        public static string Value(string json, string key, bool complete)
        {
            var m = Regex.Match(json ?? "", "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"");
            if (!m.Success) return null;
            var sb = new StringBuilder();
            for (int i = m.Index + m.Length; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i + 1 >= json.Length) break;
                char e = json[++i];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 >= json.Length) { i = json.Length; break; }
                        if (int.TryParse(json.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) sb.Append((char)code);
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
            return complete ? null : sb.ToString();
        }
    }
}
