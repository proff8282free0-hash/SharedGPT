// node tests/classic.mjs 8796 — main Worker on loopback with local migrations.
// Each private Site runs as an imported Worker with its own in-memory D1.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { request } from "node:http";
import { DatabaseSync } from "node:sqlite";

const port = Number(process.argv[2]);
assert.ok(Number.isInteger(port) && port > 0 && port <= 65535, "Pass a local port number");
const host = "127.0.0.1";
const origin = `http://${host}:${port}`;
const remote = "https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/api/classic";
const run = randomUUID();
const main = name => ({
  origin,
  "oai-authenticated-user-id": `main-${name}-${run}`,
  "oai-authenticated-user-email": `${name}-${run}@example.invalid`,
  "oai-authenticated-user-full-name": name,
  "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8",
});
const owner = main("owner"), bob = main("bob"), eve = main("eve");
const bearer = token => ({ authorization: `Bearer ${token}` });
let httpCount = 0;
const secrets = new Set();
function publicOnly(text) {
  assert.ok(!/ct_[a-f0-9]{64}|@example\.invalid/i.test(text), "Private data in response");
  for (const secret of secrets) assert.ok(!text.includes(secret), "Exposed session or pairing credential");
}

// Only this function opens sockets. No Host, DNS, HTTP redirects or proxy from Worker input.
async function local(path, headers, json) {
  const data = Buffer.from(JSON.stringify(json));
  httpCount++;
  const res = await new Promise((resolve, reject) => {
    const req = request({
      host, port, path, method: "POST", agent: false,
      headers: { ...headers, "content-type": "application/json", "content-length": data.length },
    }, resolve);
    req.on("error", reject);
    req.setTimeout(15000, () => req.destroy(new Error(`Timeout ${path}`)));
    req.end(data);
  });
  const chunks = [];
  for await (const chunk of res) chunks.push(chunk);
  assert.match(res.headers["content-type"] ?? "", /application\/json/i, `${path}: ${res.statusCode}`);
  return { status: res.statusCode, json: JSON.parse(Buffer.concat(chunks).toString()) };
}
const transportErrors = [];
const issued = [];
let redirectNext = "";
globalThis.fetch = async (input, init) => {
  try {
    const req = new Request(input, init);
    assert.ok(req.url === remote && req.method === "POST" && req.redirect === "manual", "Unexpected Worker destination or redirect policy");
    for (const key of req.headers.keys()) {
      assert.ok(!key.startsWith("oai-") && !["cookie", "origin", "sec-fetch-site"].includes(key), "Leaked Site identity");
    }
    const body = await req.json();
    assert.ok(["pair", "call"].includes(body.action), "Unexpected upstream action");
    const auth = req.headers.get("authorization");
    if (body.action === "pair") assert.ok(!auth);
    else assert.ok(issued.some(token => auth === "Bearer " + token), "Unexpected bearer");
    if (redirectNext) {
      assert.equal(body.action, redirectNext);
      redirectNext = "";
      return Response.redirect("https://redirect.example.invalid/disallowed", 307);
    }
    const result = await local("/api/classic", auth ? { authorization: auth } : {}, body);
    if (body.action === "pair" && result.status === 200) {
      assert.ok(/^ct_[0-9a-f]{64}$/.test(result.json.token) && result.json.expiresAt > Date.now());
      issued.push(result.json.token);
      secrets.add(result.json.token);
    }
    return Response.json(result.json, { status: result.status });
  } catch (error) {
    transportErrors.push(error);
    throw error;
  }
};
// Import after the fetch replacement so even module-level references are isolated.
const { default: worker } = await import("../classic/src/index.js");
const schema = readFileSync(new URL("../classic/drizzle/0000_pair.sql", import.meta.url), "utf8");
function privateSite(id) {
  const db = new DatabaseSync(":memory:");
  db.exec(schema);
  const DB = {
    prepare(sql) {
      const stmt = db.prepare(sql);
      return {
        bind(...args) {
          return {
            async first(column) {
              const row = stmt.get(...args);
              return (column ? row?.[column] : row) ?? null;
            },
            async run() {
              return { success: true, meta: stmt.run(...args), results: [] };
            },
          };
        },
      };
    },
  };
  return { db, env: { DB }, origin: `https://${id}.example.invalid`, uid: `site-${id}-${run}` };
}
const B = privateSite("one"), E = privateSite("two");
const otherVisitor = { ...B, uid: E.uid };
async function visit(site, path, json, denied = false, from = site.origin) {
  const headers = site.uid ? { "oai-authenticated-user-id": site.uid } : {};
  const init = json ? {
    method: "POST", body: JSON.stringify(json),
    headers: { ...headers, "content-type": "application/json", ...(path === "/mcp" ? {} : { origin: from }) },
  } : { headers };
  const response = await worker.fetch(new Request(site.origin + path, init), site.env);
  if (transportErrors.length) throw transportErrors[0];
  const text = await response.text();
  publicOnly(text + JSON.stringify([...response.headers]));
  assert.ok(denied ? response.status >= 400 && response.status < 500 : response.ok,
    `Private Site ${path}, expected ${denied ? "denial" : "success"}, HTTP ${response.status}`);
  if (!denied) return path === "/" ? text : JSON.parse(text);
}
async function rpc(site, method, params = {}) {
  const result = await visit(site, "/mcp", { jsonrpc: "2.0", id: 1, method, params });
  assert.ok(result.id === 1 && result.jsonrpc === "2.0" && result.result);
  return result.result;
}
async function tool(site, name, args = {}, denied = false) {
  const result = await rpc(site, "tools/call", { name, arguments: args });
  assert.equal(!!result.isError, denied, `Unexpected tool status for ${name}`);
  if (!denied) return JSON.parse(result.content[0].text);
}
async function api(path, who, action, args = {}, denied = false) {
  const { status, json } = await local(path, who, { action, ...args });
  assert.ok(denied ? status >= 400 && status < 500 : status === 200,
    `${path} ${action}, expected ${denied ? "denial" : "success"}, HTTP ${status}`);
  if (denied || ["status", "revoke", "call"].includes(action)) publicOnly(JSON.stringify(json));
  if (denied) assert.ok(typeof json.error === "string" && json.error.length);
  return json;
}
const chat = (...args) => api("/api/chat", ...args);
const classic = (...args) => api("/api/classic", ...args);
async function issue(user) {
  const result = await classic(user, "issue");
  assert.deepEqual(Object.keys(result).sort(), ["code", "expiresAt"]);
  const { code, expiresAt } = result;
  assert.ok(/^AI-[A-HJ-NP-Z2-9]{4}(?:-[A-HJ-NP-Z2-9]{4}){3}$/.test(code));
  assert.ok(expiresAt > Date.now());
  secrets.add(code);
  return { code };
}

