# Warframe Info dashboard

A small Deno web server that opens in your browser and shows what WFInfo is
doing, styled with [GOV.UK Frontend](https://frontend.design-system.service.gov.uk/).
Warframe Info is an independent digital service: it is not affiliated with
Digital Extremes, WFCD, or warframe.market.

## Pages

| Page | What it shows |
|---|---|
| `/logs` | Live tail of `debug.log` (newest first, filter box, auto-refresh) |
| `/recent` | Recently seen prime parts: reward screens parsed from `debug.log` and OCR test-suite results from `ocr_runs/` |
| `/scan` | Newest OCR reward-screen scan: which part to take for the best platinum return, every priced choice, and the captured screenshot |
| `/overlay` | Compact live view of the newest scan for a small in-game window: each part with plat and ducats, the best pick in yellow, and a Scan button |
| `/wfmarket` | Cached prime-part prices (plat, volume, ducats) with search and sort; select a part for live 90-day statistics |

## Quick start

From the repo root inside the flake dev shell:

```bash
nix develop
cd dashboard && deno task dev
```

Then open <http://localhost:8000>. Use a different port with `PORT=8765`.

A busy port stops the start with `error: port 8000 is already in use`; the
server never picks another port on its own.

To run it without the watch mode:

```bash
nix run .#dashboard
```

To develop the dashboard and the headless backend together, run the dev stack.
It serves the dashboard with live reload and rebuilds and re-runs the
reward-screen scan after every edit under `headless/`. One Ctrl-C stops both.

```bash
nix run .#dev-all
```

The dev stack turns scan notifications off and takes extra arguments for the
scan, for example `nix run .#dev-all -- --file docs/images/window.png`.

The dev stack prints the dashboard address it chose. It takes the first free
port from 8000 up, so a service that already holds 8000 (a container, another
dev server) does not stop it. Set `PORT` to pin the port instead: a busy `PORT`
is then a start error.

## Data sources

The dashboard reads WFInfo's local application data. It writes one file only,
`<data dir>/WFInfo/wfinfo-ext-settings.json` (the scan settings, see below):

- `<data dir>/WFInfo/debug.log` — log tail and reward-screen events.
- `<data dir>/WFInfo/ocr_runs/` — OCR suite results (written by the headless
  runner on every `--test` run: `latest.json` plus a timestamped file).
- `<data dir>/WFInfo/market_items.json` + `market_data.json` — cached market
  catalog and price sheet (downloaded by the app or the headless runner; see
  Item data update).
- `<data dir>/WFInfo/scans/` — newest OCR scan record (`latest.json`) and the
  captured screenshot (`last.png`), written by the headless scanner.

On Linux the data dir resolves to `~/.config/WFInfo` (or the XDG config home).
Set `WFINFO_DATA_DIR` to override, exactly as the headless runner does.

## Item data update

As the Windows app does at its start, the dashboard updates the item data when
it starts: it runs the headless runner with `--update-data`. The pages are
ready at once; the update runs in the background.

The `/wfmarket` page shows the date of the data. Its **Reload data** button
downloads all of it again (`--update-data --force`); the page answers when the
download ended. After a failed update the page shows the error code. If one
source was silent, the lists that arrived are saved and the page says that the
date of the item data is unknown; after other errors the saved data stays. The
button follows the same rules as a scan request: from
the page itself and, by default, only from the host that serves the page.

An update that takes more than 10 minutes is stopped. With `WFINFO_SCAN_CMD`
set, the dashboard does not update the data. Automatic scanning that already
runs keeps its loaded data: start it again to use the new data. The rules of
the update are in `headless/README.md`, "Item data update".

## Live scan

The `/scan` page shows the newest reward-screen scan: the part worth taking
for the best platinum return, every choice the OCR recognised with its
platinum price and ducats, and the screenshot the prices came from. The page
refreshes automatically while visible, so a scan triggered by the scan hotkey
appears without a reload.

Press **Scan now** on that page to start a scan from the browser. The button
runs the scan command on the machine that hosts the dashboard (it captures that
machine's screen), then reloads the result and reports how the scan ended.
Keep the Warframe reward screen visible while it runs.

Above the button, two lists pick what the scan captures:

- **Display** — the monitor to capture (`grim -o <name>`), from `wlr-randr`.
  Leave it on *Every output (automatic)* to let the scanner try each output.
- **Window** — capture one window's frame instead of a whole display
  (`grim -g "X,Y WxH"`), from the compositor's client list. A chosen window
  wins over the display. Window geometry comes from mango IPC (`mmsg get
  all-clients`); under another compositor the list stays empty and the display
  choice still works.

Below the button, **Scan settings** has two switches. Both are off by default:

- **Notify on automatic scans** — a desktop notification for each scan that
  the EE.log watcher starts. Scans from this page and the hotkey never notify.
- **Pin the overlay after a scan** — keep the overlay on screen after a scan
  that found part names.

A change is saved at once (`POST /settings`; without JavaScript, press **Save
settings**). The file is `wfinfo-ext-settings.json` in the app dir,
`{"version":1,"notifications":false,"overlayPin":false,"lanAccess":false}`. The scanner reads it
at each scan, so no restart is needed. `GET /api/settings` returns it.

**Refresh lists** re-reads both lists, so a window that just opened (Warframe,
for example) appears without a page reload. The choice is resolved when the
scan starts: a window that closed in the meantime is reported, and no scan
runs.

Scans are produced by the headless scanner:

```bash
nix run .#scan
```

The default command is the flake's scan app at the repository root
(`nix run <checkout>#scan -- --no-notify`); the first press compiles the runner.
Set the environment variables below to change that. The board only reads the
scan record and screenshot; the runner writes them.

| Variable | Effect |
|---|---|
| `WFINFO_SCAN_CMD` | The program that runs one scan, instead of the default, as a JSON array (see below). |
| `WFINFO_SCAN_ROOT` | Checkout the default command builds the runner from. |
| `WFINFO_SCAN_REMOTE` | Set to `1` to accept scan requests from another host, and to show it the display and window lists. Default: loopback only. Also needed when the dashboard is reached under another name (a reverse proxy or a host alias): scan, settings and window-list requests must name `localhost`, `127.0.0.1` or `[::1]` in their Host header. |

### A custom scan command

No shell reads the scan command. `WFINFO_SCAN_CMD` is a JSON array of strings:
the program, then its arguments. Each string is one argument, so a path with
spaces needs no more quotes:

```bash
WFINFO_SCAN_CMD='["/opt/my tools/scan","--no-notify"]' deno task start
```

A shell line such as `dotnet run --project headless` no longer works, and the
dashboard does not start with one. To use a shell on purpose, write it as the
program. The dashboard adds the chosen capture target (for example
`--output 1`) at the end of the array, so pass it on with `"$@"`:

```bash
WFINFO_SCAN_CMD='["sh","-c","cd /opt/scan && ./scan \"$@\"","sh"]' deno task start
```

The dashboard has no login. A scan is accepted only from the page itself (no
cross-site post) and, by default, only from the host that serves the page.
The display and window lists show window titles, so by default only that host
gets them too; another host sees empty lists and a note. Do not expose the dashboard to an untrusted network with `WFINFO_SCAN_REMOTE=1`.

By default the dashboard listens on this computer only (`127.0.0.1` and `::1`).
The **Open to the local network** switch on the Scan page makes it listen on
the local network too, from its next start. It does not open it to the
internet, and it can be changed only on this computer.

## Permissions

The server does not run with all Deno permissions. `deno task start`,
`deno task dev` and the two flake apps run `src/launch.ts`, which starts the
server with only these (the definition is `src/lib/permissions.ts`):

| Permission | Allowed |
|---|---|
| Read | `src/static/`, the files that show a checkout and a built runner, the WFInfo data folder, the GOV.UK cache |
| Write | The WFInfo data folder and the GOV.UK cache |
| Network | `127.0.0.1` and `::1` on the dashboard port, `unpkg.com`, `api.warframe.market`; the local network only when that switch is on |
| Programs | The scan program, and `wfinfo-mac` (macOS) or `wlr-randr`, `mmsg` and `wlrctl` if installed (Linux) |
| Environment | The variables the dashboard reads |
| System | The host name and network addresses, only when the local network switch is on |

What this does **not** limit:

- A started program (`dotnet`, `nix`, `wfinfo-mac`, your own scan program)
  runs outside Deno's limits. It can do all that your user account can.
- Deno limits which program starts, not its arguments. `dotnet` and `nix` can
  run any code. The limits reduce what a bug in the dashboard can reach; they
  are not a sandbox against code that already runs inside it.
- Deno checks a path as written: a symbolic link inside an allowed folder
  leads where it points.
- `src/launch.ts`, which computes the list, can itself read files and start
  programs. It takes no web request.

Start it again after you change **Open to the local network**, or after you
install a program it needs. The launcher does not pass `LD_*` and `DYLD_*`
variables on (Deno then refuses to start programs), and it refuses a path with a
comma.

### When a scan is stopped

The dashboard has no permission to signal other processes, so it stops only the
program it started: first it asks it to end, and 2 seconds later it forces it.
**A program that one started can keep running after a timeout**, for example
`wfinfo-mac`, which captures the screen and reads the text. The page still gets
its answer. Such a helper normally ends when its one task is done. A helper that
hangs stays until you end it:

```bash
pkill wfinfo-mac
```

This command also ends a `wfinfo-mac` that other WFInfo parts run. Ctrl-C in
the terminal, or closing it, reaches the scan and its helpers directly.

## In-game overlay

Open <http://localhost:8000/overlay> in a small browser window over the game,
for example a pinned page in the Steam overlay browser. The page:

- shows only the newest scan: each part with its platinum and ducat values,
  the best pick in a yellow band, and the scan time and age;
- has no header or footer, and fits 4 parts without scrolling from 300 px
  wide;
- updates without a reload. The server pushes each new scan record over
  server-sent events (`/api/scan/events`), normally well within 1 s. If the
  stream fails, the page polls `/api/scan?view=overlay` every second. The
  label at the top right shows `Live`, `Polling` or `Offline`;
- has a **Scan** button that runs the same scan as **Scan now** on `/scan`.

To capture one display or window from the overlay button, copy the choice
token into the URL, for example `/overlay?display=display:DP-2`. Without one,
the scanner tries every output.

## Checks

```bash
deno fmt --check && deno check src && deno lint   # static gates
deno test -A src                                   # offline unit tests
nix flake check                                    # all gates in a sandbox
```

## GOV.UK assets

The GOV.UK stylesheet, fonts, and icons are mirrored on demand from unpkg into
`~/.cache/wfinfo-dashboard/govuk-6.5.0` (first page load needs network). For
offline use, point `WFINFO_GOVUK_DIR` at an unpacked `govuk-frontend` dist.

## Layout

- `src/launch.ts` — starts the server with its permissions.
- `src/main.ts` — server and routing.
- `src/lib/` — data parsing, GOV.UK asset mirror, live statistics, templates,
  scan and data update runs.
- `src/static/` — bespoke stylesheets, page scripts (`dashboard.js`,
  `overlay.js`), and the logo asset.
