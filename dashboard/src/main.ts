/**
 * Warframe Info dashboard — Deno server.
 *
 * Serves GOV.UK-styled pages over WFInfo's local application data:
 *   /logs       — live tail of debug.log
 *   /recent     — reward screens from debug.log + OCR test-suite results
 *   /scan       — newest OCR reward-screen scan and which part to take
 *   /overlay    — compact live view of the newest scan, for an in-game browser
 *   /api/scan/events — server-sent events: the overlay body on every change
 *                  of scans/latest.json
 *   POST /scan/run — start a scan and answer with the outcome
 *   POST /settings — change a WFInfo-ext switch (wfinfo-ext-settings.json)
 *   /wfmarket   — cached prime-part prices, with live 90-day statistics per item
 *
 * Environment:
 *   PORT                 listen port (default 8000; a busy port is a startup
 *                        error, never a fallback port)
 *   WFINFO_DATA_DIR      mirrors the headless runner: acts as the config root,
 *                        app dir becomes <dir>/WFInfo (default ~/.config/WFInfo;
 *                        ignored on macOS: ~/Library/Application Support/WFInfo)
 *   WFINFO_GOVUK_DIR     unpacked govuk-frontend dist/govuk (offline override)
 *   WFINFO_CACHE_DIR     replace the XDG cache root for govuk assets
 *   WFINFO_SCAN_CMD      shell command that runs one reward-screen scan
 *                        (default: the flake's scan app, nix run
 *                        <checkout>#scan -- --no-notify; on macOS dotnet runs
 *                        the headless runner, prebuilt DLL else dotnet run)
 *   WFINFO_SCAN_ROOT     checkout the default command builds the runner from
 *   WFINFO_SCAN_REMOTE   set to 1 to accept scan requests and settings
 *                        changes from another host, and to show it the
 *                        display and window lists
 *   WFINFO_MAC_HELPER    macOS: wfinfo-mac path for the display/window lists
 *                        (default <checkout>/headless/bin/Debug/net9.0/wfinfo-mac)
 *
 * No runtime dependencies beyond the Deno standard library.
 */

import {
  parseLogLines,
  parseSuiteResult,
  resolveAppDir,
  type RunRecord,
  tailLines,
} from "./lib/fsdata.ts";
import {
  type CatalogItem,
  indexMarket,
  lookupPrice,
  type MarketIndex,
  pricedCatalog,
  slugForName,
} from "./lib/items.ts";
import { extractRewardEvents, type RewardLogEvent } from "./lib/recent.ts";
import { dashboardSources, logEventsResponse } from "./lib/logwatch.ts";
import { govukAsset, warmGovuk } from "./lib/govuk.ts";
import { fetchItemStats, type LiveStats } from "./lib/wfm.ts";
import {
  errorPageHtml,
  itemPageHtml,
  logsPageHtml,
  notFoundPageHtml,
  recentPageHtml,
  type RecentState,
  type RewardView,
  type RunScenarioView,
  type RunView,
  scanBodyHtml,
  type ScanChoiceView,
  scanPageHtml,
  type ScanPageState,
  type ScanView,
  type TokenView,
  wfmarketPageHtml,
} from "./lib/view.ts";
import { parseScanResult, resolveBest, type ScanResult } from "./lib/scan.ts";
import { FileWatch } from "./lib/filewatch.ts";
import {
  overlayBodyHtml,
  type OverlayCapture,
  overlayPageHtml,
  type OverlayState,
} from "./lib/overlay.ts";
import { failureCode, Scanner } from "./lib/scanner.ts";
import { listenAddresses, ownHostNames, serveOn } from "./lib/listen.ts";
import { dashboardFailure } from "./lib/errors.ts";
import { defaultScanCommand, macHelperPath } from "./lib/platform.ts";
import { fromHotkey, hotkeyScanId, PinHolder } from "./lib/pinhold.ts";
import { apiSettings, readSettings, settingsRoute } from "./lib/settings.ts";
import {
  denoRunner,
  discoverTargets,
  foreignHost,
  foreignHostText,
  remoteClient,
  resolveCapture,
  type ScanTargets,
  toOptions,
  withheldTargets,
} from "./lib/targets.ts";

const PORT = Number(Deno.env.get("PORT") ?? "8000");
const APP_DIR = resolveAppDir(Deno.env.toObject());
const DEBUG_LOG = `${APP_DIR}/debug.log`;
const RUNS_DIR = `${APP_DIR}/ocr_runs`;
const SCAN_FILE = `${APP_DIR}/scans/latest.json`;
const SCAN_SHOT = `${APP_DIR}/scans/last.png`;
const MARKET_ITEMS = `${APP_DIR}/market_items.json`;
const MARKET_DATA = `${APP_DIR}/market_data.json`;
const TAIL_BYTES = 512 * 1024;

