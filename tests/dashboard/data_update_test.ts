/**
 * The dashboard's data update: the reload button, its guards, and what the
 * page shows. main.ts reads the environment at import, so it is set first; a
 * stand-in takes the place of dotnet or nix. If this fails, the button starts
 * the wrong thing, another host can start it, or a failure shows no code.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import {
  assertEquals,
  assertStringIncludes,
  assertTrue,
} from "../../dashboard/src/lib/testutil.ts";
import { resolveAppDir } from "../../dashboard/src/lib/fsdata.ts";

const from = (hostname: string): Deno.ServeHandlerInfo => ({
  remoteAddr: { transport: "tcp", hostname, port: 5 },
  completed: Promise.resolve(),
});

Deno.test({
  name: "Reload data runs a forced update and shows the date or the code",
  // The stand-in is an `sh` script.
  ignore: Deno.build.os === "windows",
  fn: async () => {
    const root = await Deno.makeTempDir({ prefix: "wfinfo_update_" });
    const saved = new Map(
      ["HOME", "WFINFO_DATA_DIR", "WFINFO_SCAN_CMD", "PATH"].map(
        (name) => [name, Deno.env.get(name)],
      ),
    );
    try {
      const appDir = resolveAppDir({ HOME: root, WFINFO_DATA_DIR: root });
      await Deno.mkdir(appDir, { recursive: true });
      const program = Deno.build.os === "darwin" ? "dotnet" : "nix";
      await Deno.writeTextFile(
        `${root}/${program}`,
        [
          "#!/bin/sh",
          `echo "$*" >> '${root}/runs'`,
          `if [ -f '${root}/down' ]; then`,
          `  echo 'WARNING NET-003 Drought: Data update failed'; exit 2`,
          "fi",
          `echo '{"timestamp":"2026-11-29T18:30:00Z"}' > '${appDir}/market_data.json'`,
          "",
        ].join("\n"),
      );
      await Deno.chmod(`${root}/${program}`, 0o755);
      Deno.env.set("HOME", root);
      Deno.env.set("WFINFO_DATA_DIR", root);
      Deno.env.delete("WFINFO_SCAN_CMD");
      Deno.env.set("PATH", `${root}:${saved.get("PATH")}`);
      const { handler } = await import("../../dashboard/src/main.ts");

      const page = async () =>
        await (await handler(new Request("http://localhost/wfmarket"))).text();
      const reload = (
        headers: Record<string, string> = {},
        client = "127.0.0.1",
      ) =>
        handler(
          new Request("http://localhost/data/reload", {
            method: "POST",
            headers,
          }),
          from(client),
        );
      const runs = () => Deno.readTextFile(`${root}/runs`).catch(() => "");

      // Importing the server starts nothing, and the guards start nothing.
      assertStringIncludes(await page(), "date of the item data is unknown");
      assertStringIncludes(await page(), 'action="/data/reload"');
      const get = await handler(new Request("http://localhost/data/reload"));
      assertEquals(get.status, 405);
      const refusals = [
        reload({ origin: "http://evil.example", host: "localhost" }),
        reload({}, "192.168.1.50"),
        reload({ host: "evil.example" }),
      ];
      for (const refusal of refusals) {
        const answer = await refusal;
        assertEquals(answer.status, 403);
        assertEquals((await answer.json()).code, "HTTP-403");
      }
      assertEquals(await runs(), "");

      const done = await reload();
      assertEquals(done.status, 303);
      assertEquals(done.headers.get("location"), "/wfmarket");
      assertTrue((await runs()).trim().endsWith("--update-data --force"));
      const fresh = await page();
      assertStringIncludes(fresh, "Item data from ");
      assertStringIncludes(fresh, "2026");
      assertTrue(!fresh.includes("NET-003"), "no code after a success");

      await Deno.writeTextFile(`${root}/down`, "");
      const failed = await reload({ accept: "application/json" });
      assertEquals(failed.status, 502);
      assertEquals(await failed.json(), { ok: false, code: "NET-003" });
      const after = await page();
      assertStringIncludes(after, "NET-003");
      assertStringIncludes(after, "Item data from ");

      // Two at once: the second is refused, never queued.
      await Deno.remove(`${root}/down`);
      const first = reload({ accept: "application/json" });
      const second = await reload({ accept: "application/json" });
      assertEquals(second.status, 409);
      await second.body?.cancel();
      assertEquals((await first).status, 200);
      await (await first).body?.cancel();
      assertTrue(!(await page()).includes("NET-003"), "a success clears it");
    } finally {
      for (const [name, value] of saved) {
        if (value === undefined) Deno.env.delete(name);
        else Deno.env.set(name, value);
      }
      await Deno.remove(root, { recursive: true });
    }
  },
});
