using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlsqlDevAgent.Util;

namespace PlsqlDevAgent.Agent
{
    /// <summary>
    /// Skills from a web server: an entry of the setting Skills that is an http(s) URL. The plug-in keeps a copy in
    /// %APPDATA%\PlsqlDevAgent\skills-cache and reads the skills from there like from a folder, so they also work while
    /// the server cannot be reached (then the last copy is used). The copy is refreshed in the background after
    /// <see cref="RefreshAfter"/> and every time the settings page shows the skills. The URL may name
    ///  - a zip file with skill folders (e.g. the skills folder zipped, or the download of a repository): every folder
    ///    with a SKILL.md in it is a skill, at any depth;
    ///  - an index (JSON) listing the files relative to the index:
    ///    {"files": ["release-script/SKILL.md", "release-script/examples/install.sql"]};
    ///  - a single SKILL.md.
    /// Nothing from the server is run; paths that would leave the copy's folder are refused.
    /// </summary>
    public static class RemoteSkills
    {
        public static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
        private const int MaxDownloadBytes = 20 * 1024 * 1024;
        internal const int MaxFileBytes = 5 * 1024 * 1024;
        internal const long MaxTotalBytes = 50L * 1024 * 1024;
        internal const int MaxFiles = 500;
        private const string InfoFile = ".plpilot-source.json";

        public static bool IsUrl(string entry) =>
            (entry ?? "").Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) || (entry ?? "").Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        public static string CacheRoot => Path.Combine(Path.GetDirectoryName(AgentConfig.FilePath) ?? "", "skills-cache");

        /// <summary>The state of the copy of one URL.</summary>
        public sealed class Mirror
        {
            public string Url;
            /// <summary>Folder of the copy (null: there is none).</summary>
            public string Dir;
            /// <summary>When the copy was downloaded (local time).</summary>
            public DateTime? Downloaded;
            /// <summary>Why the last download failed (the copy, if any, is older), or null.</summary>
            public string Error;
            /// <summary>Downloaded just now (not the copy of an earlier download).</summary>
            public bool Fresh;

            public string Describe()
            {
                var time = Downloaded?.ToString("g") ?? ""; // in the format of Windows
                if (Error == null) return "✔ " + L.T(Fresh ? "{0}: downloaded now" : "{0}: copy of {1}", Url, time);
                return Dir != null ? "✖ " + L.T("{0}: {1} – using the copy of {2}", Url, Error, time) : "✖ " + L.T("{0}: {1}", Url, Error);
            }
        }

        private sealed class SourceInfo
        {
            public string Url;
            public DateTime Downloaded;
            public string Format;
        }