/** A scan run is the headless runner; the page triggers it through this command. */
const REPO_ROOT = decodeURIComponent(
  new URL("../../", import.meta.url).pathname,
).replace(/\/+$/, "");

/** The runner must be built from a writable checkout, never a store copy. */
const HEADLESS_PROJECT = "headless/WFInfo.Headless.csproj";

function isCheckout(root: string): boolean {
  if (root.startsWith("/nix/store/")) return false;
  try {
    return Deno.statSync(`${root}/${HEADLESS_PROJECT}`).isFile;
  } catch {
    return false;
  }
}

/**
 * The default is the flake's scan app: `nix run <root>#scan` builds the runner
 * from `WFINFO_SCAN_ROOT` (else its working directory) and captures the screen.
 * The root is pinned to a checkout that holds the runner, so the dashboard
 * works from any directory and from the packaged `.#dashboard` app, whose own
 * copy lives in the read-only store. Without a checkout the app reports its
 * own "no headless/WFInfo.Headless.csproj" error; set WFINFO_SCAN_CMD to run
 * the scan another way. On macOS the default is `dotnet` (src/lib/platform.ts).
 */
const scanRoot = [Deno.cwd(), REPO_ROOT].find(isCheckout);
const flakeRoot = scanRoot ?? REPO_ROOT;
const scanCommand = (Deno.env.get("WFINFO_SCAN_CMD") ?? "").trim() ||
  defaultScanCommand({ os: Deno.build.os, scanRoot, flakeRoot, isFile });
const MAC_HELPER = macHelperPath(Deno.env.toObject(), flakeRoot);

function isFile(path: string): boolean {
  try {
    return Deno.statSync(path).isFile;
  } catch {
    return false;
  }
}

const scanner = new Scanner({ command: scanCommand });
const pinHolder = new PinHolder(scanCommand);
/** With LAN access on, this machine's other names pass the Host check. */
let ownNames: string[] = [];
const SCAN_REMOTE = ["1", "true", "yes"].includes(
  (Deno.env.get("WFINFO_SCAN_REMOTE") ?? "").trim().toLowerCase(),
);

/**
 * Capture targets of this host. Discovery shells out to `wlr-randr` and the
 * compositor, so a short memo keeps a page load and its follow-up request from
 * asking twice; the Refresh button forces a fresh list.
 */
const TARGETS_TTL_MS = 3000;
let targetCache: { at: number; targets: ScanTargets } | null = null;

/**
 * True from the moment a scan request claims the slot until its run ends.
 * `Scanner.busy` alone is not enough: a request reads the form and the target
 * list before it starts the process, and a second request must not slip in
 * during that window.
 */
let scanStarting = false;

async function captureTargets(force = false): Promise<ScanTargets> {
  const now = Date.now();
  if (!force && targetCache !== null && now - targetCache.at < TARGETS_TTL_MS) {
    return targetCache.targets;
  }
  const targets = await discoverTargets(denoRunner(), {
    macHelper: MAC_HELPER,
  });
  targetCache = { at: now, targets };
  return targets;
}

const html = (body: string): Response =>
  new Response(body, {
    headers: {
      "content-type": "text/html; charset=utf-8",
      "cache-control": "no-store",
    },
  });

const json = (value: unknown, status = 200): Response =>
  new Response(JSON.stringify(value), {
    status,
    headers: {
      "content-type": "application/json; charset=utf-8",
      "cache-control": "no-store",
    },
  });

const redirect = (to: string): Response =>
  new Response(null, { status: 302, headers: { location: to } });

/* ------------------------------------------------------------------ */
/* File helpers                                                        */
/* ------------------------------------------------------------------ */

function fileExists(p: string): boolean {
  try {
    return Deno.statSync(p).isFile;
  } catch {
    return false;
  }
}

function dirExists(p: string): boolean {
  try {
    return Deno.statSync(p).isDirectory;
  } catch {
    return false;
  }
}

function fileMtime(p: string): number | null {
  try {
    return Math.floor(Deno.statSync(p).mtime?.getTime() ?? NaN);
  } catch {
    return null;
  }
}

function readText(p: string): string | null {
  try {
    return Deno.readTextFileSync(p);
  } catch {
    return null;
  }
}

