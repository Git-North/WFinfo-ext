/**
 * By default only this computer can open the dashboard. If these fail, the
 * pages are open to the network again, Steam's overlay cannot open localhost,
 * or another host can open the dashboard to the network.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import { assertEquals } from "../../dashboard/src/lib/testutil.ts";
import { listenAddresses, serveOn } from "../../dashboard/src/lib/listen.ts";
import {
  parseSettings,
  readSettings,
  settingsRoute,
} from "../../dashboard/src/lib/settings.ts";

Deno.test("default: both loopback addresses answer and nothing else is bound", async () => {
  assertEquals(listenAddresses(false), ["127.0.0.1", "::1"]);
  assertEquals(listenAddresses(true), ["0.0.0.0", "::1"]);
  const servers = serveOn(
    0,
    listenAddresses(false),
    () => new Response("ok"),
    () => {},
  );
  try {
    assertEquals(servers.map((s) => s.addr.hostname), ["127.0.0.1", "::1"]);
    const port = servers[0].addr.port;
    for (const host of ["127.0.0.1", "[::1]", "localhost"]) {
      assertEquals(
        await (await fetch(`http://${host}:${port}/`)).text(),
        "ok",
        host,
      );
    }
  } finally {
    for (const server of servers) await server.shutdown();
  }
});

Deno.test("lanAccess is off unless the file says true; only this computer changes it", async () => {
  assertEquals(
    parseSettings('{"version":1,"overlayPin":true}').settings.lanAccess,
    false,
  );
  assertEquals(
    parseSettings('{"version":1,"lanAccess":"yes"}').settings.lanAccess,
    false,
  );
  assertEquals(parseSettings("{").settings.lanAccess, false);
  const root = await Deno.makeTempDir({ prefix: "wfinfo_lan_" });
  try {
    const post = async (from: string, body: string) =>
      (await settingsRoute(
        new Request("http://localhost/settings", {
          method: "POST",
          headers: {
            accept: "application/json",
            "content-type": "application/json",
          },
          body,
        }),
        {
          appDir: root,
          remoteAddr: { transport: "tcp", hostname: from, port: 5 },
          allowRemote: true,
          errorPage: (message) => message,
        },
      )).status;
    assertEquals(await post("192.168.1.9", '{"lanAccess":true}'), 403);
    assertEquals((await readSettings(root)).settings.lanAccess, false);
    assertEquals(await post("192.168.1.9", '{"overlayPin":true}'), 200);
    assertEquals(await post("::1", '{"lanAccess":true}'), 200);
    assertEquals((await readSettings(root)).settings.lanAccess, true);
  } finally {
    await Deno.remove(root, { recursive: true });
  }
});
