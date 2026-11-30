/**
 * If this fails, the file lists of the test runner and the coverage report
 * change order. [Claude Opus 5.5, 2026-11-30]
 */

import { assertEquals } from "../../dashboard/src/lib/testutil.ts";
import { byText } from "./by_text.ts";

Deno.test("paths keep the order of a plain sort", () => {
  const paths = [
    "b/a.ts",
    "a.ts",
    "B.ts",
    "a.ts",
    "a/10.ts",
    "a/2.ts",
    "\u00e4.ts",
  ];
  assertEquals([...paths].sort(byText), [
    "B.ts",
    "a.ts",
    "a.ts",
    "a/10.ts",
    "a/2.ts",
    "b/a.ts",
    "\u00e4.ts",
  ]);
});
