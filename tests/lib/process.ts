/**
 * Commands with a deadline that stops their whole process tree, so a hung test
 * ends with its name instead of with the CI job's time limit.
 */

const unix = Deno.build.os !== "windows";

/** Processes started here that still run (on Unix, each leads its group). */
const running = new Set<number>();

function killTree(pid: number): void {
  try {
    // Unix: the negative id is the whole process group. Windows has no groups
    // here, so only the command itself is stopped.
    Deno.kill(unix ? -pid : pid, "SIGKILL");
  } catch (error) {
    if (!(error instanceof Deno.errors.NotFound)) throw error;
  }
}

/** Stops every process started here, for a Ctrl-C or a cancelled CI step. */
export function killRunning(): void {
  for (const pid of running) killTree(pid);
}

export interface LimitedOptions {
  cwd?: string;
  env?: Record<string, string>;
  /** Milliseconds the command may take; undefined means no limit. */
  limitMs?: number;
}

/**
 * Runs a command with its output on the terminal. Throws when it fails, or,
 * after stopping it and its children, when it passes the limit.
 */
export async function runLimited(
  command: string,
  args: string[],
  options: LimitedOptions = {},
): Promise<void> {
  const line = `${command} ${args.join(" ")}`;
  if (options.limitMs !== undefined && options.limitMs <= 0) {
    throw new Error(`no time left, not started: ${line}`);
  }
  const child = new Deno.Command(command, {
    args,
    cwd: options.cwd,
    env: options.env,
    stdin: "null",
    stdout: "inherit",
    stderr: "inherit",
    detached: unix,
  }).spawn();
  running.add(child.pid);
  let expired = false;
  const timer = options.limitMs === undefined ? undefined : setTimeout(() => {
    expired = true;
    killTree(child.pid);
  }, options.limitMs);
  try {
    const status = await child.status;
    if (expired) {
      const seconds = Math.round(options.limitMs! / 1000);
      throw new Error(`TIME LIMIT: stopped after ${seconds} s: ${line}`);
    }
    if (!status.success) {
      throw new Error(`${command} ${args[0]} exited with ${status.code}`);
    }
  } finally {
    clearTimeout(timer);
    running.delete(child.pid);
  }
}
