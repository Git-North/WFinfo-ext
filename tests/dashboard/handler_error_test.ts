/**
 * A dashboard failure gets a code that points at its own place, and the page
 * promises no crash report (the dashboard writes none). If this fails, all bugs
 * of one type share a code again. [Claude Sonnet 5.5, 2026-11-30]
 */

import { assertEquals, assertTrue } from "../../dashboard/src/lib/testutil.ts";
import {
  dashboardFailure,
  dashboardSite,
} from "../../dashboard/src/lib/errors.ts";
import { errorPageHtml } from "../../dashboard/src/lib/view.ts";

const frame = (text: string) =>
  `TypeError: x\n    at ${text}\n    at next (ext:core/a.js:1:1)`;

Deno.test("the site is the first dashboard frame, without line numbers", () => {
  const url = "file:///Users/ann/repo/dashboard/src/lib/scan.ts:12:3";
  assertEquals(dashboardSite(frame(`parse (${url})`)), "lib/scan.ts.parse");
  assertEquals(
    dashboardSite(frame(`async parse (${url})`)),
    "lib/scan.ts.parse",
  );
  assertEquals(dashboardSite(frame(url)), "lib/scan.ts.anonymous");
  assertEquals(
    dashboardSite(frame("run (ext:deno/x.js:1:1)")),
    "dashboard.handler",
  );
  assertEquals(dashboardSite(undefined), "dashboard.handler");
});

Deno.test("two places give two codes, one place one code", () => {
  const first = () => {
    throw new TypeError("a");
  };
  const second = () => {
    throw new TypeError("b");
  };
  const caught = (run: () => void, file: string) => {
    try {
      run();
    } catch (err) {
      // The test lives outside dashboard/src; its frames stand in for it.
      const error = err as Error;
      error.stack = error.stack!.replaceAll(
        "/tests/dashboard/",
        `/dashboard/src/${file}/`,
      );
      return dashboardFailure(error);
    }
    throw new Error("no throw");
  };
  const a = caught(first, "x");
  assertEquals(caught(first, "x").code, a.code);
  assertTrue(caught(second, "x").code !== a.code);
  const page = errorPageHtml("failed", a);
  assertTrue(!page.includes("crash-reports"), page);
  assertTrue(page.includes("console output"), page);
});
