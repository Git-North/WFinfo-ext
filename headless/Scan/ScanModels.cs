using System.Collections.Generic;
using Newtonsoft.Json;

namespace WFInfo.Scan
{
    /// <summary>
    /// One OCR scan of a Warframe reward screen: what the screen showed, the
    /// platinum/ducat value of every choice, and which choice pays best.
    ///
    /// Serialized to &lt;app dir&gt;/scans/latest.json and one timestamped file per
    /// run, so the Warframe Info dashboard can show the newest scan. The field
    /// list is documented in headless/README.md ("Scan"); the dashboard reader is
    /// dashboard/src/lib/scan.ts — change the two together.
    /// </summary>
    internal sealed class ScanResult
    {
        [JsonProperty("Version")] public int Version { get; set; } = 1;
        [JsonProperty("StartedAt")] public string StartedAt { get; set; }
        [JsonProperty("FinishedAt")] public string FinishedAt { get; set; }
        [JsonProperty("DurationMs")] public long DurationMs { get; set; }
        [JsonProperty("CaptureSource")] public string CaptureSource { get; set; }
        [JsonProperty("CaptureTarget")] public string CaptureTarget { get; set; }
        [JsonProperty("ScreenshotPath")] public string ScreenshotPath { get; set; }
        [JsonProperty("ScreenshotWidth")] public int ScreenshotWidth { get; set; }
        [JsonProperty("ScreenshotHeight")] public int ScreenshotHeight { get; set; }
        [JsonProperty("UiScaling")] public double UiScaling { get; set; }

        /// <summary>UI theme used for the extraction ("AUTO" probe result or a forced theme).</summary>
        [JsonProperty("Theme")] public string Theme { get; set; }

        /// <summary>Confidence of the automatic theme probe (0 when a theme was forced).</summary>
        [JsonProperty("ThemeWeight")] public double ThemeWeight { get; set; }

        /// <summary>Text engine that read the part names: "vision-layout" (macOS, Apple Vision on the name rows) or "tesseract".</summary>
        [JsonProperty("OcrEngine")] public string OcrEngine { get; set; }
        [JsonProperty("Choices")] public List<ScanChoice> Choices { get; set; } = new List<ScanChoice>();
        [JsonProperty("Best")] public ScanBest Best { get; set; }
        [JsonProperty("BestDucats")] public ScanBestDucats BestDucats { get; set; }
        [JsonProperty("PriceCache")] public PriceCacheStats PriceCache { get; set; } = new PriceCacheStats();
        [JsonProperty("Error")] public string Error { get; set; }

        /// <summary>
        /// One scan's id, shared by its fast and deep records (watch mode
        /// publishes both). Format: yyyyMMdd_HHmmssfff-pid.
        /// </summary>
        [JsonProperty("ScanId")] public string ScanId { get; set; }

        /// <summary>"fast" or "deep" (automatic two-pass scan), "single" (manual).</summary>
        [JsonProperty("Stage")] public string Stage { get; set; }

        /// <summary>"watch" (EE.log trigger) or "manual" (CLI, hotkey, dashboard).</summary>
        [JsonProperty("Trigger")] public string Trigger { get; set; }

        /// <summary>Catalog code of <see cref="Error"/> (errors/catalog.json), or null.</summary>
        [JsonProperty("ErrorCode")] public string ErrorCode { get; set; }

        /// <summary>Catalog name of the code ("Shutter"), or null.</summary>
        [JsonProperty("ErrorName")] public string ErrorName { get; set; }

        /// <summary>What to do about the error, from the catalog, or null.</summary>
        [JsonProperty("ErrorAction")] public string ErrorAction { get; set; }

        /// <summary>
        /// A note on top of the record, e.g. "Last scan found nothing at 14:32"
        /// when a manual scan found nothing and the last good record was kept.
        /// </summary>
        [JsonProperty("Notice")] public string Notice { get; set; }

        /// <summary>
        /// True only on a record kept from an earlier scan (the keep-last-good
        /// rule): its prices are not those of the newest screen. A field, so the
        /// dashboard does not have to read the notice text. [Claude Sonnet 5.5, 2026-11-29]
        /// </summary>
        [JsonProperty("Stale")] public bool Stale { get; set; }

        /// <summary>Crash report written for this scan (~/-relative path), or null.</summary>
        [JsonProperty("CrashReport")] public string CrashReport { get; set; }
    }

    /// <summary>One reward-screen choice (screen order, <see cref="Index"/> starts at 1).</summary>
    internal sealed class ScanChoice
    {
        [JsonProperty("Index")] public int Index { get; set; }
        [JsonProperty("Part")] public string Part { get; set; }
        [JsonProperty("Slug")] public string Slug { get; set; }
        [JsonProperty("Plat")] public double? Plat { get; set; }
        [JsonProperty("PlatSource")] public string PlatSource { get; set; }
        [JsonProperty("PlatFetchedAt")] public string PlatFetchedAt { get; set; }
        [JsonProperty("Volume")] public long? Volume { get; set; }
        [JsonProperty("Ducats")] public int? Ducats { get; set; }
        [JsonProperty("Best")] public bool Best { get; set; }

        /// <summary>Source label for a choice whose price came from the local sheet.</summary>
        public const string SourceSheet = "sheet";

        /// <summary>Source label for a fresh warframe.market fetch.</summary>
        public const string SourceLive = "wfm";

        /// <summary>Source label for a cache hit.</summary>
        public const string SourceCache = "cache";

        /// <summary>Source label for a part with no price anywhere.</summary>
        public const string SourceNone = "none";
    }

    /// <summary>Best platinum choice of the scan.</summary>
    internal sealed class ScanBest
    {
        [JsonProperty("Index")] public int Index { get; set; }
        [JsonProperty("Part")] public string Part { get; set; }
        [JsonProperty("Plat")] public double Plat { get; set; }
    }

    /// <summary>Best ducat choice of the scan.</summary>
    internal sealed class ScanBestDucats
    {
        [JsonProperty("Index")] public int Index { get; set; }
        [JsonProperty("Part")] public string Part { get; set; }
        [JsonProperty("Ducats")] public int Ducats { get; set; }
    }

    /// <summary>Per-run price-resolution counters and the cache size afterwards.</summary>
    internal sealed class PriceCacheStats
    {
        [JsonProperty("Hits")] public int Hits { get; set; }
        [JsonProperty("Fetched")] public int Fetched { get; set; }
        [JsonProperty("Failed")] public int Failed { get; set; }
        [JsonProperty("Entries")] public int Entries { get; set; }
    }
}
