/**
 * The dashboard's side of the pin after a hotkey scan. The pin and its time
 * live in the runner (`--scan --pin-hold`, headless/Scan/HotkeyPin.cs), so the
 * pin rules exist once. The dashboard starts that process at the first such
 * scan and writes it one scan id per line. When the dashboard stops, also by a
 * crash, the input closes and the runner unpins.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import type { ScanCommand } from "./platform.ts";
import { parseScanResult } from "./scan.ts";

/**
 * `wfinfo-mac hotkey` sends this header; a request without it is the website's.
 * Why a header: a form cannot send one, and a script on another origin can only
 * after a preflight, which POST /scan/run refuses. Its other guards stay.
 */
export const TRIGGER_HEADER = "x-wfinfo-trigger";

export const fromHotkey = (req: Request): boolean =>
  req.headers.get(TRIGGER_HEADER) === "hotkey";

/**
 * The id of the record in `file` when it is a manual scan with names that
 * started at `sinceMs` or later, else null. Why the checks: a scan that finds
 * nothing leaves the earlier record there, and the watch writes it too.
 */
export async function hotkeyScanId(
  file: string,
  sinceMs: number,
): Promise<string | null> {
  let raw: unknown;
  try {
    raw = JSON.parse(await Deno.readTextFile(file));
  } catch {
    return null;
  }
  const scan = parseScanResult(raw);
  if (scan === null || scan.trigger !== "manual") return null;
  if (scan.choices.length === 0) return null;
  return scan.startedMs >= sinceMs ? scan.scanId : null;
}

interface Holder {
  input: WritableStreamDefaultWriter<Uint8Array>;
  done: Promise<void>;
  gone: boolean;
}

export class PinHolder {
  #holder: Holder | null = null;
  #queue: Promise<unknown> = Promise.resolve();

  /** `command` is the scan command; the holder is it with `--pin-hold`. */
  constructor(readonly command: ScanCommand) {}

  /**
   * Hand over one scan, starting the process when none runs. Why detached: a
   * terminal's Ctrl-C would kill it with the dashboard; it must live on to
   * unpin, and ends when its input closes.
   */
  send(scanId: string): Promise<void> {
    const run = this.#queue.then(async () => {
      const line = new TextEncoder().encode(`${scanId}\n`);
      for (let attempt = 0;; attempt++) {
        const holder = this.#holder?.gone === false
          ? this.#holder
          : this.#start();
        try {
          await holder.input.write(line);
          return;
        } catch (err) {
          holder.gone = true;
          if (attempt > 0) throw err;
        }
      }
    });
    this.#queue = run.catch(() => {});
    return run;
  }

  /** Completes when the process that runs now has ended. */
  async exited(): Promise<void> {
    await this.#holder?.done;
  }

  /** Close the input, so the holder unpins, and wait for it to end. */
  async close(): Promise<void> {
    await this.#queue;
    const holder = this.#holder;
    if (holder === null) return;
    this.#holder = null;
    await holder.input.close().catch(() => {});
    await holder.done;
  }

  #start(): Holder {
    // Started directly, not through a shell. Why: the dashboard's permissions
    // allow the scan program only. [Claude Opus 5.5, 2026-11-30]
    const child = new Deno.Command(this.command.program, {
      args: [...this.command.args, "--pin-hold"],
      env: this.command.env,
      stdin: "piped",
      stdout: "inherit",
      stderr: "inherit",
      detached: Deno.build.os !== "windows",
    }).spawn();
    const holder: Holder = {
      input: child.stdin.getWriter(),
      gone: false,
      done: child.status.then(() => {
        holder.gone = true;
      }),
    };
    this.#holder = holder;
    return holder;
  }
}
