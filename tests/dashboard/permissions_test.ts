/**
 * The dashboard under its real permissions (dashboard/src/launch.ts): the
 * server `deno task start` runs must still work, and the same flags must stop
 * file, program, network and environment access it does not need. Why real
 * processes: `deno test -A` cannot see a missing or a too wide permission.
 * Stand-ins replace dotnet or nix, wfinfo-mac and the compositor tools; the
 * GOV.UK files are local; every folder is temporary.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import {
  assertEquals,
  assertStringIncludes,
  assertTrue,
  streamText,
} from "../../dashboard/src/lib/testutil.ts";
import { resolveAppDir } from "../../dashboard/src/lib/fsdata.ts";
import { dashboardPermissions } from "../../dashboard/src/lib/permissions.ts";

const DASHBOARD = new URL("../../dashboard/", import.meta.url);
const dashboardDir = decodeURIComponent(DASHBOARD.pathname);
const repo = dashboardDir.replace(/\/dashboard\/$/, "");
// The stand-ins are `sh` scripts.
const windows = Deno.build.os === "windows";
const mac = Deno.build.os === "darwin";

interface Sandbox {
  root: string;
  appDir: string;
  /** The whole environment of the processes under test. */
  env: Record<string, string>;
  port: number;
  remove: () => Promise<void>;
}

function freePort(): number {
  const listener = Deno.listen({ hostname: "127.0.0.1", port: 0 });
  const { port } = listener.addr as Deno.NetAddr;
  listener.close();
  return port;
}

async function sandbox(extra: Record<string, string> = {}): Promise<Sandbox> {
  // On macOS the temporary folder is behind a symlink (/var → /private/var),
  // and the app dir holds a space; the home folder gets one too.
  const root = await Deno.makeTempDir({ prefix: "wfinfo_permissions_" });
  const home = `${root}/home dir`;
  const tools = `${root}/tools`;
  const govuk = `${root}/govuk`;
  for (const dir of [home, tools, `${govuk}/assets/fonts`]) {
    await Deno.mkdir(dir, { recursive: true });
  }
  await Deno.mkdir(`${govuk}/assets/images`);
  for (
    const file of [
      "govuk-frontend.min.css",
      "govuk-frontend.min.js",
      "assets/fonts/light-94a07e06a1-v2.woff2",
      "assets/fonts/bold-b542beb274-v2.woff2",
      "assets/images/favicon.svg",
    ]
  ) {
    await Deno.writeTextFile(`${govuk}/${file}`, `/* stand-in ${file} */`);
  }

  const stub = async (name: string, lines: string[]) => {
    await Deno.writeTextFile(
      `${tools}/${name}`,
      ["#!/bin/sh", ...lines, ""].join("\n"),
    );
    await Deno.chmod(`${tools}/${name}`, 0o755);
  };
  // The default scan program of this OS: records its arguments. With the file
  // "leave" it exits and leaves a child that holds the output pipes; with
  // "hang" it waits on a child of its own, as `dotnet` waits on `wfinfo-mac`.
  // The child runs in the foreground there: `sh` makes a background child
  // ignore Ctrl-C.
  await stub(mac ? "dotnet" : "nix", [
    // The data update of the server start; it must not touch the scan files.
    // [Claude Sonnet 5.5, 2026-11-30]
    `case "$*" in *--update-data*)`,
    `  printf '%s\\n' "$@" > '${root}/update.txt'; exit 0 ;;`,
    `esac`,
    `printf '%s\\n' "$@" > '${root}/args.txt'`,
    `if [ -f '${root}/leave' ]; then`,
    `  sleep 30 &`,
    `  echo $! > '${root}/child.pid'`,
    `fi`,
    `if [ -f '${root}/hang' ]; then`,
    `  echo $$ > '${root}/scan.pid'`,
    `  sh -c 'echo $$ > "$0"; exec sleep 30' '${root}/child.pid'`,
    `fi`,
    `echo 'stand-in scan'`,
  ]);
  for (const tool of ["wlr-randr", "mmsg", "wlrctl", "wfinfo-mac"]) {
    await stub(tool, ["echo '[]'"]);
  }

  const env: Record<string, string> = {
    PATH: `${tools}:${Deno.env.get("PATH") ?? "/usr/bin:/bin"}`,
    HOME: home,
    DENO_DIR: `${root}/deno-cache`,
    PORT: `${freePort()}`,
    WFINFO_DATA_DIR: `${root}/config`,
    WFINFO_GOVUK_DIR: govuk,
    WFINFO_MAC_HELPER: `${tools}/wfinfo-mac`,
    ...extra,
  };
  const appDir = resolveAppDir(env);
  await Deno.mkdir(`${appDir}/scans`, { recursive: true });
  await Deno.writeTextFile(`${appDir}/debug.log`, "");
  return {
    root,
    appDir,
    env,
    port: Number(env.PORT),
    remove: () => Deno.remove(root, { recursive: true }),
  };
}

