/**
 * DNS rebinding: a web page that resolves its own name to 127.0.0.1 posts as
 * "same origin" from this machine. If these fail, such a page can flip the
 * switches, start a screen capture or read the window titles.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import {
  assertEquals,
  assertStringIncludes,
} from "../../dashboard/src/lib/testutil.ts";
import { foreignHost } from "../../dashboard/src/lib/targets.ts";
import { settingsRoute } from "../../dashboard/src/lib/settings.ts";

const request = (host: string, path = "/settings") =>
  new Request(`http://localhost${path}`, {
    method: "POST",
    headers: {
      host,
      origin: `http://${host}`,
      accept: "application/json",
      "content-type": "application/json",
    },
    body: '{"overlayPin":true}',
  });

const loopback: Deno.NetAddr = {
  transport: "tcp",
  hostname: "127.0.0.1",
  port: 50000,
};

Deno.test("only this machine's names pass the Host check", () => {
  for (
    const host of [
      "localhost",
      "localhost:8000",
      "127.0.0.1:8000",
      "[::1]:8000",
    ]
  ) {
    assertEquals(foreignHost(request(host), false), null, host);
  }
  for (
    const host of [
      "evil.test:8000",
      "localhost.evil.test",
      "evil.test@localhost",
      "[bad",
    ]
  ) {
    assertEquals(foreignHost(request(host), false), host, host);
    assertEquals(foreignHost(request(host), true), null, host);
  }
  assertEquals(
    foreignHost(request("mac.local:8000"), false, ["mac.local"]),
    null,
  );
  assertEquals(foreignHost(new Request("http://localhost/"), false), null);
});

Deno.test("both POST routes and the window list refuse a foreign Host", async () => {
  const root = await Deno.makeTempDir({ prefix: "wfinfo_host_guard_" });
  const saved = new Map(
    ["HOME", "WFINFO_DATA_DIR", "WFINFO_SCAN_CMD", "WFINFO_MAC_HELPER"].map(
      (name) => [name, Deno.env.get(name)],
    ),
  );
  try {
    const refused = await settingsRoute(request("evil.test:8000"), {
      appDir: root,
      remoteAddr: loopback,
      allowRemote: false,
      errorPage: (message) => message,
    });
    assertEquals(refused.status, 403);
    assertStringIncludes((await refused.json()).error, "WFINFO_SCAN_REMOTE");
    assertEquals([...Deno.readDirSync(root)], []);

    Deno.env.set("HOME", root);
    Deno.env.set("WFINFO_DATA_DIR", root);
    Deno.env.set("WFINFO_MAC_HELPER", `${root}/no-helper`);
    Deno.env.set("WFINFO_SCAN_CMD", JSON.stringify(["touch", `${root}/ran`]));
    const { handler } = await import("../../dashboard/src/main.ts");
    const info = { remoteAddr: loopback } as Deno.ServeHandlerInfo<
      Deno.NetAddr
    >;
    const scan = await handler(request("evil.test:8000", "/scan/run"), info);
    assertEquals(scan.status, 403);
    assertStringIncludes((await scan.json()).error, "WFINFO_SCAN_REMOTE");
    const ran = await Deno.stat(`${root}/ran`).then(() => true, () => false);
    assertEquals(ran, false);
    const targets = await handler(
      new Request("http://localhost/api/scan/targets", {
        headers: { host: "evil.test:8000" },
      }),
      info,
    );
    assertStringIncludes(await targets.text(), "WFINFO_SCAN_REMOTE");
  } finally {
    for (const [name, value] of saved) {
      if (value === undefined) Deno.env.delete(name);
      else Deno.env.set(name, value);
    }
    await Deno.remove(root, { recursive: true });
  }
});
