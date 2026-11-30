import { assertEquals, assertStringIncludes, assertTrue } from "./testutil.ts";
import { Scanner } from "./scanner.ts";

/* The stand-in scans are `sh` scripts, so they are portable and
   deterministic: no network, no files written outside nothing at all. */

/**
 * `sh -c <script>` as a scan command: extra arguments become $1, $2, …
 * [Claude Sonnet 5.5, 2026-11-30]
 */
const sh = (script: string) => ({ program: "sh", args: ["-c", script, "sh"] });

Deno.test("scanner runs a command and reports success", async () => {
  const scanner = new Scanner({ command: sh("echo scanned") });
  assertTrue(!scanner.busy, "a fresh scanner is free");

  const outcome = await scanner.run();

  assertEquals(outcome.status, "ok");
  assertEquals(outcome.exitCode, 0);
  assertStringIncludes(outcome.output, "scanned");
  assertTrue(!scanner.busy, "the scanner is free again after the run");
});

Deno.test("scanner reports a failing command with its output", async () => {
  const scanner = new Scanner({ command: sh("echo boom >&2; exit 3") });

  const outcome = await scanner.run();

  assertEquals(outcome.status, "failed");
  assertEquals(outcome.exitCode, 3);
  assertStringIncludes(outcome.output, "boom");
});

Deno.test("scan arguments reach the program as written, never a shell", async () => {
  // If this fails, a value from the page (or a path) can run as shell text.
  // [Claude Sonnet 5.5, 2026-11-30]
  const scanner = new Scanner({
    command: { program: "printf", args: ["%s\\n", "a b"] },
  });

  const outcome = await scanner.run(["$(echo run)", "; echo no", "it's"]);

  assertEquals(outcome.output, "a b\n$(echo run)\n; echo no\nit's");
});

Deno.test("scan command env is added to the inherited environment", async () => {
  // If this fails, the Linux default loses WFINFO_SCAN_ROOT or PATH.
  // [Claude Sonnet 5.5, 2026-11-30]
  const scanner = new Scanner({
    command: {
      ...sh('echo "$WFINFO_SCAN_ROOT|${PATH:+path}"'),
      env: { WFINFO_SCAN_ROOT: "/a b" },
    },
  });

  assertEquals((await scanner.run()).output, "/a b|path");
});

Deno.test("a scan program that does not exist is an error outcome", async () => {
  // If this fails, a missing dotnet or nix breaks the page instead of
  // reporting DSH-001. [Claude Sonnet 5.5, 2026-11-30]
  const scanner = new Scanner({
    command: { program: "wfinfo-no-such-program", args: [] },
  });

  assertEquals((await scanner.run()).status, "error");
  assertTrue(!scanner.busy, "the scanner is free again");
});

Deno.test("scanner refuses a second run while one is in flight", async () => {
  const scanner = new Scanner({ command: sh("sleep 0.4") });
  const first = scanner.run();
  assertTrue(scanner.busy, "the first run holds the scanner");

  let refused = false;
  try {
    scanner.run();
  } catch {
    refused = true;
  }
  assertTrue(refused, "the second run is refused, never queued");

  assertEquals((await first).status, "ok");
  assertTrue(!scanner.busy, "the scanner frees up when the run ends");
});

Deno.test("scanner kills a command that passes the deadline", async () => {
  // `sleep 5` would outlive the test; the deadline must end the run instead.
  const scanner = new Scanner({ command: sh("sleep 5"), timeoutMs: 150 });
  const startedMs = Date.now();

  const outcome = await scanner.run();

  assertEquals(outcome.status, "timeout");
  assertTrue(
    Date.now() - startedMs < 3000,
    "the run ended at the deadline, not at the command's own exit",
  );
  assertTrue(!scanner.busy, "a stopped run frees the scanner");
});

/** The pid a command wrote to `file`, polled until it appears. */
async function readPid(file: string): Promise<number> {
  for (let i = 0; i < 100; i++) {
    const text = await Deno.readTextFile(file).catch(() => "");
    if (text.trim() !== "") return Number(text.trim());
    await new Promise((resolve) => setTimeout(resolve, 20));
  }
  throw new Error(`no pid in ${file}`);
}