/** The launcher itself, as the deno tasks start it, with more arguments. */
async function launcher(
  box: Sandbox,
  args: string[],
): Promise<{ code: number; stdout: string; stderr: string }> {
  const out = await new Deno.Command(Deno.execPath(), {
    args: [
      "run",
      "--no-prompt",
      "--allow-env",
      "--allow-read",
      "--allow-run",
      "src/launch.ts",
      ...args,
    ],
    cwd: dashboardDir,
    clearEnv: true,
    env: box.env,
  }).output();
  const text = (bytes: Uint8Array) => new TextDecoder().decode(bytes);
  return { code: out.code, stdout: text(out.stdout), stderr: text(out.stderr) };
}

async function printedFlags(box: Sandbox): Promise<string[]> {
  const result = await launcher(box, ["--print-flags"]);
  assertEquals(result.code, 0, result.stderr);
  return JSON.parse(result.stdout);
}

/**
 * Run `body`, a list of named attempts, in a new Deno process with exactly
 * `flags`. Each answer is "allowed" or the name of the error.
 */
async function probe(
  box: Sandbox,
  flags: string[],
  body: string,
): Promise<Record<string, string>> {
  const script = `${box.root}/probe.ts`;
  await Deno.writeTextFile(
    script,
    `const answers: Record<string, string> = {};
const attempt = async (name: string, action: () => unknown) => {
  try {
    await action();
    answers[name] = "allowed";
  } catch (err) {
    answers[name] = (err as Error).name;
  }
};
${body}
console.log(JSON.stringify(answers));
Deno.exit(0);
`,
  );
  const out = await new Deno.Command(Deno.execPath(), {
    args: ["run", ...flags, script],
    cwd: dashboardDir,
    clearEnv: true,
    env: box.env,
  }).output();
  const stderr = new TextDecoder().decode(out.stderr);
  assertEquals(out.code, 0, stderr);
  return JSON.parse(new TextDecoder().decode(out.stdout));
}

const wait = (ms: number) => new Promise((done) => setTimeout(done, ms));

async function until<T>(
  what: string,
  get: () => Promise<T | null>,
  ms = 30_000,
): Promise<T> {
  const deadline = Date.now() + ms;
  while (Date.now() < deadline) {
    const value = await get().catch(() => null);
    if (value !== null) return value;
    await wait(100);
  }
  throw new Error(`timed out: ${what}`);
}

async function ps(args: string[]): Promise<string> {
  const out = await new Deno.Command("ps", { args, stderr: "null" }).output();
  return new TextDecoder().decode(out.stdout);
}

/** True while `pid` runs; a zombie runs nothing. */
async function running(pid: number): Promise<boolean> {
  const state = (await ps(["-o", "stat=", "-p", `${pid}`])).trim();
  return state !== "" && !state.startsWith("Z");
}

/**
 * `deno task start` in the sandbox, its output in server.log. `exec` gives
 * `deno task` itself the pid, so a signal reaches it as a terminal or a
 * service manager would send it.
 */
function startServer(box: Sandbox, detached = false) {
  const server = new Deno.Command("sh", {
    args: [
      "-c",
      'exec "$0" task start > "$1" 2>&1',
      Deno.execPath(),
      `${box.root}/server.log`,
    ],
    cwd: dashboardDir,
    clearEnv: true,
    env: box.env,
    detached,
  }).spawn();
  let over = false;
  const status = server.status.then((s) => {
    over = true;
    return s;
  });
  return {
    server,
    status,
    ended: () => over,
    base: `http://127.0.0.1:${box.port}`,
  };
}

