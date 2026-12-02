using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PlsqlDevAgent.Agent.Tools;

namespace PlsqlDevAgent.Agent
{
    /// <summary>
    /// Skills in the format other AI coding tools use (Agent Skills): a folder with a SKILL.md – a header with name and
    /// description (YAML front matter), then the instructions – and optionally further files the instructions refer to
    /// (references, examples, templates). The system prompt lists only the names and descriptions; the agent loads a
    /// skill with load_skill when a request matches it, and the user can start one with /name.
    /// Skills are found in (a later source replaces a skill of the same name from an earlier one):
    ///  1. the "skills" folder next to the plug-in (shipped with it by the team),
    ///  2. the entries of the setting Skills (several separated by ;): folders, e.g. on a network share, and http(s) URLs
    ///     of an internal web server (a local copy is kept, see <see cref="RemoteSkills"/>),
    ///  3. the personal folder %APPDATA%\PlsqlDevAgent\skills,
    ///  4. .plsqlagent\skills in the project folder (also .claude\skills, .opencode\skill(s) and .agents\skills, so skills
    ///     written for other tools work too).
    /// The plug-in starts no programs: scripts in a skill folder can be read, not run.
    /// </summary>
    public static class SkillsLoader
    {
        public const string FileName = "SKILL.md";
        public const int MaxSkills = 100;
        public const int MaxDescriptionChars = 1024;
        /// <summary>Most characters of the skill list in the system prompt (longer descriptions are shortened).</summary>
        public const int MaxCatalogChars = 16000;
        public const int MaxSkillChars = 100000;

        /// <summary>Skill names: lower case letters, digits, - and _ (they are also slash commands).</summary>
        public static readonly Regex NamePattern = new Regex("^[a-z0-9][a-z0-9_-]{0,63}$");

        private static readonly string[] ProjectFolders =
        {
            Path.Combine(".plsqlagent", "skills"), Path.Combine(".claude", "skills"), Path.Combine(".opencode", "skill"),
            Path.Combine(".opencode", "skills"), Path.Combine(".agents", "skills"),
        };

        public sealed class Skill
        {
            public string Name;
            public string Description;
            /// <summary>Folder of the skill and its SKILL.md.</summary>
            public string Dir, File;
            /// <summary>"plug-in", "team", "web", "personal" or "project".</summary>
            public string Source;
            /// <summary>For skills from a web server: the URL of the setting (the files are a local copy).</summary>
            public string Origin;
            public bool Enabled = true;
            /// <summary>Why the skill cannot be used (no description, invalid name …), or null.</summary>
            public string Error;
            /// <summary>Another skill of the same name from a later source replaces this one.</summary>
            public string ReplacedBy;
            public bool Usable => Error == null && ReplacedBy == null && Enabled;
        }

        public static string PluginSkillsDir => Path.Combine(Path.GetDirectoryName(typeof(SkillsLoader).Assembly.Location) ?? "", "skills");

        public static string PersonalSkillsDir => Path.Combine(Path.GetDirectoryName(AgentConfig.FilePath) ?? "", "skills");

        /// <summary>The entries of the setting Skills: folders (%VARIABLES% expanded) and http(s) URLs, in their order.</summary>
        public static List<string> ConfiguredEntries(AgentConfig cfg) =>
            (cfg.SkillsPath ?? "").Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => RemoteSkills.IsUrl(e) ? e.Trim() : RulesLoader.Expand(e)).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>The configured folders of the setting Skills (without the URLs).</summary>
        public static List<string> ConfiguredDirs(AgentConfig cfg) => ConfiguredEntries(cfg).Where(e => !RemoteSkills.IsUrl(e)).ToList();

