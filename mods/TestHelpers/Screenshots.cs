// In-game screenshot through AutomationRun.TryCaptureScreenshot, waiting until the file is really written.
//
// Unity writes the PNG asynchronously at the end of the frame. The file can exist with length 0 for a moment,
// so the wait looks for a non-empty file whose length no longer changes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using APIShared.Automation;

namespace Testkit.Harness
{
    public sealed class ScreenshotResult
    {
        public bool Ok { get; internal set; }
        public string Path { get; internal set; }
        public long Bytes { get; internal set; }
        /// <summary>Why it failed, or an empty string.</summary>
        public string Reason { get; internal set; } = string.Empty;

        public override string ToString() => Ok ? Path + " (" + Bytes + " bytes)" : "no screenshot: " + Reason;
    }

    public static class Screenshots
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

        /// <summary>
        /// Requests a screenshot and waits up to <paramref name="timeout"/> (default 20 s, wall clock) for the file.
        /// The directory is created if needed. APIShared refuses an existing file, a relative path, a path not ending
        /// in .png and calls outside the Unity thread; the reason is in <see cref="ScreenshotResult.Reason"/>.
        /// A minimized window may produce no file.
        /// </summary>
        public static IEnumerable<AutomationWait> Capture(AutomationRun run, string path, ScreenshotResult result, TimeSpan? timeout = null)
        {
            if (run == null) throw new ArgumentNullException(nameof(run));
            if (result == null) throw new ArgumentNullException(nameof(result));
            result.Path = path;
            try
            {
                string directory = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            }
            catch (Exception e)
            {
                result.Reason = "cannot create the folder: " + e.Message;
                yield break;
            }
            if (!run.TryCaptureScreenshot(path, out string refusal))
            {
                result.Reason = "refused: " + refusal;
                yield break;
            }

            var clock = Stopwatch.StartNew();
            TimeSpan limit = timeout ?? DefaultTimeout;
            long lastLength = -1;
            yield return AutomationWait.Until("screenshot file " + System.IO.Path.GetFileName(path), () =>
            {
                long length = Length(path);
                bool settled = length > 0 && length == lastLength;
                lastLength = length;
                return settled || clock.Elapsed > limit;
            });
            yield return AutomationWait.NextFrame;
            result.Bytes = Math.Max(0, Length(path));
            result.Ok = result.Bytes > 0;
            if (!result.Ok) result.Reason = "no file after " + (int)limit.TotalSeconds + " s";
        }

        /// <summary>A file name part made of safe characters, for example from a step or lord name.</summary>
        public static string SafeName(string text)
        {
            var chars = (text ?? string.Empty).ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (!(char.IsLetterOrDigit(chars[i]) || chars[i] == '-' || chars[i] == '_' || chars[i] == '.')) chars[i] = '_';
            string name = new string(chars).Trim('.');
            return name.Length == 0 ? "shot" : name;
        }

        private static long Length(string path)
        {
            try { var info = new FileInfo(path); return info.Exists ? info.Length : -1; }
            catch (Exception) { return -1; }
        }
    }
}