function readTail(p: string, maxBytes: number): string | null {
  try {
    const stat = Deno.statSync(p);
    if (stat.size <= maxBytes) return Deno.readTextFileSync(p);
    const f = Deno.openSync(p, { read: true });
    try {
      f.seekSync(-maxBytes, Deno.SeekMode.End);
      const buf = new Uint8Array(maxBytes);
      const n = f.readSync(buf);
      return new TextDecoder().decode(buf.subarray(0, n ?? 0));
    } finally {
      f.close();
    }
  } catch {
    return null;
  }
}

function parseJson(p: string): unknown | null {
  const text = readText(p);
  if (text === null) return null;
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

function readDebugEntries(): {
  entries: ReturnType<typeof parseLogLines>;
  anchorMs: number;
} {
  const text = readTail(DEBUG_LOG, TAIL_BYTES) ?? "";
  const anchorMs = fileMtime(DEBUG_LOG) ?? Date.now();
  return { entries: parseLogLines(text, anchorMs), anchorMs };
}

function listRunRecords(): RunRecord[] {
  if (!dirExists(RUNS_DIR)) return [];
  let names: string[] = [];
  try {
    names = [...Deno.readDirSync(RUNS_DIR)]
      .filter((e) => e.isFile && e.name.toLowerCase().endsWith(".json"))
      .map((e) => e.name);
  } catch {
    return [];
  }
  const seen = new Set<string>();
  const records: RunRecord[] = [];
  const byMtime = names
    .map((name) => ({ name, ms: fileMtime(`${RUNS_DIR}/${name}`) ?? 0 }))
    .sort((a, b) => b.ms - a.ms);
  for (const { name } of byMtime) {
    const record = parseSuiteResult(parseJson(`${RUNS_DIR}/${name}`), name);
    if (record === null) continue;
    const key = `${record.suite}|${record.startedMs}`;
    if (seen.has(key)) continue;
    seen.add(key);
    records.push(record);
    if (records.length >= 8) break;
  }
  return records;
}

/* ------------------------------------------------------------------ */
/* Market catalogue (short-lived memo)                                 */
/* ------------------------------------------------------------------ */

interface CatalogSnapshot {
  at: number;
  index: MarketIndex;
  items: CatalogItem[];
  dbPresent: boolean;
}

let catalog: CatalogSnapshot | null = null;
const CATALOG_TTL_MS = 60 * 1000;

function snapshotCatalog(): CatalogSnapshot {
  const now = Date.now();
  if (catalog && now - catalog.at < CATALOG_TTL_MS) return catalog;
  const dbPresent = fileExists(MARKET_ITEMS) || fileExists(MARKET_DATA);
  const rawItems = parseJson(MARKET_ITEMS);
  const rawData = parseJson(MARKET_DATA);
  const index = indexMarket(rawItems, rawData);
  catalog = { at: now, index, items: pricedCatalog(index), dbPresent };
  return catalog;
}

function toTokenView(name: string, index: MarketIndex): TokenView {
  const price = lookupPrice(index, name);
  return {
    name,
    slug: slugForName(index, name),
    plat: price?.plat ?? null,
    ducats: price?.ducats ?? null,
  };
}

/* ------------------------------------------------------------------ */
/* Page state builders                                                 */
/* ------------------------------------------------------------------ */

function logsState(): Parameters<typeof logsPageHtml>[0] {
  const { entries } = readDebugEntries();
  const total = entries.length;
  const text = readTail(DEBUG_LOG, TAIL_BYTES) ?? "";
  const newestFirst = tailLines(text, 400);
  const updatedAtMs = fileMtime(DEBUG_LOG) ?? Date.now();
  return {
    lines: newestFirst,
    shown: newestFirst.length,
    total,
    updatedAtMs,
    appDir: APP_DIR,
  };
}

function recentState(): RecentState {
  const { entries } = readDebugEntries();
  const index = snapshotCatalog().index;

  const events: RewardLogEvent[] = extractRewardEvents(entries).reverse();
  const rewards: RewardView[] = events.slice(0, 40).map((e) => ({
    ts: e.ts,
    tsText: e.tsText,
    chosen: e.chosen,
    rewards: e.rewards.map((name) => toTokenView(name, index)),
  }));

  const runs: RunView[] = listRunRecords().map((r) => {
    const scenarios: RunScenarioView[] = r.scenarios.map((s) => ({
      name: s.name,
      success: s.success,
      accuracy: s.accuracy,
      parts: s.actualParts.slice(0, 60).map((name) => toTokenView(name, index)),
      missing: s.missingParts,
      extra: s.extraParts,
      errorMessage: s.errorMessage,
    }));
    return {
      fileName: r.fileName,
      suite: r.suite,
      startedMs: r.startedMs,
      total: r.total,
      passed: r.passed,
      failed: r.failed,
      errors: r.errors,
      accuracy: r.accuracy,
      scenarios,
    };
  });

  return {
    appDir: APP_DIR,
    rewards,
    runs,
    generatedMs: Date.now(),
    ocrRunsDirExists: dirExists(RUNS_DIR),
  };
}

function marketState(
  url: URL,
): Parameters<typeof wfmarketPageHtml>[0] {
  const snap = snapshotCatalog();
  const q = (url.searchParams.get("q") ?? "").trim();
  const sortParam = url.searchParams.get("sort") ?? "name";
  const dirParam = url.searchParams.get("dir") === "desc" ? "desc" : "asc";
  const sort = ["name", "plat", "volume", "ducats"].includes(sortParam)
    ? (sortParam as Parameters<typeof wfmarketPageHtml>[0]["sort"])
    : "name";

  let items = snap.items;
  if (q.length > 0) {
    const needle = q.toLowerCase();
    items = items.filter((it) =>
      `${it.name} ${it.fullName} ${it.slug}`.toLowerCase().includes(needle)
    );
  }

  const num = (it: CatalogItem): number => {
    const v = sort === "name" ? 0 : it[sort];
    return v === null ? Number.NEGATIVE_INFINITY : (v as number);
  };
  const byName = (a: CatalogItem, b: CatalogItem): number =>
    a.fullName.localeCompare(b.fullName, "en");
  items = [...items].sort((a, b) => {
    const cmp = sort === "name" ? byName(a, b) : num(a) - num(b);
    if (cmp !== 0) return dirParam === "desc" ? -cmp : cmp;
    return byName(a, b);
  });

  const total = items.length;
  if (url.searchParams.get("all") !== "1" && total > 250) {
    items = items.slice(0, 250);
  }

  return {
    items,
    total,
    q,
    sort,
    dir: dirParam,
    appDir: APP_DIR,
    dbPresent: snap.dbPresent,
  };
}

async function itemDetailState(slug: string): Promise<
  Parameters<typeof itemPageHtml>[0] | null
> {
  const snap = snapshotCatalog();
  const item = snap.items.find((it) => it.slug === slug);
  if (!item) return null;
  const stats: LiveStats = await fetchItemStats(slug);
  return { item, stats, appDir: APP_DIR };
}

function scanState(): ScanPageState {
  const scan = parseScanResult(parseJson(SCAN_FILE));
  return {
    appDir: APP_DIR,
    scan: scan === null ? null : toScanView(scan, fileExists(SCAN_SHOT)),
    generatedMs: Date.now(),
  };
}

/** Map the parsed record onto the view model the /scan page renders (exported for tests). */
export function toScanView(scan: ScanResult, screenshot: boolean): ScanView {
  const best = resolveBest(scan);
  const bestAt = best === null ? -1 : scan.choices.indexOf(best);
  const choices: ScanChoiceView[] = scan.choices.map((c, i) => ({
    index: c.index,
    part: c.part,
    slug: c.slug,
    plat: c.plat,
    platSource: c.platSource,
    volume: c.volume,
    ducats: c.ducats,
    best: c.best || i === bestAt,
  }));
  return {
    startedMs: Number.isFinite(scan.startedMs) ? scan.startedMs : null,
    finishedMs: scan.finishedMs,
    durationMs: scan.durationMs,
    captureSource: scan.captureSource,
    captureTarget: scan.captureTarget,
    screenshot,
    choices,
    best: bestAt >= 0 ? choices[bestAt] : null,
    priceCache: scan.priceCache,
    error: scan.error,
    errorCode: scan.errorCode,
    errorName: scan.errorName,
    crashReport: scan.crashReport,
    stage: scan.stage,
    notice: scan.notice,
    stale: scan.stale,
  };
}

/* ------------------------------------------------------------------ */
/* API responses                                                       */
/* ------------------------------------------------------------------ */

function apiLogs(): Response {
  const { entries } = readDebugEntries();
  const text = readTail(DEBUG_LOG, TAIL_BYTES) ?? "";
  return json({
    updatedAt: fileMtime(DEBUG_LOG) ?? Date.now(),
    total: entries.length,
    lines: tailLines(text, 400),
  });
}

function apiRewardEvents(): Response {
  const { entries } = readDebugEntries();
  const index = snapshotCatalog().index;
  const rewards: RewardView[] = extractRewardEvents(entries).reverse()
    .slice(0, 40)
    .map((e) => ({
      ts: e.ts,
      tsText: e.tsText,
      chosen: e.chosen,
      rewards: e.rewards.map((name) => toTokenView(name, index)),
    }));
  return json({ rewards });
}

function apiOcrRuns(): Response {
  const index = snapshotCatalog().index;
  const runs: RunView[] = listRunRecords().map((r) => ({
    fileName: r.fileName,
    suite: r.suite,
    startedMs: r.startedMs,
    total: r.total,
    passed: r.passed,
    failed: r.failed,
    errors: r.errors,
    accuracy: r.accuracy,
    scenarios: r.scenarios.map((s) => ({
      name: s.name,
      success: s.success,
      accuracy: s.accuracy,
      parts: s.actualParts.slice(0, 60).map((name) => toTokenView(name, index)),
      missing: s.missingParts,
      extra: s.extraParts,
      errorMessage: s.errorMessage,
    })),
  }));
  return json({ runs });
}

function apiScan(url: URL): Response {
  if (url.searchParams.get("view") === "overlay") {
    return json(overlayPayload(readText(SCAN_FILE)));
  }
  return json({
    updatedAt: fileMtime(SCAN_FILE) ?? Date.now(),
    body: scanBodyHtml(scanState()),
  });
}

/* ------------------------------------------------------------------ */
/* Overlay (/overlay, /api/scan/events)                                */
/* ------------------------------------------------------------------ */

/** One shared watcher for every open overlay; it runs only while one is open. */
const scanWatch = new FileWatch({ path: SCAN_FILE });

/** Interval of the SSE comment line that keeps idle connections open. */
const SSE_PING_MS = 15_000;

/** Overlay state from the scan record text (null: no record on disk). */
function overlayState(text: string | null): OverlayState {
  if (text === null) {
    return { status: "none", scan: null, recordPath: SCAN_FILE };
  }
  let raw: unknown = null;
  try {
    raw = JSON.parse(text);
  } catch {
    raw = null;
  }
  const scan = parseScanResult(raw);
  if (scan === null) {
    return { status: "unreadable", scan: null, recordPath: SCAN_FILE };
  }
  return {
    status: "scan",
    scan: toScanView(scan, fileExists(SCAN_SHOT)),
    recordPath: SCAN_FILE,
  };
}

/**
 * The message the overlay swaps in: rendered body plus a version stamp.
 * `version` changes with the record text, so the page can skip a repeat.
 */
function overlayPayload(text: string | null): {
  updatedAt: number;
  version: string;
  body: string;
} {
  return {
    updatedAt: fileMtime(SCAN_FILE) ?? Date.now(),
    version: text === null ? "none" : `${text.length}:${hashText(text)}`,
    body: overlayBodyHtml(overlayState(text)),
  };
}

/** FNV-1a over UTF-16 code units: a cheap change stamp, not a security hash. */
function hashText(text: string): string {
  let h = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h.toString(16);
}

/** Capture tokens from the overlay URL, forwarded as-is by the Scan button. */
function overlayCapture(url: URL): OverlayCapture {
  const token = (key: string): string =>
    (url.searchParams.get(key) ?? "").trim().slice(0, 200);
  return { display: token("display"), window: token("window") };
}

/**
 * Server-sent events for the overlay. The stream opens with the current
 * state, then sends one `scan` event per change of scans/latest.json (file
 * watcher, polling fallback) and a comment line every 15 s. A closed tab
 * cancels the stream, which ends the subscription.
 */
function apiScanEvents(req: Request): Response {
  const encoder = new TextEncoder();
  let cleanup = (): void => {};

  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      let closed = false;
      let ping: ReturnType<typeof setInterval> | null = null;
      let unsubscribe = (): void => {};

      const send = (chunk: string): void => {
        if (closed) return;
        try {
          controller.enqueue(encoder.encode(chunk));
        } catch {
          cleanup();
        }
      };
      const sendScan = (text: string | null): void => {
        const payload = overlayPayload(text);
        send(
          `event: scan\nid: ${payload.version}\ndata: ${
            JSON.stringify(payload)
          }\n\n`,
        );
      };

      cleanup = () => {
        if (closed) return;
        closed = true;
        unsubscribe();
        if (ping !== null) clearInterval(ping);
        req.signal.removeEventListener("abort", cleanup);
        try {
          controller.close();
        } catch {
          // The client already went away.
        }
      };

      // Subscribe first: the baseline it returns is the state this client
      // gets now, so a change in between is never lost.
      const sub = scanWatch.subscribe(sendScan);
      unsubscribe = sub.unsubscribe;
      send("retry: 2000\n\n");
      sendScan(sub.current);
      ping = setInterval(() => send(": ping\n\n"), SSE_PING_MS);
      req.signal.addEventListener("abort", cleanup);
    },
    cancel() {
      cleanup();
    },
  });

  return new Response(body, {
    headers: {
      "content-type": "text/event-stream; charset=utf-8",
      "cache-control": "no-store",
      "x-accel-buffering": "no",
    },
  });
}

