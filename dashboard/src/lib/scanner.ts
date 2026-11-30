/**
 * Dashboard-triggered scan runs.
 *
 * The dashboard cannot OCR by itself: a scan is the headless runner
 * (`WFInfo.Headless --scan` — capture, OCR, prices, record). This module runs
 * the configured program (no shell), one run at a time, under a deadline, and
 * reports what it did. The runner owns every file a scan writes (`scans/`,
 * `price_cache.json`); the dashboard itself still writes nothing.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import { lookup } from "./errors.ts";
import type { ScanCommand } from "./platform.ts";

/** A first run compiles the runner, so the default deadline is generous. */
export const DEFAULT_SCAN_TIMEOUT_MS = 180_000;

/** How much of the command's output is kept for the response. */
const OUTPUT_TAIL_CHARS = 4000;

/**
 * How long the output pipes may stay open after the program is gone. A child it
 * left behind (`wfinfo-mac`) keeps them open, and would otherwise hold the
 * run, and the scanner, until it exits. [Claude Sonnet 5.5, 2026-11-30]
 */
const PIPE_GRACE_MS = 1000;

/**
 * How long a scan program has to end after SIGTERM before it gets SIGKILL.
 * [Claude Sonnet 5.5, 2026-11-30]
 */
const STOP_GRACE_MS = 2000;

export type ScanStatus = "ok" | "failed" | "timeout" | "error";

export interface ScanOutcome {
  /** `ok` only when the command exited 0 within the deadline. */
  status: ScanStatus;
  /** Exit code, or null when the command never ran to completion. */
  exitCode: number | null;
  durationMs: number;
  /** Tail of the combined stdout and stderr. */
  output: string;
}

export interface ScannerOptions {
  /** Program and arguments that run one scan. */
  command: ScanCommand;
  /** Deadline for one run; the program is stopped when it passes. */
  timeoutMs?: number;
  /** Time between SIGTERM and SIGKILL when the program is stopped. */
  stopGraceMs?: number;
}

/** Read a stream as text to its end, or until `cancel` stops the read. */
function collect(stream: ReadableStream<Uint8Array>): {
  text: Promise<string>;
  cancel: () => void;
} {
  const reader = stream.getReader();
  const text = (async () => {
    const decoder = new TextDecoder();
    let out = "";
    try {
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        out += decoder.decode(value, { stream: true });
      }
    } catch {
      // A cancelled read ends the text where it is.
    }
    return out + decoder.decode();
  })();
  return { text, cancel: () => void reader.cancel().catch(() => {}) };
}

export interface ScanSpawnOptions {
  stdin: "null" | "piped";
  stdout: "piped" | "inherit";
  stderr: "piped" | "inherit";
  /**
   * Own process group (POSIX): the terminal's signals then do not reach it.
   * Only for a process that must outlive a Ctrl-C and ends by itself.
   */
  detached?: boolean;
}

/**
 * Start the scan program with extra arguments, each one argument as written:
 * no shell reads them. Why not detached by default: the dashboard may signal
 * only this one process, so a Ctrl-C or a group kill has to reach its children
 * directly. Exported for any other caller that starts the scan command.
 * [Claude Sonnet 5.5, 2026-11-30]
 */
export function startScan(
  command: ScanCommand,
  extraArgs: readonly string[],
  options: ScanSpawnOptions,
): Deno.ChildProcess {
  return new Deno.Command(command.program, {
    args: [...command.args, ...extraArgs],
    env: command.env,
    ...options,
  }).spawn();
}

/** Send one signal to a process of ours; one that already ended is left be. */
export function signalScan(
  child: Deno.ChildProcess,
  signal: Deno.Signal,
): void {
  try {
    child.kill(signal);
  } catch {
    // Already exited.
  }
}

/**
 * Stop a process `startScan` made: SIGTERM, then SIGKILL after `graceMs`.
 * Completes when it has ended. Why this process only: a signal to its process
 * group needs permission to run `kill` or every program, and the user chose
 * neither. So a child it does not end itself, such as `wfinfo-mac`, can keep
 * running. Why SIGTERM first: `dotnet run` then ends the runner it started;
 * after SIGKILL the runner stays. [Claude Sonnet 5.5, 2026-11-30]
 */
export async function stopScan(
  child: Deno.ChildProcess,
  graceMs: number = STOP_GRACE_MS,
): Promise<void> {
  signalScan(child, "SIGTERM");
  const force = setTimeout(() => signalScan(child, "SIGKILL"), graceMs);
  try {
    await child.status;
  } finally {
    clearTimeout(force);
  }
}

