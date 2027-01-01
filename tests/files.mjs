// node tests/files.mjs 8796 [--full]
// Run only with an isolated, migrated Worker. The full case uses local R2 space.
// Only the small concurrency fixture buffers several parts. --full streams one part at a time.
import assert from "node:assert/strict";
import { createCipheriv, createHash, randomUUID } from "node:crypto";
import { Agent, request } from "node:http";
import { setTimeout as delay } from "node:timers/promises";

const port = Number(process.argv[2]);
const full = process.argv[3] === "--full";
assert.ok(Number.isInteger(port) && port > 0 && port <= 65535, "Pass a local port number");
assert.equal(process.argv.length, full ? 4 : 3, "Usage: node tests/files.mjs PORT [--full]");
const host = "127.0.0.1";
const origin = `http://${host}:${port}`;
const partSize = 5 * 1024 ** 2;
const limit = 4 * 1024 ** 3;
const run = randomUUID();
const startedAt = performance.now();
const seconds = start => ((performance.now() - start) / 1000).toFixed(2);
const web = name => ({
  origin,
  "oai-authenticated-user-id": `${name}-${run}`,
  "oai-authenticated-user-email": `${name}-${run}@example.invalid`,
  "oai-authenticated-user-full-name": name,
  "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8",
});
const owner = web("owner"), bob = web("bob"), eve = web("eve"), outsider = web("outsider");
const anon = {};
const localConnections = new Agent({ keepAlive: true, maxSockets: 3, maxFreeSockets: 1 });
let requests = 0;
let retries = 0;

// Only part transfers are retried. The same bytes, part index, upload handle
// and JSON-RPC ID are reused. Protocol or integrity failures remain fatal.
async function retryPart(label, fn) {
  for (let attempt = 1; ; attempt++) {
    try { return await fn(); }
    catch (error) {
      if (attempt === 4 || !["ECONNRESET", "EPIPE", "ETIMEDOUT", "ECONNABORTED",
        "ERR_STREAM_PREMATURE_CLOSE", "LOCAL_GATEWAY"].includes(error.code)) throw error;
      console.warn(`${label}: ${error.code}, retry ${attempt}/3`);
      retries++;
      await delay(500 * 2 ** (attempt - 1));
    }
  }
}

// No URLs supplied by a user, redirects, cookies, proxies or non-loopback hosts.
async function local(user, path, body) {
  const headers = { ...user };
  let data;
  if (body !== undefined) {
    const binary = Buffer.isBuffer(body);
    data = binary ? body : Buffer.from(JSON.stringify(body));
    headers["content-type"] = binary ? "application/octet-stream" : "application/json";
    headers["content-length"] = data.length;
  }
  requests++;
  const response = await new Promise((resolve, reject) => {
    const req = request({ host, port, path, headers, method: data ? "POST" : "GET", agent: localConnections }, resolve);
    req.on("error", reject);
    req.setTimeout(180000, () => req.destroy(Object.assign(new Error("Local request timeout"), { code: "ETIMEDOUT" })));
    req.end(data);
  });
  if ([502, 504].includes(response.statusCode)) {
    response.resume();
    throw Object.assign(new Error(`Local adapter HTTP ${response.statusCode}`), { code: "LOCAL_GATEWAY" });
  }
  return response;
}
async function json(user, path, body, expected = false) {
  const response = await local(user, path, body);
  const status = response.statusCode;
  const index = new URLSearchParams(path.split("?")[1]).get("part");
  const label = `${path.split("?")[0]} ${body?.action ?? (body ? "POST" : "GET")}${index ? " #" + index : ""} HTTP ${status}`;
  const chunks = [];
  let size = 0;
  for await (const chunk of response) {
    size += chunk.length;
    assert.ok(size <= 8 * 1024 * 1024, `Unexpectedly large JSON response: ${label}`);
    chunks.push(chunk);
  }
  assert.match(response.headers["content-type"] ?? "", /application\/json/i, label);
  const value = JSON.parse(Buffer.concat(chunks).toString());
  // Only deliberate races accept more than one HTTP status.
  if (Array.isArray(expected)) assert.ok(expected.includes(status), label);
  else if (expected === true) assert.ok(status >= 400 && status < 500, `Expected denial: ${label}`);
  else assert.equal(status, expected || 200, `${label}: ${value.error ?? ""}`);
  if (status !== 200) assert.ok(typeof value.error === "string" && value.error.length > 0, label);
  return value;
}
const chat = (u, action, args = {}, denied) => json(u, "/api/chat", { action, ...args }, denied);
const action = (u, action, args, denied) => json(u, "/api/files", { action, ...args }, denied);
const start = (u, args, denied) => action(u, "start", args, denied);
const complete = (u, uploadId, denied) => action(u, "complete", { uploadId }, denied);
const abort = (u, uploadId, denied) => action(u, "abort", { uploadId }, denied);
const part = (u, uploadId, number, bytes, denied) => json(u,
  "/api/files?" + new URLSearchParams({ uploadId, part: number }), bytes, denied);