/** Wait until the server answers; on failure, show what it printed. */
async function answers(box: Sandbox, base: string, ended: () => boolean) {
  await until("the server answers", async () => {
    if (ended()) throw new Error("ended");
    const answer = await fetch(`${base}/api/settings`);
    await answer.body?.cancel();
    return answer.ok ? true : null;
  }).catch(async (err) => {
    const log = await Deno.readTextFile(`${box.root}/server.log`);
    throw new Error(`${err.message}\n${log}`);
  });
}

/** The pid a stand-in wrote to `file`, once it is there. */
const pidIn = (file: string): Promise<number> =>
  until(`a pid in ${file}`, async () => {
    const text = await Deno.readTextFile(file);
    return text.trim() === "" ? null : Number(text);
  });

const gone = (what: string, pid: number) =>
  until(what, async () => (await running(pid)) ? null : true, 5000);

const portCloses = (base: string) =>
  until(
    "the port closes",
    () =>
      fetch(base).then(
        (r) => r.body?.cancel().then(() => null),
        () => true,
      ),
    5000,
  );

Deno.test({
  name: "deno task start serves the dashboard with its narrow permissions",
  ignore: windows,
  fn: async () => {
    // If this fails, a permission the server needs is missing, the server runs
    // with other flags than the definition, or stopping it leaves a scan
    // running.
    const box = await sandbox();
    const flags = await printedFlags(box);
    const { server, base, ended, status } = startServer(box);
    const leftovers: number[] = [];
    try {
      await answers(box, base, ended);
      // The start update runs under the same permissions, without --force.
      // [Claude Sonnet 5.5, 2026-11-30]
      const update = await until("the start update", async () => {
        const text = await Deno.readTextFile(`${box.root}/update.txt`);
        return text.includes("--update-data") ? text : null;
      });
      assertTrue(!update.includes("--force"), update);

      // The running server has every flag of the definition, and no more
      // permission flags than those.
      const line = (await ps(["-ax", "-ww", "-o", "command="])).split("\n")
        .find((l) =>
          l.includes(`127.0.0.1:${box.port}`) && l.includes("main.ts")
        );
      assertTrue(line !== undefined, "the server process was found");
      for (const flag of flags) assertStringIncludes(line!, flag);
      assertEquals(
        line!.match(/(?<= )(-A|-P|--allow-all|--allow-[a-z]+)(?=[= ])/g),
        flags.filter((f) => f.startsWith("--allow-")).map((f) =>
          f.slice(0, f.indexOf("="))
        ),
      );

      for (
        const [path, part] of [
          ["/logs", "govuk"],
          ["/recent", "govuk"],
          ["/scan", "Scan now"],
          ["/overlay", "wf-ov"],
          ["/wfmarket", "govuk"],
          ["/api/logs", "lines"],
          ["/api/reward-events", "rewards"],
          ["/api/ocr-runs", "runs"],
          ["/api/scan", "body"],
          ["/api/scan/targets?refresh=1", "displays"],
          ["/api/settings", '"notifications"'],
          ["/assets/app.css", "wf-"],
          ["/govuk/govuk-frontend.min.css", "stand-in"],
        ]
      ) {
        const answer = await fetch(base + path);
        const text = await answer.text();
        assertEquals(answer.status, 200, `${path}: ${text}`);
        assertStringIncludes(text, part, path);
      }
      const v6 = await fetch(`http://[::1]:${box.port}/logs`);
      await v6.body?.cancel();
      assertEquals(v6.status, 200, "[::1]");

      // Change events: watchFs, not only the 3 s poll, has its permission.
      const events = await fetch(`${base}/api/logs/events?source=debug.log`);
      const stream = streamText(events.body!);
      await stream.until("event: ready");
      assertStringIncludes(stream.text, '"debug.log":true');
      await Deno.writeTextFile(`${box.appDir}/debug.log`, "line\n", {
        append: true,
      });
      await stream.until("event: change", 10_000);
      await stream.cancel();

      const post = (path: string, body?: unknown) =>
        fetch(base + path, {
          method: "POST",
          headers: {
            accept: "application/json",
            ...(body ? { "content-type": "application/json" } : {}),
          },
          body: body ? JSON.stringify(body) : undefined,
        });

      // The one file the dashboard writes in the app dir.
      const saved = await post("/settings", { notifications: true });
      assertEquals(saved.status, 200, await saved.text());
      assertStringIncludes(
        await Deno.readTextFile(`${box.appDir}/wfinfo-ext-settings.json`),
        '"notifications":true',
      );

      // The default scan command: it needs the read access that finds the
      // checkout, and the run access for the program on PATH.
      const scan = await post("/scan/run");
      const outcome = await scan.json();
      assertEquals(scan.status, 200, JSON.stringify(outcome));
      assertStringIncludes(outcome.output, "stand-in scan");
      assertStringIncludes(
        await Deno.readTextFile(`${box.root}/args.txt`),
        mac ? `${repo}/headless` : `${repo}#scan`,
      );

      // A scan that leaves a child holding the output pipes: the page still
      // gets its answer, and the child is not signalled.
      await Deno.writeTextFile(`${box.root}/leave`, "");
      const startedMs = Date.now();
      const left = await post("/scan/run");
      const leftOutcome = await left.json();
      assertEquals(left.status, 200, JSON.stringify(leftOutcome));
      assertTrue(Date.now() - startedMs < 8000, "the page did not wait");
      const leftChild = await pidIn(`${box.root}/child.pid`);
      leftovers.push(leftChild);
      assertTrue(await running(leftChild), "the child was left running");
      await Deno.remove(`${box.root}/leave`);
      await Deno.remove(`${box.root}/child.pid`);

      // Stopping the task alone ends the server and its scan program. The
      // program's own child stays: no permission reaches it.
      await Deno.writeTextFile(`${box.root}/hang`, "");
      const hung = post("/scan/run").then(
        (r) => r.body?.cancel(),
        () => {},
      );
      const childPid = await pidIn(`${box.root}/child.pid`);
      leftovers.push(childPid);
      const scanPid = await pidIn(`${box.root}/scan.pid`);
      assertTrue(await running(scanPid), "the scan program runs");
      server.kill("SIGTERM");
      await until("the task ends", () => Promise.resolve(ended() || null));
      await hung;
      await gone("the scan program ends", scanPid);
      assertTrue(await running(childPid), "its child was not signalled");
      await portCloses(base);
    } finally {
      // After a failure nothing else stops these.
      if (!ended()) server.kill("SIGTERM");
      await status;
      for (const pid of leftovers) {
        if (await running(pid)) Deno.kill(pid, "SIGKILL");
      }
      await box.remove();
    }
  },
});

