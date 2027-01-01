// Windows x64. Start from any directory after building shared-gpt and the bridge.
// --server-only runs all API suites without launching either native test.
// A short-lived loopback adapter avoids Wrangler's live reload and connects only to dispatchFetch.
import { Miniflare, convertV4MiniflareOptions } from "../shared-gpt/node_modules/miniflare/dist/src/index.js";
import { readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { spawn } from "node:child_process";
import { createServer } from "node:http";
import { Readable } from "node:stream";
import { pipeline } from "node:stream/promises";
import { randomUUID } from "node:crypto";

const base = fileURLToPath(new URL("../", import.meta.url));
const root = join(base, "shared-gpt", "dist", "server");
const migrations = join(base, "shared-gpt", "drizzle");
const config = JSON.parse(readFileSync(join(root, "wrangler.json"), "utf8"));
const all = readdirSync(root, { recursive: true });
const files = [config.main, ...all.filter(f => f.endsWith(".js") && f !== config.main)];
const host = "127.0.0.1";
const worker = new Miniflare(convertV4MiniflareOptions({
  cf: false, host, port: 0,
  unsafeDevRegistryPath: join(process.env.SHARED_GPT_TEST_WORK || join(base, "..", "work"), "registry-" + randomUUID()),
  compatibilityDate: config.compatibility_date,
  compatibilityFlags: config.compatibility_flags,
  d1Databases: ["DB"], r2Buckets: ["BUCKET"], modulesRoot: root,
  modules: files.map(f => ({
    type: "ESModule", path: join(root, f), contents: readFileSync(join(root, f), "utf8"),
  })),
}));
function run(cmd, args) {
  return new Promise((ok, fail) => {
    const child = spawn(cmd, args, { cwd: base, stdio: "inherit", windowsHide: true });
    child.on("error", fail);
    child.on("close", n => n === 0 ? ok() : fail(new Error(cmd + " exit " + n)));
  });
}

let port;
const server = createServer(async (req, res) => {
  let endpoint = "unknown";
  let responseStatus = null;
  try {
    const route = req.url.split("?")[0];
    const allowed = route === "/api/files" ? ["POST", "GET"].includes(req.method)
      : req.method === "POST" && ["/api/chat", "/api/messages", "/api/classic", "/api/site-tools", "/mcp"].includes(route);
    if (!allowed) {
      res.writeHead(404).end();
      return;
    }
    endpoint = route; // Only the literal, allow-listed path, never query parameters.
    const chunks = [];
    for await (const chunk of req) chunks.push(chunk);
    const headers = { ...req.headers };
    for (const key of ["connection", "host", "content-length", "transfer-encoding"]) delete headers[key];
    const response = await worker.dispatchFetch("http://" + host + ":" + port + req.url, {
      method: req.method, body: req.method === "POST" ? Buffer.concat(chunks) : undefined, headers, redirect: "manual",
    });
    responseStatus = response.status;
    const outgoing = {};
    for (const k of ["content-type", "content-length", "content-disposition", "cache-control", "x-content-type-options", "cross-origin-resource-policy"]) {
      const value = response.headers.get(k);
      if (value !== null) outgoing[k] = value;
    }
    // If the request was canceled while dispatchFetch ran, pipeline() may
    // reject before attaching its reader. Release the Worker body explicitly.
    if (res.destroyed || res.writableEnded) {
      if (response.body) await response.body.cancel();
      return;
    }
    res.writeHead(response.status, outgoing);
    if (response.body) await pipeline(Readable.fromWeb(response.body), res);
    else res.end();
  } catch (e) {
    const code = e?.code;
    console.error("Local dispatch failed", JSON.stringify({
      endpoint, code: typeof code === "string" && /^(?:ERR_[A-Z_]{1,60}|ECONNRESET|EPIPE)$/.test(code) ? code : "other",
      responseStatus, requestComplete: req.complete, headersSent: res.headersSent,
      responseDestroyed: res.destroyed, responseFinished: res.writableFinished,
      socketDestroyed: req.socket?.destroyed,
    }));
    if (!res.headersSent) res.writeHead(502).end();
    else res.destroy();
  }
});
try {
  await worker.ready;
  const db = await worker.getD1Database("DB");
  for (const file of readdirSync(migrations).filter(f => f.endsWith(".sql")).sort()) {
    const sql = readFileSync(join(migrations, file), "utf8");
    for (const part of sql.split("--> statement-breakpoint")) if (part.trim()) await db.prepare(part.trim()).run();
    console.log("Applied", file);
  }
  await new Promise((ok, fail) => { server.on("error", fail); server.listen(0, host, ok); });
  port = String(server.address().port);
  const full = process.argv.includes("--full");
  const filesOnly = process.argv.includes("--files-only");
  await run(process.execPath, ["tests/files.mjs", port, ...(full ? ["--full"] : [])]);
  if (!filesOnly) {
    for (const suite of ["loopback", "classic", "site-tools", "room-settings", "web-images", "message-actions", "task-status"]) {
      await run(process.execPath, ["tests/" + suite + ".mjs", port]);
    }
    if (!process.argv.includes("--server-only")) {
      await run("cmd.exe", ["/d", "/c", "bridge\\test.cmd", port]);
      await run("pwsh.exe", ["-NoProfile", "-File", "desktop/test.ps1", port]);
    }
  }
} finally {
  // A canceled parallel download can leave a local adapter connection open
  // after the client exits. Only tear down sockets of this isolated test server.
  server.close();
  server.closeAllConnections();
  await worker.dispose();
  console.log("Closed local HTTP adapter and Worker.");
}