const pathFor = (fileId, number) => "/api/files?" + new URLSearchParams({
  fileId, ...(number === undefined ? {} : { part: number }),
});
const deniedGet = (u, id, n) => json(u, pathFor(id, n), undefined, true);
async function tool(user, name, args, denied = false) {
  const body = { jsonrpc: "2.0", id: randomUUID(), method: "tools/call", params: { name, arguments: args } };
  const label = `${name} ${args.action ?? ""} ${args.part ?? ""}`;
  const send = () => json(user, "/mcp", body);
  const byPart = name === "transfer_file" && args.action === "part" || name === "download_file" && args.part;
  const value = byPart && !denied ? await retryPart(label, send) : await send();
  assert.equal(value.id, body.id);
  assert.equal(value.jsonrpc, "2.0");
  assert.ok(value.result, label);
  const { isError, content } = value.result;
  assert.equal(Boolean(isError), denied, denied ? `${label}: expected denial` : `${label}: ${content[0].text.slice(0, 100)}`);
  if (!denied) return JSON.parse(content[0].text);
}
const sendAI = (u, args, denied) => tool(u, "transfer_file", args, denied);
async function desktop(user) {
  const { code } = await chat(user, "issueCode");
  const { token } = await chat(anon, "redeem", { code });
  return { authorization: `Bearer ${token}` };
}

// Deterministic, incompressible test data, identical between runs. Independent
// counters keep every part distinct even above 2 GiB and allow random access.
const zeros = Buffer.alloc(partSize);
const key = createHash("sha256").update("SharedGPT file test 1.2").digest();
function bytesAt(size, number) {
  const length = Math.min(partSize, size - (number - 1) * partSize);
  assert.ok(length > 0);
  const iv = Buffer.alloc(16);
  iv.writeUInt32BE(number);
  return createCipheriv("aes-256-ctr", key, iv).update(zeros.subarray(0, length));
}
async function download(user, file, expected, number, hash) {
  const stream = await local(user, pathFor(file.id, number));
  assert.equal(stream.statusCode, 200, `GET ${number ?? "stream"}`);
  assert.match(stream.headers["content-type"] ?? "", /^application\/octet-stream\b/i);
  const disposition = stream.headers["content-disposition"] ?? "";
  const filename = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
  assert.ok(filename, "Expected a UTF-8 download name");
  assert.equal(decodeURIComponent(filename[1]), file.name);
  if (stream.headers["content-length"]) assert.equal(Number(stream.headers["content-length"]), expected.length);
  let offset = 0;
  const verified = [];
  for await (const chunk of stream) {
    assert.ok(chunk.equals(expected.subarray(offset, offset + chunk.length)),
      `Data mismatch in ${number ?? "stream"} at byte ${offset}`);
    if (hash) verified.push(chunk);
    offset += chunk.length;
  }
  assert.equal(offset, expected.length, `Truncated data in ${number ?? "stream"}`);
  // Hash exactly once even if a partial response was interrupted and retried.
  for (const chunk of verified) hash.update(chunk);
}