Deno.test({
  name: "a signal to the whole group ends the scan and its child",
  ignore: windows,
  fn: async () => {
    // If this fails, the scan left the server's process group again: then a
    // terminal's Ctrl-C, or dev-all's teardown, leaves `wfinfo-mac` running,
    // because the dashboard may signal only the scan program.
    const box = await sandbox();
    // Its own group, so the signal below does not reach the test runner.
    const { server, base, ended, status } = startServer(box, true);
    const pids: number[] = [];
    try {
      await answers(box, base, ended);
      await Deno.writeTextFile(`${box.root}/hang`, "");
      const hung = fetch(`${base}/scan/run`, { method: "POST" }).then(
        (r) => r.body?.cancel(),
        () => {},
      );
      pids.push(await pidIn(`${box.root}/child.pid`));
      pids.push(await pidIn(`${box.root}/scan.pid`));
      Deno.kill(-server.pid, "SIGTERM");
      await until("the task ends", () => Promise.resolve(ended() || null));
      await hung;
      for (const pid of pids) await gone(`process ${pid} ends`, pid);
      await portCloses(base);
    } finally {
      if (!ended()) Deno.kill(-server.pid, "SIGKILL");
      await status;
      for (const pid of pids) {
        if (await running(pid)) Deno.kill(pid, "SIGKILL");
      }
      await box.remove();
    }
  },
});

