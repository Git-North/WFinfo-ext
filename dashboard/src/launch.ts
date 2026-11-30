/**
 * Starts the dashboard (src/main.ts) with only the permissions it needs
 * (src/lib/permissions.ts). Why a second process: Deno takes permissions at
 * start only, and the paths depend on the environment and the settings file.
 * This process reads no web request and opens no port.
 *
 *   deno run --no-prompt --allow-env --allow-read --allow-run src/launch.ts
 *     [--watch]        restart the server when a source file changes
 *     [--print-flags]  print the server's flags as JSON and exit
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import { resolveAppDir } from "./lib/fsdata.ts";
import { dashboardPermissions } from "./lib/permissions.ts";
import { repoRoot } from "./lib/platform.ts";
import { readSettings } from "./lib/settings.ts";

const windows = Deno.build.os === "windows";

function isFile(path: string): boolean {
  try {
    return Deno.statSync(path).isFile;
  } catch {
    return false;
  }
}

/**
 * The first executable `name` on PATH. Relative PATH entries are skipped: they
 * would allow whatever lies in the working directory.
 */
function which(name: string): string | null {
  const dirs = (Deno.env.get("PATH") ?? "").split(windows ? ";" : ":");
  const endings = windows ? [".exe", ".cmd", ".bat", ""] : [""];
  for (const dir of dirs) {
    if (!(windows ? /^[A-Za-z]:/ : /^\//).test(dir)) continue;
    for (const ending of endings) {
      const path = `${dir}/${name}${ending}`;
      try {
        const info = Deno.statSync(path);
        if (info.isFile && (windows || ((info.mode ?? 0) & 0o111) !== 0)) {
          return path;
        }
      } catch {
        // Not in this folder.
      }
    }
  }
  return null;
}

async function main(): Promise<number> {
  const env = Deno.env.toObject();
  const port = Number(env.PORT ?? "8000");
  if (!Number.isInteger(port) || port < 1 || port > 65535) {
    throw new Error(`PORT must be a number from 1 to 65535, not "${env.PORT}"`);
  }
  const { lanAccess } = (await readSettings(resolveAppDir(env))).settings;
  const { flags, notes } = dashboardPermissions({
    os: Deno.build.os,
    env,
    cwd: Deno.cwd(),
    repoRoot: repoRoot(),
    isFile,
    which,
    port,
    lanAccess,
  });

  if (Deno.args.includes("--print-flags")) {
    console.log(JSON.stringify(flags));
    return 0;
  }
  for (const note of notes) console.error(`note: ${note}`);

  // Deno refuses to start any program under a limited --allow-run while an
  // LD_* or DYLD_* variable is set (`nix develop` sets LD_LIBRARY_PATH), so
  // the server does not get them. The default scan sets its own.
  const loader = Object.keys(env).filter((name) => /^(LD|DYLD)_/.test(name));
  if (loader.length > 0) {
    console.error(
      `note: not passed to the dashboard: ${
        loader.join(", ")
      }. A WFINFO_SCAN_CMD that needs one must set it itself.`,
    );
    for (const name of loader) delete env[name];
  }

  const watch = Deno.args.includes("--watch") ? ["--watch"] : [];
  const server = new Deno.Command(Deno.execPath(), {
    args: [
      "run",
      ...flags,
      ...watch,
      new URL("./main.ts", import.meta.url).href,
    ],
    clearEnv: true,
    env,
    stdin: "inherit",
    stdout: "inherit",
    stderr: "inherit",
  }).spawn();

  // A signal sent to this process alone must stop the server too, which then
  // stops its scan. Windows sends the console's Ctrl-C to both.
  if (!windows) {
    for (const signal of ["SIGHUP", "SIGINT", "SIGQUIT", "SIGTERM"] as const) {
      Deno.addSignalListener(signal, () => {
        try {
          server.kill(signal);
        } catch {
          // Already exited.
        }
      });
    }
  }
  return (await server.status).code;
}

try {
  Deno.exit(await main());
} catch (err) {
  console.error(`error: ${(err as Error).message}`);
  Deno.exit(1);
}
