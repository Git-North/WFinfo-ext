# WFInfo.Headless — run WFInfo's OCR core natively on Linux and macOS

A .NET 9 console runner that links the real WFInfo core sources (`Ocr.cs`,
`Data.cs`, language processors, Tesseract service, settings, test harness) and
runs them on Linux and macOS without WPF/WinForms/Win32. No code forks, no mocks: the OCR
suite and theme detector execute the production pipelines.

## Quick start

```bash
nix develop
dotnet build headless/WFInfo.Headless.csproj
dotnet run --project headless -- --selfcheck          # end-to-end OCR proof
dotnet run --project headless -- --test tests/map.json out.json   # OCR suite
dotnet run --project headless -- --theme-test <folder-with-pngs>  # theme detector
```

The dev shell wires up native `libtesseract50.so`/`libleptonica-1.82.0.so`
(exact sonames the wrapper dlopens), `libgdiplus` (System.Drawing), fonts, and
`.NET` runtime libs via environment variables.

## macOS (Apple Silicon, no Nix)

On macOS, Apple's Vision framework reads the reward-strip text with the Swift
`RecognizeTextRequest` API (accurate mode; Vision can run it on the Neural
Engine) and ScreenCaptureKit captures the screen. The helper needs macOS 15 or
later. Before macOS 26 it reads one text region at a time (slower), because
three or more at once hung.
The default `--selfcheck` proves the Vision stack only: it does not run
WFInfo's own pipeline (tessdata, System.Drawing). `--selfcheck --ocr
tesseract` checks that pipeline.

The macOS scan does not use WFInfo's own reward extraction (the theme colour
filter and part boxes). That code runs on `System.Drawing`, which needs
libgdiplus on macOS. Instead, the helper crops the reward-name rows at
WFInfo's own layout positions and reads the raw colour crop with Vision; the
runner groups the lines into reward slots and matches each slot with WFInfo's
name correction. A scan and `--selfcheck` load no libgdiplus. `--ocr
tesseract` keeps WFInfo's original pipeline for comparison and needs
`mono-libgdiplus` and `tesseract`.

```bash
brew install dotnet rust                         # rust: builds the reward layout (macos/layout)
brew install mono-libgdiplus tesseract           # optional: only for --ocr tesseract, --test, --theme-test
dotnet build headless/WFInfo.Headless.csproj     # also compiles headless/macos/wfinfo-mac
dotnet run --project headless -- --selfcheck     # Vision (CoreText sample, no libgdiplus)
(cd headless/macos/layout && cargo test)          # reward-layout tests (Rust, dev only)
dotnet run --project headless -- --scan --no-notify            # capture every display
dotnet run --project headless -- --scan --watch                # scan on every reward screen
```

- **Rust** builds two libraries: the reward layout (`macos/layout`, macOS
  only) and the overlay plugin client (`native/overlay`). Both crates use the
  2024 edition, which needs Rust 1.85 or newer, and pin 1.100.0 in
  `rust-toolchain.toml`: rustup installs that version; a Rust from Homebrew
  ignores the file and uses its own. Versions between the two are not tested.
  The first build needs internet for the Rust packages. On Linux, Rust comes
  from the flake (`nix develop`).
- Without `cargo`, a macOS build fails with `cargo: command not found` and
  `error MSB3073: The command "cargo rustc ... macos/layout/Cargo.toml" exited
  with code 127`. A Linux build succeeds, prints `cargo not found: building
  without the overlay plugin client (overlay pinning stays off).`, and has no
  pin. With `cargo` present, a library that does not compile fails the build.
- The project targets net9.0 and rolls forward to the newest installed runtime
  (`RollForward=Major`), so Homebrew's .NET is enough.
- `mono-libgdiplus` and `tesseract` are optional. The developer modes
  (`--ocr tesseract`, `--test`, `--theme-test`) link Homebrew's libraries
  when they start (see `macos/MacNative.cs`), or name the `brew install`
  command when one is missing. A Vision scan never loads them.
- The UI scale comes from Warframe's `EE.cfg` next to `EE.log`
  (`Flash.FlashDrawScale`, missing = 100 %), as in WFInfo. `--ui-scale
  unknown` estimates it from the text instead; `--ui-scale 0.8` fixes it.
- A scan writes no temporary files on macOS: the helper captures and reads
  in memory and writes the capture straight to `scans/`. Each helper call
  writes its own `scans/capture-<pid>-<n>.png`; the file of the selected
  attempt becomes `scans/last.png` and the others are deleted.
- No real reward screenshot was available when this was written. The scan is
  tested on synthetic screens from `wfinfo-mac synth` (several resolutions,
  UI scales and text colours, wrapped names, squad names, busy background).
- The app dir is `~/Library/Application Support/WFInfo`. `WFINFO_DATA_DIR` has
  no effect on macOS.
- Grant **Screen Recording** to the app that starts the scan (the terminal, or
  the app that runs the dashboard): System Settings > Privacy & Security >
  Screen & System Audio Recording. Restart that app after the change.
- The first Vision call of a new helper binary prepares Apple's models (40–50 s
  once). Later calls take about 190 ms for one part image and about 250 ms for
  eight in one call (accurate mode). The scan gives each helper call 120 s, so
  the first scan does not time out (the dashboard stops a scan at 180 s).
- `--device` (or `WFINFO_VISION_DEVICE`) pins the compute device for every
  Vision stage that lists it (`wfinfo-mac devices`). Vision accepts the pin;
  timings are nearly the same on every device, so they do not show which unit
  ran the model.
  Pinning needs a helper built with Xcode 26 or later (the macOS 26 SDK). A
  helper built with Xcode 16 (the macOS 15 SDK) builds and runs, uses Vision's
  automatic device, and prints a note for `--device ane|gpu|cpu`;
  `wfinfo-mac devices` then reports `"canPinComputeDevice": false`.
- `--watch` finds `EE.log` in Steam's compatibility prefix
  (`~/Library/Application Support/Steam/steamapps/compatdata/230410/pfx/...`)
  or in a CrossOver bottle. The newest log wins. On macOS the watch reacts
  to file events (FSEvents) with a 3 s backup poll, about 35 ms from the log
  line to the scan; Linux polls every 250 ms.

The helper `headless/bin/Debug/net9.0/wfinfo-mac` also works alone:

| Command | Effect |
|---|---|
| `wfinfo-mac ocr [--fast] [--correction] [--lang en-US] [--device auto\|ane\|gpu\|cpu] <png>... \| - \| --frames` | Vision text, lines, boxes (pixels, top-left origin) and confidences as JSON; up to 4 images run at the same time, results keep input order. `--frames` reads images from stdin, each a 4-byte big-endian length and the PNG |
| `wfinfo-mac devices` | compute devices Vision offers for text recognition |
| `wfinfo-mac displays` / `windows` | displays and on-screen windows (ids for the helper's `--display`/`--window`) |
| `wfinfo-mac capture [--display <id> \| --window <id>] <out.png> \| -` | one ScreenCaptureKit screenshot; `-` writes the PNG to stdout |
| `wfinfo-mac rewards [--display\|--window\|--file] --reward-width 968 --reward-height 235 --reward-y 316 --line-height 48 --ui-scale <u> [--save <png>]` | capture (or read), crop the reward-name rows, read them with Vision (the strip plus narrow per-card tiles when the UI scale is known); every line in the crop with full-image boxes as JSON |
| `wfinfo-mac selfcheck` | render "Volt Prime Blueprint" with CoreText and read it |
| `wfinfo-mac synth --out <png> --names "A\|B" [--ui-scale u] [--color #hex] [--squad "p1\|p2"]` | synthetic reward screen for tests |
| `wfinfo-mac hotkey [--key ctrl+option+s] [--url <scan url>]` | global hotkey that starts a dashboard scan |

The helper takes `--display`/`--window`. The runner's `--scan` does not take
these ids: its `--output` and `--region` name grim/wlr-randr outputs and
layout geometry (Linux).

`rewards` returns every line it reads in the crop, also text that is not a
reward name (for example squad names). The crop is generous on purpose. The
caller keeps only the lines inside the name rows.

`hotkey` uses a Carbon hotkey, so it needs no Accessibility permission. Run it
next to the dashboard:
`wfinfo-mac hotkey --url http://127.0.0.1:8000/scan/run`. `--fire` sends one
request and exits. Log lines show the URL without user, password, query or
fragment.

## CLI

| Command | Effect |
|---|---|
| `--test <map.json> [out.json]` (or plain `<map.json>`) | OCR regression suite |
| `--theme-test <folder> [uiScale]` (`--theme-debug` also works) | theme detection over PNGs |
| `--selfcheck [--ocr <engine>]` | renders sample text and OCRs it — Tesseract: natives + tessdata + imaging; Vision (macOS default): the helper and Vision only |
| `--scan [options]` | reward-screen scan: capture, OCR, price, notify, record |
| `--scan --watch` | scan automatically on every reward screen (EE.log), until stopped |
| `--update-data [--force]` | download the item data; see "Item data update" |

Every `--test` run also persists its results to the WFInfo data dir under
`ocr_runs/` (`latest.json` plus a timestamped copy; the newest 60 are kept).
The Warframe Info dashboard (`dashboard/`, run with `nix run .#dashboard`)
shows these runs on its "Recently seen" page together with reward screens
parsed from `debug.log`.

Exit codes: `0` all passed, `1` partial failures, `2` fatal errors.

## Scan — reward-screen hotkey

`--scan` reads the screen, runs the production OCR pipeline over the reward
strip, prices every recognised part, shows the best platinum choice as a desktop
notification, and writes a scan record the dashboard's "Scan" page displays.

The same scan runs from the dashboard: press **Scan now** on its Scan page
(the server runs the command below with `WFINFO_SCAN_ROOT` set to this
checkout, and `--no-notify` because the page reports the result). The page can
also pin one display or one window; it then passes `--output` or `--region`.

```bash
nix run .#scan                     # capture every output, notify, record
nix run .#scan -- --refresh        # ignore the price-cache TTL
nix run .#scan -- --file shot.png  # price an existing screenshot (no capture)
nix run .#scan -- --output DP-2    # capture one monitor
nix run .#scan -- --region "10,44 1900x1026"   # capture one window's frame
nix run .#scan -- --json           # print the record to stdout
```

| Option | Effect |
|---|---|
| `--file <png>` | OCR this screenshot instead of capturing the screen |
| `--output <name>` | grim output (monitor) to capture; default tries each output, then the joined image |
| `--region "X,Y WxH"` | Linux: capture one layout region — a window's frame, in the same coordinates the compositor reports for its clients. macOS refuses it (exit 2); use `--window` |
| `--window <id>` | macOS: capture one window by its id (`wfinfo-mac windows`); `--output <id>` takes a display id there |
| `--ocr <engine>` | `auto` (default: Vision on macOS), `vision` or `tesseract` |
| `--ui-scale <s>` | macOS Vision scan: `auto` (EE.cfg, default), `unknown` (estimate from the text) or a fixed 0.5–1.25 |
| `--theme <name>` | force a UI theme instead of the automatic probe (`auto` restores the probe) |
| `--refresh` | ignore the local price-cache TTL for this run |
| `--ttl <hours>` | price-cache lifetime (default 6) |
| `--no-notify` | skip the desktop notification |
| `--json` | print the scan record to stdout |

Bind it to a key in the window manager (mango/dwl example, `spawn_shell`):

```
None,Print,spawn_shell,nix run /path/to/WFinfo-ext#scan
```

Each run does this:

1. Capture: `grim -o <output>` for every output (via `wlr-randr`), stopping at
   the first screen that parses, else the joined image. `--output` pins one
   output and `--region "X,Y WxH"` pins one layout region (a window's frame);
   either makes the scan a single capture, and `--file` pins an image on disk.
2. OCR (Linux, and `--ocr tesseract`): the shared `ProcessRewardScreenForTest`
   pipeline plus WFInfo's Levenshtein name correction against
   `market_items.json`. On macOS the default is the Vision layout described in
   "macOS" above, with the same name correction. A failed attempt
   retries once per UI theme, because the theme probe samples a single pixel
   column. `--theme` pins one theme and skips the retries.
3. Prices: the local cache answers instantly; missing or stale slugs are fetched
   from warframe.market's public statistics endpoint in parallel. No price is
   invented: the sheet in `market_data.json` is the offline fallback.
4. Verdict: highest platinum wins (ties: more ducats, then the later choice —
   the same rule as the Windows overlay) and is posted with `notify-send`.
5. Record: `<data dir>/WFInfo/scans/latest.json`, one timestamped copy per run
   (newest 60 kept) and the OCR'd screenshot as `scans/last.png`.
   `last.png` and `latest.json` are published as a pair: both are written
   under temporary names in `scans/` first, then renamed into place
   (screenshot first, record last). A scan that is killed leaves the previous
   pair as it was; a later run deletes its `.tmp` files.

`<data dir>/WFInfo/price_cache.json` holds the platinum cache keyed by
warframe.market slug (`plat`, 48-hour `volume`, `fetchedAt`). Failed fetches are
not cached, so a network hiccup retries on the next scan instead of pinning a
stale price.

### Automatic scanning (EE.log watch)

The Windows app has an "Auto" mode: it reads Warframe's debug log and shows the
overlay as soon as the game reports a reward screen. `--watch` is the Linux
equivalent — it watches `EE.log` in the Proton prefix (macOS: Steam's
compatibility prefix or a CrossOver bottle) and runs a scan for every reward
screen. The trigger is the same message the Windows watcher keys on,
`ProjectionRewardChoice.lua: Got rewards`.

```bash
nix run .#scan-watch                          # watch, notify on every reward screen
nix run .#scan-watch -- --output DP-2         # ...capturing one monitor
nix run .#scan-watch -- --once                # scan on the first trigger, then exit
nix run .#scan-watch -- --log /path/EE.log    # watch a specific log
```

| Option | Effect |
|---|---|
| `--watch` | keep running and scan on every reward screen |
| `--once` | scan on the first trigger, then exit (implies `--watch`) |
| `--log <path>` | EE.log to watch; default is the Steam/Proton prefix, else `$WFINFO_EE_LOG` |
| `--wait <seconds>` | keep re-capturing until a part is recognised (default 10 in watch mode) |
| `--cooldown <seconds>` | ignore further triggers for this long after a scan ends (default 5) |
| `--two-pass` | macOS: fast pass, then deep pass on the same capture, for a manual scan |

The watch first updates the item data (see "Item data update"). If that fails,
it prints the code and watches with the saved files.

The engines, market sheet and price cache are built once at start-up, so a
triggered scan is one capture plus the OCR — about a second with a warm price
cache.

The game writes the trigger line *before* the reward panel is on screen, so a
triggered scan re-captures every 400 ms until a part is recognised or `--wait`
runs out.

On macOS a triggered scan has two passes. Both records have the same
`ScanId` and `Trigger: "watch"`:

1. **Fast** (`Stage: "fast"`): Vision fast mode (`rewards --fast`), no tiles,
   one read at the EE.cfg UI scale, else at the scale the last deep pass
   estimated, else over the wide range. The re-capture loop runs here. The
   record is published at once when it has parts. When the fast read of a
   capture finds nothing (small UI scales), the loop reads that capture again
   accurately at once; if that finds parts, it is the deep pass, and the scan
   publishes only its record (`Stage: "deep"`).
2. **Deep** (`Stage: "deep"`): always, also when the fast pass found parts or
   found nothing (then it is the loop's last accurate read, not a second one).
   After a fast read with parts, the runner gives the same capture back to the helper
   (`--file`): accurate mode, tiles, and the unknown-scale second pass. The
   deep record replaces the fast one. When the deep pass reads fewer parts
   than the fast pass, or fails, the deep record keeps the fast parts (a
   failure also sets `Notice`).

Only the selected capture becomes `last.png`. `--two-pass` runs the same two
passes for a manual scan (also with `--file`, the test path). Measured on
Apple silicon with a synthetic 1920x1080 screen (`--file`, warm helper): fast
record about 170 ms after start, deep record about 410 ms (known UI scale) or
740 ms (unknown); one manual accurate pass about 270 ms. The first accurate
call of a new process can take some seconds more (Vision prepares its model).

A watch scan posts a desktop notification only when
`wfinfo-ext-settings.json` has `notifications: true` (default off; read at
each trigger; `--no-notify` still wins). The deep record notifies again only
when it reads other names than the fast record (`ScanNews.FoundNewNames`).
Linux and `--ocr tesseract` scans have one pass (`Stage: "single"`).

**Keep-last-good.** Manual scans (`Trigger: "manual"`, CLI, hotkey,
dashboard) read once, accurate (`Stage: "single"`). A record without choices
(nothing found, or a failure) does not replace a previous record with
choices: `latest.json` keeps that record with a `Notice` ("Last scan found
nothing at 14:32", "Last scan failed at 14:32: CAP-001 Shutter"), and
`last.png` stays. Only the record file changes (same atomic rename). The empty
or failed record still goes into `scan-<stamp>.json` with its `ErrorCode`.
Without a previous good record the empty or failed record is published. A
deep pass that also found nothing follows the same rule. A new good record
has no `Notice`. A record kept from an earlier scan also has `Stale: true`,
and `/overlay` shows "Prices from an earlier scan" with the notice above the
table.

The watch is event-based on every OS: a file watcher on the log's folder
(inotify on Linux, FSEvents on macOS, ReadDirectoryChangesW on Windows),
filtered to the log's name, so a log that the game replaces is still seen. A
backup check every 3 s catches missed events. If the watcher fails (for
example, the Linux inotify watch limit), the watch checks every 250 ms and
tries the watcher again every 10 s. Measured delay from the log line to the
trigger: about 28 ms on macOS (FSEvents) and 6–17 ms on Linux (inotify); the
earlier 250 ms poll took about 208 ms on Linux.

On macOS an automatic scan takes two screenshots. After the in-depth pass of
the first, it reads a new one in depth, to catch names that appear late. The
second answer is used only when it matches more reward names, or as many with
a smaller total spelling difference; on a tie the first stays. It is skipped when the reward screen has
ended or 12 s have passed.

### WFInfo-ext settings

`<app dir>/wfinfo-ext-settings.json` holds two switches, both off by default:
`{"version":1,"notifications":false,"overlayPin":false}`. `notifications`
turns on the desktop notification for scans that the EE.log watch starts;
`overlayPin` pins the overlay after a watch scan finds new reward names (see
"Overlay auto-pin" below). The dashboard's Scan page
writes the file; the runner only reads it (`Scan/ExtSettings.cs`), at each scan
start and each watch trigger, so a change applies without a restart. A missing
file means all off. An unreadable or invalid file also means all off, plus the
warning SET-001 (Scroll).

### Overlay auto-pin

With `overlayPin` on, the EE.log watch (`--watch`) pins the Millennium
plugin's `browser` window when a scan publishes reward names that this reward
screen has not pinned for yet; a scan with no new names sends nothing. Before a
pin, the watch asks the plugin which windows are pinned (`list`). If `browser`
is pinned already, it sends nothing, so a window you pinned stays yours. If
`list` fails, it does not pin. When EE.log shows the screen ended
("MatchingService::EndSession" or "Relic timer closed", the lines WFInfo uses),
and before the watch stops (Ctrl-C, SIGTERM, or SIGHUP for a closed terminal),
it unpins a window that its own pin changed, or may have changed: after a pin
whose answer was lost or unreadable (PLG-003, 004, 005, 010, 011, 017 or a
`GEN-` code), it unpins too. A failed unpin is tried three times (waits of
0.5 s and 2 s), reported once, and tried again at the next screen end and at
exit. At exit the watch waits at most 15 s for these calls. When the answer
says that Steam is gone (PLG-001, PLG-002) or that the window is not open
(PLG-008), the watch forgets its pin: it deletes the marker file below and does
not unpin later, because that could unpin a window that you pinned. A pin that
Steam keeps after a restart then stays.

Before each pin the watch writes `<app dir>/overlay-pin.json` (its process id
and start time) and deletes it after the unpin. If it cannot write the file, it
does not pin (DAT-005). When a watch starts and finds the file of a process
that no longer runs (a crash or `kill -9`), it unpins once, also with
`overlayPin` off. Known limit: if you pinned the browser yourself after such a
crash, the next watch unpins it once.

With `--once` the watch does not pin, because it would unpin at once. A manual
scan from the dashboard page never pins. A failed call never fails a
scan: it is printed, logged, and added to that scan's notice (also on the
scan's later deep record).

A scan from `wfinfo-mac hotkey` (header `X-WFInfo-Trigger: hotkey`) that finds
names pins too, for `overlayPinSeconds` in the settings file (default 15, 5-120;
a bad value gives 15 and SET-001); each such scan starts the time again.
The process `--scan --pin-hold`, started by the dashboard, owns that pin; it
unpins at the time or when the dashboard stops, and the watch leaves it alone.

### Item data update

`--update-data` runs the Windows app's own data update (`Data.cs`). The Windows
app runs it at each start; its "Reload data" button forces it.

```bash
dotnet run --project headless -- --update-data           # update
dotnet run --project headless -- --update-data --force   # download all again
nix run .#scan -- --update-data                          # Linux, the flake app
```

- When it runs: on this command, at each `--watch` start, and from the
  dashboard (at its start and from **Reload data**). A single scan does not
  update. `WFINFO_DATA_UPDATE=off` skips the update at the watch start only.
- Without `--force` it follows `Data.cs`: with no saved ETags, data of this
  version that is less than 12 hours old is kept with no download.
- Sources: `api.warframestat.us` (its backup is `wfinfo.duckdns.org`) and
  `api.warframe.market`. It reads no game file and does not look for the game.
- Safe writes: the update works on a copy in `<app dir>/.data-update-*`, then
  renames each changed file into place. A scan reads an old file or a new file,
  never a part of one. The rename is per file, so a scan during the last step
  can read files from both sets.
- One at a time: `<app dir>/data-update.lock` is held during an update. A
  second update waits up to 5 minutes; with `--force` it prints
  `Data Update already in progress` and exits 0.
- A damaged saved file is downloaded again.
- Silent source: as in the Windows app (it shows "FALLBACK"), the update goes
  on with a saved copy of that list and saves the partly new set. The command
  prints `NET-003 Drought` and exits 2. `market_data.json` then has no
  `timestamp`, so the next update does not take the data for recent.
- Error: if the update stops with an error (for example a source does not
  answer and there is no saved copy), no data file changes. It also prints
  `NET-003` and exits 2.
- Unknown price: the price sheet does not list every item, and `Data.cs` asks
  for the others one by one. When a lookup fails or the item has no sale in 90
  days, `Data.cs` sets 999 with no sales. This fork never shows that 999: the
  item keeps its saved price, and with no saved price `market_data.json` gets
  `"plat": -1`. The scan and the dashboard read a negative price as no price. A
  saved 999 with no sales becomes -1 too. This differs from the Windows app,
  which keeps 999.

### Game access

What the scanner touches in Warframe's files, and what it never does:

| File | Access | Use |
|---|---|---|
| `EE.log` (the game's log) | read only, while the watch runs | finds the two reward-screen lines |
| `EE.cfg` (the game's settings) | read only, once per scan start | the UI scale (`Flash.FlashDrawScale`), as WFInfo does |
| `steamapps/libraryfolders.vdf` (Steam) | read only, at start | finds Steam libraries on other drives, to locate `EE.log` |
| The screen | capture (grim, or ScreenCaptureKit on macOS) | reads the reward names, as WFInfo does |

- Every file is opened read-only with `FileShare.ReadWrite | FileShare.Delete`
  and closed after each read, so the game can always write, replace or delete
  it. Reading starts at the end of `EE.log`: text written before the watch
  started is not read.
- The scanner never writes, renames or creates anything in the game's
  folders or in the Wine/Proton/CrossOver prefix. It never touches the game's
  process or memory, never sends input to the game, and never changes game
  files. It writes only its own app dir (`scans/`, `price_cache.json`,
  `debug.log`, crash reports and the item data files).
- Only the two trigger lines are used ("Got rewards", "Pause countdown done").
  `EE.log` also holds PC specs, the public IP address and the account e-mail,
  so no other line is printed, logged, or stored. The scanner prints only the
  trigger phrase, not the line.
- Wine/Proton/CrossOver: the game writes `EE.log` through Wine into a normal
  folder on the host, so host file events fire as usual. Wine's file-sharing
  checks apply only between Wine processes, so a host process cannot block
  the game. The game can buffer its log writes, so a trigger can arrive late;
  the scan's re-capture wait (`--wait`) covers that.
- Context: Warframe uses no client anti-cheat such as EasyAntiCheat or
  BattlEye; Digital Extremes uses its own server-side checks. DE's "Third-Party
  Software and You" (2022) says third-party tools are used at your own risk,
  and bans altering game files, cheating, exploiting and automation. The
  scanner does none of those. The Windows WFInfo app reads the same lines from
  the game's debug output; its opt-in text calls them "the same info being
  written to EE.log".

Bind the watch to a session start (mango example):

```
exec,nix run /path/to/WFinfo-ext#scan-watch
```

Stop it with Ctrl-C; it also exits on `SIGTERM`.

### Scan record

`scans/latest.json` (and each `scans/scan-<stamp>.json`) is the contract with
the dashboard's Scan page; `dashboard/src/lib/scan.ts` parses it.

```json
{
  "Version": 1,
  "StartedAt": "2026-09-10T14:31:02.123Z",
  "FinishedAt": "2026-09-10T14:31:03.480Z",
  "DurationMs": 1357,
  "CaptureSource": "grim",
  "CaptureTarget": "DP-2",
  "ScreenshotPath": "~/.config/WFInfo/scans/last.png",
  "ScreenshotWidth": 1920,
  "ScreenshotHeight": 1080,
  "UiScaling": 1.0,
  "Theme": "STALKER",
  "ThemeWeight": 0.00398406374501992,
  "OcrEngine": "tesseract",
  "Choices": [
    {
      "Index": 1,
      "Part": "Mirage Prime Systems",
      "Slug": "mirage_prime_systems_blueprint",
      "Plat": 62.0,
      "PlatSource": "wfm",
      "PlatFetchedAt": "2026-09-10T14:31:03.201Z",
      "Volume": 41,
      "Ducats": 45,
      "Best": true
    }
  ],
  "Best": { "Index": 1, "Part": "Mirage Prime Systems", "Plat": 62.0 },
  "BestDucats": { "Index": 1, "Part": "Mirage Prime Systems", "Ducats": 45 },
  "PriceCache": { "Hits": 1, "Fetched": 2, "Failed": 0, "Entries": 137 },
  "Error": null
}
```

- `ScreenshotPath`, `CaptureTarget` (`--file`), `Error` and `CrashReport`
  write the home folder as `~`; older records hold full paths. A path outside
  the home folder stays as it is.
- Keys are always present, except `OcrEngine` in records written before that
  field existed; numbers are `null` when unknown.
- `CaptureSource`: `grim` (Linux capture), `screencapturekit` (macOS
  capture) or `file` (`--file`).
- `Choices[]` is in screen order, `Index` starts at 1; `Part` is the
  OCR-corrected market name, `Slug` the warframe.market `url_name`.
- `PlatSource`: `wfm` (fetched this run), `cache`, `sheet` (offline fallback) or
  `none`.
- `OcrEngine`: `vision-layout` (macOS: Vision on the name rows, no WFInfo
  extraction) or `tesseract`. Records from before this field do not have it;
  readers treat it as unknown. A `vision-layout` record has `Theme: null` and
  `ThemeWeight: 0` (no theme probe runs), and `UiScaling` is the EE.cfg or
  estimated UI scale.
- `Theme` is the UI theme used for the extraction: the probe result, the retry
  that matched, or the forced name. `ThemeWeight` is the probe confidence and is
  `0` when a theme is forced.
- `Best`/`BestDucats` follow the Windows overlay ranking; the same entry carries
  `"Best": true`.
- A scan with no reward screen on screen still writes a history record with
  `Choices: []`, `Error: null` and `ErrorCode: "SCN-001"` (Hollow); a capture
  or database failure sets `Error`. `latest.json` follows the keep-last-good
  rule (see Automatic scanning).
- `ScanId` (`yyyyMMdd_HHmmssfff-pid`), `Stage` (`fast`, `deep`, `single`),
  `Trigger` (`watch`, `manual`): see Automatic scanning.
- `ErrorCode`, `ErrorName`, `ErrorAction`: the catalog entry
  (`errors/catalog.json`) of `Error` or of SCN-001. A failure with no entry
  gets a generated `GEN-` code and a crash report (`CrashReport`, a `~/` path).
- `Notice`: a note on a kept record, on a deep record that shows the fast
  result, or about a failed overlay call; two notes are joined with "; ". Null
  otherwise.
- `Stale`: true only on a record kept from an earlier scan.

## Errors and crash reports

Every failure has a code from `errors/catalog.json` (see `errors/AGENTS.md`).
The runner prints it on stderr and exits 2:

```text
ERROR SYS-004 Keystone: Helper path is wrong — WFINFO_MAC_HELPER names a file that does not exist.
  Detail: WFINFO_MAC_HELPER names a missing file: '/nonexistent'
  What to do: Fix the path in WFINFO_MAC_HELPER, or unset it to use the helper next to the runner.
```

- A known failure prints the code only. An unexpected error gets a generated
  code (`GEN-xxxxxx` plus a name, the same code for the same bug) and a crash
  report: `<app dir>/crash-reports/crash-<yyyy-MM-dd_HH.mm.ss>-<component>.txt`.
  The line names the report. The newest 20 reports are kept.
- A report has no personal data: home paths are `~`, and e-mail addresses,
  IP addresses and EE.log lines are removed.
- `wfinfo-mac` prints `wfinfo-mac: [CAP-001] <message>` on stderr; the runner
  reads the code back. Usage errors have no code.
- The reward layout library answers `{"error": {"code": "LAY-001", "message": "..."}}`.
- `WFINFO_FAULT=crash` (developer hook) makes the runner fail on purpose, to
  check the crash report. Set `HOME` and `CFFIXED_USER_HOME` to a temp root
  first, so the report does not go into the real app dir.

## Environment

- `WFINFO_NATIVE_LIBS` — directory containing `libtesseract50.so` and
  `libleptonica-1.82.0.so` (set by `nix develop`; override for other distros).
- `WFINFO_DATA_DIR` — application-data root override. tessdata and the market
  databases are stored under `<data dir>/WFInfo` (default: OS XDG config dir).
  No effect on macOS (the runner warns): .NET does not read `XDG_CONFIG_HOME`
  there.
- `WFINFO_DATA_UPDATE` — `off` skips the item data update at the `--watch`
  start. `--update-data` still updates.
- `WFINFO_EE_LOG` — path to Warframe's `EE.log` for `--watch`; overrides the
  Steam/Proton prefix search (same as `--log`).
- `WFINFO_OCR_ENGINE` — default for `--ocr`: `auto` (Vision on macOS when the
  helper is built, else Tesseract), `vision` or `tesseract`.
- `WFINFO_VISION_DEVICE` — Vision compute device: `auto` (Vision chooses),
  `ane`, `gpu` or `cpu`.
- `WFINFO_MAC_HELPER` — path of `wfinfo-mac` (default: next to the runner).
  White space around the path is ignored, and a blank value counts as unset.
  On macOS a path to a missing file is an error; it does not fall back to
  Tesseract.

## Architecture

- `WFInfo.Headless.csproj` links shared sources from `../WFInfo` — this list is
  the core boundary.
- `macos/` holds the macOS code: the Swift helper and its C# callers.
- `Platform/` holds compile-time seams only (see `AGENTS.md` in this folder):
  stubs for Windows-only classes referenced by shared code, WPF/WinForms type
  shims, and a Bitmap→Pix bridge (lossless PNG round-trip).
- `System.Drawing.Common` is pinned to **6.0.0**: newer versions throw
  `PlatformNotSupportedException` on Linux.
- Shared core files must stay Windows-equivalent; path building uses
  `Path.Combine`.

See `AGENTS.md` in this folder and the repo root for contracts.