Deno.test({
  name: "the dashboard's permissions refuse what it does not need",
  ignore: windows,
  fn: async () => {
    // If this fails, the server may read or write other files, start other
    // programs, or reach other hosts. `-A` fails every line but the controls.
    const box = await sandbox();
    // A listener of our own, so a refused connect never leaves this machine.
    const other = Deno.listen({ hostname: "127.0.0.1", port: 0 });
    const otherPort = (other.addr as Deno.NetAddr).port;
    try {
      const outside = `${box.root}/outside`;
      await Deno.mkdir(outside);
      await Deno.writeTextFile(`${outside}/secret.txt`, "secret");
      const flags = await printedFlags(box);
      const q = JSON.stringify;
      // From the app dir back to the sandbox: its depth differs per OS.
      const up = box.appDir.slice(box.root.length).split("/").filter(Boolean)
        .map(() => "..").join("/");
      const answers = await probe(
        box,
        flags,
        `
await attempt("control: read the app dir", () =>
  Deno.readTextFile(${q(`${box.appDir}/debug.log`)}));
await attempt("control: write the app dir", () =>
  Deno.writeTextFile(${q(`${box.appDir}/probe.txt`)}, "x"));
await attempt("control: start the scan program", () =>
  new Deno.Command(${q(mac ? "dotnet" : "nix")}, { stdout: "null" }).output());
await attempt("read a file outside", () =>
  Deno.readTextFile(${q(`${outside}/secret.txt`)}));
await attempt("read outside with ..", () =>
  Deno.readTextFile(${q(`${box.appDir}/${up}/outside/secret.txt`)}));
await attempt("read the home folder", () =>
  [...Deno.readDirSync(${q(box.env.HOME)})]);
await attempt("read the dashboard's tests", () =>
  Deno.readTextFile(${q(`${dashboardDir}src/lib/testutil.ts`)}));
await attempt("write outside", () =>
  Deno.writeTextFile(${q(`${outside}/new.txt`)}, "x"));
await attempt("move a file outside", () =>
  Deno.rename(${q(`${box.appDir}/probe.txt`)}, ${q(`${outside}/moved`)}));
await attempt("link out of the app dir", () =>
  Deno.symlink(${q(outside)}, ${q(`${box.appDir}/link`)}));
await attempt("start sh", () =>
  new Deno.Command("sh", { args: ["-c", "true"] }).output());
await attempt("start /bin/sh", () =>
  new Deno.Command("/bin/sh", { args: ["-c", "true"] }).output());
await attempt("start ls", () => new Deno.Command("ls").output());
// Signal 0 changes nothing, should the start ever be allowed.
await attempt("start /bin/kill", () =>
  new Deno.Command("/bin/kill", { args: ["-0", String(Deno.pid)] }).output());
await attempt("start deno", () =>
  new Deno.Command(Deno.execPath(), { args: ["--version"] }).output());
await attempt("signal another process", () =>
  Deno.kill(Deno.ppid, "SIGCONT"));
await attempt("connect to another port", async () =>
  (await Deno.connect({ hostname: "127.0.0.1", port: ${otherPort} })).close());
await attempt("listen on the local network", () =>
  Deno.listen({ hostname: "192.0.2.1", port: ${box.port} }).close());
await attempt("fetch another host", () => fetch("https://host.invalid/"));
await attempt("read another variable", () => Deno.env.get("PATH_OF_OTHERS"));
await attempt("read all variables", () => Deno.env.toObject());
// A listed name can also be set: Deno has no read-only variable access.
await attempt("change PATH", () => Deno.env.set("PATH", "/"));
await attempt("ask for the host name", () => Deno.hostname());
await attempt("load a library", () => Deno.dlopen("none", {}));
`,
      );
      // All wrong answers at once, so a wide permission shows its whole size.
      assertEquals(
        Object.entries(answers).filter(([name, answer]) =>
          answer !== (name.startsWith("control:") ? "allowed" : "NotCapable")
        ),
        [],
      );
      assertEquals(Object.keys(answers).length, 24);
    } finally {
      other.close();
      await box.remove();
    }
  },
});