        private static readonly object Lock = new object();
        private static readonly HashSet<string> Refreshing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Folder of the copy of <paramref name="url"/>: host name and a hash of the URL.</summary>
        public static string DirFor(string url)
        {
            string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "web";
            using (var sha = SHA1.Create())
            {
                var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url.Trim().ToLowerInvariant()))).Replace("-", "").Substring(0, 12).ToLowerInvariant();
                return Path.Combine(CacheRoot, new string(host.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_').ToArray()) + "-" + hash);
            }
        }

        /// <summary>
        /// The copy of the skills at <paramref name="url"/>. Downloaded now when there is none yet or <paramref name="refresh"/>
        /// is set (settings page); otherwise an outdated copy is used and refreshed in the background.
        /// </summary>
        public static Mirror Get(string url, AgentConfig cfg, bool refresh)
        {
            url = url.Trim();
            var dir = DirFor(url);
            var info = ReadInfo(dir);
            if (info != null && !refresh)
            {
                if (DateTime.Now - info.Downloaded > RefreshAfter) RefreshInBackground(url, cfg);
                return new Mirror { Url = url, Dir = dir, Downloaded = info.Downloaded };
            }
            try
            {
                lock (Lock) Download(url, cfg, dir);
                return new Mirror { Url = url, Dir = dir, Downloaded = ReadInfo(dir)?.Downloaded ?? DateTime.Now, Fresh = true };
            }
            catch (Exception ex)
            {
                var message = Describe(url, ex);
                Log.Warn($"Skills from {url} could not be downloaded: {message}");
                return info != null
                    ? new Mirror { Url = url, Dir = dir, Downloaded = info.Downloaded, Error = message }
                    : new Mirror { Url = url, Error = message };
            }
        }

        private static void RefreshInBackground(string url, AgentConfig cfg)
        {
            lock (Refreshing) if (!Refreshing.Add(url)) return;
            var copy = cfg.Clone();
            Task.Run(() =>
            {
                try
                {
                    lock (Lock) Download(url, copy, DirFor(url));
                    SkillsLoader.Invalidate(); // the next request reads the new copy
                }
                catch (Exception ex) { Log.Warn($"Skills from {url} could not be refreshed (the last copy stays in use): {Describe(url, ex)}"); }
                finally { lock (Refreshing) Refreshing.Remove(url); }
            });
        }

        private static SourceInfo ReadInfo(string dir)
        {
            try
            {
                var file = Path.Combine(dir, InfoFile);
                return File.Exists(file) ? JsonConvert.DeserializeObject<SourceInfo>(File.ReadAllText(file, Encoding.UTF8)) : null;
            }
            catch { return null; }
        }

        private static string Describe(string url, Exception ex)
        {
            ex = ex is AggregateException ae && ae.InnerExceptions.Count == 1 ? ae.InnerException : ex;
            if (ex is HttpRequestException hre) return HttpFactory.DescribeConnectionError(url, hre);
            if (ex is TaskCanceledException || ex is OperationCanceledException) return L.T("no answer within {0} s", (int)RequestTimeout.TotalSeconds);
            return ex.Message;
        }

        /// <summary>
        /// Downloads the skills at <paramref name="url"/> (zip, index or single SKILL.md) into the folder
        /// <paramref name="target"/>; returns the format. Throws with a readable message (/skill shows it, too).
        /// </summary>
        internal static string Fetch(string url, AgentConfig cfg, string target)
        {
            var uri = new Uri(url);
            using (var http = new HttpClient(HttpFactory.Handler(cfg.UseSystemProxy, cfg.TrustedCertificates, cfg.SkillsWindowsLogin)) { Timeout = RequestTimeout })
            {
                try
                {
                    Directory.CreateDirectory(target);
                    var bytes = Get(http, uri, MaxDownloadBytes, main: true);
                    string format;
                    if (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K' && bytes[2] == 3 && bytes[3] == 4)
                    {
                        ExtractZip(bytes, target);
                        format = "zip";
                    }
                    else
                    {
                        var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');
                        var trimmed = text.TrimStart();
                        if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
                        {
                            DownloadIndex(http, uri, text, target);
                            format = "index";
                        }
                        else if (SkillsLoader.FrontMatter(text, out _).Count > 0 || uri.AbsolutePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                        {
                            var segments = uri.AbsolutePath.Trim('/').Split('/');
                            WriteSingleSkill(text, segments.Length >= 2 ? segments[segments.Length - 2] : "skill", target);
                            format = "skill";
                        }
                        else throw new InvalidDataException(L.T("The address is neither a zip file, an index (JSON with \"files\") nor a SKILL.md."));
                    }
                    if (!Directory.EnumerateFiles(target, SkillsLoader.FileName, SearchOption.AllDirectories).Any())
                        throw new InvalidDataException(L.T("The download contains no SKILL.md."));
                    return format;
                }
                catch (Exception ex) when (!(ex is InvalidDataException)) { throw new InvalidDataException(Describe(url, ex), ex); }
            }
        }

        /// <summary>One SKILL.md as &lt;target&gt;/&lt;name&gt;/SKILL.md (the name from its header, else <paramref name="fallbackName"/>).</summary>
        internal static void WriteSingleSkill(string text, string fallbackName, string target)
        {
            SkillsLoader.FrontMatter(text, out _).TryGetValue("name", out var name);
            if (string.IsNullOrWhiteSpace(name)) name = fallbackName;
            Write(target, SafeSegment(name.Trim().ToLowerInvariant()) + "/" + SkillsLoader.FileName, Encoding.UTF8.GetBytes(text));
        }

        /// <summary>Downloads the skills into a new folder and replaces the copy with it (the old copy stays if anything fails).</summary>
        private static void Download(string url, AgentConfig cfg, string dir)
        {
            var tmp = dir + ".new-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                string format;
                try { format = Fetch(url, cfg, tmp); }
                catch (InvalidDataException ex) when (ex.InnerException != null) { throw ex.InnerException; } // described by Get's caller
                File.WriteAllText(Path.Combine(tmp, InfoFile), JsonConvert.SerializeObject(new SourceInfo { Url = url, Downloaded = DateTime.Now, Format = format }), Encoding.UTF8);

                // replace the old copy
                if (Directory.Exists(dir))
                {
                    var old = dir + ".old-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    Directory.Move(dir, old);
                    try { Directory.Delete(old, true); } catch (Exception ex) { Log.Warn($"Old copy of skills {old} not deleted: {ex.Message}"); }
                }
                Directory.Move(tmp, dir);
                Log.Info($"Skills downloaded from {url} ({format}) to {dir}");
            }
            finally
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            }
        }

        private static byte[] Get(HttpClient http, Uri uri, int maxBytes, bool main = false)
        {
            using (var response = http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new InvalidDataException(L.T("access denied (HTTP {0}). If the server needs your Windows login, switch on \"Send Windows login to skill servers\".", (int)response.StatusCode));
                if (!response.IsSuccessStatusCode)
                    throw new InvalidDataException(main
                        ? L.T("the server answered HTTP {0} {1}", (int)response.StatusCode, response.ReasonPhrase)
                        : L.T("{0} answered HTTP {1} {2}", uri, (int)response.StatusCode, response.ReasonPhrase));
                using (var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var ms = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ms.Write(buffer, 0, n);
                        if (ms.Length > maxBytes) throw new InvalidDataException(L.T("{0} is too large (more than {1} MB).", uri, maxBytes / 1024 / 1024));
                    }
                    return ms.ToArray();
                }
            }
        }

        /// <summary>The files of an index, relative to the index's URL.</summary>
        private static void DownloadIndex(HttpClient http, Uri indexUri, string json, string tmp)
        {
            JToken token;
            try { token = JToken.Parse(json); }
            catch (JsonException ex) { throw new InvalidDataException(L.T("The index is not valid JSON: {0}", ex.Message)); }
            var files = (token is JArray a ? a : token["files"] as JArray)?.Select(f => (string)f).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            if (files == null || files.Count == 0) throw new InvalidDataException(L.T("The index has no \"files\" list."));
            if (files.Count > MaxFiles) throw new InvalidDataException(L.T("The index lists more than {0} files.", MaxFiles));
            long total = 0;
            foreach (var file in files)
            {
                var rel = SafeRelative(file);
                var bytes = Get(http, new Uri(indexUri, string.Join("/", rel.Split('/').Select(Uri.EscapeDataString))), MaxFileBytes);
                total += bytes.Length;
                if (total > MaxTotalBytes) throw new InvalidDataException(L.T("The skills are larger than {0} MB in total.", MaxTotalBytes / 1024 / 1024));
                Write(tmp, rel, bytes);
            }
        }

        internal static void ExtractZip(byte[] bytes, string tmp)
        {
            using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            {
                var entries = zip.Entries.Where(e => !e.FullName.EndsWith("/") && !e.FullName.EndsWith("\\")).ToList();
                if (entries.Count > MaxFiles) throw new InvalidDataException(L.T("The zip file contains more than {0} files.", MaxFiles));
                long total = 0;
                foreach (var entry in entries)
                {
                    var rel = SafeRelative(entry.FullName);
                    if (entry.Length > MaxFileBytes) throw new InvalidDataException(L.T("{0} in the zip file is larger than {1} MB.", rel, MaxFileBytes / 1024 / 1024));
                    total += entry.Length;
                    if (total > MaxTotalBytes) throw new InvalidDataException(L.T("The skills are larger than {0} MB in total.", MaxTotalBytes / 1024 / 1024));
                    using (var s = entry.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        Write(tmp, rel, ms.ToArray());
                    }
                }
            }
        }

        /// <summary>A relative path that stays inside the copy's folder ("a/b/SKILL.md"); anything else is refused.</summary>
        private static string SafeRelative(string path)
        {
            var p = (path ?? "").Replace('\\', '/').Trim();
            var parts = p.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.StartsWith("/") || p.Contains(":") || parts.Length == 0 || parts.Any(s => s == "." || s == "..") ||
                parts.Any(s => s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || parts[0].Equals(InfoFile, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T("Refused the path \"{0}\": only relative paths inside the skills are allowed.", path));
            return string.Join("/", parts);
        }

        private static string SafeSegment(string name) =>
            SkillsLoader.NamePattern.IsMatch(name) ? name : "skill";

        private static void Write(string root, string rel, byte[] bytes)
        {
            var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T("Refused the path \"{0}\": only relative paths inside the skills are allowed.", rel));
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, bytes);
        }
    }
}
