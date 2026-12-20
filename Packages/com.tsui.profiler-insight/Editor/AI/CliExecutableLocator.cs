using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Tsui.ProfilerInsight.AI
{
    internal readonly struct CliExecutableLocation
    {
        public CliExecutableLocation(string path, bool isConfigured)
        {
            Path = path;
            IsConfigured = isConfigured;
        }

        public string Path { get; }
        public bool IsConfigured { get; }
    }

    internal sealed class CliExecutableLocator
    {
        private readonly bool windows;
        private readonly string path;
        private readonly string[] extensions;
        private readonly string[] commonDirectories;
        private readonly Func<string, bool> isExecutable;

        public CliExecutableLocator() : this(Environment.OSVersion.Platform == PlatformID.Win32NT,
            Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATHEXT"),
            GetCommonDirectories(), IsExecutable)
        {
        }

        internal CliExecutableLocator(bool windows, string path, string pathExtensions, string[] commonDirectories,
            Func<string, bool> isExecutable = null)
        {
            this.windows = windows;
            this.path = path;
            this.commonDirectories = commonDirectories;
            this.isExecutable = isExecutable ?? File.Exists;
            extensions = (string.IsNullOrWhiteSpace(pathExtensions) ? ".COM;.EXE;.BAT;.CMD" : pathExtensions)
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public string Find(string name, string configuredPath) => Locate(name, configuredPath).Path;

        public CliExecutableLocation Locate(string name, string configuredPath)
        {
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                var configured = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
                if (configured.StartsWith("~/", StringComparison.Ordinal) || configured.StartsWith("~\\", StringComparison.Ordinal))
                    configured = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), configured.Substring(2));
                if (Path.IsPathRooted(configured))
                {
                    var candidate = FindCandidate(configured);
                    if (candidate != null)
                        return new CliExecutableLocation(candidate, isConfigured: true);
                }
            }

            var directories = (path ?? string.Empty).Split(windows ? ';' : ':').Concat(commonDirectories);
            foreach (var entry in directories)
            {
                var directory = entry.Trim().Trim('"');
                if (!Path.IsPathRooted(directory))
                    continue;
                var candidate = FindCandidate(Path.Combine(directory, name));
                if (candidate != null)
                    return new CliExecutableLocation(candidate, isConfigured: false);
            }

            return default;
        }

        public static bool IsBatchScript(string path)
        {
            var extension = Path.GetExtension(path);
            return string.Equals(extension, ".cmd", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".bat", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ChildPath(string executable)
        {
            return string.Join(Path.PathSeparator.ToString(), new[] { Path.GetDirectoryName(executable) }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
                .Concat(GetCommonDirectories())
                .Where(directory => !string.IsNullOrWhiteSpace(directory))
                .Distinct(Environment.OSVersion.Platform == PlatformID.Win32NT ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
        }

        private string FindCandidate(string candidate)
        {
            if (!windows || Path.HasExtension(candidate))
                return isExecutable(candidate) ? candidate : null;

            foreach (var extension in extensions)
            {
                if (isExecutable(candidate + extension))
                    return candidate + extension;
            }

            return null;
        }

        private static bool IsExecutable(string path)
        {
            const int executePermission = 1;
            return File.Exists(path) && (Environment.OSVersion.Platform == PlatformID.Win32NT ||
                Access(path, executePermission) == 0);
        }

        [DllImport("libc", EntryPoint = "access", SetLastError = true)]
        private static extern int Access(string path, int mode);

        private static string[] GetCommonDirectories()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var localBin = Path.Combine(home, ".local", "bin");
            var npmPrefix = Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX");
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                return new[]
                {
                    localBin,
                    npmPrefix ?? string.Empty,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs")
                };
            }

            return new[]
            {
                localBin,
                Path.Combine(npmPrefix ?? string.Empty, "bin"),
                Path.Combine(home, ".npm-global", "bin"),
                "/usr/local/bin", "/opt/homebrew/bin", "/opt/local/bin", "/usr/bin", "/bin"
            };
        }
    }
}
