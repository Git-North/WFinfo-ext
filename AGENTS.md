# WFInfo — Agent Guide (DOX root)

- DOX is highly performant AGENTS.md hierarchy installed here.
- Agent must follow DOX instructions across any edits.
- This repository is a fork (origin: `git@github.com:cernoh/WFinfo-ext.git`); the
  Windows app is WFInfo, a Warframe companion (OCR + market prices + overlay).

## Core Contract

- AGENTS.md files are binding work contracts for their subtrees.
- Work products, source materials, instructions, records, assets, and durable
  docs must stay understandable from the nearest applicable AGENTS.md plus every
  parent AGENTS.md above it.
- No child doc may weaken DOX. The closer a doc is to the work, the more
  specific and practical it must be.

## Read Before Editing

1. Read the root AGENTS.md (this file).
2. Identify every file or folder you expect to touch.
3. Walk from the repository root to each target path; read every AGENTS.md found
   along each route. Re-read the applicable chain in the current session; do not
   rely on memory.

## Purpose

WFInfo scans Warframe fissure reward screens and the prime inventory with OCR,
matches part names against market data, and displays plat/ducat values. The
Windows release is `.NET Framework 4.8` + WPF/WinForms and is Windows-only.

Since 2026 the repo also carries a **Linux-native headless core**: the
platform-neutral OCR/theme/market-data/test code (linked, not copied) builds and
runs as a .NET 9 console runner via the Nix flake in `flake.nix`. The same
runner also builds natively on macOS (Homebrew .NET, no Nix): there Apple Vision
reads the text and ScreenCaptureKit captures the screen (`headless/macos/`);
the macOS scan loads no libgdiplus and changes no shared `WFInfo/` file.
Windows UI and Win32 surfaces are NOT portable and stay Windows-only.

The repo also carries `dashboard/`: a Deno + GOV.UK Frontend web dashboard
("Warframe Info", an independent digital service) that presents the local
WFInfo data — OCR logs, OCR test runs, and cached market prices — in a browser,
and can start a reward-screen scan from its Scan page.

## Ownership

- `WFInfo/` — Windows desktop app AND the shared core sources (Ocr.cs, Data.cs,
  LanguageProcessing/, Services/, Settings/, Tests/). Child: `WFInfo/AGENTS.md`.
- `headless/` — Linux/macOS-native runner project, platform seams, and the
  macOS Swift helper (`headless/macos/`). Child: `headless/AGENTS.md`.
  Carries the reward-screen scan (`--scan`) and its automatic EE.log-driven mode
  (`--scan --watch`).
- `dashboard/` — Deno + GOV.UK Frontend web dashboard over local WFInfo data
  (logs, OCR runs, market DBs), plus the browser-triggered scan button.
  Child: `dashboard/AGENTS.md`.
- `tests/` — the fork's tests (layout and the `tests/run.ts` entry point), plus
  the OCR/theme regression framework docs and scenario data. Child: `tests/AGENTS.md`.
- `errors/` — the shared error catalog (codes, names, generated-code rule,
  crash-report layout) for the runner, helper, Rust libraries and dashboard.
  Child: `errors/AGENTS.md`.
- `docs/` — GitHub Pages website (has CNAME/index.html; do not drop engineering
  docs into it), owned at root.
- `flake.nix`, `.gitignore`, README files, `.github/` (CI workflows),
  `.sonar-config.json` — root-owned.

## Local Contracts

- Remote-repo workflow (origin exists): never edit `master` directly; use a
  feature branch + PR. GitHub **issues are disabled** on this remote — PRs cannot
  be issue-linked here; write a complete PR body instead and tag the PR title
  with `(#<number>)`.
- Windows app build/run: `dotnet build WFInfo.sln -c Release` (Windows + Visual
  Studio / .NET Framework 4.8 tooling). Startup object:
  `WFInfo.CustomEntrypoint.Main` — a `.json`/`--test` argument redirects to the
  headless OCR test runner; `--theme-debug <folder> [uiScale]` runs the theme
  detector over PNGs.
- Cross-platform guardrails for shared sources:
  - Path building MUST use `Path.Combine` (backslash string concat breaks Linux).
  - Do NOT add new WPF/WinForms/Win32 or `System.Windows.*` references to core
    logic files (Ocr.cs, Data.cs, LanguageProcessing, Services, Settings,
    Tests). Interfaces must not leak WinForms types.
  - Do NOT add `#if` platform forks in shared code. If a Windows-only type must
    be referenced from shared code, the headless project supplies a compile-time
    shape in `headless/Platform/` (see its AGENTS.md).