        /// <summary>The places searched for skills, in order, with their source ("web": a URL).</summary>
        public static List<KeyValuePair<string, string>> Dirs(AgentConfig cfg)
        {
            var dirs = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(PluginSkillsDir, "plug-in") };
            dirs.AddRange(ConfiguredEntries(cfg).Select(d => new KeyValuePair<string, string>(d, RemoteSkills.IsUrl(d) ? "web" : "team")));
            dirs.Add(new KeyValuePair<string, string>(PersonalSkillsDir, "personal"));
            if (cfg.HasWorkspace)
                dirs.AddRange(ProjectFolders.Select(f => new KeyValuePair<string, string>(Path.Combine(cfg.WorkspaceDir, f), "project")));
            return dirs;
        }

        // ---- cache: the chat looks the skills up for slash commands on the UI thread; a network share can be slow ----
        private sealed class CacheEntry
        {
            public List<Skill> Skills;
            public DateTime Time;
            public bool Refreshing;
        }
        private static readonly object CacheLock = new object();
        /// <summary>By configuration (the chat's and the one shown in the settings page may differ).</summary>
        private static readonly Dictionary<string, CacheEntry> Cache = new Dictionary<string, CacheEntry>();
        private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

        private static string CacheKey(AgentConfig cfg) => string.Join("|", cfg.SkillsPath, cfg.WorkspaceDir,
            string.Join(",", cfg.DisabledSkills ?? new List<string>()), PersonalSkillsDir);

        /// <summary>Forgets the cached skills (settings saved, a skill created or edited).</summary>
        public static void Invalidate()
        {
            lock (CacheLock) foreach (var e in Cache.Values) e.Time = DateTime.MinValue;
        }

        /// <summary>
        /// All skills found (also switched off ones, replaced ones and ones with errors); reads the folders now. Skills of
        /// a URL come from its local copy; <paramref name="refreshRemote"/> downloads them again first (settings page).
        /// <paramref name="remote"/> receives the state of each URL.
        /// </summary>
        public static List<Skill> Load(AgentConfig cfg, bool refreshRemote = false, List<RemoteSkills.Mirror> remote = null)
        {
            var key = CacheKey(cfg);
            var all = new List<Skill>();
            foreach (var dir in Dirs(cfg))
            {
                if (all.Count >= MaxSkills * 2) break;
                if (dir.Value != "web") { AddDir(all, dir.Key, dir.Value); continue; }
                var mirror = RemoteSkills.Get(dir.Key, cfg, refreshRemote);
                remote?.Add(mirror);
                if (mirror.Dir == null) { all.Add(new Skill { Dir = null, File = dir.Key, Source = "web", Origin = dir.Key, Error = mirror.Error }); continue; }
                int before = all.Count;
                AddDir(all, mirror.Dir, "web", recursive: true);
                foreach (var s in all.Skip(before)) s.Origin = dir.Key;
            }
            // a later source replaces a skill of the same name
            var byName = new Dictionary<string, Skill>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in all.Where(s => s.Error == null))
            {
                if (byName.TryGetValue(s.Name, out var earlier)) earlier.ReplacedBy = s.File;
                byName[s.Name] = s;
            }
            var disabled = new HashSet<string>(cfg.DisabledSkills ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var s in all) s.Enabled = s.Name == null || !disabled.Contains(s.Name);
            int usable = 0;
            foreach (var s in all.Where(s => s.Usable))
                if (++usable > MaxSkills) s.Error = $"more than {MaxSkills} skills: not loaded";
            lock (CacheLock)
            {
                if (Cache.Count > 8 && !Cache.ContainsKey(key)) Cache.Clear();
                if (!Cache.TryGetValue(key, out var entry)) Cache[key] = entry = new CacheEntry();
                entry.Skills = all;
                entry.Time = DateTime.UtcNow;
            }
            return all;
        }

        /// <summary>The skills the agent may use now (read from the folders unless read in the last seconds).</summary>
        public static List<Skill> Available(AgentConfig cfg)
        {
            if (!cfg.SkillsEnabled) return new List<Skill>();
            List<Skill> list = null;
            lock (CacheLock)
                if (Cache.TryGetValue(CacheKey(cfg), out var e) && e.Skills != null && DateTime.UtcNow - e.Time < CacheLifetime) list = e.Skills;
            return (list ?? Load(cfg)).Where(s => s.Usable).ToList();
        }

        /// <summary>
        /// The skills as last read, without reading any folder (for the UI thread); an outdated list is refreshed in the
        /// background. Empty until the folders were read once.
        /// </summary>
        public static List<Skill> Cached(AgentConfig cfg)
        {
            if (!cfg.SkillsEnabled) return new List<Skill>();
            var key = CacheKey(cfg);
            List<Skill> list;
            bool refresh;
            lock (CacheLock)
            {
                if (!Cache.TryGetValue(key, out var entry)) Cache[key] = entry = new CacheEntry();
                list = entry.Skills;
                refresh = (list == null || DateTime.UtcNow - entry.Time >= CacheLifetime) && !entry.Refreshing;
                if (refresh) entry.Refreshing = true;
            }
            if (refresh)
            {
                var copy = cfg.Clone();
                Task.Run(() =>
                {
                    try { Load(copy); }
                    catch (Exception ex) { Util.Log.Warn("Reading the skills failed: " + ex.Message); }
                    finally { lock (CacheLock) if (Cache.TryGetValue(key, out var e)) e.Refreshing = false; }
                });
            }
            return (list ?? new List<Skill>()).Where(s => s.Usable).ToList();
        }

        public static Skill Find(IEnumerable<Skill> skills, string name)
        {
            name = (name ?? "").Trim().TrimStart('/').Trim();
            return skills.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <param name="recursive">Skill folders at any depth (the copy of a download, e.g. a zipped repository).</param>
        private static void AddDir(List<Skill> list, string dir, string source, bool recursive = false)
        {
            try
            {
                if (!Directory.Exists(dir))
                {
                    if (source == "team") list.Add(new Skill { Dir = dir, File = dir, Source = source, Error = "folder not found" });
                    return;
                }
                if (recursive)
                {
                    foreach (var file in Directory.EnumerateFiles(dir, FileName, SearchOption.AllDirectories)
                                 .OrderBy(f => f.Count(c => c == '\\')).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxSkills))
                        list.Add(Read(file, source));
                    return;
                }
                // the folder may itself be one skill
                if (System.IO.File.Exists(Path.Combine(dir, FileName))) { list.Add(Read(Path.Combine(dir, FileName), source)); return; }
                foreach (var sub in Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var file = Path.Combine(sub, FileName);
                    if (System.IO.File.Exists(file)) list.Add(Read(file, source));
                }
            }
            catch (Exception ex)
            {
                list.Add(new Skill { Dir = dir, File = dir, Source = source, Error = ex.Message });
            }
        }

        /// <summary>Reads one SKILL.md (its header is checked; problems are in Error).</summary>
        internal static Skill ReadFile(string file, string source) => Read(file, source);

        private static Skill Read(string file, string source)
        {
            var skill = new Skill { File = file, Dir = Path.GetDirectoryName(file), Source = source };
            try
            {
                var header = FrontMatter(TextFile.Read(file, out _), out var body);
                header.TryGetValue("name", out var name);
                skill.Name = (string.IsNullOrWhiteSpace(name) ? Path.GetFileName(skill.Dir) : name).Trim().ToLowerInvariant();
                header.TryGetValue("description", out var description);
                // without a header: the first line of text describes the skill
                if (string.IsNullOrWhiteSpace(description))
                    description = body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#") && !l.StartsWith("<!--")) ?? "";
                skill.Description = Shorten(Regex.Replace(description, @"\s+", " ").Trim(), MaxDescriptionChars);
                if (!NamePattern.IsMatch(skill.Name))
                    skill.Error = $"invalid name \"{skill.Name}\": use lower case letters, digits, - and _ (at most 64 characters)";
                else if (skill.Description.Length == 0)
                    skill.Error = "no description: add \"description:\" to the header (what the skill does and when to use it)";
            }
            catch (Exception ex)
            {
                skill.Name = Path.GetFileName(skill.Dir).ToLowerInvariant();
                skill.Error = ex.Message;
            }
            return skill;
        }

        /// <summary>
        /// The YAML front matter of a Markdown file ("---" lines at the top): simple "key: value" pairs, quoted values,
        /// block values (| and >) and indented continuation lines. <paramref name="body"/> is the text after it.
        /// </summary>
        public static Dictionary<string, string> FrontMatter(string text, out string body)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var lines = (text ?? "").TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            body = string.Join("\n", lines);
            if (lines.Length == 0 || lines[0].Trim() != "---") return result;
            int end = Array.FindIndex(lines, 1, l => l.Trim() == "---" || l.Trim() == "...");
            if (end < 0) return result;
            body = string.Join("\n", lines.Skip(end + 1));

            string key = null;
            var value = new StringBuilder();
            bool literal = false;
            void Flush()
            {
                if (key != null) result[key] = literal ? value.ToString().TrimEnd() : value.ToString().Trim();
                key = null;
                value.Clear();
                literal = false;
            }
            for (int i = 1; i < end; i++)
            {
                var line = lines[i];
                var m = Regex.Match(line, @"^([A-Za-z][\w.-]*)\s*:(?:\s+(.*)|\s*)$");
                if (m.Success)
                {
                    Flush();
                    key = m.Groups[1].Value;
                    var v = m.Groups[2].Value.Trim();
                    if (Regex.IsMatch(v, @"^[|>][+-]?$")) literal = v[0] == '|';
                    else value.Append(Unquote(StripComment(v)));
                }
                else if (key != null && (line.Length == 0 || char.IsWhiteSpace(line[0])))
                {
                    var part = line.Trim();
                    if (literal) value.Append(value.Length > 0 ? "\n" : "").Append(part);
                    else if (part.Length > 0) value.Append(value.Length > 0 ? " " : "").Append(part);
                }
            }
            Flush();
            return result;
        }

        private static string StripComment(string v) =>
            v.StartsWith("\"") || v.StartsWith("'") ? v : Regex.Replace(v, @"\s+#.*$", "");

        private static string Unquote(string v)
        {
            if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') return v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
            if (v.Length >= 2 && v[0] == '\'' && v[v.Length - 1] == '\'') return v.Substring(1, v.Length - 2).Replace("''", "'");
            return v;
        }

        private static string Shorten(string s, int max) => s.Length > max ? s.Substring(0, max - 1) + "…" : s;

        /// <summary>The instructions of a skill (the text after the header).</summary>
        public static string Instructions(Skill skill)
        {
            FrontMatter(TextFile.Read(skill.File, out _), out var body);
            body = body.Trim();
            return body.Length > MaxSkillChars ? body.Substring(0, MaxSkillChars) + "\n[… cut: the skill is longer than " + MaxSkillChars + " characters]" : body;
        }

        /// <summary>The other files of a skill (relative paths), for the agent to read with load_skill and file.</summary>
        public static List<string> OtherFiles(Skill skill, int max = 50)
        {
            try
            {
                return Directory.EnumerateFiles(skill.Dir, "*", SearchOption.AllDirectories)
                    .Select(f => f.Substring(skill.Dir.Length).TrimStart('\\', '/').Replace('\\', '/'))
                    .Where(f => !f.Equals(FileName, StringComparison.OrdinalIgnoreCase) && !f.Split('/').Any(p => p.StartsWith(".")))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .Take(max)
                    .ToList();
            }
            catch (Exception ex)
            {
                Util.Log.Warn($"Files of skill {skill.Name}: {ex.Message}");
                return new List<string>();
            }
        }

        /// <summary>The skill block the agent gets (load_skill, /name).</summary>
        public static string Block(Skill skill)
        {
            var sb = new StringBuilder();
            sb.Append($"<skill name=\"{skill.Name}\">\n").Append(Instructions(skill)).Append("\n</skill>");
            var files = OtherFiles(skill);
            if (files.Count > 0)
                sb.Append("\nFurther files of this skill (read one with load_skill, name \"").Append(skill.Name)
                  .Append("\" and file, when the instructions refer to it): ").Append(string.Join(", ", files));
            return sb.ToString();
        }

        /// <summary>The message the agent gets when the user starts a skill with /name.</summary>
        public static string Invocation(Skill skill, string args) =>
            $"[The user started the skill \"{skill.Name}\" with /{skill.Name}. Follow its instructions; they are already loaded:]\n" +
            Block(skill) + "\n\n" + (string.IsNullOrWhiteSpace(args) ? "Apply the skill." : args.Trim());

        /// <summary>The skills section of the system prompt (null: no skills).</summary>
        public static string PromptSection(List<Skill> skills)
        {
            if (skills == null || skills.Count == 0) return null;
            var sb = new StringBuilder("# Skills\n")
                .Append("Skills are instructions for particular kinds of tasks, written by the user or the team. When a request matches the ")
                .Append("description of a skill, load it with load_skill FIRST – before other tools – and follow its instructions; they take ")
                .Append("precedence over the general guidance above (the company rules still apply). Load only skills that match the request. ")
                .Append("When the user starts a skill with /name, its instructions are already in the message.\n");
            int budget = MaxCatalogChars;
            foreach (var s in skills)
            {
                var line = $"- {s.Name}: {Shorten(s.Description, Math.Max(80, Math.Min(MaxDescriptionChars, budget - s.Name.Length - 4)))}\n";
                if (line.Length > budget) { sb.Append("- (more skills are not listed: the list is too long)\n"); break; }
                sb.Append(line);
                budget -= line.Length;
            }
            return sb.ToString();
        }

        // ---- creating and editing skills in the settings ----

        /// <summary>Where a new skill goes: the first configured skill folder, otherwise the personal folder.</summary>
        public static string NewSkillDir(AgentConfig cfg) => ConfiguredDirs(cfg).FirstOrDefault() ?? PersonalSkillsDir;

        /// <summary>Saves a skill. A new one (<paramref name="file"/> null) gets a folder named after its name in <paramref name="dir"/>.</summary>
        public static string Save(string file, string dir, string text)
        {
            text = (text ?? "").Replace("\r\n", "\n");
            var header = FrontMatter(text, out _);
            header.TryGetValue("name", out var name);
            name = (name ?? "").Trim().ToLowerInvariant();
            if (file == null)
            {
                if (!NamePattern.IsMatch(name))
                    throw new InvalidOperationException(Util.L.T("Enter the name of the skill in the header (name: …): lower case letters, digits, - and _."));
                file = Path.Combine(dir, name, FileName);
                if (System.IO.File.Exists(file)) throw new InvalidOperationException(Util.L.T("A skill named {0} already exists: {1}", name, file));
            }
            else if (name.Length > 0 && !NamePattern.IsMatch(name))
                throw new InvalidOperationException(Util.L.T("Enter the name of the skill in the header (name: …): lower case letters, digits, - and _."));
            if (!header.TryGetValue("description", out var description) || string.IsNullOrWhiteSpace(description))
                throw new InvalidOperationException(Util.L.T("Enter a description in the header (description: …): what the skill does and when the agent should use it."));
            RulesLoader.Save(file, text);
            Invalidate();
            return file;
        }

        public const string Template = @"---
