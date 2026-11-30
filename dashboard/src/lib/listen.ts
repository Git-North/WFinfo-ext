/**
 * Where the dashboard listens. By default this computer only; the lanAccess
 * switch opens it to the local network. Why two servers: "localhost" can mean
 * 127.0.0.1 or ::1 (Steam's overlay browser picks one), and Deno binds one
 * address per server. [Claude Sonnet 5.5, 2026-11-30]
 */

export function listenAddresses(lanAccess: boolean): string[] {
  return [lanAccess ? "0.0.0.0" : "127.0.0.1", "::1"];
}

/** This machine's own addresses and host name, as a URL's hostname writes them. */
export function ownHostNames(): string[] {
  const names = Deno.networkInterfaces().map((i) =>
    i.family === "IPv6" ? `[${i.address.toLowerCase()}]` : i.address
  );
  const host = Deno.hostname().toLowerCase();
  const short = host.replace(/\.local$/, "");
  return [...names, host, short, `${short}.local`];
}

/**
 * Serve `handler` on every address. A taken port throws (a half-open dashboard
 * could send "localhost" to another program); a machine without IPv6 skips ::1.
 */
export function serveOn(
  port: number,
  addresses: readonly string[],
  handler: Deno.ServeHandler<Deno.NetAddr>,
  onListen?: (address: Deno.NetAddr) => void,
): Deno.HttpServer<Deno.NetAddr>[] {
  const servers: Deno.HttpServer<Deno.NetAddr>[] = [];
  for (const hostname of addresses) {
    try {
      const server = Deno.serve(
        {
          // The port the first server got, so that port 0 works too.
          port: servers[0]?.addr.port ?? port,
          hostname,
          onListen: onListen ?? undefined,
        },
        handler,
      );
      servers.push(server);
    } catch (err) {
      if (hostname !== "::1" || err instanceof Deno.errors.AddrInUse) {
        for (const server of servers) server.shutdown();
        throw err;
      }
      console.error(`note: not listening on ::1 (${(err as Error).message})`);
    }
  }
  return servers;
}
