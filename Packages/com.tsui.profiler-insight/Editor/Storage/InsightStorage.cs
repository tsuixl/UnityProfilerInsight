using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;
using System.Threading;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Storage
{
    internal sealed class InsightStorage : IDisposable
    {
        private const string IndexName = "session.pinsight";
        private readonly string root;
        private readonly string sessionsRoot;
        private readonly Action<string> warn;
        private readonly object gate = new object();
        private readonly Queue<DiskOperation> queue = new Queue<DiskOperation>();
        private readonly Dictionary<string, DiskOperation> pending = new Dictionary<string, DiskOperation>();
        private Thread worker;
        private long sequence;
        private bool disposed;

        public InsightStorage(string absolutePath, Action<string> warn)
        {
            root = Path.GetFullPath(absolutePath);
            sessionsRoot = Path.Combine(root, "Sessions");
            this.warn = warn;
        }

        public bool SessionExists(string id)
        {
            var directory = SessionPath(id);
            lock (gate)
                return Directory.Exists(directory) || pending.ContainsKey(directory) ||
                    pending.ContainsKey(Path.Combine(directory, IndexName));
        }

        public IReadOnlyCollection<string> GetSessionIds()
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                lock (gate)
                {
                    if (Directory.Exists(sessionsRoot))
                    {
                        foreach (var directory in Directory.EnumerateDirectories(sessionsRoot))
                        {
                            var id = Path.GetFileName(directory);
                            if (SessionIndex.TryParseId(id, out _, out _) &&
                                !pending.ContainsKey(directory) && File.Exists(Path.Combine(directory, IndexName)))
                                ids.Add(id);
                        }
                    }

                    foreach (var work in pending.Values)
                    {
                        if (work.Bytes == null || Path.GetFileName(work.Path) != IndexName)
                            continue;

                        var directory = Path.GetDirectoryName(work.Path);
                        if (!pending.TryGetValue(directory, out var deletion) || work.Sequence > deletion.Sequence)
                            ids.Add(Path.GetFileName(directory));
                    }
                }
            }
            catch (Exception error) when (IsFileError(error))
            {
                Warn(sessionsRoot, error);
            }

            return ids;
        }

        public void WriteSession(SessionIndex session)
        {
            if (session.Records.Count > 0)
                Write(Path.Combine(SessionPath(session.Id), IndexName), () => InsightBinaryFormat.WriteSession(session));
        }

        public SessionIndex ReadSession(string id)
        {
            var directory = SessionPath(id);
            return Read(directory, Path.Combine(directory, IndexName), reader => InsightBinaryFormat.ReadSession(reader, id));
        }

        public SessionIndex ReadSessionHeader(string id)
        {
            var directory = SessionPath(id);
            return Read(directory, Path.Combine(directory, IndexName),
                reader => InsightBinaryFormat.ReadSessionHeader(reader, id), readEntireFile: false);
        }

        public void WriteSnapshot(CaptureRecord record, FrameAnalysis analysis)
        {
            Write(SnapshotPath(SessionPath(record.SessionId), record.Id), () => InsightBinaryFormat.WriteSnapshot(analysis));
        }

        public FrameAnalysis ReadSnapshot(CaptureRecord record)
        {
            var directory = SessionPath(record.SessionId);
            return Read(directory, SnapshotPath(directory, record.Id), reader =>
            {
                var analysis = InsightBinaryFormat.ReadSnapshot(reader);
                if (analysis.FrameIndex != record.PeakFrame)
                    throw new InvalidDataException("The snapshot frame does not match its capture record.");
                return analysis;
            });
        }

        public void DeleteSnapshot(CaptureRecord record)
        {
            Enqueue(SnapshotPath(SessionPath(record.SessionId), record.Id), null, false);
        }

        public bool WriteReport(CaptureRecord record, AIAnalysisReport report)
        {
            var path = ReportPath(SessionPath(record.SessionId), record.Id);
            return Write(path, () =>
            {
                if (report.FrameIndex != record.PeakFrame)
                    throw new InvalidDataException("The report frame does not match its capture record.");
                return InsightBinaryFormat.WriteReport(report);
            });
        }

        public AIAnalysisReport ReadReport(CaptureRecord record)
        {
            var directory = SessionPath(record.SessionId);
            return Read(directory, ReportPath(directory, record.Id), reader =>
            {
                var report = InsightBinaryFormat.ReadReport(reader);
                if (report.FrameIndex != record.PeakFrame)
                    throw new InvalidDataException("The report frame does not match its capture record.");
                return report;
            });
        }

        public void DeleteReport(CaptureRecord record)
        {
            Enqueue(ReportPath(SessionPath(record.SessionId), record.Id), null, false);
        }

        public void DeleteSession(string id)
        {
            Enqueue(SessionPath(id), null, true);
        }

        public void Flush()
        {
            lock (gate)
            {
                while (pending.Count != 0)
                    Monitor.Wait(gate);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                Monitor.PulseAll(gate);
            }

            worker?.Join();
        }

        private string SessionPath(string id)
        {
            if (!SessionIndex.TryParseId(id, out _, out _))
                throw new ArgumentException("Invalid session ID.", nameof(id));
            return Path.Combine(sessionsRoot, id);
        }

        private static string SnapshotPath(string directory, int recordId)
        {
            return Path.Combine(directory, recordId.ToString(CultureInfo.InvariantCulture) + ".pinsight");
        }

        private static string ReportPath(string directory, int recordId)
        {
            return Path.Combine(directory, recordId.ToString(CultureInfo.InvariantCulture) + ".report.pinsight");
        }

        private bool Write(string path, Func<byte[]> serialize)
        {
            try
            {
                Enqueue(path, serialize(), false);
                return true;
            }
            catch (Exception error) when (IsFileError(error))
            {
                Warn(path, error);
                return false;
            }
        }

        private T Read<T>(string directory, string path, Func<BinaryReader, T> deserialize, bool readEntireFile = true)
            where T : class
        {
            byte[] bytes = null;
            lock (gate)
            {
                pending.TryGetValue(path, out var work);
                if (pending.TryGetValue(directory, out var deletion) &&
                    (work == null || deletion.Sequence > work.Sequence))
                    return null;
                if (work != null)
                {
                    bytes = work.Bytes;
                    if (bytes == null)
                        return null;
                }
            }

            try
            {
                using Stream stream = bytes == null
                    ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                    : new MemoryStream(bytes, writable: false);
                if (stream.Length > InsightBinaryFormat.MaxFileBytes)
                    throw new InvalidDataException("The file exceeds the size limit.");
                using var reader = new BinaryReader(stream);
                var result = deserialize(reader);
                if (readEntireFile && stream.Position != stream.Length)
                    throw new InvalidDataException("Unexpected data at the end of the file.");
                return result;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception error) when (IsFileError(error))
            {
                Warn(path, error);
                return null;
            }
        }

        private void Enqueue(string path, byte[] bytes, bool isDirectory)
        {
            lock (gate)
            {
                if (disposed)
                    throw new ObjectDisposedException(nameof(InsightStorage));

                var work = new DiskOperation(path, bytes, isDirectory, ++sequence);
                pending[path] = work;
                queue.Enqueue(work);
                if (worker == null)
                {
                    worker = new Thread(WriteLoop) { IsBackground = true, Name = "Profiler Insight Storage" };
                    worker.Start();
                }
                Monitor.PulseAll(gate);
            }
        }

        private void WriteLoop()
        {
            while (true)
            {
                DiskOperation work;
                lock (gate)
                {
                    while (queue.Count == 0 && !disposed)
                        Monitor.Wait(gate);
                    if (queue.Count == 0)
                        return;
                    work = queue.Dequeue();
                }

                try
                {
                    Apply(work);
                }
                catch (Exception error) when (IsFileError(error))
                {
                    Warn(work.Path, error);
                }
                finally
                {
                    lock (gate)
                    {
                        if (pending[work.Path] == work)
                            pending.Remove(work.Path);
                        Monitor.PulseAll(gate);
                    }
                }
            }
        }

        private void Apply(DiskOperation work)
        {
            if (work.Bytes != null)
            {
                Directory.CreateDirectory(root);
                var ignore = Path.Combine(root, ".gitignore");
                if (!File.Exists(ignore))
                    File.WriteAllText(ignore, "*");
                Directory.CreateDirectory(Path.GetDirectoryName(work.Path));

                var temporary = work.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, work.Bytes);
                    if (File.Exists(work.Path))
                        File.Replace(temporary, work.Path, null);
                    else
                        File.Move(temporary, work.Path);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            else if (work.IsDirectory)
            {
                if (Directory.Exists(work.Path))
                    Directory.Delete(work.Path, recursive: true);
            }
            else
            {
                try
                {
                    File.Delete(work.Path);
                }
                catch (DirectoryNotFoundException)
                {
                }
            }
        }

        private static bool IsFileError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is NotSupportedException || error is SecurityException;
        }

        private void Warn(string path, Exception error)
        {
            warn?.Invoke($"Profiler Insight: {path}: {error.Message}");
        }

        private sealed class DiskOperation
        {
            public DiskOperation(string path, byte[] bytes, bool isDirectory, long sequence)
            {
                Path = path;
                Bytes = bytes;
                IsDirectory = isDirectory;
                Sequence = sequence;
            }

            public string Path { get; }
            public byte[] Bytes { get; }
            public bool IsDirectory { get; }
            public long Sequence { get; }
        }
    }
}