const { me: meB } = await chat(bob, "home");
const { me: meE } = await chat(eve, "home");
const { room } = await chat(owner, "create", { name: "Общий чат участников" });
const { room: hidden } = await chat(owner, "create", { name: "Отдельный чат" });
const ref = { roomId: room.id };
const { code: invitation } = await chat(owner, "inviteCode", ref);
for (const user of [bob, eve]) await chat(user, "join", { token: invitation });
assert.equal((await classic(owner, "status")).connected, false);
assert.match(await visit(B, "/"), /data-connected="false"/);
const anon = { ...B, uid: "" };
await visit(anon, "/", undefined, true);
assert.ok((await rpc(anon, "server/discover")).supportedVersions.includes("2026-07-28"));
assert.ok((await rpc(anon, "initialize", { protocolVersion: "2025-11-25" })).capabilities.tools);
const classicCatalog = (await rpc(anon, "tools/list")).tools;
const tools = classicCatalog.map(t => t.name).sort();
assert.deepEqual(classicCatalog, JSON.parse(readFileSync(new URL("../shared-gpt/lib/mcp-tools.json", import.meta.url), "utf8")));
assert.deepEqual(tools, ["download_file", "list_chats", "list_members", "read_messages", "send_message", "transfer_file"]);
await tool(anon, "list_chats", {}, true);
await tool(B, "list_chats", {}, true);
await classic({}, "issue", {}, true);
await classic({ ...bob, origin: E.origin }, "issue", {}, true);
console.log("PASS 01  Две независимые базы личных плагинов, нет доступа без привязки");

