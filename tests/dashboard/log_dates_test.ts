/** debug.log dates come in the machine's culture: dotted ones too. */

import {
  parseLogLines,
  parseLogTimestamp,
} from "../../dashboard/src/lib/fsdata.ts";
import { assertEquals } from "../../dashboard/src/lib/testutil.ts";

const anchor = Date.UTC(2026, 10, 28);

Deno.test("a dotted dd.MM.yyyy line has its time and text", () => {
  const { ts, rest } = parseLogTimestamp(
    "[27.11.2026 11:43:55]   Scan persisted to: x",
    anchor,
  );
  assertEquals(ts, Date.UTC(2026, 10, 27, 11, 43, 55));
  assertEquals(rest, "Scan persisted to: x");
});

Deno.test("a dotted date is always day first, whatever the anchor", () => {
  // 07.09 is 7 September even when 9 July is closer to the log's mtime.
  const { ts } = parseLogTimestamp(
    "[07.09.2026 21:09:12]",
    Date.UTC(2026, 6, 10),
  );
  assertEquals(ts, Date.UTC(2026, 8, 7, 21, 9, 12));
});

Deno.test("an impossible dotted date has no time", () => {
  assertEquals(
    parseLogTimestamp("[31.02.2026 10:00:00]   x", anchor).ts,
    null,
  );
});

Deno.test("mixed separators are not a date", () => {
  const text = "[07/09.2026 21:09:12]   x";
  assertEquals(parseLogTimestamp(text, anchor), { ts: null, rest: text });
});

Deno.test("dotted lines are separate log entries, not continuations", () => {
  const entries = parseLogLines(
    "[27.11.2026 11:43:55]   first\n[27.11.2026 11:43:56]   second\n",
    anchor,
  );
  assertEquals(entries.map((e) => [e.ts, e.message]), [
    [Date.UTC(2026, 10, 27, 11, 43, 55), "first"],
    [Date.UTC(2026, 10, 27, 11, 43, 56), "second"],
  ]);
});
