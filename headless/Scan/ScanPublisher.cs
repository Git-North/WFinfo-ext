using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using WFInfo.Errors;

namespace WFInfo.Scan
{
    /// <summary>
    /// Publishes scan records in a scans folder: latest.json, last.png and one
    /// scan-&lt;stamp&gt;.json per record (newest 60 kept).
    ///
    /// The screenshot and the record are one pair. Both are first written
    /// completely under per-process temporary names in the folder, then renamed
    /// into place, the screenshot first and the record last. A scan killed
    /// before the renames leaves the previous pair untouched (only .tmp files,
    /// which a later run deletes), and latest.json is never seen half-written.
    ///
    /// Keep-last-good rule: a record without choices (nothing found, or a
    /// failure) does not replace a previous record that has choices. The
    /// previous record stays with a <see cref="ScanResult.Notice"/> ("Last scan
    /// found nothing at 14:32"), last.png stays too, and only the record file
    /// changes. The empty or failed record still goes into the history.
    ///
    /// One publisher serves a process, and its lock orders every write in it (a
    /// scan, and a late notice from the overlay thread). Between two processes
    /// there is no lock: a notice can still put its record over one that another
    /// process (a manual scan beside the watch) published between this
    /// publisher's read and its rename. [Claude Sonnet 5.5, 2026-11-29]
    /// </summary>
    internal sealed class ScanPublisher
    {
        /// <summary>Record files kept next to latest.json (mirrors the OCR-suite retention).</summary>
        public const int RetentionFiles = 60;

        /// <summary>Catalog code of a scan that captured but recognised no reward name.</summary>
        public const string NothingFoundCode = "SCN-001";

        private readonly int _processId;

        /// <summary>One writer at a time for latest.json (a scan and a late notice).</summary>
        private readonly object _writes = new object();

        /// <summary>
        /// The late notices of the newest scan that got one. A later record of
        /// that scan (the deep pass) replaces latest.json, so each publish adds
        /// them again. Both fields are used under <see cref="_writes"/>.
        /// [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        private readonly List<string> _notices = new List<string>();
        private string _noticeScanId;

        public ScanPublisher(string scansDir)
            : this(scansDir, Environment.ProcessId)
        {
        }

        public ScanPublisher(string scansDir, int processId)
        {
            ScansDir = scansDir;
            _processId = processId;
        }

        public string ScansDir { get; }

        public string LatestPath => Path.Combine(ScansDir, "latest.json");

        public string ScreenshotPath => Path.Combine(ScansDir, "last.png");

        /// <summary>
        /// This run's screenshot before it is published: inside the scans
        /// folder (never $TMPDIR), named per process, so a killed scan leaves
        /// only this file.
        /// </summary>
        public string PendingScreenshot =>
            Path.Combine(ScansDir, "last.png." + _processId.ToString(CultureInfo.InvariantCulture) + ".tmp");

        public string PendingRecord =>
            Path.Combine(ScansDir, "latest.json." + _processId.ToString(CultureInfo.InvariantCulture) + ".tmp");

        /// <summary>True when a record has choices and no error: a record worth keeping.</summary>
        public static bool IsGood(ScanResult record) =>
            record != null && string.IsNullOrEmpty(record.Error) && record.Choices != null && record.Choices.Count > 0;

        /// <summary>
        /// Gives a record without choices and without an error the catalog code
        /// for "nothing found" (SCN-001). Error stays null: nothing failed.
        /// </summary>
        public static void MarkNothingFound(ScanResult record)
        {
            if (record == null || !string.IsNullOrEmpty(record.Error) || !string.IsNullOrEmpty(record.ErrorCode)) return;
            if (record.Choices != null && record.Choices.Count > 0) return;
            ErrorInfo info = ErrorCatalog.Get(NothingFoundCode);
            record.ErrorCode = NothingFoundCode;
            record.ErrorName = info?.Name;
            record.ErrorAction = info?.Action;
        }