/** The scan page's display/window lists; `?refresh=1` skips the short memo. */
async function apiScanTargets(
  req: Request,
  url: URL,
  info?: Deno.ServeHandlerInfo,
): Promise<Response> {
  const refresh = url.searchParams.get("refresh") === "1";
  return json(toOptions(await clientTargets(req, info, refresh)));
}

/**
 * The lists carry the host's window titles: like a scan run, only this host
 * gets them, unless WFINFO_SCAN_REMOTE is set. Another host gets a note.
 */
async function clientTargets(
  req: Request,
  info?: Deno.ServeHandlerInfo,
  force = false,
): Promise<ScanTargets> {
  const remote = remoteClient(info?.remoteAddr, SCAN_REMOTE) ??
    foreignHost(req, SCAN_REMOTE, ownNames);
  return remote === null
    ? await captureTargets(force)
    : withheldTargets(remote);
}

/* ------------------------------------------------------------------ */
/* Scan runs (POST /scan/run)                                          */
/* ------------------------------------------------------------------ */

/**
 * Start one reward-screen scan and report what happened. The dashboard has no
 * authentication, so a scan is accepted only from the same origin (no
 * cross-site post) and, unless WFINFO_SCAN_REMOTE is set, only from the
 * machine the dashboard runs on — that machine is the one a scan captures.
 */