/**
 * True when `pid` still runs after three seconds. A killed orphan stays a
 * zombie (signal 0 still finds it) until init reaps it, which can take a
 * moment; a zombie runs nothing and holds no pipes, so it counts as dead.
 */
async function alive(pid: number): Promise<boolean> {
  for (let i = 0; i < 150; i++) {
    try {
      Deno.kill(pid, 0); // Signal 0 only checks that the pid exists.
    } catch {
      return false;
    }
    if (await zombie(pid)) return false;
    await new Promise((resolve) => setTimeout(resolve, 20));
  }
  return true;
}

/** True when `pid` runs nothing: a zombie, or on Linux already reaped. */
async function zombie(pid: number): Promise<boolean> {
  if (Deno.build.os === "linux") {
    // Field 3 of /proc/<pid>/stat is the state ("Z" = zombie). No entry: init
    // reaped the process after the signal check. Do not ask `ps` then: minimal
    // images have none, and its spawn error is thrown past `.catch`.
    const stat = await Deno.readTextFile(`/proc/${pid}/stat`).catch(() => null);
    return stat === null || /^\d+ \(.*\) Z /.test(stat);
  }
  // macOS and other hosts without `/proc`.
  const ps = await new Deno.Command("ps", {
    args: ["-o", "stat=", "-p", `${pid}`],
    stdout: "piped",
    stderr: "null",
  }).output().catch(() => null);
  return ps !== null && new TextDecoder().decode(ps.stdout).trim()[0] === "Z";
}

/** True while `pid` runs right now. */
async function running(pid: number): Promise<boolean> {
  try {
    Deno.kill(pid, 0);
  } catch {
    return false;
  }
  return !(await zombie(pid));
}

/** End a process a test left on purpose. */
function end(pid: number): void {
  try {
    Deno.kill(pid, "SIGKILL");
  } catch {
    // Already gone.
  }
}

/*
 * Only the scan program itself is signalled: the dashboard has no permission to
 * signal others. These tests hold what that means. A `ready` line in the pid
 * file comes after the script's trap, so the signal cannot arrive too early.
 */

Deno.test({
  name: "a child the program leaves behind keeps running and hangs nothing",
  ignore: Deno.build.os === "windows",
  fn: async () => {
    // If this fails, the page waits for a leftover that holds the output
    // pipes, or the documented limit is no longer true.
    // [Claude Sonnet 5.5, 2026-11-30]
    const pidFile = await Deno.makeTempFile();
    let sleepPid: number | null = null;
    try {
      const scanner = new Scanner({
        command: sh(`sleep 20 & echo $! > '${pidFile}'; wait; echo done`),
        timeoutMs: 300,
      });
      const startedMs = Date.now();

      const outcome = await scanner.run();

      sleepPid = await readPid(pidFile);
      assertEquals(outcome.status, "timeout");
      assertTrue(
        Date.now() - startedMs < 4000,
        "the run ended at the deadline, not when the child exited",
      );
      assertTrue(!outcome.output.includes("done"), "the list never finished");
      assertTrue(await running(sleepPid), "the child was not signalled");
      assertTrue(!scanner.busy, "a stopped run frees the scanner");
    } finally {
      if (sleepPid !== null) end(sleepPid);
      await Deno.remove(pidFile);
    }
  },
});

Deno.test({
  name: "a program that ends its child on SIGTERM leaves nothing",
  ignore: Deno.build.os === "windows",
  fn: async () => {
    // If this fails, the scan program gets no chance to clean up: SIGKILL came
    // first, or no SIGTERM at all. [Claude Sonnet 5.5, 2026-11-30]
    const pidFile = await Deno.makeTempFile();
    let sleepPid: number | null = null;
    try {
      const scanner = new Scanner({
        command: sh(
          `sleep 20 & c=$!; trap 'kill $c; echo cleaned; exit 7' TERM; ` +
            `echo $c > '${pidFile}'; wait`,
        ),
        timeoutMs: 500,
      });

      const outcome = await scanner.run();

      sleepPid = await readPid(pidFile);
      assertEquals(outcome.status, "timeout");
      assertEquals(outcome.exitCode, 7);
      assertStringIncludes(outcome.output, "cleaned");
      assertTrue(!(await alive(sleepPid)), "the child ended");
    } finally {
      if (sleepPid !== null) end(sleepPid);
      await Deno.remove(pidFile);
    }
  },
});