const from = await desktop(bob), to = await desktop(eve);
const { me: sender } = await chat(from, "home");
const { me: recipient } = await chat(to, "home");
const { me: stranger } = await chat(outsider, "home");
const { room } = await chat(owner, "create", { name: "Файлы 1.2" });
const roomId = room.id;
const { code } = await chat(owner, "inviteCode", { roomId });
for (const user of [from, eve]) await chat(user, "join", { token: code });
const history = async u => (await chat(u, "history", { roomId })).messages;
const draft = (size, recipientId = recipient.id) => ({
  roomId, recipientId, requestId: randomUUID(), text: "Вложение", name: "Данные проверки.bin", size,
});
const wrongOrigin = { ...bob, origin: "https://example.invalid" };
const invalid = draft(1024);
for (const user of [anon, wrongOrigin, outsider]) await start(user, invalid, true);
for (const size of [-1, 0, 0.5, limit + 1]) await start(from, draft(size), true);
for (const attrs of [{ name: "../test.bin" }, { recipientId: stranger.id }, { recipientId: sender.id }]) {
  await start(from, { ...draft(1024), ...attrs }, true);
}
assert.deepEqual(await history(from), []);
console.log("PASS 01  Вход, получатель, имя, границы размеров и отказ при 4 ГиБ + 1 байт");

const small = draft(1024, null);
const smallBytes = bytesAt(small.size, 1);
const { uploadId: cancelled } = await start(bob, small);
assert.ok(cancelled);
await part(from, cancelled, 1, smallBytes);
await abort(owner, cancelled, true);
assert.equal((await abort(from, cancelled)).ok, true);
await part(from, cancelled, 1, smallBytes, true);
await complete(bob, cancelled, true);
assert.deepEqual(await history(eve), []);
const { uploadId: fresh } = await start(from, small);
assert.ok(fresh && fresh !== cancelled);
await part(bob, fresh, 1, smallBytes);
const { message: shared } = await complete(from, fresh);
assert.equal(shared.recipientId, null);
assert.equal(shared.file.size, small.size);
assert.equal(shared.file.name, small.name);
await download(owner, shared.file, smallBytes);
await download(to, shared.file, smallBytes, 1);
await deniedGet(outsider, shared.file.id);
assert.deepEqual(await chat(eve, "download", { fileId: shared.file.id }), {
  name: small.name, data: smallBytes.toString("base64"),
});
const legacy = { name: "Архив.txt", data: Buffer.from("Старое вложение").toString("base64") };
const { message: old } = await chat(from, "send", {
  roomId, recipientId: recipient.id, text: "", requestId: randomUUID(), file: legacy,
});
await download(eve, old.file, Buffer.from(legacy.data, "base64"));
await download(to, old.file, Buffer.from(legacy.data, "base64"), 1);
await deniedGet(owner, old.file.id);
await deniedGet(owner, old.file.id, 1);
assert.deepEqual(await chat(to, "download", { fileId: old.file.id }), legacy);
console.log("PASS 02  Отмена, перезапуск, общий файл и совместимость со старой передачей");

