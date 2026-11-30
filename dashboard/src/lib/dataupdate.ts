/**
 * The item data update from the dashboard: once at the server start, as the
 * Windows app updates at its start, and forced by the "Reload data" button.
 * The headless runner does the work (`--update-data`), so the dashboard writes
 * none of the data. Why the Scanner class: same program, same no-shell start,
 * one run at a time, and the same stop rules. [Claude Sonnet 5.5, 2026-11-30]
 */

import type { ScanCommand } from "./platform.ts";
import { failureCode, Scanner } from "./scanner.ts";

/** A first update asks warframe.market item by item; a first run also builds. */
const UPDATE_TIMEOUT_MS = 600_000;

export interface DataStatus {
  /** False with a custom scan command: the dashboard cannot know its update. */
  available: boolean;
  running: boolean;
  /** The code of the last update that failed, until one succeeds. */
  failure: string | null;
}

export class DataUpdater {
  #scanner: Scanner | null;
  #failure: string | null = null;

  constructor(
    command: ScanCommand | null,
    /** Called when an update ended, so cached data is read again. */
    private readonly ended: () => void,
  ) {
    this.#scanner = command === null
      ? null
      : new Scanner({ command, timeoutMs: UPDATE_TIMEOUT_MS });
  }

  status(): DataStatus {
    return {
      available: this.#scanner !== null,
      running: this.#scanner?.busy ?? false,
      failure: this.#failure,
    };
  }

  /**
   * Start an update; the promise completes when it ended. Null when there is no
   * update command or one runs already. `force` is the button: download again.
   */
  start(force: boolean): Promise<void> | null {
    const scanner = this.#scanner;
    if (scanner === null || scanner.busy) return null;
    return scanner.run(force ? ["--force"] : []).then((outcome) => {
      if (outcome.status === "ok") this.#failure = null;
      else {
        // The runner printed its code as a warning, or as an error.
        this.#failure = failureCode(outcome.output) ?? "NET-003";
        console.error(
          `data update ${outcome.status} (${this.#failure}):\n${outcome.output}`,
        );
      }
      this.ended();
    });
  }

  async stop(): Promise<void> {
    await this.#scanner?.stop();
  }

  kill(): void {
    this.#scanner?.kill();
  }
}
