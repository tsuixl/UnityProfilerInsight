using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal abstract class CliAIProvider : IAIProvider, IAIModelCatalogSource, ICliExecutableSource
    {
        private readonly CliExecutableLocator locator;
        private readonly ICliProcessRunner runner;
        private readonly string binary;
        private readonly string configuredPath;
        private readonly string loginCommand;
        private readonly string[] statusArguments;

        protected CliAIProvider(CliExecutableLocator locator, ICliProcessRunner runner, string binary,
            string configuredPath, string loginCommand, params string[] statusArguments)
        {
            this.locator = locator;
            this.runner = runner;
            this.binary = binary;
            this.configuredPath = configuredPath;
            this.loginCommand = loginCommand;
            this.statusArguments = statusArguments;
        }

        public abstract AIChannel Channel { get; }
        public abstract string DisplayName { get; }
        public abstract IReadOnlyList<string> Efforts { get; }
        public abstract AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation);

        public CliExecutableLocation LocateExecutable() => locator.Locate(binary, configuredPath);

        public AIProviderStatus GetStatus(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var executable = locator.Find(binary, configuredPath);
            if (executable == null)
                return new AIProviderStatus(AIAvailability.NotInstalled,
                    $"{DisplayName} was not found. Install it and run {loginCommand} in a terminal.");

            return InTemporaryDirectory("checking sign-in", cancellation, directory =>
            {
                var result = runner.Run(executable, statusArguments, null, directory, TimeSpan.FromSeconds(10), cancellation);
                return ReadLoginStatus(result)
                    ? new AIProviderStatus(AIAvailability.Available, $"{DisplayName} is signed in.")
                    : new AIProviderStatus(AIAvailability.NotSignedIn,
                        $"{DisplayName} is not signed in. Run {loginCommand} in a terminal.");
            });
        }

        public string Request(AIAnalysisRequest request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var effort = ValidateEffort(request.Effort);
            return WithExecutable("analyzing the frame", cancellation, (executable, directory) =>
                RequestInDirectory(executable, request, effort, directory, cancellation));
        }

        protected T WithExecutable<T>(string operation, CancellationToken cancellation, Func<string, string, T> act)
        {
            cancellation.ThrowIfCancellationRequested();
            var executable = locator.Find(binary, configuredPath);
            if (executable == null)
                throw new AIProviderException($"{DisplayName} was not found. Install it and run {loginCommand} in a terminal.");

            return InTemporaryDirectory(operation, cancellation, directory => act(executable, directory));
        }

        protected abstract bool ReadLoginStatus(CliProcessResult result);

        protected abstract string RequestInDirectory(string executable, AIAnalysisRequest request, string effort,
            string directory, CancellationToken cancellation);

        protected static string[] ExistingSourceDirectories(AIAnalysisRequest request)
        {
            return request.Source?.Directories.Where(Directory.Exists).ToArray() ?? Array.Empty<string>();
        }

        protected static string BuildSourcePrompt(AIAnalysisRequest request, IReadOnlyList<string> sourceDirectories,
            string toolInstruction)
        {
            if (sourceDirectories.Count == 0)
                return request.Prompt;

            return request.Prompt + "\n\n## Project source access\n" +
                $"Project root: {request.Source.ProjectRoot}\n" +
                "Read-only source directories (only these):\n- " + string.Join("\n- ", sourceDirectories) + "\n" +
                toolInstruction + "\n" +
                "Inspect files only. Do not modify, create, or delete files, access anything outside the listed directories, " +
                "use the network, or launch other programs.\n" +
                "In the report, use paths relative to the project root with / separators, for example Assets/Scripts/Foo.cs.";
        }

        protected CliProcessResult Run(string executable, IReadOnlyList<string> arguments, string prompt,
            string directory, TimeSpan timeout, CancellationToken cancellation,
            int stdoutLimit = CliProcessRunner.DefaultOutputLimit)
        {
            return runner.Run(executable, arguments, prompt, directory, timeout, cancellation, stdoutLimit);
        }

        internal static string ValidateEffort(string effort)
        {
            if (string.IsNullOrWhiteSpace(effort))
                return null;
            if (effort.Length > 16)
                throw new AIProviderException("The configured reasoning effort is invalid.");
            foreach (var character in effort)
                if (character < 'a' || character > 'z')
                    throw new AIProviderException("The configured reasoning effort is invalid.");
            return effort;
        }

        protected static void AddModel(List<string> arguments, string model)
        {
            if (string.IsNullOrWhiteSpace(model))
                return;

            model = model.Trim();
            if (model[0] == '-')
                throw new AIProviderException("The configured model name cannot start with a hyphen.");
            arguments.Add("--model");
            arguments.Add(model);
        }

        protected void EnsureSuccess(CliProcessResult result)
        {
            if (result.ExitCode != 0)
                throw new AIProviderException(FormattableString.Invariant(
                    $"{DisplayName} exited with code {result.ExitCode}. Check the CLI in a terminal and try again."));
        }

        private T InTemporaryDirectory<T>(string operation, CancellationToken cancellation, Func<string, T> act)
        {
            var directory = string.Empty;
            try
            {
                directory = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var result = act(directory);
                cancellation.ThrowIfCancellationRequested();
                return result;
            }
            catch (TimeoutException)
            {
                throw new AIProviderException($"{DisplayName} timed out while {operation}.");
            }
            catch (DecoderFallbackException)
            {
                throw new AIProviderException($"{DisplayName} returned output that was not valid UTF-8.");
            }
            catch (Exception error) when (IsEnvironmentError(error))
            {
                cancellation.ThrowIfCancellationRequested();
                throw new AIProviderException($"{DisplayName} could not complete its local CLI operation while {operation}. " +
                    "Check that the executable and system temporary directory are accessible.");
            }
            finally
            {
                if (directory.Length != 0)
                {
                    try
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                    catch (Exception error) when (IsEnvironmentError(error))
                    {
                        // 保留原始调用结果。取消时进程退出与文件句柄关闭可能不同步。
                    }
                }
            }
        }

        private static bool IsEnvironmentError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
                error is ArgumentException || error is NotSupportedException || error is SecurityException;
        }
    }
}
