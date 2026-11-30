# AGENTS.md — dashboard/

## Purpose

`dashboard/` is the Warframe Info web dashboard: a Deno server styled with
GOV.UK Frontend that opens in a browser and presents WFInfo's local application
data — OCR logs, OCR test-suite results, cached market prices, and the newest
OCR reward-screen scan. It also starts a scan on demand: the "Scan now" button
on the Scan page posts to `/scan/run`, which runs the configured scan command
and reports the outcome. The `/overlay` page shows only the newest scan in a
compact, live view for a small in-game browser window (Steam overlay). It is an
"independent digital service" (see
`src/static/warframe-info-logo.webp`): no crown crest, no affiliation claims.

## Ownership

- `deno.json` — tasks (`start`, `dev`, `check`, `test`, `fmt`, `lint`) and
  fmt/lint exclusions (AGENTS.md, README.md, `src/static`).
- `src/launch.ts` — starts `src/main.ts` with the permissions below
  (`--watch` restarts on a source change, `--print-flags` prints them).
- `src/lib/permissions.ts` — the one definition of the server's Deno flags.
- `src/main.ts` — HTTP server: routing (including `/scan`, `POST /scan/run`,
  `/api/scan` (`?view=overlay` for the overlay body), `/api/scan/targets`,
  `/scan/screenshot`, `/overlay`, the `/api/scan/events` event stream,
  `/api/logs/events`, `POST /settings` and `/api/settings`, `POST
  /data/reload`), env config (`PORT`,
  `WFINFO_DATA_DIR`, `WFINFO_GOVUK_DIR`, `WFINFO_CACHE_DIR`, `WFINFO_SCAN_CMD`,
  `WFINFO_SCAN_ROOT`, `WFINFO_SCAN_REMOTE`, `WFINFO_MAC_HELPER`), file
  reading, API endpoints.
- `src/lib/scanner.ts` — one scan run at a time: start the configured program
  with the per-run capture arguments (`startScan`), stop that program at the
  deadline or on server shutdown (`stopScan`: SIGTERM, then SIGKILL), report
  status/exit code/output. Any other code that starts the scan uses both.
- `src/lib/dataupdate.ts` — the item data update (`DataUpdater`): runs the
  runner's `--update-data` through `Scanner`, keeps the code of a failed run.
- `src/lib/targets.ts` — what a scan can capture on this host: `wlr-randr`
  displays, `mmsg get all-clients` window frames (mango IPC), `wlrctl toplevel
  list` names as a fallback, and the choice → `--output`/`--region` mapping.
  On macOS: `wfinfo-mac displays`/`windows` (the headless Swift helper), and the
  choice → `--output <display id>`/`--window <window id>` mapping. Also the
  loopback check (`remoteClient`) that guards the lists and the scan run.
- `src/lib/platform.ts` — per-OS defaults: the scan command as program,
  arguments and env (`nix run` on Linux; `dotnet` with the prebuilt runner
  DLL, else `dotnet run`, on macOS), the data update command, the
  `WFINFO_SCAN_CMD` reader, the checkout search, the `wfinfo-mac` path, and `DASHBOARD_ENV`.
- `src/lib/settings.ts` — `wfinfo-ext-settings.json`: read rules, the
  atomic write, and the `POST /settings` / `GET /api/settings` routes.
- `src/lib/fsdata.ts` — app-data dir resolution (mirrors headless
  `ConfigureEnvironment`), `debug.log` tail/parse helpers, OCR suite-result
  parsing.
- `src/lib/errors.ts` — the error catalog (`errors/catalog.json`, a JSON
  import): `lookup`, `generated` (GEN- codes, same rule as the runner) and
  `errorBlockHtml(code, detail, crashReport)` (GOV.UK inset, escaped).
- `src/lib/scan.ts` — scan-record parsing: `parseScanResult` for the
  `scans/latest.json` contract (`OcrEngine` is optional: old records have
  none), plus best-choice resolution with the contract
  tie rules (highest plat, then higher ducats, then the later index).
- `src/lib/logwatch.ts` — log change events: shared, reference-counted
  `Deno.watchFs` per directory with a polling fallback (`WatchHub`), and the
  `/api/logs/events` server-sent events response.
- `src/lib/recent.ts` — reward-screen event extraction from log lines
  ("…, detected choice: N").