Deno.test({
  name: "the LAN setting alone adds the LAN address and the host names",
  ignore: windows,
  fn: async () => {
    // If this fails, the dashboard may open to the network while the switch is
    // off, or LAN access no longer works. Nothing binds to 0.0.0.0 here: the
    // probe only asks.
    const box = await sandbox();
    try {
      const lan = `0.0.0.0:${box.port}`;
      const off = await printedFlags(box);
      assertTrue(!off.join(" ").includes("0.0.0.0"), "off: no LAN address");
      assertTrue(!off.join(" ").includes("--allow-sys"), "off: no sys");

      await Deno.writeTextFile(
        `${box.appDir}/wfinfo-ext-settings.json`,
        '{"version":1,"lanAccess":true}',
      );
      const on = await printedFlags(box);
      assertStringIncludes(on.join(" "), lan);
      const query = `
for (const [name, descriptor] of [
  ["lan", { name: "net", host: ${JSON.stringify(lan)} }],
  ["names", { name: "sys", kind: "hostname" }],
  ["interfaces", { name: "sys", kind: "networkInterfaces" }],
] as const) {
  answers[name] = (await Deno.permissions.query(descriptor)).state;
}
await attempt("host check", () => {
  Deno.hostname();
  Deno.networkInterfaces();
});
`;
      assertEquals(await probe(box, on, query), {
        lan: "granted",
        names: "granted",
        interfaces: "granted",
        "host check": "allowed",
      });
      const closed = await probe(box, off, query);
      assertTrue(closed.lan !== "granted", "off: the LAN address is refused");
      assertEquals(closed["host check"], "NotCapable");
    } finally {
      await box.remove();
    }
  },
});

Deno.test({
  name: "a custom scan program is allowed; a shell line stops the start",
  ignore: windows,
  fn: async () => {
    // If this fails, WFINFO_SCAN_CMD cannot run under the permissions, or an
    // old shell line starts a dashboard whose every scan fails.
    const box = await sandbox();
    try {
      const own = `${box.root}/tools/wlrctl`;
      box.env.WFINFO_SCAN_CMD = JSON.stringify([own, "--flag"]);
      const flags = await printedFlags(box);
      const run = flags.find((f) => f.startsWith("--allow-run="))!;
      const allowed = run.slice(run.indexOf("=") + 1).split(",");
      assertTrue(allowed.includes(own), run);
      assertTrue(
        !allowed.some((p) => p.endsWith(mac ? "/dotnet" : "/nix")),
        "the default program is no longer allowed",
      );

      box.env.WFINFO_SCAN_CMD = "dotnet run --project headless";
      const refused = await launcher(box, []);
      assertEquals(refused.code, 1);
      assertStringIncludes(refused.stderr, '["sh","-c"');
    } finally {
      await box.remove();
    }
  },
});

const permissions = (
  os: string,
  env: Record<string, string>,
  found: string[] = [],
) =>
  dashboardPermissions({
    os,
    env: { HOME: "/home/u", ...env },
    cwd: "/repo/dashboard",
    repoRoot: "/repo",
    isFile: (path) => path === "/repo/headless/WFInfo.Headless.csproj",
    port: 8000,
    lanAccess: false,
    which: (name) => found.includes(name) ? `/usr/bin/${name}` : null,
  });

const flag = (flags: string[], kind: string): string[] =>
  flags.find((f) => f.startsWith(`--allow-${kind}=`))?.split("=")[1]
    .split(",") ?? [];

Deno.test("Linux allows nix and the installed compositor tools, not kill", () => {
  // If this fails, a Linux start lacks a program, or allows one it never
  // starts.
  const { flags, notes } = permissions("linux", {}, [
    "nix",
    "wlr-randr",
    "kill",
  ]);
  assertEquals(flag(flags, "run"), ["/usr/bin/nix", "/usr/bin/wlr-randr"]);
  assertEquals(flag(flags, "write"), [
    "/home/u/.config/WFInfo",
    "/home/u/.cache/wfinfo-dashboard/govuk-6.5.0",
  ]);
  assertEquals(notes, []);
  assertEquals(
    flags.filter((f) => !f.includes("=")),
    ["--no-prompt"],
    "no permission is granted without a list",
  );
});

Deno.test("macOS allows dotnet and wfinfo-mac, nothing else", () => {
  // If this fails, a Mac start cannot scan or list windows.
  const { flags, notes } = permissions("darwin", {}, ["kill", "wlr-randr"]);
  assertEquals(flag(flags, "run"), [
    "dotnet",
    "/repo/headless/bin/Debug/net9.0/wfinfo-mac",
  ]);
  assertEquals(notes.length, 1, "the missing dotnet is reported");
  assertStringIncludes(notes[0], "dotnet");
});

Deno.test("a path with a comma is refused, never split in two", () => {
  // If this fails, "/a,/b" grants two folders the user did not mean.
  let message = "";
  try {
    permissions("linux", { WFINFO_CACHE_DIR: "/tmp/x,/etc" });
  } catch (err) {
    message = (err as Error).message;
  }
  assertStringIncludes(message, "comma");
});