        /// <summary>
        /// The notice for a kept record: "Last scan found nothing at 14:32" or
        /// "Last scan failed at 14:32: CAP-001 Shutter" (local time).
        /// </summary>
        public static string NoticeFor(ScanResult attempt, DateTime localTime)
        {
            string time = localTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (attempt == null || string.IsNullOrEmpty(attempt.Error))
                return "Last scan found nothing at " + time;
            string code = string.IsNullOrEmpty(attempt.ErrorCode)
                ? string.Empty
                : ": " + (attempt.ErrorCode + " " + (attempt.ErrorName ?? string.Empty)).Trim();
            return "Last scan failed at " + time + code;
        }

        /// <summary>
        /// The record latest.json holds after <paramref name="attempt"/>: the
        /// attempt itself, or (keep-last-good) a copy of <paramref name="latest"/>
        /// with a notice. Pure: reads and writes no file.
        /// </summary>
        public static ScanResult Decide(ScanResult attempt, ScanResult latest, DateTime localTime, out bool keptPrevious)
        {
            keptPrevious = !IsGood(attempt) && IsGood(latest);
            if (!keptPrevious) return attempt;

            ScanResult kept = Copy(latest);
            // The same scan's own fast record is not from an earlier screen. [Claude Sonnet 5.5, 2026-11-29]
            kept.Stale = kept.ScanId == null || kept.ScanId != attempt?.ScanId;
            kept.Notice = NoticeFor(attempt, localTime);
            return kept;
        }

