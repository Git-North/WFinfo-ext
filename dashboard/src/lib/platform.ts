/**
 * Host-specific defaults: which program runs a scan, where the macOS helper
 * lives, and which environment variables the dashboard reads. Pure functions —
 * the OS, environment and file checks come in as arguments, so the tests can
 * choose any platform, and the launcher (src/launch.ts) gets the same answers
 * as the server.
 *
 * A scan command is a program and its arguments, never a shell line. Linux runs
 * the flake's scan app (`nix run <root>#scan`). macOS has no Nix here: the
 * scan is the headless runner under Homebrew `dotnet`, prebuilt when its DLL
 * exists, else built first with `dotnet run`.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

/** Build output of `headless/` (Debug, net9.0), relative to the checkout. */
export const HEADLESS_BIN = "headless/bin/Debug/net9.0";

/**
 * Every environment variable the dashboard reads. Why a list: the launcher
 * grants exactly these, and `Deno.env.toObject()` would need all of them.
 * [Claude Sonnet 5.5, 2026-11-30]
 */
export const DASHBOARD_ENV = [
  "APPDATA",
  "HOME",
  "PORT",
  "WFINFO_CACHE_DIR",
  "WFINFO_DATA_DIR",
  "WFINFO_GOVUK_DIR",
  "WFINFO_MAC_HELPER",
  "WFINFO_SCAN_CMD",
  "WFINFO_SCAN_REMOTE",
  "XDG_CACHE_HOME",
  "XDG_CONFIG_HOME",
] as const;

/** The listed variables that are set, read one by one through `get`. */
export function dashboardEnv(
  get: (name: string) => string | undefined,
): Record<string, string | undefined> {
  return Object.fromEntries(DASHBOARD_ENV.map((name) => [name, get(name)]));
}

/** One scan command: what is started, without a shell in between. */
export interface ScanCommand {
  program: string;
  args: string[];
  /** Variables added to the inherited environment. */
  env?: Record<string, string>;
}

export interface ScanCommandInput {
  /** Host OS, as `Deno.build.os` spells it. */
  os: string;
  /** Checkout that holds `headless/`, or undefined when none was found. */
  scanRoot: string | undefined;
  /** Root the command falls back to without a checkout. */
  flakeRoot: string;
  /** True when the path is an existing file. */
  isFile: (path: string) => boolean;
}

/** The prebuilt runner under a checkout. */
export const runnerDll = (root: string): string =>
  `${root}/${HEADLESS_BIN}/WFInfo.Headless.dll`;

/**
 * The default runner's data update (`--update-data`): the same program as the
 * default scan, so it needs no other permission. [Claude Sonnet 5.5, 2026-11-30]
 */
export function defaultUpdateCommand(input: ScanCommandInput): ScanCommand {
  const scan = defaultScanCommand(input);
  // Both defaults end in the runner's arguments: from "--scan" under dotnet,
  // and after "--" under nix, whose scan app adds "--scan" itself.
  const at = scan.args.indexOf(input.os === "darwin" ? "--scan" : "--") +
    (input.os === "darwin" ? 0 : 1);
  return { ...scan, args: [...scan.args.slice(0, at), "--update-data"] };
}

/** The scan command used when WFINFO_SCAN_CMD is unset. */
export function defaultScanCommand(input: ScanCommandInput): ScanCommand {
  const root = input.scanRoot ?? input.flakeRoot;
  const scan = ["--scan", "--no-notify"];
  if (input.os === "darwin") {
    const dll = runnerDll(root);
    return {
      program: "dotnet",
      args: input.isFile(dll)
        ? [dll, ...scan]
        : ["run", "--project", `${root}/headless`, "--", ...scan],
    };
  }
  return {
    program: "nix",
    args: ["run", `${input.flakeRoot}#scan`, "--", "--no-notify"],
    ...(input.scanRoot ? { env: { WFINFO_SCAN_ROOT: input.scanRoot } } : {}),
  };
}

const CUSTOM_FORMAT =
  'WFINFO_SCAN_CMD must be a JSON array of strings: the program, then its arguments, for example ["/opt/scan","--no-notify"]. A shell line no longer works; to use a shell on purpose write ["sh","-c","your command \\"$@\\"","sh"].';

/**
 * WFINFO_SCAN_CMD as a command, or null when it is unset or blank. Why JSON:
 * paths with spaces need no quoting rules of our own. Anything else throws, so
 * an old shell line stops the start with the fix instead of failing each scan.
 * [Claude Sonnet 5.5, 2026-11-30]
 */
export function parseScanCommand(text: string): ScanCommand | null {
  if (text.trim() === "") return null;
  let value: unknown = null;
  try {
    value = JSON.parse(text);
  } catch {
    throw new Error(CUSTOM_FORMAT);
  }
  if (
    !Array.isArray(value) || !value.every((v) => typeof v === "string") ||
    (value[0] ?? "").trim() === ""
  ) {
    throw new Error(CUSTOM_FORMAT);
  }
  return { program: value[0], args: value.slice(1) };
}

/** The `wfinfo-mac` helper: WFINFO_MAC_HELPER, else the headless build output. */
export function macHelperPath(
  env: Record<string, string | undefined>,
  root: string,
): string {
  const override = (env.WFINFO_MAC_HELPER ?? "").trim();
  return override !== "" ? override : `${root}/${HEADLESS_BIN}/wfinfo-mac`;
}

/** The checkout (or store copy) that holds this dashboard. */
export function repoRoot(): string {
  return decodeURIComponent(new URL("../../../", import.meta.url).pathname)
    .replace(/\/+$/, "");
}

/** The file that marks a checkout the runner can be built from. */
export const projectFile = (root: string): string =>
  `${root}/headless/WFInfo.Headless.csproj`;

export interface ScanSetupInput {
  os: string;
  env: Record<string, string | undefined>;
  cwd: string;
  repoRoot: string;
  isFile: (path: string) => boolean;
}

export interface ScanSetup {
  scanRoot: string | undefined;
  flakeRoot: string;
  command: ScanCommand;
  /** Null with a custom scan command: it may not be this runner at all.
   * [Claude Sonnet 5.5, 2026-11-30] */
  update: ScanCommand | null;
  macHelper: string;
}

/**
 * What a scan runs on this host. The runner must be built from a writable
 * checkout, never a store copy: the working directory if it is one, else the
 * dashboard's own. Without a checkout the flake app reports its own "no
 * headless/WFInfo.Headless.csproj" error. One function for the server and the
 * launcher, so the program that is allowed is the program that is started.
 * [Claude Sonnet 5.5, 2026-11-30]
 */
export function scanSetup(input: ScanSetupInput): ScanSetup {
  const { os, env, isFile } = input;
  const scanRoot = [input.cwd, input.repoRoot].find((root) =>
    !root.startsWith("/nix/store/") && isFile(projectFile(root))
  );
  const flakeRoot = scanRoot ?? input.repoRoot;
  const custom = parseScanCommand(env.WFINFO_SCAN_CMD ?? "");
  const defaults = { os, scanRoot, flakeRoot, isFile };
  return {
    scanRoot,
    flakeRoot,
    command: custom ?? defaultScanCommand(defaults),
    update: custom ? null : defaultUpdateCommand(defaults),
    macHelper: macHelperPath(env, flakeRoot),
  };
}