- `src/lib/items.ts` — market DB parsing: `market_items.json` slug catalog,
  `market_data.json` price sheet, joins and lookups. A negative plat is no
  price (the runner writes -1 for an unknown one).
- `src/lib/wfm.ts` — live warframe.market statistics (public v1 endpoint),
  in-process TTL cache.
- `src/lib/charts.ts` — pure inline-SVG price chart (GOV.UK palette).
- `src/lib/govuk.ts` — mirrors govuk-frontend npm assets into a local cache
  (no npm imports at runtime).
- `src/lib/view.ts` — GOV.UK page templates and bespoke `wf-` styles wiring.
- `src/lib/overlay.ts` — `/overlay` page and its live body (no GOV.UK header,
  footer or tabs; dark, high contrast; `wf-ov` classes).
- `src/lib/filewatch.ts` — `FileWatch`: tells subscribers when one file's text
  changes (`Deno.watchFs` on its directory, polling fallback). Feeds
  `/api/scan/events`.
- `src/static/` — `app.css` (bespoke `wf-` classes), `dashboard.js` (log
  and scan events with a polling fallback, `/scan` polling, filter and the
  scan-button submit, progressive enhancement), `overlay.css` + `overlay.js`
  (the overlay page: styles, event stream with polling fallback, Scan button),
  `warframe-info-logo.webp` (brand asset).
- `src/lib/*_test.ts` + `src/lib/testutil.ts` — offline unit tests.

## Local Contracts

- Permissions: never start the server with `-A`. `deno task start`, `deno task
  dev` and both flake apps run `src/launch.ts`, which takes its flags from
  `src/lib/permissions.ts`. A new file, host, program or system call goes
  there; a new environment variable goes into `DASHBOARD_ENV`
  (`src/lib/platform.ts`). Read single variables, never
  `Deno.env.toObject()` in the server. Add a line to
  `tests/dashboard/permissions_test.ts` for each new access: `deno test -A`
  cannot see a missing permission.
- Flags: `--no-prompt`; read: `src/static`, the checkout marker
  (`headless/WFInfo.Headless.csproj` under the working directory and the
  repository), the runner DLL, the app dir, the GOV.UK cache; write: the app
  dir and the GOV.UK cache; net: `127.0.0.1` and `::1` on `PORT`,
  `unpkg.com:443`, `api.warframe.market:443`, and `0.0.0.0:PORT` only when
  `lanAccess` is on at start; env: `DASHBOARD_ENV`; run: the scan program,
  `wfinfo-mac` (macOS) or the installed `LINUX_TOOLS`, never `kill`; sys:
  host name and network interfaces, only with `lanAccess`.
- What the flags do not limit: a started program (`dotnet`, `nix`,
  `wfinfo-mac`, a `WFINFO_SCAN_CMD` program) runs outside Deno's limits. The
  run list limits which program starts, not its arguments or env; `dotnet` and
  `nix` can run any code, also files the dashboard wrote. So the flags limit
  what a bug in the server can touch; they do not hold back code that runs
  inside it. Deno checks a path as written, so a symlink in an allowed folder
  leads where it points. `src/launch.ts` itself has env, read and unlimited
  run access: give it no request input.
- Deno 2.9 facts behind the code: `Deno.kill` on another process needs
  unlimited run access (`ChildProcess.kill` does not, and reaches that one
  process only); any `LD_*` or `DYLD_*` variable blocks every start
  under a limited run list, so the launcher removes them (`nix develop` sets
  `LD_LIBRARY_PATH`); a comma in a path cannot be escaped, so the launcher
  refuses it; `--allow-env` for a name allows reading and setting it.
- After a change of the LAN switch, stop and start the dashboard. A `--watch`
  restart keeps the old permissions; the server then stays local and says so.
- Zero runtime dependencies: no remote or package imports anywhere in
  `src/`. Network access is confined to `src/lib/wfm.ts` (warframe.market) and
  `src/lib/govuk.ts` (unpkg asset mirror). Tests never touch the network, which
  keeps the `nix flake check` gates offline.
- Data-dir resolution must mirror the .NET side: `WFINFO_DATA_DIR` acts as the
  config root (app dir = `<dir>/WFInfo`), else XDG/`%APPDATA%` rules apply.
  On macOS the app dir is always `~/Library/Application Support/WFInfo`
  (.NET ignores the override there), so tests that need a fake app dir set
  `HOME` too.
