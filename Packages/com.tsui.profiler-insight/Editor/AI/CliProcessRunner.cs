using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tsui.ProfilerInsight.AI
{
    internal interface ICliProcessRunner
    {
        CliProcessResult Run(string executable, IReadOnlyList<string> arguments, string input, string workingDirectory,
            TimeSpan timeout, CancellationToken cancellation, int stdoutLimit = CliProcessRunner.DefaultOutputLimit,
            bool tolerateInvalidUtf8 = false, IReadOnlyDictionary<string, string> environment = null);
    }

    internal sealed class CliProcessResult
    {
        public CliProcessResult(int exitCode, string stdout = "", string stderr = "")
        {
            ExitCode = exitCode;
            Stdout = stdout;
            Stderr = stderr;
        }

        public int ExitCode { get; }
        public string Stdout { get; }
        public string Stderr { get; }
    }

    internal sealed class CliProcessRunner : ICliProcessRunner
    {
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        internal const int DefaultOutputLimit = 1024 * 1024;

        public CliProcessResult Run(string executable, IReadOnlyList<string> arguments, string input, string workingDirectory,
            TimeSpan timeout, CancellationToken cancellation, int stdoutLimit = DefaultOutputLimit,
            bool tolerateInvalidUtf8 = false, IReadOnlyDictionary<string, string> environment = null)
        {
            cancellation.ThrowIfCancellationRequested();
            var startInfo = CreateStartInfo(executable, arguments, workingDirectory);
            if (tolerateInvalidUtf8)
                startInfo.StandardOutputEncoding = startInfo.StandardErrorEncoding = new UTF8Encoding(false);
            if (environment != null)
                foreach (var variable in environment)
                    startInfo.EnvironmentVariables[variable.Key] = variable.Value;
            var clock = Stopwatch.StartNew();
            using var process = Process.Start(startInfo);
            if (process == null)
                throw new IOException("Could not start the CLI process.");

            using var tree = new CliProcessTree(process);
            Task<string> stdout = null;
            Task<string> stderr = null;
            Task stdin = null;
            try
            {
                var stdoutReader = process.StandardOutput;
                var stderrReader = process.StandardError;
                var inputStream = process.StandardInput.BaseStream;
                stdout = Task.Run(() => ReadStream(stdoutReader, stdoutLimit));
                stderr = Task.Run(() => ReadStream(stderrReader, DefaultOutputLimit));
                stdin = Task.Run(() => WriteInput(inputStream, input));
                while (!process.HasExited || !stdout.IsCompleted || !stderr.IsCompleted || !stdin.IsCompleted)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (stdout.IsFaulted)
                        stdout.GetAwaiter().GetResult();
                    if (stderr.IsFaulted)
                        stderr.GetAwaiter().GetResult();
                    if (clock.Elapsed >= timeout)
                        throw new TimeoutException();
                    cancellation.WaitHandle.WaitOne(25);
                }

                cancellation.ThrowIfCancellationRequested();
                if (process.ExitCode == 0)
                    stdin.GetAwaiter().GetResult();
                return new CliProcessResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
            }
            finally
            {
                tree.Terminate();
                ObserveFailure(stdin);
                ObserveFailure(stdout);
                ObserveFailure(stderr);
            }
        }

        internal static ProcessStartInfo CreateStartInfo(string executable, IReadOnlyList<string> arguments, string directory)
        {
            var info = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = string.Join(" ", arguments.Select(QuoteArgument)),
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };
            info.EnvironmentVariables["PATH"] = CliExecutableLocator.ChildPath(executable);

            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                if (CliExecutableLocator.IsBatchScript(executable))
                {
                    info.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                    var command = new List<string> { BatchArgument(info, 0, executable) };
                    for (var index = 0; index < arguments.Count; index++)
                        command.Add(BatchArgument(info, index + 1, arguments[index]));
                    info.Arguments = "/d /v:off /s /c \"" + string.Join(" ", command) + "\"";
                }
            }
            else if (File.Exists("/usr/bin/setsid"))
            {
                info.FileName = "/usr/bin/setsid";
                info.Arguments = "-- " + QuoteArgument(executable) + " " + info.Arguments;
            }
            else if (File.Exists("/usr/bin/perl"))
            {
                // macOS 没有 setsid 命令。先建进程组，再用 exec 保留组长 PID。
                const string launcher = "POSIX::setsid() >= 0 or die 'setsid failed'; exec {$ARGV[0]} @ARGV or die 'exec failed';";
                info.FileName = "/usr/bin/perl";
                info.Arguments = "-MPOSIX -e " + QuoteArgument(launcher) + " -- " + QuoteArgument(executable) + " " + info.Arguments;
            }
            else
                throw new IOException("The operating system does not provide a CLI process group launcher.");

            return info;
        }

        internal static string QuoteArgument(string argument)
        {
            if (argument.Length > 0 && argument.All(character => character != '"' && !char.IsWhiteSpace(character)))
                return argument;

            var quoted = new StringBuilder("\"");
            var slashes = 0;
            foreach (var character in argument)
            {
                if (character == '\\')
                {
                    slashes++;
                    continue;
                }

                quoted.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
                quoted.Append(character);
                slashes = 0;
            }

            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }

        private static string BatchArgument(ProcessStartInfo info, int index, string value)
        {
            if (value.Any(character => character == '"' || char.IsControl(character)))
                throw new AIProviderException("A Windows batch CLI argument contains a quote or control character.");

            // 命令只包含带引号的变量引用。值中的百分号不会在同一轮展开中再次求值。
            var key = "PINSIGHT_CLI_ARG_" + index.ToString(CultureInfo.InvariantCulture);
            if (value.Length == 0)
                return "\"\"";
            var trailingSlashes = value.Length - value.TrimEnd('\\').Length;
            info.EnvironmentVariables[key] = value + new string('\\', trailingSlashes);
            return "\"%" + key + "%\"";
        }

        private static async Task WriteInput(Stream stream, string input)
        {
            using (stream)
            {
                if (string.IsNullOrEmpty(input))
                    return;
                var bytes = Utf8.GetBytes(input);
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
        }

        private static async Task<string> ReadStream(StreamReader stream, int outputLimit)
        {
            using (stream)
            {
                var output = new StringBuilder();
                var buffer = new char[4096];
                int count;
                while ((count = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
                {
                    if (count > outputLimit - output.Length)
                        throw new AIProviderException("The CLI returned too much output.");
                    output.Append(buffer, 0, count);
                }

                return output.ToString();
            }
        }

        private static void ObserveFailure(Task task)
        {
            // Windows 管道可能直到进程树结束后才返回 I/O 错误。
            _ = task?.ContinueWith(failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
