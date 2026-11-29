/**
 * /overlay must not show old prices as current. After a scan that finds nothing
 * or fails, the runner keeps the last good record, marks that copy "Stale" and
 * adds a notice; the overlay shows both above the table. If this fails, old
 * prices can look current over the game. [Claude Sonnet 5.5, 2026-11-29]
 */

import {
  assertEquals,
  assertStringIncludes,
  assertTrue,
} from "../../dashboard/src/lib/testutil.ts";
import { resolveAppDir } from "../../dashboard/src/lib/fsdata.ts";
import { parseScanResult } from "../../dashboard/src/lib/scan.ts";

const base = {
  Version: 1,
  StartedAt: "2026-11-27T14:32:00.000Z",
  ScanId: "20261127_143200000-1",
  Trigger: "watch",
  Stage: "deep",
  Choices: [{ Index: 1, Part: "Forma Blueprint", Plat: 10 }],
};

/** The overlay body of one record, served by the real route. */
async function overlayBodies(
  records: Record<string, unknown>[],
): Promise<string[]> {
  const root = await Deno.makeTempDir({ prefix: "wfinfo_overlay_stale_" });
  const realAppDir = resolveAppDir(Deno.env.toObject());
  const savedHome = Deno.env.get("HOME");
  const savedData = Deno.env.get("WFINFO_DATA_DIR");
  try {
    const appDir = resolveAppDir({ WFINFO_DATA_DIR: root, HOME: root });
    if (appDir === realAppDir || !appDir.startsWith(root)) {
      throw new Error(`refusing to write into the real app dir ${appDir}`);
    }
    await Deno.mkdir(`${appDir}/scans`, { recursive: true });
    Deno.env.set("WFINFO_DATA_DIR", root);
    Deno.env.set("HOME", root);
    // main.ts resolves its app dir at import time, so one root serves all records.
    const { handler } = await import("../../dashboard/src/main.ts");
    const bodies: string[] = [];
    for (const record of records) {
      await Deno.writeTextFile(
        `${appDir}/scans/latest.json`,
        JSON.stringify(record),
      );
      const answer = await handler(
        new Request("http://localhost/api/scan?view=overlay"),
      );
      bodies.push((await answer.json()).body);
    }
    return bodies;
  } finally {
    if (savedHome === undefined) Deno.env.delete("HOME");
    else Deno.env.set("HOME", savedHome);
    if (savedData === undefined) Deno.env.delete("WFINFO_DATA_DIR");
    else Deno.env.set("WFINFO_DATA_DIR", savedData);
    await Deno.remove(root, { recursive: true });
  }
}

const above = (body: string, text: string): boolean => {
  const at = body.indexOf(text);
  return at >= 0 && at < body.indexOf("<table");
};

Deno.test("overlay: stale prices, a note, and a current record", async () => {
  const [stale, note, current] = await overlayBodies([
    {
      ...base,
      Stale: true,
      Notice: "Last scan failed at 14:33: CAP-001 Shutter <b>x</b>",
    },
    { ...base, Notice: "Overlay pin failed: PLG-001 Doormat" },
    base,
  ]);

  assertStringIncludes(stale, "wf-ov__notice--error");
  assertTrue(above(stale, "Prices from an earlier scan"), "stale: above table");
  assertTrue(above(stale, "CAP-001 Shutter"), "stale: the notice text");
  assertStringIncludes(stale, "&lt;b&gt;x&lt;/b&gt;");
  assertTrue(!stale.includes("<b>"), "the notice is escaped");

  assertStringIncludes(note, "wf-ov__notice--info");
  assertTrue(above(note, ">Note</p>"), "note: above the table");
  assertTrue(above(note, "PLG-001 Doormat"), "note: the notice text");
  assertTrue(!note.includes("earlier scan"), "a note is not stale");

  assertTrue(!current.includes("wf-ov__notice"), "no notice on a current one");
});

Deno.test("scan record: Stale is true only when the record says so", () => {
  assertEquals(parseScanResult(base)!.stale, false);
  assertEquals(parseScanResult({ ...base, Stale: "yes" })!.stale, false);
  assertEquals(parseScanResult({ ...base, Stale: true })!.stale, true);
});