async function scanRun(
  req: Request,
  info?: Deno.ServeHandlerInfo,
): Promise<Response> {
  if (req.method !== "POST") {
    return new Response("method not allowed", { status: 405 });
  }

  const origin = req.headers.get("origin");
  if (origin !== null) {
    let originHost: string | null = null;
    try {
      originHost = new URL(origin).host;
    } catch {
      originHost = null;
    }
    if (originHost === null || originHost !== req.headers.get("host")) {
      return refused(403, "This request did not come from the dashboard page.");
    }
  }

  const host = foreignHost(req, SCAN_REMOTE, ownNames);
  if (host !== null) {
    return refused(403, foreignHostText(host));
  }
  const remote = remoteClient(info?.remoteAddr, SCAN_REMOTE);
  if (remote !== null) {
    return refused(
      403,
      `A scan captures the screen of the machine that hosts the dashboard, and ${remote} is another host. Set WFINFO_SCAN_REMOTE=1 to accept scan requests from other hosts.`,
    );
  }

  // Claim the slot before the first await: reading the form and the target
  // list takes time, and two requests that overlap there must not both start a
  // scan. The reservation is released when the run (or the failure) is done.
  if (scanner.busy || scanStarting) {
    return json(
      { error: "A scan is already running.", code: "SCN-002" },
      409,
    );
  }
  scanStarting = true;

  try {
    // The form carries the chosen display and window. A window is resolved to
    // its current frame here, not in the browser: the choice is an id, the
    // geometry is whatever the compositor reports now.
    const form = await scanFormValues(req);
    const choice = resolveCapture(
      await captureTargets(form.refresh),
      form.display,
      form.window,
    );
    if (!choice.ok) {
      const message = `${choice.error} Scan not started.`;
      if (!wantsJson(req)) return html(errorPageHtml(message, "HTTP-400"));
      return refused(400, message);
    }

    const startedMs = Date.now();
    const outcome = await scanner.run(choice.capture.args);
    if (outcome.status === "ok" && fromHotkey(req)) {
      await holdPin(startedMs);
    }
    const seconds = (outcome.durationMs / 1000).toFixed(1);
    const message = outcome.status === "ok"
      ? `Scan complete in ${seconds} s. Capture: ${choice.capture.label}.`
      : outcome.status === "timeout"
      ? `The scan did not finish within ${
        Math.round(scanner.timeoutMs / 1000)
      } s and was stopped.`
      : outcome.status === "failed"
      ? `The scan command failed (exit code ${outcome.exitCode}).`
      : "The scan command could not be started.";
    const code = outcome.status === "timeout"
      ? "SCN-003"
      : outcome.status === "ok"
      ? undefined
      : outcome.status === "failed"
      // The runner printed its own code; DSH-002 when it printed none.
      ? failureCode(outcome.output) ?? "DSH-002"
      : "DSH-001";

    // The page script asks for JSON and refreshes the body itself; a plain
    // form post (no script) gets a redirect back to the page, or the failure
    // page.
    if (!wantsJson(req)) {
      return outcome.status === "ok"
        ? redirect("/scan")
        : html(errorPageHtml(`${message} ${outcome.output}`, code));
    }
    return json(
      { ...outcome, ok: outcome.status === "ok", message, code },
      outcome.status === "ok" ? 200 : 502,
    );
  } finally {
    scanStarting = false;
  }
}