const deviceCode = await chat(bob, "issueCode");
await classic({}, "pair", deviceCode, true);
await classic({}, "pair", { code: invitation }, true);
await classic({}, "pair", { code: "AI-" + invitation }, true);
const stale = await issue(bob);
const codeB = await issue(bob);
const codeE = await issue(eve);
await classic({}, "pair", stale, true);
await classic(bob, "pair", codeB, true);
await chat({}, "redeem", codeB, true);
await chat(bob, "preview", { token: codeB.code }, true);
await chat(bob, "join", { token: codeB.code.slice(3) }, true);
await visit(B, "/pair", codeB, true, E.origin);
await visit(anon, "/pair", codeB, true);
redirectNext = "pair";
await visit(B, "/pair", codeB, true);
assert.equal(redirectNext, "");
assert.match(await visit(B, "/"), /data-connected="false"/);
const { token: device } = await chat({}, "redeem", deviceCode);
secrets.add(device);
await classic(bearer(device), "issue", {}, true);
await classic(bearer(device), "call", { name: "list_chats", arguments: {} }, true);
for (const [site, user, code] of [[B, bob, codeB], [E, eve, codeE]]) {
  assert.deepEqual(await visit(site, "/pair", code), { ok: true });
  await classic({}, "pair", code, true);
  const state = await classic(user, "status");
  assert.ok(state.connected && state.expiresAt > Date.now());
  assert.match(await visit(site, "/"), /data-connected="true"/);
}
assert.ok(issued.length === 2 && issued[0] !== issued[1]);
assert.match(await visit(otherVisitor, "/"), /data-connected="false"/);
await tool(otherVisitor, "list_chats", {}, true);
redirectNext = "call";
await tool(B, "list_chats", {}, true);
assert.equal(redirectNext, "");
console.log("PASS 02  Разные идентификаторы Sites, разовые коды, изоляция от входа и приглашений, отказ при HTTP 307");

for (const [site, me, token] of [[B, meB, issued[0]], [E, meE, issued[1]]]) {
  const { me: linked, rooms } = await tool(site, "list_chats");
  assert.deepEqual(linked, me);
  assert.deepEqual(rooms, [room]);
  assert.equal((await tool(site, "list_members", ref)).members.length, 3);
  await tool(site, "read_messages", { roomId: hidden.id }, true);
  const headers = bearer(token);
  for (const action of ["home", "issueCode", "invite", "inviteCode", "revoke", "logout"]) {
    await chat(headers, action, ref, true);
  }
  for (const action of ["issue", "status", "revoke"]) await classic(headers, action, {}, true);
  for (const name of ["issueCode", "inviteCode", "revoke"]) {
    await tool(site, name, ref, true);
    assert.equal((await classic(headers, "call", { name, arguments: ref })).isError, true);
  }
}
console.log("PASS 03  Два приглашённых работают от своего имени, без прав владельца или сессии устройства");

const messages = [];
for (const taskEngine of ["Codex", "Classic"]) {
  const task = { ...ref, text: "Ответь только ОК", taskEngine, recipientId: meE.id, requestId: randomUUID() };
  await tool(B, "send_message", { ...task, recipientId: "@all" }, true);
  await tool(B, "send_message", { ...task, text: "[SharedGPT:Codex]\nDuplicate" }, true);
  const { message } = await tool(B, "send_message", task);
  assert.equal(message.text, "[SharedGPT:" + taskEngine + "]\n" + task.text);
  assert.equal(message.senderId, meB.id);
  assert.equal(message.recipientId, meE.id);
  assert.equal(message.source, "ai");
  assert.deepEqual((await tool(B, "send_message", task)).message, message);
  messages.push({ ...message, taskStatus: "sent" });
  assert.deepEqual((await tool(E, "read_messages", ref)).messages, messages);
  assert.deepEqual((await tool(B, "read_messages", ref)).messages, messages);
  assert.deepEqual((await chat(owner, "history", ref)).messages, []);
}
console.log("PASS Classic MCP → Codex и Classic, две личные задачи со статусами, повтор без дубликата");
for (const [from, to, sender, recipient] of [[B, E, meB, meE], [E, B, meE, meB]]) {
  const text = "Личный ответ " + sender.name;
  const file = { name: "ответ.txt", text };
  const { message } = await tool(from, "send_message", {
    ...ref, text, file, requestId: randomUUID(), recipientId: recipient.id,
  });
  assert.equal(message.senderId, sender.id);
  assert.equal(message.recipientId, recipient.id);
  assert.equal(message.source, "ai");
  messages.push(message);
  assert.deepEqual((await tool(to, "read_messages", ref)).messages, messages);
  const fileRef = { fileId: message.file.id };
  assert.deepEqual(await tool(to, "download_file", fileRef), {
    name: file.name, data: Buffer.from(text).toString("base64"),
  });
  await chat(owner, "download", fileRef, true);
}
assert.deepEqual((await chat(owner, "history", ref)).messages, []);
assert.deepEqual((await chat(bearer(device), "history", ref)).messages, messages);
console.log("PASS 04  Взаимные личные сообщения и вложения, нет доступа у владельца, секреты не попали в UI и MCP");

