using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PlsqlDevAgent.Agent.Tools;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent
{
    /// <summary>A command could not be carried out; the message is shown to the user as it is.</summary>
    public sealed class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }

    /// <summary>
    /// /skill: without arguments lists the skills; "/skill name text" starts the skill – if it is not there (yet), the
    /// skill sources are read again and the web addresses downloaded again first, so a skill just published on the team's
    /// share or server can be used right away; "/skill address" installs the skills found at a web address, a folder, a
    /// zip file or a SKILL.md into the personal skills folder.
    /// </summary>
    public static class SkillCommand
    {
        public const string Name = "skill";

        /// <summary>An address to install from rather than the name of a skill.</summary>
        public static bool IsAddress(string arg)
        {
            var s = (arg ?? "").Trim().Trim('"');
            if (s.Length == 0) return false;
            return RemoteSkills.IsUrl(s) || s.StartsWith(@"\\") || Regex.IsMatch(s, @"^[A-Za-z]:[\\/]") || s.StartsWith("%") || s.StartsWith(".")
                   || s.Contains("\\") || s.Contains("/") || s.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>"release-script ticket 4711" → ("release-script", "ticket 4711").</summary>
        public static (string Name, string Args) Split(string args)
        {
            var m = Regex.Match(args ?? "", @"^\s*/?(\S+)(?:\s+([\s\S]*))?$");
            return m.Success ? (m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value.Trim() : "") : ("", "");
        }

        /// <summary>
        /// The message that starts the skill <paramref name="name"/>. Not found among the skills as read now: the sources
        /// are read again and the web addresses downloaded again (<paramref name="notice"/> tells the user), then it is
        /// looked up once more. Throws <see cref="CommandException"/> with what exists when it cannot be found.
        /// </summary>
        public static Task<string> ResolveAsync(AgentConfig cfg, string name, string rest, Action<string> notice, CancellationToken ct) => Task.Run(() =>
        {
            if (!cfg.SkillsEnabled) throw new CommandException(L.T("Skills are switched off (Settings → Instructions & Rules → Use skills)."));
            var all = SkillsLoader.Load(cfg);
            var skill = SkillsLoader.Find(all.Where(s => s.Usable), name);
            bool pulled = false;
            if (skill == null)
            {
                int web = SkillsLoader.ConfiguredEntries(cfg).Count(RemoteSkills.IsUrl);
                notice?.Invoke(web > 0
                    ? L.T("The skill {0} is not here yet: reading the skill folders again and downloading the skills of {1} web address(es)…", name, web)
                    : L.T("The skill {0} is not here yet: reading the skill folders again…", name));
                ct.ThrowIfCancellationRequested();
                all = SkillsLoader.Load(cfg, refreshRemote: true);
                skill = SkillsLoader.Find(all.Where(s => s.Usable), name);
                pulled = skill != null;
            }
            ct.ThrowIfCancellationRequested();
            if (skill == null) throw new CommandException(NotFound(cfg, all, name));
            SkillsLoader.Invalidate(); // the commands list (/name) gets the skill, too
            if (pulled) notice?.Invoke(L.T("Found the skill {0} in {1}.", skill.Name, skill.Origin ?? skill.Dir));
            Log.Info($"/skill {skill.Name}{(pulled ? " (pulled from the sources)" : "")}");
            return SkillsLoader.Invocation(skill, rest);
        }, ct);

        private static string NotFound(AgentConfig cfg, List<SkillsLoader.Skill> all, string name)
        {
            var same = all.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Any(s => s.Error == null && !s.Enabled)) return L.T("The skill {0} is switched off in the settings (Settings → Skills).", name);
            var broken = same.FirstOrDefault(s => s.Error != null);
            if (broken != null) return L.T("The skill {0} cannot be used: {1}", name, L.T(broken.Error));
            var usable = all.Where(s => s.Usable).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();
            var similar = usable.Where(s => s.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            var errors = all.Where(s => s.Source == "web" && s.Error != null && s.Name == null).Select(s => s.Origin + ": " + s.Error).ToList();
            var sb = new StringBuilder(L.T("There is no skill named {0} in your skill sources (checked again just now).", name));
            if (similar.Count > 0) sb.Append(' ').Append(L.T("Did you mean {0}?", string.Join(", ", similar.Select(s => "/" + s))));
            sb.Append(' ').Append(usable.Count > 0 ? L.T("Available: {0}.", string.Join(", ", usable)) : L.T("No skills are available yet."));
            if (errors.Count > 0) sb.Append(' ').Append(L.T("Not reachable: {0}.", string.Join("; ", errors)));
            sb.Append(' ').Append(L.T("To install a skill from a web address, a folder or a zip file: /skill <address>."));
            return sb.ToString();
        }

        /// <summary>/skill without a name: the skills as Markdown (reads the folders – not on the UI thread).</summary>
        public static string ListMarkdown(AgentConfig cfg)
        {
            var sb = new StringBuilder("**/skill**\n\n");
            if (!cfg.SkillsEnabled) return sb.Append(L.T("Skills are switched off (Settings → Instructions & Rules → Use skills).")).ToString();
            var skills = SkillsLoader.Load(cfg).Where(s => s.Usable).OrderBy(s => s.Name).ToList();
            if (skills.Count == 0) sb.Append(L.T("No skills yet.")).Append("\n\n");
            else
            {
                sb.Append(L.T("Your skills:")).Append("\n\n");
                foreach (var s in skills)
                    sb.Append($"- `/{s.Name}` – {Shorten(s.Description)} _({L.T(SourceLabel(s.Source))})_\n");
                sb.Append('\n');
            }
            return sb.Append(L.T("`/skill name text` starts a skill – one that is not here yet is pulled from your skill sources first. `/skill address` installs skills from a web address, a folder, a zip file or a SKILL.md into your personal skills folder.")).ToString();
        }

        private static string SourceLabel(string source) =>
            source == "plug-in" ? "Plug-in folder" : source == "team" ? "Skills folder" : source == "web" ? "Web server" : source == "project" ? "Project folder" : "Personal";

        private static string Shorten(string s)
        {
            s = (s ?? "").Replace('\n', ' ').Trim();
            return s.Length > 140 ? s.Substring(0, 139) + "…" : s;
        }

        // ------------------------------------------------------------------ install from an address

        public sealed class InstallResult
        {
            public string Address;
            public List<(SkillsLoader.Skill Skill, bool Replaced)> Installed = new List<(SkillsLoader.Skill, bool)>();
            public List<string> Problems = new List<string>();

            public string Markdown()
            {
                var sb = new StringBuilder($"**/skill {Address}**\n\n");
                if (Installed.Count > 0)
                {
                    sb.Append(L.T("Installed into your personal skills folder ({0}):", SkillsLoader.PersonalSkillsDir)).Append("\n\n");
                    foreach (var (s, replaced) in Installed)
                        sb.Append($"- `/{s.Name}` – {Shorten(s.Description)}{(replaced ? " _(" + L.T("updated: the previous version was replaced") + ")_" : "")}\n");
                    sb.Append('\n').Append(L.T("Start it with `/name` or `/skill name`.")).Append('\n');
                }
                if (Problems.Count > 0)
                {
                    sb.Append('\n').Append(L.T("Not installed:")).Append('\n');
                    foreach (var p in Problems) sb.Append("- ").Append(p).Append('\n');
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// Installs the skills at <paramref name="address"/> (http(s) URL of a zip / index / SKILL.md, a folder, a zip
        /// file or a SKILL.md) into the personal skills folder; a skill of the same name there is replaced. Throws
        /// <see cref="CommandException"/> when nothing can be installed.
        /// </summary>
        public static InstallResult Install(string address, AgentConfig cfg)
        {
            address = (address ?? "").Trim().Trim('"');
            var result = new InstallResult { Address = address };
            var tmp = Path.Combine(Path.GetTempPath(), "plpilot-skill-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                try
                {
                    if (RemoteSkills.IsUrl(address)) RemoteSkills.Fetch(address, cfg, tmp);
                    else CopyLocal(RulesLoader.Expand(address), tmp);
                }
                catch (InvalidDataException ex) { throw new CommandException(L.T("Nothing installed from {0}: {1}", address, ex.Message)); }
                catch (IOException ex) { throw new CommandException(L.T("Nothing installed from {0}: {1}", address, ex.Message)); }
                catch (UnauthorizedAccessException ex) { throw new CommandException(L.T("Nothing installed from {0}: {1}", address, ex.Message)); }

                var files = Directory.EnumerateFiles(tmp, SkillsLoader.FileName, SearchOption.AllDirectories).OrderBy(f => f.Length).ToList();
                if (files.Count == 0) throw new CommandException(L.T("Nothing installed from {0}: it contains no SKILL.md.", address));
                Directory.CreateDirectory(SkillsLoader.PersonalSkillsDir);
                var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    var skill = SkillsLoader.ReadFile(file, "personal");
                    var rel = file.Substring(tmp.Length).TrimStart('\\');
                    if (skill.Error != null) { result.Problems.Add($"{rel}: {L.T(skill.Error)}"); continue; }
                    if (!done.Add(skill.Name)) { result.Problems.Add(L.T("{0}: a second skill named {1}", rel, skill.Name)); continue; }
                    var dest = Path.Combine(SkillsLoader.PersonalSkillsDir, skill.Name);
                    bool replaced = Directory.Exists(dest);
                    if (replaced) Directory.Delete(dest, true);
                    CopyDirectory(skill.Dir, dest);
                    var installed = SkillsLoader.ReadFile(Path.Combine(dest, SkillsLoader.FileName), "personal");
                    result.Installed.Add((installed, replaced));
                    Log.Info($"Skill {skill.Name} installed from {address} into {dest}{(replaced ? " (replaced)" : "")}");
                }
                if (result.Installed.Count == 0) throw new CommandException(L.T("Nothing installed from {0}:", address) + " " + string.Join("; ", result.Problems));
                SkillsLoader.Invalidate();
                return result;
            }
            finally
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            }
        }

        /// <summary>A folder (with skills at any depth), a zip file or one SKILL.md (with the files next to it) into <paramref name="target"/>.</summary>
        private static void CopyLocal(string path, string target)
        {
            Directory.CreateDirectory(target);
            if (Directory.Exists(path)) { CopyDirectory(path, target); return; }
            if (!File.Exists(path)) throw new CommandException(L.T("Nothing installed from {0}: the folder or file does not exist.", path));
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(path).Length > 20L * 1024 * 1024) throw new InvalidDataException(L.T("{0} is too large (more than {1} MB).", path, 20));
                RemoteSkills.ExtractZip(File.ReadAllBytes(path), target);
            }
            else if (Path.GetFileName(path).Equals(SkillsLoader.FileName, StringComparison.OrdinalIgnoreCase))
                CopyDirectory(Path.GetDirectoryName(path), Path.Combine(target, new DirectoryInfo(Path.GetDirectoryName(path)).Name));
            else if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                RemoteSkills.WriteSingleSkill(TextFile.Read(path, out _), Path.GetFileNameWithoutExtension(path), target);
            else throw new CommandException(L.T("Nothing installed from {0}: give a folder, a zip file, a SKILL.md or a web address.", path));
        }

        /// <summary>Copies a folder within the download limits (files, size); version control folders are left out.</summary>
        private static void CopyDirectory(string source, string target)
        {
            int files = 0;
            long bytes = 0;
            var root = Path.GetFullPath(source).TrimEnd('\\');
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(root.Length).TrimStart('\\');
                if (rel.Split('\\').Any(p => p == ".git" || p == ".svn" || p == "node_modules")) continue;
                if (++files > RemoteSkills.MaxFiles) throw new InvalidDataException(L.T("The folder contains more than {0} files.", RemoteSkills.MaxFiles));
                bytes += new FileInfo(file).Length;
                if (bytes > RemoteSkills.MaxTotalBytes) throw new InvalidDataException(L.T("The skills are larger than {0} MB in total.", RemoteSkills.MaxTotalBytes / 1024 / 1024));
                var dest = Path.Combine(target, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(file, dest, true);
            }
        }
    }
}
