/**
 * A tab opened earlier shows old switches. Saving one change must send only
 * that switch; if this fails, a stale tab puts the other switches back.
 * Why a fake window and document: the script runs in the browser only.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import { assertEquals } from "../../dashboard/src/lib/testutil.ts";

Deno.test("a changed switch is the only one the page script posts", async () => {
  const source = await Deno.readTextFile(
    new URL("../../dashboard/src/static/dashboard.js", import.meta.url),
  );
  const boxes = [
    { name: "notifications", type: "checkbox", checked: true, disabled: false },
    { name: "overlayPin", type: "checkbox", checked: true, disabled: false },
  ];
  const listeners: Record<string, (event: unknown) => void> = {};
  const form = {
    action: "/settings",
    querySelectorAll: () => boxes,
    addEventListener: (name: string, listener: (event: unknown) => void) => {
      listeners[name] = listener;
    },
  };
  const sent: { headers: Record<string, string>; body: unknown }[] = [];
  const fetch = (_url: string, options: (typeof sent)[number]) => {
    sent.push(options);
    return new Promise(() => {});
  };
  const window = { fetch, URLSearchParams };
  const document = {
    readyState: "complete",
    hidden: false,
    getElementById: (id: string) => id === "wf-settings-form" ? form : null,
    addEventListener: () => {},
    querySelector: () => null,
    querySelectorAll: () => [],
  };
  new Function("window", "document", "fetch", source)(window, document, fetch);

  listeners.change({ target: boxes[1] });
  assertEquals(sent[0].headers["Content-Type"], "application/json");
  assertEquals(sent[0].body, '{"overlayPin":true}');

  listeners.submit({ preventDefault: () => {} });
  assertEquals(String(sent[1].body), "notifications=on&overlayPin=on");
});
