using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class CodexCliProvider : CliAIProvider
    {
        private const string SchemaFile = "report-schema.json";
        private const string ReportFile = "report.json";
        private const int ModelListOutputLimit = 8 * 1024 * 1024;
        private const int MaxConfigBytes = 1024 * 1024;
        private const string UnexpectedModelList = "Codex CLI returned an unexpected model list.";
        private static readonly IReadOnlyList<string> SupportedEfforts = Array.AsReadOnly(new[] { "low", "medium", "high", "xhigh" });
        private static readonly Regex SandboxSetting = new Regex(@"^sandbox\s*=\s*([""'])(elevated|unelevated)\1\s*(?:#.*)?$");
        private readonly Func<string> readConfig;

        public CodexCliProvider(CliExecutableLocator locator, ICliProcessRunner runner, string configuredPath = null,
            Func<string> readConfig = null)
            : base(locator, runner, "codex", configuredPath, "codex login", "login", "status")
        {
            this.readConfig = readConfig ?? ReadConfig;
        }

        public override AIChannel Channel => AIChannel.CodexCli;
        public override string DisplayName => "Codex CLI";
        public override IReadOnlyList<string> Efforts => SupportedEfforts;

        public override AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation)
        {
            return WithExecutable("fetching models", cancellation, (executable, directory) =>
            {
                var result = Run(executable, new[] { "debug", "models" }, null, directory, timeout, cancellation,
                    ModelListOutputLimit);
                if (result.ExitCode != 0)
                    throw new AIProviderException(UnexpectedModelList);

                ModelList list;
                try
                {
                    list = JsonUtility.FromJson<ModelList>(result.Stdout);
                }
                catch (ArgumentException)
                {
                    throw new AIProviderException(UnexpectedModelList);
                }
                if (list?.models == null)
                    throw new AIProviderException(UnexpectedModelList);

                // 分析调用带 --ignore-user-config，用户自定义 Provider 不会加载，带 Provider 前缀的模型无法使用。
                var models = list.models
                    .Where(model => model?.visibility == "list" && !string.IsNullOrWhiteSpace(model.slug) && !model.slug.Contains("/"))
                    .Select(model => new AIModelInfo(model.slug,
                        string.IsNullOrWhiteSpace(model.default_reasoning_level) ? null : model.default_reasoning_level,
                        model.supported_reasoning_levels?.Select(level => level?.effort)
                            .Where(effort => !string.IsNullOrWhiteSpace(effort))));
                return new AIModelCatalog(models);
            });
        }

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

        protected override string RequestInDirectory(string executable, AIAnalysisRequest request, string effort,
            string directory, CancellationToken cancellation)
        {
            var projectRoot = ExistingProjectRoot(request);
            File.WriteAllText(Path.Combine(directory, SchemaFile), request.Schema, CliProcessRunner.Utf8);
            var arguments = new List<string>
            {
                "exec", "--ephemeral", "--skip-git-repo-check", "-s", "read-only",
                "--ignore-user-config", "--ignore-rules", "--no-subagents"
            };
            if (projectRoot == null)
                arguments.AddRange(new[] { "--disable", "shell_tool" });
            else
            {
                // --ignore-user-config 会丢掉批准策略和 Windows 沙箱设置。codex exec 无法交互，默认策略会直接拒绝命令。
                arguments.AddRange(new[] { "-c", "approval_policy=never" });
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    arguments.AddRange(new[] { "-c", "windows.sandbox=" + (ParseWindowsSandbox(readConfig()) ?? "unelevated") });
            }
            arguments.AddRange(new[] { "--disable", "hooks", "--disable", "plugins", "-c", "web_search=disabled" });
            if (effort != null)
                arguments.AddRange(new[] { "-c", "model_reasoning_effort=" + effort });
            AddModel(arguments, request.Model);
            arguments.AddRange(new[] { "--output-schema", SchemaFile, "--output-last-message", ReportFile, "-" });

            // read-only 沙箱不限制读取范围，允许读取的目录只能通过提示词约束。
            var prompt = BuildSourcePrompt(request, projectRoot,
                "Inspect source using only read-only shell commands such as rg, Get-Content, and Get-ChildItem.");
            var result = Run(executable, arguments, prompt, directory, request.Timeout, cancellation);
            EnsureSuccess(result);

            var report = new FileInfo(Path.Combine(directory, ReportFile));
            if (!report.Exists)
                throw new AIProviderException("Codex CLI did not write a report.");
            if (report.Length > AnalysisReportParser.MaxLength * 4)
                throw new AIProviderException("Codex CLI returned a report that exceeded the size limit.");
            return File.ReadAllText(report.FullName, CliProcessRunner.Utf8);
        }

        internal static string ParseWindowsSandbox(string config)
        {
            if (string.IsNullOrEmpty(config))
                return null;

            using var reader = new StringReader(config);
            var inWindows = false;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.StartsWith("[", StringComparison.Ordinal))
                    inWindows = line == "[windows]";
                else if (inWindows)
                {
                    var match = SandboxSetting.Match(line);
                    if (match.Success)
                        return match.Groups[2].Value;
                }
            }
            return null;
        }

        private static string ReadConfig()
        {
            try
            {
                var configDirectory = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (string.IsNullOrEmpty(configDirectory))
                {
                    var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (string.IsNullOrEmpty(profile))
                        return null;
                    configDirectory = Path.Combine(profile, ".codex");
                }

                using var stream = File.OpenRead(Path.Combine(configDirectory, "config.toml"));
                if (stream.Length > MaxConfigBytes)
                    return null;
                using var reader = new BinaryReader(stream);
                var bytes = reader.ReadBytes(MaxConfigBytes + 1);
                if (bytes.Length > MaxConfigBytes)
                    return null;
                return CliProcessRunner.Utf8.GetString(bytes).TrimStart('\uFEFF');
            }
            catch (Exception error) when (ProjectSourceAccess.IsFileError(error))
            {
                return null;
            }
        }

        [Serializable]
        private sealed class ModelList
        {
            public ModelFields[] models;
        }

        [Serializable]
        private sealed class ModelFields
        {
            public string slug;
            public string visibility;
            public string default_reasoning_level;
            public ReasoningLevel[] supported_reasoning_levels;
        }

        [Serializable]
        private sealed class ReasoningLevel
        {
            public string effort;
        }
    }
}
