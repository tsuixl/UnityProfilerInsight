using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class ClaudeCliProvider : CliAIProvider
    {
        private const string SettingsFile = "claude-settings.json";
        private static readonly IReadOnlyList<string> SupportedEfforts = Array.AsReadOnly(new[] { "low", "medium", "high", "xhigh", "max" });
        private static readonly AIModelCatalog Catalog = new AIModelCatalog(
            new[] { "fable", "opus", "sonnet", "haiku" }.Select(id => new AIModelInfo(id, efforts: SupportedEfforts)));

        public ClaudeCliProvider(CliExecutableLocator locator, ICliProcessRunner runner, string configuredPath = null)
            : base(locator, runner, "claude", configuredPath, "claude auth login", "auth", "status", "--json")
        {
        }

        public override AIChannel Channel => AIChannel.ClaudeCli;
        public override string DisplayName => "Claude Code CLI";
        public override IReadOnlyList<string> Efforts => SupportedEfforts;

        public override AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return Catalog;
        }

        protected override bool ReadLoginStatus(CliProcessResult result)
        {
            try
            {
                var fields = JsonFields.ReadObject(result.Stdout);
                if (fields.TryGetValue("loggedIn", out var loggedIn))
                {
                    if (loggedIn == "false")
                        return false;
                    if (loggedIn == "true" && result.ExitCode == 0)
                        return true;
                }
            }
            catch (FormatException)
            {
            }

            EnsureSuccess(result);
            throw new AIProviderException("Claude Code CLI returned an unreadable sign-in status. Run claude auth status in a terminal.");
        }

        protected override string RequestInDirectory(string executable, AIAnalysisRequest request, string effort,
            string directory, CancellationToken cancellation)
        {
            File.WriteAllText(Path.Combine(directory, SettingsFile), "{\"disableAllHooks\":true}", CliProcessRunner.Utf8);
            var isBatchScript = CliExecutableLocator.IsBatchScript(executable);
            // 首轮 cmd 参数转义无法保证批处理包装器后续转发目录路径的方式。
            var sourceDirectories = isBatchScript ? Array.Empty<string>() : ExistingSourceDirectories(request);
            var arguments = new List<string> { "-p", "--output-format", "json" };
            if (!isBatchScript)
                arguments.AddRange(new[] { "--json-schema", request.Schema });
            AddModel(arguments, request.Model);
            if (effort != null)
                arguments.AddRange(new[] { "--effort", effort });
            if (sourceDirectories.Length != 0)
            {
                arguments.Add("--add-dir");
                arguments.AddRange(sourceDirectories);
            }
            arguments.AddRange(new[]
            {
                "--tools", sourceDirectories.Length == 0 ? "" : "Read,Grep,Glob",
                "--disable-slash-commands", "--no-session-persistence", "--strict-mcp-config",
                "--permission-mode", "dontAsk", "--setting-sources", "", "--settings", SettingsFile
            });

            var prompt = BuildSourcePrompt(request, sourceDirectories, "Use Read, Grep, and Glob to inspect source files.");
            var result = Run(executable, arguments, prompt, directory, request.Timeout, cancellation);
            string structured = null;
            string reportText = null;
            var output = result.Stdout.Trim();
            try
            {
                var messages = output.StartsWith("[", StringComparison.Ordinal)
                    ? JsonFields.ReadArray(output)
                    : new List<string> { output };
                foreach (var message in messages)
                {
                    var fields = JsonFields.ReadObject(message);
                    if (fields.TryGetValue("is_error", out var failed) && failed == "true")
                    {
                        if (fields.TryGetValue("subtype", out var subtype) && subtype == "\"error_max_structured_output_retries\"")
                            throw new AIProviderException("Claude Code CLI could not generate a report that matched the output schema.");
                        throw new AIProviderException("Claude Code CLI reported an analysis error. Check the CLI in a terminal and try again.");
                    }

                    if (fields.TryGetValue("structured_output", out var payload) && payload != "null")
                        structured = payload;
                    if (fields.TryGetValue("result", out var text) && text[0] == '"')
                        reportText = JsonUtility.FromJson<ResultEnvelope>(message)?.result;
                }
            }
            catch (Exception error) when (error is FormatException || error is ArgumentException)
            {
                EnsureSuccess(result);
                throw new AIProviderException("Claude Code CLI returned an unrecognized JSON response.");
            }

            EnsureSuccess(result);
            if (structured != null)
                return structured;
            if (!string.IsNullOrWhiteSpace(reportText))
                return reportText;
            throw new AIProviderException("Claude Code CLI returned no report.");
        }

        [Serializable]
        private sealed class ResultEnvelope
        {
            public string result;
        }
    }
}
