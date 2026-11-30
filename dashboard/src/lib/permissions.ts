/**
 * The one definition of the dashboard's Deno permissions. src/launch.ts is the
 * only caller that starts the server with it. Why computed and not written in
 * deno.json: the paths depend on HOME, PORT, the checkout and WFINFO_*.
 * A started program (dotnet, nix, wfinfo-mac, a custom scan program) is NOT
 * limited by these flags. [Claude Sonnet 5.5, 2026-11-30]
 */

import { resolveAppDir } from "./fsdata.ts";
import { govukDir } from "./govuk.ts";
import {
  DASHBOARD_ENV,
  projectFile,
  runnerDll,
  scanSetup,
  type ScanSetupInput,
} from "./platform.ts";
import { LINUX_TOOLS } from "./targets.ts";

export interface PermissionInput extends ScanSetupInput {
  port: number;
  /** The lanAccess setting as it is at this start. */
  lanAccess: boolean;
  /** The absolute path of a program name on PATH, or null. */
  which: (name: string) => string | null;
}

export interface Permissions {
  flags: string[];
  /** Things the person who starts the dashboard should know. */
  notes: string[];
}

/** One `--allow-<kind>=a,b` flag. Deno 2.9 cannot escape a comma in a value. */
function allow(kind: string, values: readonly string[]): string {
  const unique = [...new Set(values)];
  const comma = unique.find((value) => value.includes(","));
  if (comma !== undefined) {
    throw new Error(
      `cannot grant access to "${comma}": Deno splits permission lists at commas. Move or rename it.`,
    );
  }
  return `--allow-${kind}=${unique.join(",")}`;
}

/**
 * The `deno run` flags for one start. Throws when WFINFO_SCAN_CMD is not a
 * JSON array or a path has a comma. [Claude Sonnet 5.5, 2026-11-30]
 */
export function dashboardPermissions(input: PermissionInput): Permissions {
  const { os, env, cwd, port, lanAccess, which } = input;
  const notes: string[] = [];
  const setup = scanSetup(input);
  const appDir = resolveAppDir(env, os);
  const assets = govukDir(env);

  const read = [
    `${input.repoRoot}/dashboard/src/static`,
    // Which folder is a checkout, and whether the runner is built.
    projectFile(cwd),
    projectFile(input.repoRoot),
    runnerDll(setup.flakeRoot),
    appDir,
    assets,
  ];

  const net = [
    `127.0.0.1:${port}`,
    `[::1]:${port}`,
    "unpkg.com:443",
    "api.warframe.market:443",
    ...(lanAccess ? [`0.0.0.0:${port}`] : []),
  ];

  const run: string[] = [];
  // A path is allowed as written; a name is allowed as the file PATH finds.
  const find = (program: string): string | null =>
    /[/\\]/.test(program) ? program : which(program);

  // The scan program is allowed even when it is missing, so a scan then says
  // "not found" and not "no permission".
  const scanProgram = find(setup.command.program);
  if (scanProgram === null) {
    notes.push(
      `the scan program "${setup.command.program}" is not on PATH: a scan fails until it is installed and the dashboard is started again`,
    );
  }
  run.push(scanProgram ?? setup.command.program);
  if (os === "darwin") {
    run.push(find(setup.macHelper) ?? setup.macHelper);
  } else {
    // A missing tool only shortens the capture lists.
    for (const tool of LINUX_TOOLS) {
      const path = which(tool);
      if (path !== null) run.push(path);
    }
  }

  return {
    flags: [
      "--no-prompt",
      allow("read", read),
      allow("write", [appDir, assets]),
      allow("net", net),
      allow("env", DASHBOARD_ENV),
      allow("run", run),
      // Only the LAN Host check asks for this machine's names.
      ...(lanAccess ? [allow("sys", ["hostname", "networkInterfaces"])] : []),
    ],
    notes,
  };
}
