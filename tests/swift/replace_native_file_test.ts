/**
 * headless/native/ReplaceNativeFile.proj, the step that puts a native binary
 * (the Swift helper, the Rust libraries) next to the runner or into a publish
 * folder. On macOS an in-place overwrite keeps the inode, and the kernel then
 * keeps the old code signature and kills the program ("Code Signature
 * Invalid"), so the step must give the destination a new file.
 */

import { assertEquals, assertTrue } from "../../dashboard/src/lib/testutil.ts";
import { macTest } from "./helper.ts";

const PROJECT = decodeURIComponent(
  new URL("../../headless/native/ReplaceNativeFile.proj", import.meta.url)
    .pathname,
);

async function replace(source: string, destination: string): Promise<void> {
  const out = await new Deno.Command("dotnet", {
    args: [
      "msbuild",
      PROJECT,
      "-nologo",
      "-v:q",
      `-p:Source=${source}`,
      `-p:Destination=${destination}`,
    ],
    stdout: "piped",
    stderr: "piped",
  }).output();
  assertTrue(out.success, new TextDecoder().decode(out.stdout));
}

const inode = async (path: string) => (await Deno.stat(path)).ino;

macTest(
  "an existing destination gets a new file, not new bytes",
  async (dir) => {
    const source = `${dir}/new build/lib.dylib`;
    const destination = `${dir}/out dir/lib.dylib`;
    await Deno.mkdir(`${dir}/new build`);
    await Deno.mkdir(`${dir}/out dir`);
    await Deno.writeTextFile(source, "new");
    // Why 0o700: not the mode of a new file, so it shows that the copy keeps the
    // mode, and others get no access (Sonar S2612). [Claude Opus 5.5, 2026-11-30]
    await Deno.chmod(source, 0o700);
    await Deno.writeTextFile(destination, "old");
    // A second name for the old file: an in-place overwrite would change it too.
    await Deno.link(destination, `${dir}/loaded-by-a-process`);
    const before = await inode(destination);

    await replace(source, destination);

    assertEquals(await Deno.readTextFile(destination), "new");
    assertTrue(await inode(destination) !== before, "same inode");
    assertEquals(await Deno.readTextFile(`${dir}/loaded-by-a-process`), "old");
    assertEquals((await Deno.stat(destination)).mode! & 0o777, 0o700);
    const left = Array.from(Deno.readDirSync(`${dir}/out dir`), (e) => e.name);
    assertEquals(left, ["lib.dylib"]);
  },
);

macTest("a missing destination is created", async (dir) => {
  await Deno.writeTextFile(`${dir}/helper`, "x");

  await replace(`${dir}/helper`, `${dir}/publish/helper`);

  assertEquals(await Deno.readTextFile(`${dir}/publish/helper`), "x");
});
