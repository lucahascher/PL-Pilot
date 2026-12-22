using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.RegularExpressions;
using PlsqlDevAgent.Ide;

namespace PlsqlDevAgent.Agent
{
    public enum GuardMode
    {
        /// <summary>Changes allowed (with the normal approvals).</summary>
        Normal,
        /// <summary>Read-only because "Read-only mode" is enabled in the settings.</summary>
        ReadOnlySetting,
        /// <summary>Read-only because the connection matches a protected pattern.</summary>
        Protected,
        /// <summary>Connection matches a protected pattern, but the user allowed changes for this session.</summary>
        ProtectedOverridden,
        /// <summary>The user locked this connection manually.</summary>
        Locked,
    }

    public sealed class GuardState
    {
        public GuardMode Mode;
        public string Connection;
        public string Pattern;
        /// <summary>The name the pattern matched (connection text or a name of the database itself).</summary>
        public string MatchedName;
        public bool ReadOnly => Mode == GuardMode.ReadOnlySetting || Mode == GuardMode.Protected || Mode == GuardMode.Locked;

        /// <summary>
        /// The agent has no database session of its own (PL/SQL Developer's session mode, or the setting "Separate session" is
        /// off): it must not change the database, because DDL would commit the user's open transaction and a rollback would
        /// undo the user's own changes. Reading, editor and file edits stay possible. Set by the agent session.
        /// </summary>
        public bool SharedSession;

        /// <summary>
        /// The user chose "local files only" in this chat (the plug-in's question before changing an object that also has local
        /// source files): the agent does not change the database at all – no approval card for a database change may come up,
        /// the user does not expect one (user report 2026-12-22). Set by the agent session.
        /// </summary>
        public bool LocalFilesOnly;

        /// <summary>Database-changing tools are not offered (shared session or "local files only").</summary>
        public bool DatabaseChangesOff => SharedSession || LocalFilesOnly;

        private string Matched => string.IsNullOrEmpty(MatchedName) || MatchedName == Connection ? "" : $", matched by the name {MatchedName}";

        public string Describe()
        {
            if (SharedSession && !ReadOnly)
                return "NOT ALLOWED TO CHANGE THE DATABASE: it has no database session of its own here, its statements would run in the user's " +
                       "PL/SQL Developer session (DDL would commit the user's open transaction). Reading the database and editor and file " +
                       "edits work as usual" + (Mode == GuardMode.ProtectedOverridden ? $"; CAUTION: {Connection} is a protected connection the user unlocked" : "");
            if (LocalFilesOnly && !ReadOnly)
                return "LOCAL FILES ONLY – NOT ALLOWED TO CHANGE THE DATABASE in this chat: the user chose that changes go to the local files of " +
                       "the project folder only (no compile, DDL or DML). Reading the database and file edits work as usual";
            switch (Mode)
            {
                case GuardMode.ReadOnlySetting: return "READ-ONLY (read-only mode is enabled in the settings)";
                case GuardMode.Protected: return $"READ-ONLY (connection {Connection} is protected by the pattern '{Pattern}'{Matched})";
                case GuardMode.ProtectedOverridden: return $"changes allowed, but CAUTION: {Connection} is a protected connection (pattern '{Pattern}'{Matched}) – the user unlocked it for this session";
                case GuardMode.Locked: return $"READ-ONLY (the user locked connection {Connection})";
                default: return "changes allowed (each change needs the user's approval)";
            }
        }
    }

    /// <summary>
    /// Production guard: connections matching configurable wildcard patterns (e.g. *PROD*) are read-only for
    /// the agent. The user can unlock a protected connection or lock any other connection for the current
    /// IDE session (not persisted, so a restart is always safe).
    /// </summary>
    public sealed class ConnectionGuard
    {
        private readonly ConcurrentDictionary<string, bool> _overrides = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <param name="databaseIdentity">Names of the database itself (IIde.DatabaseIdentity), matched as well.</param>
        public GuardState Evaluate(AgentConfig cfg, IdeContext ctx, string databaseIdentity = null)
        {
            var label = ctx != null && ctx.Connected ? $"{ctx.User}@{ctx.Database}" : "";
            var state = new GuardState { Connection = label, Pattern = MatchingPattern(cfg.ProtectedConnections, ctx, databaseIdentity, out var matched) };
            state.MatchedName = matched;
            if (cfg.ReadOnlyMode) { state.Mode = GuardMode.ReadOnlySetting; return state; }
            _overrides.TryGetValue(label, out var allow);
            bool hasOverride = _overrides.ContainsKey(label);
            if (state.Pattern != null)
                state.Mode = hasOverride && allow ? GuardMode.ProtectedOverridden : GuardMode.Protected;
            else
                state.Mode = hasOverride && !allow ? GuardMode.Locked : GuardMode.Normal;
            return state;
        }

        /// <summary>allow = true: unlock (protected connection); allow = false: lock; null: back to the configured default.</summary>
        public void SetOverride(string connection, bool? allow)
        {
            if (string.IsNullOrEmpty(connection)) return;
            if (allow.HasValue) _overrides[connection] = allow.Value;
            else _overrides.TryRemove(connection, out _);
        }

        public static string MatchingPattern(string patterns, IdeContext ctx, string databaseIdentity = null) =>
            MatchingPattern(patterns, ctx, databaseIdentity, out _);

        /// <summary>
        /// The first pattern matching the connection text (user@database, database) or one of the database's own names
        /// (database, unique and service name, container, server host, instance), so a protected database is also
        /// recognized when it is reached through an alias, EZConnect string or IP address.
        /// </summary>
        public static string MatchingPattern(string patterns, IdeContext ctx, string databaseIdentity, out string matched)
        {
            matched = null;
            if (ctx == null || !ctx.Connected || string.IsNullOrWhiteSpace(patterns)) return null;
            var candidates = new[] { $"{ctx.User}@{ctx.Database}", ctx.Database ?? "" }
                .Concat((databaseIdentity ?? "").Split('|').Select(n => n.Trim()).Where(n => n.Length > 0))
                .ToArray();
            foreach (var raw in patterns.Split(new[] { ';', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Trim();
                if (p.Length == 0) continue;
                var regex = "^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                matched = candidates.FirstOrDefault(c => Regex.IsMatch(c, regex, RegexOptions.IgnoreCase));
                if (matched != null) return p;
            }
            return null;
        }
    }
}
