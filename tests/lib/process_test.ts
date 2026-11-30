import {
  assertStringIncludes,
  assertTrue,
} from "../../dashboard/src/lib/testutil.ts";
import { runLimited } from "./process.ts";

async function failure(body: Promise<void>): Promise<string> {
  try {
    await body;
  } catch (error) {
    return (error as Error).message;
  }
  throw new Error("expected a failure");
}

const deno = Deno.execPath();

Deno.test("a command inside its limit succeeds", async () => {
  await runLimited(deno, ["eval", "0"], { limitMs: 60_000 });
});

Deno.test("a failing command is reported with its exit code", async () => {
  const message = await failure(runLimited(deno, ["eval", "Deno.exit(3)"]));
  assertStringIncludes(message, "exited with 3");
});

Deno.test("no time left means the command is not started", async () => {
  const message = await failure(
    runLimited(deno, ["eval", "0"], { limitMs: 0 }),
  );
  assertStringIncludes(message, "no time left");
});

Deno.test("a command past its limit is named and its children stop too", async () => {
  const dir = await Deno.makeTempDir({ prefix: "wfinfo_limit_" });
  const beat = `${dir}/beat`.replaceAll("\\", "/");
  try {
    // The command starts a child that writes a file again and again, then
    // both would run for a minute.
    const child = `setInterval(() => Deno.writeTextFileSync(` +
      `${JSON.stringify(beat)}, String(Date.now())), 50);`;
    const parent = `new Deno.Command(Deno.execPath(), { args: ["eval", ` +
      `${JSON.stringify(child)}] }).spawn(); ` +
      `await new Promise((r) => setTimeout(r, 60000));`;
    const started = Date.now();

    const message = await failure(
      runLimited(deno, ["eval", parent], { limitMs: 3000 }),
    );

    assertStringIncludes(message, "TIME LIMIT: stopped after 3 s");
    assertStringIncludes(message, "eval");
    assertTrue(Date.now() - started < 30_000, "did not wait for the command");
    if (Deno.build.os !== "windows") {
      await new Promise((r) => setTimeout(r, 300));
      const last = await Deno.readTextFile(beat);
      await new Promise((r) => setTimeout(r, 500));
      assertTrue(await Deno.readTextFile(beat) === last, "the child stopped");
    }
  } finally {
    await Deno.remove(dir, { recursive: true });
  }
});
