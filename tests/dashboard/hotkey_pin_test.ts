/**
 * Which scans the dashboard hands to the process that pins them. If this fails,
 * a scan from the website pins the overlay, or a hotkey scan does not.
 * The scan command is a stand-in: no runner, no plugin.
 * [Claude Sonnet 5.5, 2026-11-30]
 */

import { assertEquals } from "../../dashboard/src/lib/testutil.ts";
import { resolveAppDir } from "../../dashboard/src/lib/fsdata.ts";
import { guardNotRealAppDir } from "./settings_testutil.ts";

/** Scans write the record in `next`; `--pin-hold` collects its input. */
const STAND_IN = `
case "$*" in
  *--pin-hold*)
    echo start >> "$ROOT/held"
    while IFS= read -r line; do
      echo "$line" >> "$ROOT/held"
      [ -f "$ROOT/one-line" ] && break
    done
    echo end >> "$ROOT/held" ;;
  *)
    now=$(date -u +%Y-%m-%dT%H:%M:%S.999Z)
    sed "s/NOW/$now/" "$ROOT/next" > "$APP/scans/latest.json" ;;
esac
`;

const record = (more: Record<string, unknown> = {}) =>
  JSON.stringify({
    Version: 1,
    StartedAt: "NOW",
    ScanId: "scan-1",
    Trigger: "manual",
    Choices: [{ Index: 1, Part: "Forma Blueprint" }],
    ...more,
  });

Deno.test({
  name: "POST /scan/run hands only a hotkey scan with names to the pin holder",
  ignore: Deno.build.os === "windows",
  async fn(t) {
    const root = await Deno.makeTempDir({ prefix: "wfinfo_hotkey_pin_" });
    const names = [
      "HOME",
      "WFINFO_DATA_DIR",
      "WFINFO_SCAN_CMD",
      "WFINFO_MAC_HELPER",
    ];
    const saved = new Map(names.map((name) => [name, Deno.env.get(name)]));
    const appDir = resolveAppDir({ WFINFO_DATA_DIR: root, HOME: root });
    guardNotRealAppDir(appDir);
    try {
      await Deno.mkdir(`${appDir}/scans`, { recursive: true });
      await Deno.writeTextFile(`${root}/scan.sh`, STAND_IN);
      Deno.env.set("HOME", root);
      Deno.env.set("WFINFO_DATA_DIR", root);
      Deno.env.set("WFINFO_MAC_HELPER", `${root}/no-helper`);
      Deno.env.set(
        "WFINFO_SCAN_CMD",
        // A JSON array: the dashboard starts no shell of its own. [Claude Opus 5.5, 2026-11-30]
        JSON.stringify([
          "env",
          `ROOT=${root}`,
          `APP=${appDir}`,
          "sh",
          `${root}/scan.sh`,
        ]),
      );
      const { handler, pinHolder } = await import(
        "../../dashboard/src/main.ts"
      );

      const settings = (overlayPin: boolean) =>
        Deno.writeTextFile(
          `${appDir}/wfinfo-ext-settings.json`,
          JSON.stringify({ version: 1, overlayPin }),
        );
      /** One scan, then what the holders got since the last call. */
      const scan = async (
        headers: Record<string, string>,
        next = record(),
        status = 200,
      ): Promise<string> => {
        await Deno.writeTextFile(`${root}/next`, next);
        const answer = await handler(
          new Request("http://localhost/scan/run", {
            method: "POST",
            headers: { accept: "application/json", ...headers },
          }),
        );
        await answer.body?.cancel();
        assertEquals(answer.status, status);
        await pinHolder.close();
        const held = await Deno.readTextFile(`${root}/held`).catch(() => "");
        await Deno.remove(`${root}/held`).catch(() => {});
        return held;
      };
      const hotkey = { "x-wfinfo-trigger": "hotkey" };
      await settings(true);

      await t.step("a hotkey scan with names", async () => {
        assertEquals(await scan(hotkey), "start\nscan-1\nend\n");
      });
      await t.step("an unmarked scan is the website's", async () => {
        assertEquals(await scan({}), "");
        assertEquals(await scan({ "x-wfinfo-trigger": "page" }), "");
      });
      await t.step("nothing found", async () => {
        assertEquals(await scan(hotkey, record({ Choices: [] })), "");
        // The runner keeps the earlier record with names then.
        assertEquals(
          await scan(
            hotkey,
            record({ StartedAt: "2026-01-01T00:00:00.000Z", Stale: true }),
          ),
          "",
        );
        assertEquals(await scan(hotkey, record({ Trigger: "watch" })), "");
      });
      await t.step("the guards stay for a marked request", async () => {
        const origin = { ...hotkey, origin: "http://evil.test" };
        assertEquals(await scan(origin, record(), 403), "");
        const host = { ...hotkey, host: "evil.test" };
        assertEquals(await scan(host, record(), 403), "");
      });
      await t.step("the pin setting off", async () => {
        await settings(false);
        assertEquals(await scan(hotkey), "");
        await settings(true);
      });
      await t.step("one holder serves two scans", async () => {
        await Deno.writeTextFile(`${root}/next`, record());
        for (let press = 0; press < 2; press++) {
          const answer = await handler(
            new Request("http://localhost/scan/run", {
              method: "POST",
              headers: { accept: "application/json", ...hotkey },
            }),
          );
          await answer.body?.cancel();
        }
        await pinHolder.close();
        assertEquals(
          await Deno.readTextFile(`${root}/held`),
          "start\nscan-1\nscan-1\nend\n",
        );
        await Deno.remove(`${root}/held`);
      });
      await t.step("a holder that ended is started again", async () => {
        await Deno.writeTextFile(`${root}/one-line`, "");
        await pinHolder.send("first");
        await pinHolder.exited();
        await pinHolder.send("second");
        await pinHolder.close();
        assertEquals(
          await Deno.readTextFile(`${root}/held`),
          "start\nfirst\nend\nstart\nsecond\nend\n",
        );
      });
    } finally {
      for (const [name, value] of saved) {
        if (value === undefined) Deno.env.delete(name);
        else Deno.env.set(name, value);
      }
      await Deno.remove(root, { recursive: true });
    }
  },
});