name: release-script
description: Writes the installation script for a release of changed database objects, following our deployment conventions. Use it when the user asks for a release, deployment or installation script.
---

# Release script

<!-- Template: describe step by step how the agent should do this kind of task.
     Until the agent loads the skill it only sees the name and the description above, so the description says
     WHAT the skill does and WHEN to use it. The name is also the command: /release-script.
     Further files (examples, references, templates) may be put next to this file; mention them here,
     e.g. ""see example_install.sql"" – the agent reads them when it needs them. -->

## Steps
1. Find out which objects belong to the release (ask the user for the ticket or the list of objects if it is not given).
2. Check the dependencies of the objects with find_dependencies and order them so that every object comes after
   the objects it uses (types, tables, views, package specifications, package bodies, triggers).
3. Write `release/<ticket>/install.sql` into the project folder:
   - a header comment with ticket, author and date,
   - `whenever sqlerror exit failure rollback`,
   - one `@@<file>` line per object file, in dependency order,
   - at the end: recompile the invalid objects of the schema and list the ones that stay invalid.
4. Write the matching `release/<ticket>/rollback.sql`.
5. Report the files and the order of the objects.

## Rules
- No DML on production data in a release script without asking the user.
- Never use DROP in install.sql; changes of tables only with ALTER TABLE.
";

        public const string TemplateDe = @"---