        /// <summary>The record in latest.json, or null when it is missing or unreadable.</summary>
        public ScanResult ReadLatest()
        {
            try
            {
                if (!File.Exists(LatestPath)) return null;
                return JsonConvert.DeserializeObject<ScanResult>(File.ReadAllText(LatestPath));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Adds a notice to this scan: to latest.json if it holds the scan's
        /// record now (record file only, atomic), and to every record of the
        /// scan published after this call, with its history file. A history
        /// file already written stays as it is. Used for a late overlay pin
        /// failure. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        public void AddNotice(string scanId, string notice)
        {
            // The overlay calls back from another thread: without the lock the
            // notice could share the pending file with a publish and put an
            // older record back over a newer one.
            lock (_writes)
            {
                if (scanId != _noticeScanId)
                {
                    _noticeScanId = scanId;
                    _notices.Clear();
                }
                _notices.Add(notice);

                ScanResult latest = ReadLatest();
                if (latest == null || latest.ScanId != scanId) return;
                MergeNotices(latest);
                File.WriteAllText(PendingRecord, JsonConvert.SerializeObject(latest, Formatting.Indented));
                File.Move(PendingRecord, LatestPath, overwrite: true);
            }
        }

        /// <summary>
        /// Publishes one scan record. The pending screenshot (if the caller
        /// wrote one) goes with it, unless the keep-last-good rule keeps the
        /// previous pair; then the pending screenshot is deleted. Returns the
        /// record that latest.json now holds; <paramref name="keptPrevious"/>
        /// tells whether that is the previous record.
        /// </summary>
        public ScanResult Publish(ScanResult attempt, DateTime localTime, out bool keptPrevious)
        {
            lock (_writes)
            {
                return PublishLocked(attempt, localTime, out keptPrevious);
            }
        }

        private ScanResult PublishLocked(ScanResult attempt, DateTime localTime, out bool keptPrevious)
        {
            MarkNothingFound(attempt);
            ScanResult published = Decide(attempt, ReadLatest(), localTime, out keptPrevious);
            // After Decide, which sets the notice of a kept record. The attempt
            // is the history record (and, unless kept, the published one).
            // [Claude Sonnet 5.5, 2026-11-29]
            MergeNotices(published);
            MergeNotices(attempt);

            if (keptPrevious) TryDelete(PendingScreenshot);

            File.WriteAllText(PendingRecord, JsonConvert.SerializeObject(published, Formatting.Indented));
            if (!keptPrevious && File.Exists(PendingScreenshot))
                File.Move(PendingScreenshot, ScreenshotPath, overwrite: true);
            File.Move(PendingRecord, LatestPath, overwrite: true);

            WriteHistory(attempt);
            return published;
        }

        /// <summary>
        /// Adds the stored notices of the record's scan to its notice, each text
        /// once. Why once: latest.json may hold a notice already when the same
        /// scan is published again. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        private void MergeNotices(ScanResult record)
        {
            if (record.ScanId == null || record.ScanId != _noticeScanId) return;
            foreach (string notice in _notices)
            {
                if (string.IsNullOrEmpty(record.Notice)) record.Notice = notice;
                else if (!record.Notice.Contains(notice, StringComparison.Ordinal)) record.Notice += "; " + notice;
            }
        }

        /// <summary>One scan-&lt;stamp&gt;.json per record (also an empty or failed one), newest 60 kept.</summary>
        private void WriteHistory(ScanResult attempt)
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture);
            string path = Path.Combine(ScansDir, "scan-" + stamp + ".json");
            for (int n = 2; File.Exists(path); n++)
                // "_2" sorts after the first file ("." < "_"); "-2" would sort before it.
                path = Path.Combine(ScansDir, "scan-" + stamp + "_" + n.ToString(CultureInfo.InvariantCulture) + ".json");
            File.WriteAllText(path, JsonConvert.SerializeObject(attempt, Formatting.Indented));

            foreach (FileInfo old in new DirectoryInfo(ScansDir).GetFiles("*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(RetentionFiles))
            {
                TryDelete(old.FullName); // the next scan retries
            }
        }

        /// <summary>
        /// Deletes pending files that a killed scan left behind: those whose
        /// process is gone, and any older than ten minutes. A scan still running
        /// in another process keeps its own.
        /// </summary>
        // Also removes captures (screenshots) that a killed scan left. Why the same
        // rule as for .tmp files, and a strict name: a live scan keeps its file, and
        // nothing else in the folder is ever touched. [Claude Sonnet 5.5, 2026-11-29]
        public void DeleteStalePending()
        {
            DateTime cutoff = DateTime.UtcNow.AddMinutes(-10);
            FileInfo[] pendingFiles;
            try
            {
                pendingFiles = new DirectoryInfo(ScansDir).GetFiles();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return; // best-effort
            }

            foreach (FileInfo pending in pendingFiles)
            {
                // last.png.<pid>.tmp / latest.json.<pid>.tmp
                string name = pending.Name;
                string owner;
                Match capture = CaptureName.Match(name);
                if (capture.Success)
                {
                    owner = capture.Groups[1].Value;
                }
                else if (name.EndsWith(".tmp", StringComparison.Ordinal) &&
                    (name.StartsWith("last.png.", StringComparison.Ordinal) ||
                     name.StartsWith("latest.json.", StringComparison.Ordinal)))
                {
                    string[] parts = name.Split('.');
                    owner = parts.Length >= 4 ? parts[parts.Length - 2] : null;
                }
                else
                {
                    continue;
                }
                bool ownerGone = int.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) &&
                    pid != _processId && !ProcessRunning(pid);
                if (ownerGone || pending.LastWriteTimeUtc < cutoff) TryDelete(pending.FullName);
            }
        }

        // ScanRunner.NextCapturePath's names. [Claude Sonnet 5.5, 2026-11-29]
        private static readonly Regex CaptureName = new Regex(@"\Acapture-(\d+)-\d+\.png\z",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        private static bool ProcessRunning(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                    return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static ScanResult Copy(ScanResult record) =>
            JsonConvert.DeserializeObject<ScanResult>(JsonConvert.SerializeObject(record));

        private static void TryDelete(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // best-effort; the next scan retries
            }
        }
    }
}