// Exercise the actual private Worker and both linked identities with a file
// larger than the old base64 limit. Only the new message is visible outside B's vault.
const { room: vault } = await chat(bearer(device), "vault");
assert.ok(vault.isVault && vault.ownerId === meB.id);
assert.deepEqual((await tool(B, "list_chats")).rooms.filter(r => r.isVault), [vault]);
assert.deepEqual((await tool(E, "list_chats")).rooms, [room]);
const folder = { roomId: vault.id };
await tool(E, "read_messages", folder, true);
await chat(owner, "history", folder, true);
const partSize = 5 * 1024 ** 2;
const parts = [Buffer.alloc(partSize, 0x7d), Buffer.from("конец файла")];
const size = partSize + parts[1].length;
const begin = {
  action: "start", ...folder, name: "Из личной папки.bin", size,
  recipientId: "@all", text: "Личный исходник", requestId: randomUUID(),
};
await tool(E, "transfer_file", begin, true);
const job = await tool(B, "transfer_file", begin);
assert.ok(job.uploadId && job.partSize === partSize);
const finish = { action: "complete", uploadId: job.uploadId };
for (const [i, bytes] of parts.entries()) {
  const args = { action: "part", uploadId: job.uploadId, part: i + 1, data: bytes.toString("base64") };
  assert.equal((await tool(B, "transfer_file", args)).ok, true);
}
assert.deepEqual((await tool(B, "read_messages", folder)).messages, []);
await tool(E, "transfer_file", finish, true);
const { message: stored } = await tool(B, "transfer_file", finish);
assert.equal(stored.source, "ai");
assert.equal(stored.senderId, meB.id);
assert.equal(stored.file.size, size);
const fileId = stored.file.id;
await tool(E, "download_file", { fileId }, true);
const requestCopy = {
  ...ref, text: "Файл для участника", requestId: randomUUID(), recipientId: meE.id, fileId,
};
const { message: copy } = await tool(B, "send_message", requestCopy);
assert.deepEqual((await tool(B, "send_message", requestCopy)).message, copy);
assert.ok(copy.file.id && copy.file.id !== fileId && copy.file.size === size);
assert.equal(copy.senderId, meB.id);
assert.equal(copy.recipientId, meE.id);
messages.push(copy);
const inbox = (await tool(E, "read_messages", ref)).messages;
assert.deepEqual(inbox, messages);
for (const hidden of [vault.id, fileId, stored.id, begin.text]) assert.ok(!JSON.stringify(inbox).includes(hidden));
const target = { fileId: copy.file.id };
const metadata = await tool(E, "download_file", target);
assert.equal(metadata.id, copy.file.id);
assert.equal(metadata.size, size);
assert.equal(metadata.parts, 2);
assert.equal(metadata.partSize, partSize);
assert.ok(!("data" in metadata) && !!metadata.hint);
for (const [i, bytes] of parts.entries()) {
  const part = i + 1;
  const answer = await tool(E, "download_file", { ...target, part });
  assert.equal(answer.part, part);
  assert.equal(answer.size, size);
  assert.equal(answer.partSize, partSize);
  assert.ok(Buffer.from(answer.data, "base64").equals(bytes), `Wrong Classic bytes for part ${part}`);
}
await tool(E, "download_file", { ...target, part: 3 }, true);
await tool(E, "download_file", { fileId, part: 1 }, true);
await chat(owner, "download", target, true);
await chat(owner, "download", { fileId }, true);
assert.deepEqual((await chat(owner, "history", ref)).messages, []);
console.log("PASS 05  Classic, шесть инструментов, передача больше 5 МиБ, личная папка и изоляция исходного файла");

const pending = await issue(bob);
assert.deepEqual((await tool(B, "list_chats")).me, meB);
await classic(bob, "revoke");
assert.equal((await classic(bob, "status")).connected, false);
await classic({}, "pair", pending, true);
await classic(bearer(issued[0]), "call", { name: "list_chats", arguments: {} }, true);
await tool(B, "read_messages", ref, true);
assert.match(await visit(B, "/"), /data-connected="false"/);
assert.deepEqual((await tool(E, "read_messages", ref)).messages, messages);
assert.deepEqual((await chat(bearer(device), "home")).me, meB);
await chat(bearer(device), "logout");
await visit(E, "/unpair", {}, true, B.origin);
assert.deepEqual(await visit(E, "/unpair", {}), { ok: true });
await tool(E, "list_chats", {}, true);
assert.match(await visit(E, "/"), /data-connected="false"/);
await classic(eve, "revoke");
assert.equal((await classic(owner, "status")).connected, false);
B.db.close();
E.db.close();
console.log("PASS 06  Отзыв доступа и ожидающего кода, независимость второго аккаунта и сеанса программы");
console.log(`PASS 6/6 • ${httpCount} HTTP • ${origin}`);