/**
 * The catalog code a failed scan command printed: its last "ERROR <code>" line,
 * else the code at the end of its "no choices:" line; null when it printed
 * neither. Why only these two shapes: warnings and any other text (EE.log
 * paths, details) are not the failure. [Claude Sonnet 5.5, 2026-11-30]
 */
export function failureCode(output: string): string | null {
  const code = "([A-Z]{3}-\\d{3}|GEN-[0-9a-f]{6})";
  for (
    const pattern of [
      `^ERROR ${code}\\b`,
      `^[ \\t]*no choices:.*\\[${code} [^\\]\\r\\n]+\\][ \\t\\r]*$`,
    ]
  ) {
    const found = [...output.matchAll(new RegExp(pattern, "gm"))]
      .map((match) => match[1])
      .filter((value) => lookup(value) !== null);
    if (found.length > 0) return found[found.length - 1];
  }
  return null;
}

export class Scanner {
  readonly command: ScanCommand;
  readonly timeoutMs: number;
  readonly stopGraceMs: number;
  #running: Promise<ScanOutcome> | null = null;
  #child: Deno.ChildProcess | null = null;

  constructor(options: ScannerOptions) {
    this.command = options.command;
    this.timeoutMs = options.timeoutMs ?? DEFAULT_SCAN_TIMEOUT_MS;
    this.stopGraceMs = options.stopGraceMs ?? STOP_GRACE_MS;
  }

  /** True while a run holds the scanner. */
  get busy(): boolean {
    return this.#running !== null;
  }

  /**
   * Run one scan with extra command-line arguments (for example
   * `["--region", "10,44 1900x1026"]`). Callers test `busy` first: two runs at
   * once would capture the screen twice and race on the scan record.
   */
  run(extraArgs: string[] = []): Promise<ScanOutcome> {
    if (this.#running !== null) {
      throw new Error("a scan is already running");
    }
    const startedMs = Date.now();
    const running = this.#execute(startedMs, extraArgs).finally(() => {
      this.#running = null;
    });
    this.#running = running;
    return running;
  }

  async #execute(
    startedMs: number,
    extraArgs: string[],
  ): Promise<ScanOutcome> {
    const outcome = (
      status: ScanStatus,
      exitCode: number | null,
      output: string,
    ): ScanOutcome => {
      const text = output.trim();
      return {
        status,
        exitCode,
        durationMs: Date.now() - startedMs,
        output: text.length <= OUTPUT_TAIL_CHARS
          ? text
          : `…${text.slice(-OUTPUT_TAIL_CHARS)}`,
      };
    };

    let child: Deno.ChildProcess;
    try {
      child = startScan(this.command, extraArgs, {
        stdin: "null",
        stdout: "piped",
        stderr: "piped",
      });
    } catch (err) {
      return outcome(
        "error",
        null,
        err instanceof Error ? err.message : `${err}`,
      );
    }

    this.#child = child;
    let timedOut = false;
    const deadline = setTimeout(() => {
      timedOut = true;
      void stopScan(child, this.stopGraceMs);
    }, this.timeoutMs);

    const stdout = collect(child.stdout);
    const stderr = collect(child.stderr);
    try {
      const { code } = await child.status;
      // The program is gone; the pipes close when the last process that holds
      // them exits. Stop reading after a grace, so a child it left behind
      // cannot keep the run busy. [Claude Sonnet 5.5, 2026-11-30]
      const grace = setTimeout(() => {
        stdout.cancel();
        stderr.cancel();
      }, PIPE_GRACE_MS);
      const [out, errOut] = await Promise.all([stdout.text, stderr.text]);
      clearTimeout(grace);
      const text = `${out}\n${errOut}`;
      if (timedOut) return outcome("timeout", code, text);
      return outcome(code === 0 ? "ok" : "failed", code, text);
    } catch (err) {
      return outcome(
        "error",
        null,
        err instanceof Error ? err.message : `${err}`,
      );
    } finally {
      clearTimeout(deadline);
      this.#child = null;
    }
  }

  /**
   * Stop the run in flight, if any, as `stopScan` does. The server calls this
   * on a shutdown signal and waits. [Claude Sonnet 5.5, 2026-11-30]
   */
  async stop(): Promise<void> {
    if (this.#child !== null) await stopScan(this.#child, this.stopGraceMs);
  }

  /**
   * SIGKILL the run in flight, if any. For `unload`, which cannot wait.
   * [Claude Sonnet 5.5, 2026-11-30]
   */
  kill(): void {
    if (this.#child !== null) signalScan(this.#child, "SIGKILL");
  }
}
