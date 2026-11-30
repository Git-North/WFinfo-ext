import { assertEquals, assertStringIncludes } from "./testutil.ts";
import {
  defaultScanCommand,
  defaultUpdateCommand,
  macHelperPath,
  parseScanCommand,
} from "./platform.ts";

const DLL = "/repo/headless/bin/Debug/net9.0/WFInfo.Headless.dll";

// The defaults are a program and arguments: if these fail, the Scan button
// starts something else. [Claude Sonnet 5.5, 2026-11-30]
const SCAN = ["--scan", "--no-notify"];

Deno.test("macOS runs the prebuilt runner DLL when it exists", () => {
  assertEquals(
    defaultScanCommand({
      os: "darwin",
      scanRoot: "/repo",
      flakeRoot: "/repo",
      isFile: (path) => path === DLL,
    }),
    { program: "dotnet", args: [DLL, ...SCAN] },
  );
});

Deno.test("macOS builds the runner with dotnet run when no DLL exists", () => {
  assertEquals(
    defaultScanCommand({
      os: "darwin",
      scanRoot: "/it's a",
      flakeRoot: "/it's a",
      isFile: () => false,
    }),
    {
      program: "dotnet",
      args: ["run", "--project", "/it's a/headless", "--", ...SCAN],
    },
    "a path with a space and a quote stays one argument",
  );
});

Deno.test("Linux keeps the flake's scan app as the default", () => {
  const input = {
    os: "linux",
    scanRoot: "/home/u/WFinfo-ext",
    flakeRoot: "/home/u/WFinfo-ext",
    isFile: () => true,
  };
  assertEquals(defaultScanCommand(input), {
    program: "nix",
    args: ["run", "/home/u/WFinfo-ext#scan", "--", "--no-notify"],
    env: { WFINFO_SCAN_ROOT: "/home/u/WFinfo-ext" },
  });
  assertEquals(
    defaultScanCommand({
      ...input,
      scanRoot: undefined,
      flakeRoot: "/nix/store/x",
    }),
    { program: "nix", args: ["run", "/nix/store/x#scan", "--", "--no-notify"] },
    "without a checkout there is no WFINFO_SCAN_ROOT",
  );
});

Deno.test("the update command is the default runner with --update-data", () => {
  // If this fails, the start update runs a scan, or another program that needs
  // its own permission. [Claude Sonnet 5.5, 2026-11-30]
  const root = { scanRoot: "/repo", flakeRoot: "/repo" };
  const mac = { os: "darwin", ...root };
  assertEquals(defaultUpdateCommand({ ...mac, isFile: () => true }), {
    program: "dotnet",
    args: [DLL, "--update-data"],
  });
  assertEquals(defaultUpdateCommand({ ...mac, isFile: () => false }).args, [
    "run",
    "--project",
    "/repo/headless",
    "--",
    "--update-data",
  ]);
  assertEquals(
    defaultUpdateCommand({ os: "linux", ...root, isFile: () => true }),
    {
      program: "nix",
      args: ["run", "/repo#scan", "--", "--update-data"],
      env: { WFINFO_SCAN_ROOT: "/repo" },
    },
  );
});

Deno.test("WFINFO_SCAN_CMD is a JSON array: the program and its arguments", () => {
  // If this fails, a custom scan command starts the wrong program.
  // [Claude Sonnet 5.5, 2026-11-30]
  assertEquals(parseScanCommand(""), null);
  assertEquals(parseScanCommand("  "), null);
  assertEquals(parseScanCommand('["/a b/scan"]'), {
    program: "/a b/scan",
    args: [],
  });
  assertEquals(parseScanCommand(' ["sh","-c","echo x"] '), {
    program: "sh",
    args: ["-c", "echo x"],
  });
});

Deno.test("a shell line or another JSON value is refused with the fix", () => {
  // If this fails, an old shell line is started as a program name, or the
  // message no longer says what to write. [Claude Sonnet 5.5, 2026-11-30]
  const bad = [
    "dotnet run --project headless",
    '"dotnet"',
    "{}",
    "[]",
    '[""]',
    '["dotnet",1]',
    "[1]",
  ];
  for (const text of bad) {
    let message = "";
    try {
      parseScanCommand(text);
    } catch (err) {
      message = (err as Error).message;
    }
    assertStringIncludes(message, '["sh","-c"', text);
  }
});

Deno.test("the helper path is WFINFO_MAC_HELPER, else the headless build output", () => {
  assertEquals(
    macHelperPath({}, "/repo"),
    "/repo/headless/bin/Debug/net9.0/wfinfo-mac",
  );
  assertEquals(
    macHelperPath({ WFINFO_MAC_HELPER: "/opt/wfinfo-mac" }, "/repo"),
    "/opt/wfinfo-mac",
  );
  assertEquals(
    macHelperPath({ WFINFO_MAC_HELPER: "  " }, "/repo"),
    "/repo/headless/bin/Debug/net9.0/wfinfo-mac",
  );
});
