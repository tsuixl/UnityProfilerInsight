using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class CodexCliProvider : CliAIProvider
    {
        private const string SchemaFile = "report-schema.json";
        private const string ReportFile = "report.json";

        public CodexCliProvider(CliExecutableLocator locator, ICliProcessRunner runner, string configuredPath = null)
            : base(locator, runner, "codex", configuredPath, "codex login", "login", "status")
        {
        }

        public override AIChannel Channel => AIChannel.CodexCli;
        public override string DisplayName => "Codex CLI";

        protected override bool ReadLoginStatus(CliProcessResult result)
        {
            foreach (var line in (result.Stdout + "\n" + result.Stderr).Split('\n'))
            {
                var status = line.Trim();
                if (result.ExitCode == 0 && status.StartsWith("Logged in", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (status.StartsWith("Not logged in", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            EnsureSuccess(result);
            throw new AIProviderException("Codex CLI returned an unreadable sign-in status. Run codex login status in a terminal.");
        }

        protected override string RequestInDirectory(string executable, string prompt, string model, string directory,
            TimeSpan timeout, CancellationToken cancellation)
        {
            File.WriteAllText(Path.Combine(directory, SchemaFile), AnalysisReportParser.Schema, CliProcessRunner.Utf8);
            var arguments = new List<string>
            {
                "exec", "--ephemeral", "--skip-git-repo-check", "-s", "read-only",
                "--ignore-user-config", "--ignore-rules", "--no-subagents",
                "--disable", "shell_tool", "--disable", "hooks", "--disable", "plugins",
                "-c", "web_search=disabled"
            };
            AddModel(arguments, model);
            arguments.AddRange(new[] { "--output-schema", SchemaFile, "--output-last-message", ReportFile, "-" });

            var result = Run(executable, arguments, prompt, directory, timeout, cancellation);
            EnsureSuccess(result);

            var report = new FileInfo(Path.Combine(directory, ReportFile));
            if (!report.Exists)
                throw new AIProviderException("Codex CLI did not write a report.");
            if (report.Length > AnalysisReportParser.MaxLength * 4)
                throw new AIProviderException("Codex CLI returned a report that exceeded the size limit.");
            return File.ReadAllText(report.FullName, CliProcessRunner.Utf8);
        }
    }
}
