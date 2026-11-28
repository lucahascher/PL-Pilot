using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlsqlDevAgent.Agent.Tools
{
    /// <summary>Loads a skill (its instructions) or another file of a skill; see <see cref="SkillsLoader"/>.</summary>
    internal sealed class LoadSkillTool : AgentTool
    {
        public const string ToolName = "load_skill";
        public override string Name => ToolName;
        public override string Description =>
            "Loads a skill: instructions for a particular kind of task, written by the user or the team (the available skills are " +
            "listed in the system prompt under # Skills). Call it first when a request matches the description of a skill, then " +
            "follow the instructions it returns. With file, reads another file of the skill (an example, reference or template " +
            "the instructions mention).";
        public override JObject Parameters => Schema(
            Req("name", "string", "Name of the skill, as listed under # Skills."),
            Opt("file", "string", "Optional: another file of the skill, relative to its folder (e.g. examples/install.sql)."));
        public override string Summarize(JObject args) => Str(args, "name", "") + (Str(args, "file") is string f && f.Length > 0 ? " · " + f : "");

        public override Task<string> ExecuteAsync(JObject args, ToolContext ctx) => Task.Run(() => Load(args, ctx));

        private static string Load(JObject args, ToolContext ctx)
        {
            var skills = SkillsLoader.Available(ctx.Config);
            if (skills.Count == 0) return "No skills are available (the user has none or switched them off).";
            var skill = SkillsLoader.Find(skills, ReqStr(args, "name"));
            if (skill == null) return $"There is no skill named \"{Str(args, "name")}\". Available skills: {string.Join(", ", skills.Select(s => s.Name))}.";
            var file = (Str(args, "file") ?? "").Trim();
            if (file.Length == 0 || file.Equals(SkillsLoader.FileName, StringComparison.OrdinalIgnoreCase)) return SkillsLoader.Block(skill);

            // only files inside the skill's folder
            string full;
            try { full = Path.GetFullPath(Path.Combine(skill.Dir, file.TrimStart('\\', '/'))); }
            catch (Exception ex) { return $"Invalid file name \"{file}\": {ex.Message}"; }
            var root = Path.GetFullPath(skill.Dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var others = SkillsLoader.OtherFiles(skill);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return $"Not read: \"{file}\" is outside the folder of the skill {skill.Name}. Its files: {(others.Count > 0 ? string.Join(", ", others) : "(none)")}.";
            if (!File.Exists(full))
                return $"The skill {skill.Name} has no file \"{file}\". Its files: {(others.Count > 0 ? string.Join(", ", others) : "(none)")}.";
            if (new FileInfo(full).Length > 5 * 1024 * 1024) return $"\"{file}\" is too large to read (more than 5 MB).";
            var text = TextFile.Read(full, out _);
            if (text.IndexOf('\0') >= 0) return $"\"{file}\" is not a text file.";
            return $"<skill_file skill=\"{skill.Name}\" path=\"{full.Substring(root.Length).Replace('\\', '/')}\">\n" +
                   Db.Truncate(text.Replace("\r\n", "\n").TrimEnd(), ctx.Config.ToolOutputLimit) + "\n</skill_file>";
        }
    }
}