async function parallelTransfer() {
  const size = 6 * partSize + 113;
  const input = draft(size);
  const count = Math.ceil(size / partSize);
  const started = performance.now();
  const tail = bytesAt(size, count);
  // Abort concurrently with two different part numbers. Neither a late write nor
  // a late completion can resurrect this upload or occupy its requestId.
  const first = await start(from, input);
  assert.ok(first.uploadId);
  assert.equal(first.parallelParts, 6);
  const [, , cancelled] = await Promise.all([
    part(from, first.uploadId, 1, bytesAt(size, 1), [200, 404, 409]),
    part(from, first.uploadId, count, tail, [200, 404, 409]),
    abort(from, first.uploadId),
  ]);
  assert.equal(cancelled.ok, true);
  await complete(from, first.uploadId, 404);
  await part(from, first.uploadId, count, tail, 404);
  assert.deepEqual(await history(to), [shared, old]);

  const job = await start(from, input);
  const { uploadId } = job;
  assert.ok(uploadId && uploadId !== first.uploadId);
  assert.equal(job.partSize, partSize);
  assert.equal(job.parallelParts, 6);
  let message;
  try {
    const replay = await start(bob, input);
    assert.equal(replay.uploadId, uploadId);
    assert.equal(replay.partSize, partSize);
    assert.equal(replay.parallelParts, 6);
    await start(from, { ...input, name: "Другое имя.bin" }, true);
    for (const user of [anon, owner, to, outsider, wrongOrigin]) {
      await abort(user, uploadId, true);
      await complete(user, uploadId, true);
      await part(user, uploadId, count, tail, true);
    }
    await part(from, uploadId, 0, smallBytes, true);
    await part(from, uploadId, count + 1, smallBytes, true);
    await part(from, uploadId, 1, smallBytes, true);
    await part(from, uploadId, count, smallBytes, true);

    // The short tail arrives first. One duplicate may race the lock, but a
    // settled replay must match the stored digest even after a conflict.
    const same = await Promise.all([from, bob].map(user => part(user, uploadId, count, tail, [200, 409])));
    assert.ok(same.some(result => result.ok === true));
    const changed = Buffer.from(tail);
    changed[0] ^= 1;
    await part(from, uploadId, count, changed, 409);
    assert.equal((await part(bob, uploadId, count, tail)).ok, true);
    await complete(from, uploadId, 409);
    assert.deepEqual(await history(to), [shared, old]);

    await Promise.all([6, 3, 4, 1, 5, 2].map(async n => {
      const data = bytesAt(size, n);
      const ack = await retryPart(`POST ${n}`, () => part(from, uploadId, n, data));
      assert.equal(ack.ok, true, `POST part ${n}`);
    }));
    await complete(owner, uploadId, true);
    await complete(to, uploadId, true);
    assert.deepEqual(await history(to), [shared, old]);
    ({ message } = await complete(from, uploadId));
  } catch (error) {
    await abort(from, uploadId).catch(() => {});
    throw error;
  }
  const received = performance.now();
  console.log(`POST ${count}/${count} • ${size} bytes • ${seconds(started)} s`);
  assert.ok(message);
  assert.equal(message.file.size, size);
  assert.equal(message.file.name, input.name);
  assert.equal(message.text, input.text);
  assert.equal(message.senderId, sender.id);
  assert.equal(message.recipientId, recipient.id);
  assert.deepEqual((await complete(bob, uploadId)).message, message);
  assert.deepEqual((await start(from, input)).message, message);
  const { file } = message;
  for (const user of [anon, owner, outsider]) {
    await deniedGet(user, file.id, 1);
    await deniedGet(user, file.id);
  }
  await deniedGet(eve, file.id, 0);
  await deniedGet(to, file.id, count + 1);
  await chat(from, "download", { fileId: file.id }, 413);
  await chat(owner, "download", { fileId: file.id }, true);
  await Promise.all([2, 3, 5, 6, 4, 1].map(n => retryPart(`GET ${n}`, () => download(to, file, bytesAt(size, n), n))));
  await download(bob, file, tail, count);
  const bytes = Buffer.concat(Array.from({ length: count }, (_, i) => bytesAt(size, i + 1)));
  const digest = createHash("sha256").update(bytes).digest("hex");
  const actual = createHash("sha256");
  await download(eve, file, bytes, undefined, actual);
  assert.equal(actual.digest("hex"), digest);
  console.log(`GET ${count}/${count} • ${size} bytes • ${seconds(received)} s • SHA256 ${digest}`);
  assert.deepEqual(await history(owner), [shared]);
  return message;
}
const medium = await parallelTransfer();
const visible = [shared, old, medium];
assert.deepEqual(await history(to), visible);
assert.deepEqual(await history(bob), visible);
console.log("PASS 03  Шесть параллельных частей, отмена, повторы, конфликт SHA, порядок, приватность и поток");