- Error display: the scan body shows a record's error with
  `errorBlockHtml` (code, name, title, description, what to do, crash
  report). The dashboard's own failures carry a code in the JSON (`code`)
  and the HTML error page: DSH-001 (scan command not started), SCN-002
  (409, a scan is running), SCN-003 (timeout), DSH-002 (the scan command
  failed without a code; else its own code, `failureCode`); the request
  catch-all shows a generated GEN- code whose site is the first
  `dashboard/src` stack frame. The dashboard writes no crash report: that
  page points at the console, which gets the stack with the home folder as
  `~`. A record's GEN- code shows the record's `ErrorName`. Take codes only
  from `errors/catalog.json`.
- Pages use GOV.UK Frontend classes only; bespoke styles are prefixed `wf-`.
- All user/file-derived text is HTML-escaped before interpolation
  (`src/lib/html.ts`).
- `dashboard.js` is a plain browser script (no build step); it is excluded
  from `deno lint` (browser globals), not from formatting.
- The logo asset is the user's brand mark; do not replace it with the GOV.UK
  crown crest.
- A scan run is the headless runner, never a dashboard re-implementation:
  `/scan/run` starts the scan program without a shell (default: the flake's
  scan app at the checkout that holds `headless/`, `--no-notify`; on macOS
  `dotnet` runs that checkout's runner, see `src/lib/platform.ts`).
  `WFINFO_SCAN_CMD` replaces it: a JSON array of strings, the program and then
  its arguments. Any other text stops the start. The capture arguments are
  added at the end; with a shell on purpose write
  `["sh","-c","my-scan \"$@\"","sh"]`. No web request chooses the program.
  The runner owns every file a scan writes (`scans/`, `price_cache.json`).
- Item data update: the runner does it; the dashboard writes no data file.
  The start runs `--update-data` once, in the background, and never waits for
  it. `POST /data/reload` runs `--update-data --force` and answers when it
  ends: a form gets 303 to `/wfmarket`; JSON gets `{ok, code}` with 200, or 502
  after a failure; 409 while an update runs or with no update command. It has
  the same guards as `POST /scan/run` (`postRefusal` in `src/main.ts`). The
  command is `defaultUpdateCommand`: the same program as the default scan, so
  it needs no new permission. Keep it so. With `WFINFO_SCAN_CMD` there is no
  update command. The page shows the `timestamp` of `market_data.json` and the
  code of the last failed update (the runner's code, else NET-003). The server
  stops a running update as it stops a scan.
- The dashboard writes one file in the data dir, and nothing else:
  `<app dir>/wfinfo-ext-settings.json`, only through `POST /settings` in
  `src/lib/settings.ts`. Why: the switches ("Notify on automatic scans", "Pin
  the overlay after a scan", both off by default) must reach the runner, which
  reads the file at the watch start and each trigger, and the page is where
  the user changes them. Format: `{"version":1,"notifications":false,
  "overlayPin":false,"lanAccess":false}`. Write a temporary file in the same folder, then
  rename; never write in place. A failed write is SET-002 (Seal). Read rules
  match `headless/Scan/ExtSettings.cs`: a missing file means all off; an
  invalid one means all off plus SET-001 (Scroll); unknown keys are ignored.
- Listening (`src/lib/listen.ts`): `127.0.0.1` and `::1` only. With
  `lanAccess` true at startup: `0.0.0.0` and `::1`, a console line says so,
  and this machine's addresses and host name pass the Host check. `lanAccess`
  can be changed only from this computer, also with `WFINFO_SCAN_REMOTE=1`.
- A refused request (400, 403) keeps its status and answers with `code`
  `HTTP-400`/`HTTP-403` and its text; the HTML failure page shows the block.
- `POST /settings` follows the `POST /scan/run` guard: same origin only, and
  loopback only unless `WFINFO_SCAN_REMOTE=1`. A form post sets every switch
  (an unchecked box is off) and gets `303` to `/scan`; a JSON body
  (`{"notifications": true}`) sets the named switches; `Accept:
  application/json` gets JSON. `GET /api/settings` returns the switches plus
  `warning` (`SET-001` or null).
- One scan at a time: a second request while a run is in flight is answered
  `409`, never queued — two runs would capture the screen twice and race on the
  scan record. A run past its deadline (180 s) is stopped and reported as
  `timeout`.
- Stop only the scan program. The user's choice (2026-11-30): the server gets
  no `kill` and no unlimited run access, so it signals its direct child only:
  SIGTERM, then SIGKILL after 2 s. A process the program started can keep
  running, `wfinfo-mac` above all. Do not add a group kill or a process list.
  Why SIGTERM first: `dotnet run` then ends the runner; after SIGKILL the
  runner stays. A one-off scan has no stop handler, so `dotnet` does not end
  its helper.
- The scan shares the server's process group (not detached), so Ctrl-C, a
  closed terminal or a signal to the group reaches the scan and its children.
  Keep it so. A signal to the server alone makes `main.ts` run `stopScan` and
  wait; `unload` sends SIGKILL. `src/launch.ts` passes signals on to the
  server.
- The run ends when the program exits. Output that arrives after that is read
  for at most 1 s: a process it left behind keeps the pipes open and must not
  hold the page or the scanner. Processes that closed the pipes and outlive it
  (dotnet's MSBuild reuse node) are left to end by themselves.
- The Scan page offers the host's displays and windows, and the choice is
  resolved on the server: the form carries an output name (`display:DP-2`) or a
  client id (`window:7`), and `src/lib/targets.ts` turns it into `--output` or
  `--region` from the geometry the compositor reports *now*. A token the
  discovery does not know is refused (`400`), never substituted. One exception
  on Linux: when the display list is empty (no `wlr-randr`), a display name
  still goes to grim. On macOS a display id must be in the list, also when the
  list is empty. An empty choice runs the command with no capture argument
  (the runner then tries every output). Target discovery is read-only, best-effort and memoised for 3 s:
  a missing `wlr-randr`/`mmsg` (or, on macOS, a missing `wfinfo-mac`) shortens
  the list and adds a note, it never fails the page. On macOS a window is
  captured by its id (`--window`), so no geometry is passed.
- The route is a POST and is loopback-only: a cross-site post is refused, and a
  request from another host needs `WFINFO_SCAN_REMOTE=1`. The dashboard has no
  authentication; a scan captures the screen of the host that runs it.
- Overlay live updates: `/api/scan/events` is a server-sent event stream. It
  opens with the current state, then sends one `scan` event per change of the
  text of `scans/latest.json`, plus a `: ping` comment every 15 s. Each event
  carries `{updatedAt, version, body}`; `body` is server-rendered and escaped,
  the same markup as `/api/scan?view=overlay`. One shared `FileWatch` serves
  every stream and runs only while a stream is open. It reads the file twice
  before it reports, so a half-written record is not pushed (the runner
  writes in place). Target latency: under 1 s from the write.
- `overlay.js` uses the event stream first. On a stream error it polls
  `/api/scan?view=overlay` every 1 s and tries the stream again every 15 s.
  It does not pause when the page reports itself hidden: a pinned in-game
  window can count as hidden.
- The overlay Scan button posts to `/scan/run` from the same origin, so the
  loopback and same-origin guards apply unchanged. `/overlay?display=…&window=…`
  passes those capture tokens to the post as they are; the server validates
  them. The button stays hidden without the script.
- The display and window lists (`/api/scan/targets` and the `/scan` page)
  carry the host's window titles. They follow the same rule: only a loopback
  client gets them, unless `WFINFO_SCAN_REMOTE=1`. Another host gets empty
  lists and a note that says why. `remoteClient` in `src/lib/targets.ts` is
  the one loopback check for the lists and for `POST /scan/run`.
- Host check (`foreignHost` in `targets.ts`): `POST /scan/run`,
  `POST /settings` and the window lists also refuse a request whose Host header
  is not a name of this machine (DNS rebinding), unless `WFINFO_SCAN_REMOTE=1`.
  A reverse proxy or host alias needs that variable.
- Log views are event-driven: `GET /api/logs/events` sends `event: change`
  with `{"source": "debug.log" | "ocr_runs" | "scan"}` on each change
  (`dashboardSources` in `src/lib/logwatch.ts`; `scan` is
  `scans/latest.json`), `event: ready`
  when the stream opens, and `: ping` every 25 s. `?source=` (repeatable)
  picks the sources; an unknown one gets `400`. The page then re-fetches its
  JSON endpoint (`/api/logs`, `/api/reward-events`, `/api/ocr-runs`); the
  events carry no log text.
- One `Deno.watchFs` per directory, shared and reference counted; it closes
  when the last stream closes. When `Deno.watchFs` throws or the directory does
  not exist yet, the server stats every 3 s and still sends events. A change is
  a new stat stamp (size, mtime, inode), never a content read.
- Fallback in the page: without `EventSource`, or after 3 stream errors in a
  row, `dashboard.js` polls as before (`/logs` 3 s, `/recent` 10 s) and pauses
  while the tab is hidden. An open stream stays open while hidden.
- Watching is read-only: stat, list and watch only. The dashboard reads
  WFInfo's own `debug.log`, never the game's `EE.log`.
- `/scan` is live: it re-fetches `/api/scan` on each `scan` change (a watch
  scan publishes a fast and a deep record, so two changes) and polls every
  3 s only without events. The scan body shows the record's `Notice` and,
  while a `Stage: "fast"` record is newest, "Fast result refining…".
- `/overlay` shows a notice above the table: "Prices from an earlier scan"
  when the record has `Stale: true`, else "Note" when it has a `Notice`.
- Progressive enhancement: `dashboard.js` posts with `Accept: application/json`
  and renders the status and the command output. Without the script the form
  still works (302 back to `/scan`, or the error page).

## Work Guidance

- macOS without Nix: build the runner once (`dotnet build
  headless/WFInfo.Headless.csproj`, which also builds `wfinfo-mac`), then
  `cd dashboard && deno task dev`. The app that starts the dashboard needs
  Screen Recording permission for a scan to capture.
- Run inside the flake dev shell (`nix develop` from the repo root), then:
  - `cd dashboard && deno task dev` — watch server on http://localhost:8000
  - `deno task start` / `deno task check` / `deno task test` / `deno task fmt`
  - `nix run .#dashboard` — run the app from the flake
  - `nix run .#dev-all` — this dashboard with live reload, plus the headless
    backend rebuilt and re-run (scan) on every backend edit. Extra arguments
    go to the scan
- If port 8000 is busy, set `PORT` (e.g. `PORT=8765 deno task start`). The
  server treats a busy port as a start error with the port number in the
  message; it never switches port on its own. `nix run .#dev-all` picks the
  first free port from 8000 up when `PORT` is unset.
- GOV.UK assets download to `~/.cache/wfinfo-dashboard/govuk-6.5.0` on first
  request; set `WFINFO_GOVUK_DIR` to an unpacked dist/govuk for offline use.
- Data provenance (read-only): `debug.log` (reward screens + app activity),
  `ocr_runs/*.json` (headless `--test` persistence), `market_items.json` and
  `market_data.json` (cached market DBs), `scans/latest.json` and
  `scans/last.png` (headless `--scan` records and capture). The dashboard
  writes only `wfinfo-ext-settings.json` (see Local Contracts).

## Verification

- `cd dashboard && deno fmt --check && deno check src && deno lint` — clean.
- `cd dashboard && deno test -A src` — offline unit tests.
- `deno run -A tests/run.ts dashboard` (repo root) — also `tests/dashboard/`.
  `permissions_test.ts` there starts `deno task start` and checks what the
  real flags allow and refuse (POSIX).
- `nix flake check` (repo root) — format/typecheck/unit-test gates in a
  sandbox.
- Live smoke: run the server, then fetch `/logs`, `/recent`, `/scan`,
  `/wfmarket`, and a `/wfmarket/<slug>` detail page in a browser.
- Overlay smoke: open `/overlay` at 300–500 px wide; 4 parts fit with no
  scroll. Keep `curl -N /api/scan/events` open, rewrite `scans/latest.json`,
  and check that a new `event: scan` arrives in under 1 s.
  `src/lib/overlay_route_test.ts` and `src/lib/filewatch_test.ts` cover this
  offline.
- Log-events smoke: point `HOME` (macOS) or `WFINFO_DATA_DIR` at a temp dir,
  run `curl -N http://127.0.0.1:<port>/api/logs/events`, append a line to the
  temp `debug.log`, and check for `event: change`. Never write to the real
  app dir.
- Scan-button smoke: open `/scan`, press "Scan now", and check the status line
  and the refreshed record — `src/lib/scan_run_test.ts` covers the route with a
  stand-in command; a real press needs the flake's scan tools on the machine.

## Child DOX Index

None.