Deno.test({
  name: "a program that ignores SIGTERM gets SIGKILL after the grace",
  ignore: Deno.build.os === "windows",
  fn: async () => {
    // If this fails, a stuck scan holds the scanner for good.
    // [Claude Sonnet 5.5, 2026-11-30]
    const scanner = new Scanner({
      command: sh("trap '' TERM; exec sleep 20"),
      timeoutMs: 300,
      stopGraceMs: 500,
    });
    const startedMs = Date.now();

    const outcome = await scanner.run();

    const took = Date.now() - startedMs;
    assertEquals(outcome.status, "timeout");
    assertEquals(outcome.exitCode, 137, "ended by SIGKILL");
    assertTrue(took >= 750 && took < 4000, `after the grace: ${took} ms`);
    assertTrue(!scanner.busy, "a stopped run frees the scanner");
  },
});

Deno.test({
  name: "scanner stop ends the run in flight and completes when it has ended",
  ignore: Deno.build.os === "windows",
  fn: async () => {
    // If this fails, the server leaves its scan program running when it stops.
    // [Claude Sonnet 5.5, 2026-11-30]
    const pidFile = await Deno.makeTempFile();
    let scanPid: number | null = null;
    try {
      const scanner = new Scanner({
        command: sh(`echo $$ > '${pidFile}'; exec sleep 20`),
      });
      const run = scanner.run();
      scanPid = await readPid(pidFile);
      const startedMs = Date.now();

      await scanner.stop();

      assertTrue(!(await running(scanPid)), "ended when stop completes");
      const outcome = await run;
      assertTrue(Date.now() - startedMs < 3000, "stop ended the run at once");
      assertTrue(outcome.status !== "ok", "a stopped run is not a success");
      assertTrue(!scanner.busy, "a stopped run frees the scanner");
      await scanner.stop(); // A stop with nothing in flight is a no-op.
      scanner.kill();
    } finally {
      if (scanPid !== null) end(scanPid);
      await Deno.remove(pidFile);
    }
  },
});

Deno.test({
  name: "scanner stops reading output held by a process in its own session",
  ignore: Deno.build.os === "windows",
  fn: async () => {
    // A helper starts `sleep 5` in its own session with the run's pipes, so
    // no signal to the terminal's group reaches it, and exits. The run must end
    // soon after the helper, not when the `sleep` closes the pipes.
    // [Claude Sonnet 5.5, 2026-11-30]
    const dir = await Deno.makeTempDir();
    const pidFile = `${dir}/pid`;
    const helper = `${dir}/escape.ts`;
    await Deno.writeTextFile(
      helper,
      `const child = new Deno.Command("sleep", { args: ["5"], detached: true })
        .spawn();
      await Deno.writeTextFile(Deno.args[0], String(child.pid));
      child.unref();`,
    );
    try {
      const scanner = new Scanner({
        command: {
          program: Deno.execPath(),
          args: ["run", "-A", helper, pidFile],
        },
      });
      const startedMs = Date.now();

      const outcome = await scanner.run();

      assertEquals(outcome.status, "ok");
      assertTrue(
        Date.now() - startedMs < 4000,
        "the run ended after the grace, not when the escaped process exited",
      );
      assertTrue(!scanner.busy, "the scanner is free again");
    } finally {
      const pid = await readPid(pidFile).catch(() => null);
      if (pid !== null) {
        try {
          Deno.kill(pid, "SIGKILL");
        } catch {
          // Already gone.
        }
      }
      await Deno.remove(dir, { recursive: true });
    }
  },
});