name: release-skript
description: Schreibt das Installationsskript für ein Release geänderter Datenbankobjekte nach unseren Deployment-Konventionen. Verwenden, wenn der Benutzer ein Release-, Deployment- oder Installationsskript möchte.
---

# Release-Skript

<!-- Vorlage: Beschreiben Sie Schritt für Schritt, wie der Agent diese Art von Aufgabe erledigen soll.
     Bis der Agent den Skill lädt, sieht er nur den Namen und die Beschreibung oben – die Beschreibung sagt also,
     WAS der Skill tut und WANN er verwendet wird. Der Name ist zugleich der Befehl: /release-skript.
     Weitere Dateien (Beispiele, Referenzen, Vorlagen) können neben dieser Datei liegen; erwähnen Sie sie hier,
     z. B. „siehe beispiel_install.sql“ – der Agent liest sie, wenn er sie braucht. -->

## Schritte
1. Klären, welche Objekte zum Release gehören (nach dem Ticket oder der Objektliste fragen, falls sie fehlt).
2. Die Abhängigkeiten der Objekte mit find_dependencies prüfen und sie so ordnen, dass jedes Objekt nach den
   Objekten kommt, die es verwendet (Typen, Tabellen, Views, Package-Spezifikationen, Package-Bodies, Trigger).
3. `release/<ticket>/install.sql` in den Projektordner schreiben:
   - Kopfkommentar mit Ticket, Autor und Datum,
   - `whenever sqlerror exit failure rollback`,
   - je Objektdatei eine Zeile `@@<datei>`, in der Reihenfolge der Abhängigkeiten,
   - am Ende: ungültige Objekte des Schemas neu kompilieren und die weiterhin ungültigen auflisten.
4. Das passende `release/<ticket>/rollback.sql` schreiben.
5. Die Dateien und die Reihenfolge der Objekte melden.

## Regeln
- Keine DML auf Produktionsdaten in einem Release-Skript ohne Rückfrage.
- Niemals DROP in install.sql; Tabellen nur mit ALTER TABLE ändern.
";
    }
}