- `AGENTS.md`, READMEs and docs stay in Simplified Technical English (STE);
  keep them short and operational.

## Verification (current)

All fork tests: `deno run -A tests/run.ts` (see `tests/AGENTS.md`).

Run inside `nix develop`:

- `dotnet build headless/WFInfo.Headless.csproj` — must compile clean.
- `dotnet run --project headless -- --selfcheck` — native OCR end-to-end.
- `dotnet run --project headless -- --test tests/map.json out.json` — OCR suite.
- `dotnet run --project headless -- --theme-test <folder>` — theme runner.
- `dotnet run --project headless -- --scan --no-notify` — reward-screen scan
  (grim capture + OCR + prices; writes `<app dir>/scans/latest.json`).
- `dotnet run --project headless -- --update-data` — item data update (needs
  the network; writes the data files in the app dir).
- `nix run .#scan` — the same scan through the flake, for a window-manager
  hotkey (`--file <png>` prices an existing screenshot).
- `nix run .#scan-watch` — automatic scanning: tail Warframe's `EE.log`
  (Steam/Proton prefix, or `--log`/`$WFINFO_EE_LOG`) and scan on every reward
  screen. `--once` scans on the first trigger and exits, which proves the
  trigger path without a game session.

Dashboard (Deno, also inside `nix develop`):

- `cd dashboard && deno fmt --check && deno check src && deno lint` — static gates.
- `cd dashboard && deno test -A src` — offline unit tests (they include the
  `/scan/run` scan-button route with a stand-in scan command).
- `nix flake check` — format/typecheck/unit-test gates in a sandbox.
- `cd dashboard && deno task dev` — dashboard on http://localhost:8000.
- `nix run .#dev-all` — dashboard live reload plus the headless backend rebuilt
  and re-run (reward-screen scan) on every backend edit. Ctrl-C stops both.

CI (`.github/workflows/ci.yml`, root-owned) runs these gates on GitHub-hosted
runners on push to `master`, on pull requests and on `workflow_dispatch`:

- Linux job: `nix flake check`, the headless build, `--selfcheck` (needs
  network for tessdata).
- Dashboard job: the four Deno gates above.
- macOS job (Apple Silicon): headless build with the .NET 9 SDK, `swift build`
  for each `Package.swift` under `headless/` (skips if none) with
  `--force-resolved-versions` (commit `Package.resolved`), Deno gates.
- Windows job (best effort, `continue-on-error`): `dotnet build WFInfo.sln -c
  Release`, the headless build, Deno gates. It never blocks the workflow.
- Build rule (user): every build MUST pass on Linux and macOS. Windows is
  welcome but optional. Do not install a tool on an OS that does not need it
  (no Nix outside Linux, no Swift outside macOS, no Windows tooling elsewhere).
- Pin every third-party action to a full commit SHA with the tag in a comment.
  Keep `DENO_VERSION` equal to the Deno in `flake.lock`. Validate edits with
  `actionlint`.
- SonarQube (`.github/workflows/sonarqube.yml`): SonarScanner for .NET around
  the headless build, with `sonar.scanner.scanAll` for TypeScript and other
  files. Dashboard coverage: `deno test -A --coverage` → lcov →
  `sonar.javascript.lcov.reportPaths` (written outside the checkout).
  Secretless SonarQube Cloud login (OIDC). PRs wait for the quality
  gate. Settings go in `/d:` arguments; do NOT add `sonar-project.properties`
  (the .NET scanner refuses it). `.sonar-config.json` is for the `sonar` CLI.

The Windows build cannot be verified on Linux; keep shared-code edits
Windows-equivalent (Path.Combine semantics) and compile-check them here.

## Closeout

1. Re-check changed paths against the DOX chain.
2. Update nearest owning docs and any affected parents/children; refresh every
   affected Child DOX Index; delete stale notes.
3. Run existing verification relevant to the change.

## User Preferences

- Final reports in plain concise prose; evidence from real runs.
- No cheerleading; correctness first, then maintainability.

## Child DOX Index

- `WFInfo/AGENTS.md` — Windows app + shared core: architecture, entry flow,
  test-mode dispatch, portability rules.
- `headless/AGENTS.md` — Linux/macOS runner: linked-source discipline, platform seams,
  env vars, package pins.
- `dashboard/AGENTS.md` — Deno dashboard: routes, data sources, offline-gate
  rules, GOV.UK styling conventions.
- `errors/AGENTS.md` — error catalog: format, code and name rules, generated
  codes, crash reports, no personal data.
- `tests/AGENTS.md` — test layout for fork code and coverage reports; OCR/theme
  regression framework: scenario contract, data layout, known gaps.