/**
 * After a hotkey scan with names, with the pin setting on: hand the scan to the
 * pin holder. A failure here never changes the scan's answer.
 * [Claude Sonnet 5.5, 2026-11-30]
 */
async function holdPin(sinceMs: number): Promise<void> {
  try {
    if (!(await readSettings(APP_DIR)).settings.overlayPin) return;
    const scanId = await hotkeyScanId(SCAN_FILE, sinceMs);
    if (scanId !== null) await pinHolder.send(scanId);
  } catch (err) {
    const reason = err instanceof Error ? err.name : "unknown error";
    console.error(
      `DSH-001 Beacon: the overlay pin was not started (${reason})`,
    );
  }
}

/** A refused request: the status stays, the answer names HTTP-<status>. [Claude Sonnet 5.5, 2026-11-30] */
const refused = (status: 400 | 403, message: string): Response =>
  json({ code: `HTTP-${status}`, error: message }, status);

const wantsJson = (req: Request): boolean =>
  (req.headers.get("accept") ?? "").includes("application/json");

/**
 * Read the scan form's `display` and `window` fields. A POST without a form
 * body (a scripted click, or a plain form with no choice) means "no preference":
 * the runner then tries every output. `refresh` skips the target memo, so a
 * window that just opened is found.
 */
async function scanFormValues(
  req: Request,
): Promise<{ display: string; window: string; refresh: boolean }> {
  const type = (req.headers.get("content-type") ?? "").toLowerCase();
  if (
    !type.includes("application/x-www-form-urlencoded") &&
    !type.includes("multipart/form-data")
  ) {
    return { display: "", window: "", refresh: false };
  }

  try {
    const data = await req.formData();
    const value = (key: string): string => {
      const raw = data.get(key);
      return typeof raw === "string" ? raw.trim() : "";
    };
    return {
      display: value("display"),
      window: value("window"),
      refresh: value("refresh") !== "",
    };
  } catch {
    return { display: "", window: "", refresh: false };
  }
}

