/**
 * A tab opened earlier shows old switches. Saving one change must send only
 * that switch; if this fails, a stale tab puts the other switches back.
 * Why a separate process with a fake window and document: the script runs in
 * the browser only, and here it gets no permissions.
 * [Claude Sonnet 5.5, 2026-11-30; Claude Opus 5.5, 2026-11-30]
 */

import { assertEquals, assertTrue } from "../../dashboard/src/lib/testutil.ts";

Deno.test("a changed switch is the only one the page script posts", async () => {
  const out = await new Deno.Command(Deno.execPath(), {
    args: [
      "run",
      "--no-prompt",
      "--no-remote",
      "--no-config",
      "--no-lock",
      new URL("./settings_script_child.ts", import.meta.url).href,
    ],
    stdin: "null",
    stdout: "piped",
    stderr: "piped",
  }).output();
  assertTrue(out.success, new TextDecoder().decode(out.stderr));
  const { granted, sent } = JSON.parse(new TextDecoder().decode(out.stdout));

  assertEquals(granted, []);
  assertEquals(sent.length, 2);
  assertEquals(sent[0].contentType, "application/json");
  assertEquals(sent[0].body, '{"overlayPin":true}');
  assertEquals(sent[1].body, "notifications=on&overlayPin=on");
});
