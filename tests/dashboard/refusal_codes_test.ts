/**
 * Every refused dashboard request carries a code with its text. If this fails,
 * a refusal reaches the player nameless. [Claude Sonnet 5.5, 2026-11-30]
 */

import {
  assertEquals,
  assertStringIncludes,
} from "../../dashboard/src/lib/testutil.ts";
import { lookup } from "../../dashboard/src/lib/errors.ts";
import { settingsRoute } from "../../dashboard/src/lib/settings.ts";
import { errorPageHtml } from "../../dashboard/src/lib/view.ts";

Deno.test("refusals carry HTTP-400 or HTTP-403, as JSON and as a page", async () => {
  assertEquals(lookup("HTTP-400")?.area, "HTTP");
  assertEquals(lookup("HTTP-403")?.area, "HTTP");
  const refuse = async (origin: string, accept: string, body: string) => {
    const answer = await settingsRoute(
      new Request("http://localhost/settings", {
        method: "POST",
        headers: {
          host: "localhost",
          origin,
          accept,
          "content-type": "application/json",
        },
        body,
      }),
      { appDir: "/nonexistent", allowRemote: false, errorPage: errorPageHtml },
    );
    return { status: answer.status, text: await answer.text() };
  };
  const cross = await refuse("http://evil.test", "application/json", "{}");
  assertEquals(cross.status, 403);
  assertEquals(JSON.parse(cross.text).code, "HTTP-403");
  const bad = await refuse("http://localhost", "application/json", "{");
  assertEquals(bad.status, 400);
  assertEquals(JSON.parse(bad.text).code, "HTTP-400");
  assertStringIncludes(JSON.parse(bad.text).error, "not valid JSON");
  const page = await refuse("http://evil.test", "text/html", "{}");
  assertStringIncludes(page.text, "HTTP-403");
  assertStringIncludes(page.text, "did not come from the dashboard page");
});