/* ------------------------------------------------------------------ */
/* Static files                                                        */
/* ------------------------------------------------------------------ */

const STATIC_ROOT = new URL("./static/", import.meta.url);
const STATIC_MIME: Record<string, string> = {
  ".css": "text/css; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".webp": "image/webp",
  ".png": "image/png",
  ".svg": "image/svg+xml",
};

function serveStatic(pathname: string): Response | null {
  const name = pathname.replace(/^\/assets\//, "");
  if (name.length === 0 || name.includes("..") || name.includes("\0")) {
    return null;
  }
  const full = new URL(name, STATIC_ROOT);
  try {
    const bytes = Deno.readFileSync(full);
    const idx = name.lastIndexOf(".");
    const type = STATIC_MIME[idx >= 0 ? name.slice(idx) : ""] ??
      "application/octet-stream";
    return new Response(bytes, {
      headers: {
        "content-type": type,
        "cache-control": "public, max-age=3600",
      },
    });
  } catch {
    return null;
  }
}

/* ------------------------------------------------------------------ */
/* Routing                                                             */
/* ------------------------------------------------------------------ */

async function handler(
  req: Request,
  info?: Deno.ServeHandlerInfo,
): Promise<Response> {
  const url = new URL(req.url);
  const path = url.pathname;

  try {
    if (path === "/scan/run") return await scanRun(req, info);
    if (path === "/settings") {
      return await settingsRoute(req, {
        appDir: APP_DIR,
        remoteAddr: info?.remoteAddr,
        allowRemote: SCAN_REMOTE,
        ownNames,
        errorPage: errorPageHtml,
      });
    }

    if (req.method !== "GET") {
      return new Response("method not allowed", { status: 405 });
    }

    if (path === "/") return redirect("/logs");

    if (path === "/logs") return html(logsPageHtml(logsState()));

    if (path === "/recent") return html(recentPageHtml(recentState()));

    if (path === "/scan") {
      return html(
        scanPageHtml(
          scanState(),
          toOptions(await clientTargets(req, info)),
          await readSettings(APP_DIR),
        ),
      );
    }

    if (path === "/overlay") {
      return html(
        overlayPageHtml(
          overlayState(readText(SCAN_FILE)),
          overlayCapture(url),
        ),
      );
    }

    if (path === "/scan/screenshot") {
      // Only the fixed screenshot path is ever served: the route is an exact
      // match and the file name is a compile-time constant, so no request
      // input reaches the filesystem path.
      try {
        const bytes = Deno.readFileSync(SCAN_SHOT);
        return new Response(bytes, {
          headers: {
            "content-type": "image/png",
            "cache-control": "no-store",
          },
        });
      } catch {
        return new Response("scan screenshot not found", { status: 404 });
      }
    }

    if (path === "/wfmarket") return html(wfmarketPageHtml(marketState(url)));

    if (path.startsWith("/wfmarket/")) {
      const slug = decodeURIComponent(path.slice("/wfmarket/".length));
      const state = await itemDetailState(slug);
      if (state === null) return html(notFoundPageHtml());
      return html(itemPageHtml(state));
    }

    if (path === "/api/logs") return apiLogs();
    if (path === "/api/logs/events") {
      return logEventsResponse(req, dashboardSources(APP_DIR));
    }
    if (path === "/api/reward-events") return apiRewardEvents();
    if (path === "/api/ocr-runs") return apiOcrRuns();
    if (path === "/api/scan") return apiScan(url);
    if (path === "/api/scan/events") return apiScanEvents(req);
    if (path === "/api/scan/targets") {
      return await apiScanTargets(req, url, info);
    }
    if (path === "/api/settings") return await apiSettings(APP_DIR);

    if (path.startsWith("/govuk/")) {
      const asset = await govukAsset(path);
      if (asset === null) return html(notFoundPageHtml());
      return new Response(asset.bytes, {
        headers: {
          "content-type": asset.type,
          "cache-control": "public, max-age=86400",
        },
      });
    }

    if (path.startsWith("/assets/")) {
      const asset = serveStatic(path);
      if (asset === null) return html(notFoundPageHtml());
      return asset;
    }

    return html(notFoundPageHtml());
  } catch (err) {
    const failure = dashboardFailure(err);
    // The stack goes to the console, with the home folder as "~".
    // [Claude Sonnet 5.5, 2026-11-30]
    const detail = String(
      err instanceof Error ? err.stack ?? err.message : err,
    );
    const home = Deno.env.get("HOME");
    console.error(
      `request failed: ${path} — ${failure.code}: ${
        home ? detail.replaceAll(home, "~") : detail
      }`,
    );
    return html(
      errorPageHtml(
        `The server could not complete the request (${failure.code}).`,
        failure,
      ),
    );
  }
}

if (import.meta.main) {
  console.log(`Warframe Info dashboard`);
  console.log(`  data dir:  ${APP_DIR}`);
  await warmGovuk();
  // On POSIX a scan runs in its own session and process group (scanner.ts),
  // out of reach of the terminal's interrupt, quit and hang-up signals: kill
  // it before the server goes. `Deno.exit` fires `unload`. On Windows the
  // scan stays in the console's group, so the console's Ctrl-C still reaches
  // it.
  globalThis.addEventListener("unload", () => scanner.stop());
  if (Deno.build.os !== "windows") {
    const exitCodes = {
      SIGHUP: 129,
      SIGINT: 130,
      SIGQUIT: 131,
      SIGTERM: 143,
    } as const;
    for (const signal of ["SIGHUP", "SIGINT", "SIGQUIT", "SIGTERM"] as const) {
      Deno.addSignalListener(signal, () => Deno.exit(exitCodes[signal]));
    }
  }
  try {
    // A bind failure (the port belongs to another process) is thrown here, so
    // this is where the operator gets told which port is taken. Deno prints
    // its own "Listening on …" line after a successful bind.
    const { lanAccess } = (await readSettings(APP_DIR)).settings;
    if (lanAccess) {
      ownNames = ownHostNames();
      console.log(
        "  LAN access is ON: other devices on the local network can open these pages (switch it off on the Scan page, then restart)",
      );
    }
    serveOn(PORT, listenAddresses(lanAccess), handler);
  } catch (err) {
    if (err instanceof Deno.errors.AddrInUse) {
      console.error(`error: port ${PORT} is already in use`);
      console.error(
        `  stop the process that holds it, or listen elsewhere: PORT=8765 deno task dev`,
      );
      Deno.exit(1);
    }
    throw err;
  }
}

export { handler, pinHolder };
