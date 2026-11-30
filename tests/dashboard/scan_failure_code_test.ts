/**
 * A failed scan command must reach the player with a code. If this fails, the
 * Scan button's failure is nameless, or text that is no failure names one.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import { assertEquals } from "../../dashboard/src/lib/testutil.ts";
import { failureCode } from "../../dashboard/src/lib/scanner.ts";

Deno.test("failureCode reads the runner's own failure lines only", () => {
  const cases: [string, string | null][] = [
    ["ERROR CAP-001 Shutter: Screen Recording not allowed — x", "CAP-001"],
    ["ERROR GEN-27459d Badger: Unexpected error", "GEN-27459d"],
    ["  no choices: it broke [CAP-004 Smudge]\n  saved: x", "CAP-004"],
    ["ERROR CAP-001 Shutter: a\nERROR DAT-004 Hollow: b", "DAT-004"],
    ["no choices: x [CAP-004 Smudge]\nERROR CAP-001 Shutter: a", "CAP-001"],
    ["WARNING NET-001 Squall: prices", null],
    ["ERROR XYZ-999 Nothing: made up", null],
    ["looked in:\n  ~/a [CAP-001 Shutter]/EE.log", null],
    ["", null],
  ];
  for (const [output, code] of cases) {
    assertEquals(failureCode(output), code, output);
  }
});

Deno.test("POST /scan/run answers with the command's code, else DSH-002", async () => {
  const root = await Deno.makeTempDir({ prefix: "wfinfo_scan_code_" });
  const saved = new Map(
    ["HOME", "WFINFO_DATA_DIR", "WFINFO_SCAN_CMD", "WFINFO_MAC_HELPER"].map(
      (name) => [name, Deno.env.get(name)],
    ),
  );
  try {
    Deno.env.set("HOME", root);
    Deno.env.set("WFINFO_DATA_DIR", root);
    Deno.env.set("WFINFO_MAC_HELPER", `${root}/no-helper`);
    // The command prints what the file says and fails.
    Deno.env.set(
      "WFINFO_SCAN_CMD",
      JSON.stringify(["sh", "-c", `cat '${root}/output'; exit 1`]),
    );
    const { handler } = await import("../../dashboard/src/main.ts");
    const run = async (output: string) => {
      await Deno.writeTextFile(`${root}/output`, output);
      const answer = await handler(
        new Request("http://localhost/scan/run", {
          method: "POST",
          headers: { accept: "application/json" },
        }),
      );
      assertEquals(answer.status, 502);
      return (await answer.json()).code;
    };
    assertEquals(await run("ERROR CAP-001 Shutter: no\n"), "CAP-001");
    assertEquals(await run("boom\n"), "DSH-002");
  } finally {
    for (const [name, value] of saved) {
      if (value === undefined) Deno.env.delete(name);
      else Deno.env.set(name, value);
    }
    await Deno.remove(root, { recursive: true });
  }
});
