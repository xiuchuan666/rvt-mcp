using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RvtMcp.Plugin
{
    public static class CaptureOutputPath
    {
        public static string NormalizeOrDefault(string outputPath, string imageFormat)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                var format = (imageFormat ?? "png").ToLowerInvariant();
                var ext = format == "jpeg" ? "jpg" : format;
                var guid = Guid.NewGuid().ToString("N").Substring(0, 8);
                var fileName = $"capture-{DateTime.Now:yyyyMMdd-HHmmss}-{guid}.{ext}";
                return Path.Combine(PathAllowlist.CapturesDirectory, fileName);
            }
            return outputPath;
        }

        /// <summary>Folders the owner added with captureRoots / BIMWRIGHT_CAPTURE_ROOTS; empty when unset or unreadable.</summary>
        public static IReadOnlyList<string> ConfiguredRoots()
        {
            try { return RvtMcpConfig.LoadReadOnly().CaptureRootsOrEmpty; }
            catch { return new string[0]; }
        }

        public const int RetentionDays = 30;
        public const long RetentionBytes = 200L * 1024 * 1024;

        // The name NormalizeOrDefault generates, plus the view suffix Revit appends to it.
        private static readonly Regex Generated = new Regex(@"^capture-\d{8}-\d{6}-[0-9a-f]{8}.*\.(png|jpg)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Bounds the captures folder the way log groups are bounded: generated captures older than
        /// <paramref name="days"/> go, then the oldest until the rest fits <paramref name="budget"/>. Only files
        /// with a generated name directly in <paramref name="directory"/> are touched; a file the caller named
        /// is never deleted. Never throws: a capture must not fail because an old one is locked.
        /// <c>BIMWRIGHT_KEEP_ALL_LOGS</c> keeps every capture.
        /// </summary>
        public static int PruneGenerated(string directory, string keep, DateTime utcNow, int days = RetentionDays, long budget = RetentionBytes)
        {
            var deleted = 0;
            if (LogRetentionPolicy.KeepAll) return 0;
            try
            {
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return 0;
                var files = new DirectoryInfo(directory).GetFiles("capture-*")
                    .Where(f => Generated.IsMatch(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
                var total = files.Sum(f => f.Length);
                var cutoff = utcNow.AddDays(-days);
                foreach (var file in files)
                {
                    if (string.Equals(file.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
                    if (file.LastWriteTimeUtc >= cutoff && total <= budget) break;
                    try { var length = file.Length; file.Delete(); total -= length; deleted++; }
                    catch { }
                }
            }
            catch { }
            return deleted;
        }

        /// <summary>Every folder a capture may be written into, as full paths.</summary>
        public static string[] AllowedRoots()
        {
            var roots = new List<string> { PathAllowlist.TempDirectory, PathAllowlist.UserTempDirectory, PathAllowlist.CapturesDirectory };
            roots.AddRange(ConfiguredRoots());
            var distinct = new List<string>();
            foreach (var root in roots)
                if (!distinct.Exists(r => string.Equals(r.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
                    distinct.Add(root);
            return distinct.ToArray();
        }

        /// <summary>Error text for <paramref name="path"/>, or null when it resolves inside an allowed folder.</summary>
        public static string Validate(string path) => TryResolve(path, out _, out var error) ? null : error;

        internal static string Validate(string path, IReadOnlyList<string> extraRoots)
            => TryResolve(path, out _, out var error, extraRoots) ? null : error;

        /// <summary>
        /// Resolves a caller-supplied capture path to the absolute path the export writes, or explains why it
        /// cannot. A forward-slash path and a backslash path are the same path; a bare file name is resolved
        /// inside the captures folder, the default save location. Only the final location is judged: it must
        /// stay inside %TEMP%, the captures folder or a configured captureRoots folder, so the allowed set is
        /// unchanged. A path whose separators were lost in transit is reported as such instead of being echoed
        /// back as a nonsense suggestion.
        /// </summary>
        public static bool TryResolve(string path, out string resolved, out string error)
            => TryResolve(path, out resolved, out error, ConfiguredRoots());

        internal static bool TryResolve(string path, out string resolved, out string error, IReadOnlyList<string> extraRoots)
        {
            resolved = null;
            error = null;

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "output_path is required after normalization.";
                return false;
            }

            if (path.IndexOf("%TEMP%", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.IndexOf("%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var temp = PathAllowlist.TempDirectory;
                var captures = PathAllowlist.CapturesDirectory;
                error = $"output_path contains unexpanded environment variables like %TEMP% or %LOCALAPPDATA%. " +
                        $"You must expand these to their absolute folder paths before calling this tool. " +
                        $"Resolved allowlist roots: %TEMP% is '{temp}', and %LOCALAPPDATA%\\Bimwright\\rvt-mcp\\captures\\ is '{captures}'.";
                return false;
            }

            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            {
                error = "UNC paths are not allowed.";
                return false;
            }
            if (path.Contains(".."))
            {
                error = "output_path cannot contain '..'.";
                return false;
            }

            var mangled = SeparatorLossHint(path);
            if (mangled != null)
            {
                error = mangled;
                return false;
            }

            try
            {
                // A bare file name is the documented shorthand for "save under captures", the default
                // folder. Anything rooted is taken as written, with either separator.
                var candidate = Path.IsPathRooted(path) ? path : Path.Combine(PathAllowlist.CapturesDirectory, path);

                // '/', '\' and case are not part of the path's identity on Windows, but an empty or '.'
                // segment is a typo: normalizing it silently would write somewhere the caller did not name.
                var normalizedInput = candidate.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                var full = Path.GetFullPath(candidate);
                if (!string.Equals(full, normalizedInput, StringComparison.OrdinalIgnoreCase))
                {
                    error = "output_path must be canonical: it has an empty or '.' path segment. " +
                            "Send one of the allowed folders as a plain absolute path, or a bare file name to save under the captures folder.";
                    return false;
                }

                var temp = PathAllowlist.TempDirectory;
                var captures = PathAllowlist.CapturesDirectory;

                if (PathAllowlist.IsUnderTempOrCaptures(full) || IsUnderAny(full, extraRoots))
                {
                    resolved = full;
                    return true;
                }

                var allowed = $"output_path must be inside %TEMP% ({temp}) or %LOCALAPPDATA%\\Bimwright\\rvt-mcp\\captures\\ ({captures})";
                foreach (var root in extraRoots) allowed += $" or {root}";
                // Paths in an error text are masked on the way out, so the response also carries them as allowed_roots.
                // What the agent can do itself comes first; the setting is the owner's to change.
                error = allowed + "; allowed_roots lists the full paths. Omit output_path (the response returns saved_path) or use one of these folders, " +
                        "then copy the file where it is needed. To allow another folder, the user adds it to captureRoots in " +
                        $"rvtmcp.config.json or to {RvtMcpConfig.EnvCaptureRoots} (';' separated) in the Revit process environment.";
                return false;
            }
            catch (Exception ex)
            {
                error = $"Invalid output_path: {ex.Message}";
                return false;
            }
        }

        private static bool IsUnderAny(string fullPath, IReadOnlyList<string> roots)
        {
            if (roots == null) return false;
            foreach (var root in roots)
                if (PathAllowlist.IsUnderRoot(fullPath, root)) return true;
            return false;
        }

        /// <summary>
        /// Recognizes the two shapes a Windows path takes when its backslashes were consumed as JSON escapes
        /// before the request reached Revit: a drive-relative path (<c>C:Users...</c>, no separator after the
        /// colon) and one carrying the control characters <c>\r</c>, <c>\v</c>, <c>\t</c>, <c>\f</c>, <c>\0</c>
        /// turn into. Both would otherwise resolve somewhere unrelated and be reported as an unrelated refusal.
        /// </summary>
        internal static string SeparatorLossHint(string path)
        {
            var control = false;
            foreach (var ch in path)
                if (char.IsControl(ch)) { control = true; break; }

            var driveRelative = path.Length > 2 && char.IsLetter(path[0]) && path[1] == ':'
                && path[2] != '\\' && path[2] != '/';

            if (!control && !driveRelative) return null;

            var howToFix = "Send the path with its separators escaped in JSON (double every backslash, e.g. " +
                           "\"C:\\\\Users\\\\me\\\\view.png\") or with forward slashes (\"C:/Users/me/view.png\").";
            if (control)
                return "output_path contains control characters, which means some of its backslashes were read as " +
                       "JSON escapes on the way here (\\r, \\v, \\t, \\f and \\0 are escape sequences). " + howToFix;
            return "output_path looks like a Windows path whose backslashes were dropped on the way here " +
                   "(received a drive-relative path with no separator after the drive letter). " + howToFix;
        }
    }
}