// Device transports have the same AI authority, isolated from ordinary sends.
const deviceAI = (user, transfer, denied) => chat(user, "assistantTransfer", { transfer }, denied);
const aiPart = (user, uploadId, bytes, denied) => json(user,
  "/api/files?" + new URLSearchParams({ uploadId, part: 1, assistant: 1 }), bytes, denied);
const aiEnd = (user, action, uploadId, denied) => json(user, "/api/files?assistant=1", { action, uploadId }, denied);
const begin = { ...draft(smallBytes.length), action: "start" };
await deviceAI(bob, begin, true);
await chat(bob, "assistantDownload", { fileId: medium.file.id }, true);
await start(bob, { ...begin, assistant: true }, true);
await start(from, { ...begin, assistant: true, recipientId: null }, true);
const { uploadId: human } = await start(from, begin);
await sendAI(bob, begin, true);
await deviceAI(from, { action: "abort", uploadId: human }, true);
await aiPart(from, human, smallBytes, true);
await part(from, human, 1, smallBytes);
await aiEnd(from, "complete", human, true);
await sendAI(bob, { action: "complete", uploadId: human }, true);
await abort(from, human);

const pendingAI = await deviceAI(from, { ...begin, requestId: randomUUID() });
const step = { uploadId: pendingAI.uploadId, action: "part", part: 1, data: smallBytes.toString("base64") };
await part(from, pendingAI.uploadId, 1, smallBytes, true);
await abort(from, pendingAI.uploadId, true);
await deviceAI(to, step, true);
assert.equal((await deviceAI(from, step)).ok, true);
await complete(from, pendingAI.uploadId, true);
assert.equal((await aiEnd(from, "abort", pendingAI.uploadId)).ok, true);
await deviceAI(from, { action: "complete", uploadId: pendingAI.uploadId }, true);
assert.deepEqual(await history(eve), visible);

const { room: vault } = await chat(from, "vault");
assert.ok(vault.isVault && vault.ownerId === sender.id);
assert.deepEqual((await chat(bob, "vault")).room, vault);
const inVault = { ...begin, roomId: vault.id, recipientId: "@all", requestId: randomUUID() };
const { uploadId: localId } = await start(from, { ...inVault, assistant: true });
assert.ok(localId);
await aiPart(bob, localId, smallBytes, true);
assert.equal((await aiPart(from, localId, smallBytes)).ok, true);
const { message: stored } = await aiEnd(from, "complete", localId);
assert.equal(stored.source, "ai");
assert.equal(stored.recipientId, null);
assert.deepEqual((await deviceAI(from, { action: "complete", uploadId: localId })).message, stored);
assert.deepEqual((await chat(from, "history", { roomId: vault.id })).messages, [stored]);
const localFile = { fileId: stored.file.id };
await chat(to, "assistantDownload", localFile, true);
await deniedGet(owner, stored.file.id, 1);
const localRequest = { roomId, recipientId: recipient.id, requestId: randomUUID(), text: "Из личной папки", ...localFile };
const { message: localCopy } = await chat(from, "assistantSend", localRequest);
assert.equal(localCopy.source, "ai");
assert.ok(localCopy.file.id && localCopy.file.id !== stored.file.id);
const preview = await tool(eve, "download_file", { fileId: localCopy.file.id, metadataOnly: true });
assert.equal(preview.id, localCopy.file.id);
assert.equal(preview.size, smallBytes.length);
assert.ok(!("data" in preview));
assert.deepEqual((await chat(from, "assistantSend", localRequest)).message, localCopy);
visible.push(localCopy);
const localResult = await chat(to, "assistantDownload", { fileId: localCopy.file.id, part: 1 });
assert.ok(Buffer.from(localResult.data, "base64").equals(smallBytes));
const mediumRef = { fileId: medium.file.id };
const summary = await chat(to, "assistantDownload", mediumRef);
assert.ok(summary.id === medium.file.id && summary.parts === 7 && summary.size === medium.file.size && !summary.data);
const tail = await chat(to, "assistantDownload", { ...mediumRef, part: summary.parts });
assert.ok(Buffer.from(tail.data, "base64").equals(bytesAt(medium.file.size, summary.parts)));
assert.deepEqual(await history(owner), [shared]);
console.log("PASS 04  Сеансы программы и ИИ, двоичные части, личная папка, передача с новым ID");

