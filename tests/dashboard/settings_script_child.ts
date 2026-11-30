/**
 * Runs the page script with a fake page and prints what it sent, as JSON.
 * Started by settings_script_test.ts in a process without permissions. Why: the
 * tests run with -A, and the page script should not get that access. The import
 * is a literal string, so Deno loads it without read permission.
 * [Claude Opus 5.5, 2026-11-30]
 */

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
const sent: { contentType: string; body: string }[] = [];
const fetch = (
  _url: string,
  options: { headers: Record<string, string>; body: unknown },
) => {
  sent.push({
    contentType: options.headers["Content-Type"],
    body: String(options.body),
  });
  return new Promise(() => {});
};
const document = {
  readyState: "complete",
  hidden: false,
  getElementById: (id: string) => id === "wf-settings-form" ? form : null,
  addEventListener: () => {},
  querySelector: () => null,
  querySelectorAll: () => [],
};

// Asked before the script runs. Why: the test must fail if this process is
// ever started with permissions. [Claude Opus 5.5, 2026-11-30]
const names = ["read", "write", "net", "env", "run", "ffi", "sys"] as const;
const granted = names.filter((name) =>
  Deno.permissions.querySync({ name }).state === "granted"
);

Object.assign(globalThis, {
  window: { fetch, URLSearchParams },
  document,
  fetch,
});
await import("../../dashboard/src/static/dashboard.js");

listeners.change({ target: boxes[1] });
listeners.submit({ preventDefault: () => {} });
console.log(JSON.stringify({ granted, sent }));
Deno.exit(0); // the page script's timers would keep the process alive
