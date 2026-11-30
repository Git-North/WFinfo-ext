/**
 * A scan error must reach the player with its code and name, on /scan and on
 * /overlay. If this fails, a GEN- code shows as "Generated", the overlay shows
 * no code, or a record's text is not escaped. [Claude Sonnet 5.5, 2026-11-30]
 */

import {
  assertEquals,
  assertStringIncludes,
  assertTrue,
} from "../../dashboard/src/lib/testutil.ts";
import { errorBlockHtml } from "../../dashboard/src/lib/errors.ts";
import { overlayBodyHtml } from "../../dashboard/src/lib/overlay.ts";
import { parseScanResult } from "../../dashboard/src/lib/scan.ts";
import { toScanView } from "../../dashboard/src/main.ts";

const view = (extra: Record<string, unknown>) =>
  toScanView(
    parseScanResult({
      Version: 1,
      StartedAt: "2026-11-27T14:32:00.000Z",
      Choices: [],
      Error: "it broke",
      ...extra,
    })!,
    false,
  );

const overlay = (extra: Record<string, unknown>) =>
  overlayBodyHtml({
    status: "scan",
    scan: view(extra),
    recordPath: "~/r.json",
  });

Deno.test("a GEN- code keeps the record's name, a catalog name wins", () => {
  const gen = { ErrorCode: "GEN-0a1b2c", ErrorName: "Heron" };
  assertStringIncludes(overlay(gen), "Scan error GEN-0a1b2c Heron");
  assertEquals(view(gen).errorName, "Heron");
  assertStringIncludes(
    errorBlockHtml("GEN-0a1b2c", "x", null, "Heron"),
    "GEN-0a1b2c Heron:",
  );
  const known = { ErrorCode: "CAP-001", ErrorName: "Wrong" };
  assertStringIncludes(overlay(known), "Scan error CAP-001 Shutter");
  assertTrue(!errorBlockHtml("CAP-001", "x", null, "Wrong").includes("Wrong"));
  assertStringIncludes(
    errorBlockHtml("XYZ-001", "x", null, "Newt"),
    "Error XYZ-001 Newt",
  );
});

Deno.test("old records look as before, and a name is escaped", () => {
  assertStringIncludes(overlay({}), ">Scan error</p>");
  assertStringIncludes(
    errorBlockHtml("GEN-0a1b2c", "x"),
    "GEN-0a1b2c Generated:",
  );
  const hostile = { ErrorCode: "GEN-0a1b2c", ErrorName: "<img src=x>" };
  assertTrue(!overlay(hostile).includes("<img"));
  assertTrue(
    !errorBlockHtml("GEN-0a1b2c", "x", null, "<img src=x>").includes("<img"),
  );
});
