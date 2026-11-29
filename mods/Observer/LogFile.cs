// One Observer log file: exclusive create, UTF-8 without BOM, '\n' line endings, flush after every line.
// No Unity, BepInEx or game references; also compiled into mods/Observer.Tests.
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Testkit.Observer
{
    public sealed class LogFile : IDisposable
    {
        private const int MaxSuffix = 999;
        private StreamWriter _writer;

        public string Path { get; }

        private LogFile(string path, FileStream stream)
        {
            Path = path;
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        }

        /// <summary>Base file name for a start time: observer-yyyyMMdd-HHmmss.jsonl.</summary>
        public static string FileNameFor(DateTime localTime, int suffix = 0) =>
            "observer-" + localTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
            (suffix > 0 ? "-" + suffix.ToString(CultureInfo.InvariantCulture) : string.Empty) + ".jsonl";

        /// <summary>Creates a new file in <paramref name="folder"/>; never opens an existing one (adds -1, -2, ...).</summary>
        public static LogFile CreateNew(string folder, DateTime localTime)
        {
            Directory.CreateDirectory(folder);
            for (int suffix = 0; suffix <= MaxSuffix; suffix++)
            {
                string path = System.IO.Path.Combine(folder, FileNameFor(localTime, suffix));
                if (File.Exists(path)) continue;
                FileStream stream;
                try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
                catch (IOException) when (File.Exists(path)) { continue; }
                return new LogFile(path, stream);
            }
            throw new IOException("No free observer log file name in " + folder);
        }

        /// <summary>Writes one record line and flushes it. Null lines (dropped records) are ignored.</summary>
        public void WriteLine(string line)
        {
            if (line == null) return;
            if (_writer == null) throw new ObjectDisposedException(nameof(LogFile));
            if (line.IndexOf('\n') >= 0 || line.IndexOf('\r') >= 0)
                throw new ArgumentException("A record must not contain a line break.", nameof(line));
            _writer.Write(line + "\n"); // one write = one flush (AutoFlush), never half a line on disk
        }

        public void Dispose()
        {
            var w = _writer;
            _writer = null;
            w?.Dispose();
        }
    }
}
