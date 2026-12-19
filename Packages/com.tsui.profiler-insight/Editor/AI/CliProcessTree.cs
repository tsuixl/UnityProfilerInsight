using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class CliProcessTree : IDisposable
    {
        private readonly Process process;
        private readonly bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
        private readonly IntPtr job;

        public CliProcessTree(Process process)
        {
            this.process = process;
            if (!windows)
                return;

            var handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero)
                return;
            try
            {
                if (AssignProcessToJobObject(handle, process.Handle))
                    job = handle;
            }
            catch (InvalidOperationException)
            {
                // 短命的状态查询可能已经退出。
            }
            catch (Win32Exception)
            {
                // Unity 已受其他 Job 约束时，使用 taskkill 回退。
            }
            finally
            {
                if (job == IntPtr.Zero)
                    CloseHandle(handle);
            }
        }

        public void Terminate()
        {
            try
            {
                if (windows)
                {
                    if (job != IntPtr.Zero && TerminateJobObject(job, 1))
                    {
                        process.WaitForExit(1500);
                        return;
                    }
                    if (process.HasExited)
                        return;

                    var taskkill = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                        "/F /T /PID " + process.Id.ToString(CultureInfo.InvariantCulture))
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var killer = Process.Start(taskkill);
                    if (killer != null && killer.WaitForExit(1500) && killer.ExitCode == 0)
                        return;
                }
                else if (Kill(-process.Id, 9) == 0)
                {
                    process.WaitForExit(1500);
                    return;
                }

                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(1500);
                }
            }
            catch (InvalidOperationException)
            {
                // 正常退出可能与取消并发发生。
            }
            catch (Win32Exception)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill();
                }
                catch (Exception error) when (error is InvalidOperationException || error is Win32Exception)
                {
                }
            }
        }

        public void Dispose()
        {
            if (job != IntPtr.Zero)
                CloseHandle(job);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr processHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        private static extern int Kill(int pid, int signal);
    }
}