// Bob sends a private file to Eve. Eve then forwards it into a different
// room for a third account, with no membership in the source room.
const { room: second } = await chat(owner, "create", { name: "Другая комната" });
const target = { roomId: second.id };
const { code: invite } = await chat(owner, "inviteCode", target);
for (const user of [to, outsider]) await chat(user, "join", { token: invite });
const destination = await desktop(outsider);
const newHistory = async u => (await chat(u, "history", target)).messages;
const size = full ? limit : partSize + 127;
const count = Math.ceil(size / partSize);
if (full) assert.equal(count, 820);
const input = { ...draft(size), action: "start" };
for (const attrs of [{ size: limit + 1 }, { size: 0 }, { recipientId: null }, { recipientId: stranger.id }]) {
  await sendAI(bob, { ...input, ...attrs }, true);
}
const cancel = await sendAI(bob, { ...begin, requestId: randomUUID() });
await sendAI(eve, { action: "abort", uploadId: cancel.uploadId }, true);
assert.equal((await sendAI(bob, { action: "abort", uploadId: cancel.uploadId })).ok, true);
await sendAI(bob, { action: "complete", uploadId: cancel.uploadId }, true);

const uploadStart = performance.now();
const job = await sendAI(bob, input);
assert.ok(job.uploadId && job.partSize === partSize);
const uploadId = job.uploadId;
const finish = { action: "complete", uploadId };
const originalHash = createHash("sha256");
let original;
try {
  assert.equal((await sendAI(bob, input)).uploadId, uploadId);
  await sendAI(bob, { ...input, recipientId: "@all" }, true);
  await sendAI(bob, finish, true);
  await sendAI(bob, { ...step, uploadId, part: 0 }, true);
  await sendAI(bob, { ...step, uploadId, part: count + 1 }, true);
  await sendAI(bob, { ...step, uploadId }, true);
  await sendAI(eve, { ...step, uploadId }, true);
  await abort(from, uploadId, true);
  for (let n = 1; n <= count; n++) {
    const bytes = bytesAt(size, n);
    originalHash.update(bytes);
    const payload = { action: "part", uploadId, part: n, data: bytes.toString("base64") };
    assert.equal((await sendAI(bob, payload)).ok, true);
    if (n === count) {
      assert.equal((await sendAI(bob, payload)).ok, true);
      bytes[0] ^= 1;
      await sendAI(bob, { ...payload, data: bytes.toString("base64") }, true);
    }
    if (n % 50 === 0) console.log(`MCP transfer_file ${n}/${count} • ${seconds(uploadStart)} s`);
  }
  assert.deepEqual(await history(to), visible);
  await complete(from, uploadId, true);
  await sendAI(eve, finish, true);
  await sendAI(bob, { ...finish, recipientId: "@all" }, true);
  ({ message: original } = await sendAI(bob, finish));
} catch (error) {
  await sendAI(bob, { action: "abort", uploadId }).catch(() => {});
  throw error;
}
console.log(`MCP transfer_file ${count}/${count} • ${size} bytes • ${seconds(uploadStart)} s`);
assert.equal(original.source, "ai");
assert.equal(original.senderId, sender.id);
assert.equal(original.recipientId, recipient.id);
assert.equal(original.file.size, size);
assert.equal(original.file.name, input.name);
assert.deepEqual((await sendAI(bob, input)).message, original);
assert.deepEqual((await sendAI(bob, finish)).message, original);
assert.deepEqual(await history(to), [...visible, original]);
assert.deepEqual(await history(bob), [...visible, original]);
assert.deepEqual(await history(owner), [shared]);
const originalRef = { fileId: original.file.id };
await chat(from, "download", originalRef, 413);
for (const user of [owner, outsider]) {
  await deniedGet(user, original.file.id, 1);
  await tool(user, "download_file", originalRef, true);
}
const forward = {
  ...target, ...originalRef, recipientId: stranger.id, requestId: randomUUID(), text: "Только получателю",
};
await tool(owner, "send_message", forward, true);
await tool(bob, "send_message", forward, true);
await tool(eve, "send_message", { ...forward, file: legacy }, true);
const { message: copy } = await tool(eve, "send_message", forward);
assert.equal(copy.source, "ai");
assert.equal(copy.senderId, recipient.id);
assert.equal(copy.recipientId, stranger.id);
assert.ok(copy.file.id && copy.file.id !== original.file.id);
assert.equal(copy.file.size, size);
assert.equal(copy.file.name, input.name);
assert.deepEqual((await tool(eve, "send_message", forward)).message, copy);
assert.deepEqual(await newHistory(destination), [copy]);
assert.deepEqual(await newHistory(owner), []);
const copiedRef = { fileId: copy.file.id };
const metadata = await tool(outsider, "download_file", copiedRef);
assert.equal(metadata.id, copy.file.id);
assert.equal(metadata.name, input.name);
assert.equal(metadata.size, size);
assert.equal(metadata.parts, count);
assert.equal(metadata.partSize, partSize);
assert.ok(metadata.hint && !("data" in metadata));
for (const hidden of [original.file.id, original.id, roomId, uploadId, sender.id]) {
  assert.ok(!JSON.stringify([copy, metadata]).includes(hidden), "Source details exposed");
}
for (const user of [owner, bob, anon]) {
  await deniedGet(user, copy.file.id, 1);
  await deniedGet(user, copy.file.id);
  await tool(user, "download_file", copiedRef, true);
}
await deniedGet(destination, original.file.id, 1);
await deniedGet(destination, copy.file.id, count + 1);
await tool(outsider, "download_file", { ...copiedRef, part: count + 1 }, true);
for (const n of [1, count]) {
  const data = await tool(outsider, "download_file", { ...copiedRef, part: n });
  assert.equal(data.part, n);
  assert.equal(data.size, size);
  assert.equal(data.partSize, partSize);
  assert.ok(Buffer.from(data.data, "base64").equals(bytesAt(size, n)), `MCP download_file part ${n}`);
}
console.log("PASS 05  MCP transfer_file, пересылка по ID между комнатами, проверка метаданных и доступа");
const receiveStart = performance.now();
const resultHash = createHash("sha256");
for (let n = 1; n <= count; n++) {
  const expected = bytesAt(size, n);
  await retryPart(`GET ${n}`, () => download(destination, copy.file, expected, n, resultHash));
  if (n % 100 === 0) console.log(`GET ${n}/${count} • ${seconds(receiveStart)} s`);
}
const digest = originalHash.digest("hex");
assert.equal(resultHash.digest("hex"), digest);
console.log(`PASS 06  GET ${count}/${count} • ${size} bytes • ${seconds(receiveStart)} s • SHA256 ${digest}`);
await chat(destination, "logout");
await chat(to, "logout");
await deniedGet(to, medium.file.id, 1);
await chat(from, "logout");
console.log(`PASS 6/6 • ${requests} HTTP • ${retries} retries • ${seconds(startedAt)} s • ${origin}`);
