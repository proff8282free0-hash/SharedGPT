// node tests/room-settings.mjs PORT
// Only an isolated, migrated Worker on loopback. Simulates four gateway accounts.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { request } from "node:http";

const port = Number(process.argv[2]);
assert.ok(process.argv.length === 3 && Number.isInteger(port) && port > 0 && port <= 65535,
  "Usage: node tests/room-settings.mjs PORT");
const host = "127.0.0.1";
const origin = `http://${host}:${port}`;
const run = randomUUID();
const web = name => ({
  origin,
  "oai-authenticated-user-id": `${name}-${run}`,
  "oai-authenticated-user-email": `${name}-${run}@example.invalid`,
  "oai-authenticated-user-full-name": name,
  "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8",
});
const owner = web("owner"), bob = web("bob"), carol = web("carol"), outsider = web("outsider");
let requests = 0;

// No external hosts, redirects or user cookies. Only denied GETs return JSON.
async function json(user, path, body, expected = 200) {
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
    const req = request({ host, port, path, method: data ? "POST" : "GET", headers, agent: false }, resolve);
    req.on("error", reject);
    req.setTimeout(30000, () => req.destroy(new Error("Local request timeout")));
    req.end(data);
  });
  const chunks = [];
  for await (const chunk of response) chunks.push(chunk);
  const label = `${path.split("?")[0]} ${body?.action ?? body?.params?.name ?? (data ? "part" : "GET")} HTTP ${response.statusCode}`;
  assert.match(response.headers["content-type"] ?? "", /application\/json/i, label);
  const value = JSON.parse(Buffer.concat(chunks).toString());
  assert.equal(response.statusCode, expected, `${label} ${value.error ?? ""}`);
  if (expected !== 200) assert.ok(typeof value.error === "string" && value.error.length, label);
  return value;
}
const chat = (user, action, args = {}, expected) => json(user, "/api/chat", { action, ...args }, expected);
async function tool(user, name, args, denied = false) {
  const id = requests + 1;
  const rpc = await json(user, "/mcp", {
    jsonrpc: "2.0", id, method: "tools/call", params: { name, arguments: args },
  });
  assert.equal(rpc.id, id);
  assert.equal(rpc.jsonrpc, "2.0");
  assert.ok(rpc.result, name);
  const text = rpc.result.content[0].text;
  assert.equal(!!rpc.result.isError, denied, denied ? `${name}: expected denial` : `${name}: ${text.slice(0, 100)}`);
  if (!denied) return JSON.parse(text);
}
const draft = (roomId, text, props = {}) => ({ roomId, requestId: randomUUID(), text, ...props });
const bytes = Buffer.from("Данные тестовой комнаты", "utf8");
const file = { name: "test.txt", data: bytes.toString("base64") };
const upload = (roomId, recipientId, text = "") => draft(roomId, text, { recipientId, name: file.name, size: bytes.length });
const start = (user, args, expected) => json(user, "/api/files", { action: "start", ...args }, expected);
const part = (user, uploadId, expected) =>
  json(user, "/api/files?" + new URLSearchParams({ uploadId, part: 1 }), bytes, expected);
const finish = (user, uploadId, expected) => json(user, "/api/files", { action: "complete", uploadId }, expected);
async function inaccessible(user, fileId) {
  await chat(user, "download", { fileId }, 404);
  await json(user, "/api/files?" + new URLSearchParams({ fileId }), undefined, 404);
  await tool(user, "download_file", { fileId }, true);
}

const { code } = await chat(bob, "issueCode");
const { token } = await chat({}, "redeem", { code });
const app = { authorization: `Bearer ${token}` };
const { me: meA } = await chat(owner, "home");
const { me: meB } = await chat(app, "home");
const { me: meC } = await chat(carol, "home");
const { me: meD } = await chat(outsider, "home");
const { room } = await chat(owner, "create", { name: "Комната" });
const ref = { roomId: room.id };
const invite = await chat(owner, "inviteCode", ref);
for (const user of [app, carol]) await chat(user, "join", { token: invite.code });
const settings = async user => (await chat(user, "roomSettings", ref)).settings;
const history = async user => (await chat(user, "history", ref)).messages;
const all = { post: true, direct: true, files: true, ai: true, invite: true };
const defaults = { ...all, invite: false };
const override = (userId, permissions) => ({ userId, permissions });
let current = await settings(owner);
async function change(fields) {
  const { settings: updated } = await chat(owner, "updateRoom", { ...ref, version: current.version, ...fields });
  assert.equal(updated.version, current.version + 1);
  assert.deepEqual(updated.permissions, all);
  assert.deepEqual(await settings(owner), updated);
  current = updated;
}
async function checkMember(user, permissions) {
  const view = await settings(user);
  const { name, theme, emojis, version } = current;
  assert.deepEqual(view, { name, theme, emojis, version, permissions });
  assert.deepEqual((await chat(user, "history", ref)).settings, view);
}
assert.deepEqual(current, {
  name: room.name, theme: "default", emojis: [], version: 0, permissions: all, defaults, overrides: [],
});
assert.deepEqual((await chat(owner, "history", ref)).settings, current);
await checkMember(app, defaults);
await chat({}, "roomSettings", ref, 401);
await chat(outsider, "roomSettings", ref, 403);
for (const user of [app, outsider]) {
  await chat(user, "updateRoom", { ...ref, version: 0, name: "Изменение" }, 403);
  await chat(user, "deleteRoom", { ...ref, version: 0, confirmName: room.name }, 403);
}
console.log("PASS 01  Владелец, два участника, посторонний, права по умолчанию и видимость настроек");

const { room: vault } = await chat(app, "vault");
const folder = { roomId: vault.id };
assert.ok(vault.isVault && vault.ownerId === meB.id);
await chat(app, "roomSettings", folder, 403);
await chat(app, "updateRoom", { ...folder, version: 0, theme: "ocean" }, 403);
await chat(app, "deleteRoom", { ...folder, version: 0, confirmName: vault.name }, 403);
await chat(app, "inviteCode", folder, 403);
const { message: privateFile } = await chat(app, "send", draft(vault.id, "", { file }));
const privateId = privateFile.file.id;
for (const other of [owner, carol]) {
  await chat(other, "history", folder, 403);
  await chat(other, "roomSettings", folder, 403);
  await inaccessible(other, privateId);
  await tool(other, "send_message", draft(room.id, "", { recipientId: meB.id, fileId: privateId }), true);
}
console.log("PASS 02  Владелец чата не получает доступ к чужой папке и её вложениям");

const entry = override(meB.id, { invite: true });
for (const invalid of [
  { name: "  " }, { name: "а".repeat(65) }, { name: "A\nB" }, { name: "A\u202eB" },
  { theme: "unknown" }, { emojis: ["текст"] }, { emojis: ["😀😀"] }, { emojis: ["🙂", "🙂"] },
  { emojis: [..."😀😃😄😁😆😅😂🤣😊😇🙂🙃😉😌😍🥰😘😗😙😚😋😛😝😜🤪"] },
  { defaults: { post: true } }, { defaults: { ...defaults, ai: 1 } }, { defaults: { ...defaults, admin: true } },
  { overrides: [entry, entry] }, { overrides: [override(meA.id, { post: false })] },
  { overrides: [override(meD.id, { ai: true })] }, { overrides: [override(meB.id, {})] },
  { overrides: [override(meB.id, { files: "false" })] }, { overrides: [override(meC.id, { admin: true })] },
  { version: -1 }, { version: "0" },
]) await chat(owner, "updateRoom", { ...ref, version: 0, name: "Не сохранять", ...invalid }, 400);
assert.deepEqual(await settings(owner), current);
const name = "Планы 🗂️";
const emojis = ["🧠", "👩‍💻", "👍🏽", "❤️"];
await change({ name, theme: "ocean", emojis });
assert.equal(current.name, name);
assert.equal(current.theme, "ocean");
assert.deepEqual(current.emojis, emojis);
await checkMember(carol, defaults);
assert.equal((await chat(app, "home")).rooms.find(r => r.id === room.id).name, name);
assert.equal((await chat(outsider, "preview", { token: invite.code })).room.name, name);
await chat(owner, "updateRoom", { ...ref, version: 0, theme: "forest" }, 409);
assert.deepEqual(await settings(owner), current);
console.log("PASS 03  Имя, тема, составные эмодзи, проверка правил и защита от устаревшей версии");

const restricted = { ...defaults, post: false };
const exceptions = [override(meB.id, { post: true, direct: false, invite: true })];
await change({ defaults: restricted, overrides: exceptions });
assert.deepEqual(current.defaults, restricted);
assert.deepEqual(current.overrides, exceptions);
assert.deepEqual(current.emojis, emojis);
await checkMember(app, { ...all, direct: false });
await checkMember(carol, restricted);
const toCarol = { recipientId: meC.id };
const toBob = { recipientId: meB.id };
const help = "[SharedGPT:Help]\nПроверь, почему не открывается документ.";
const task = "[SharedGPT:Codex]\nСверь текст";
const classic = "[SharedGPT:Classic]\nПодготовь резюме";
await chat(app, "send", draft(room.id, "Личное", toCarol), 403);
await chat(app, "send", draft(room.id, task, toCarol), 403);
await chat(app, "send", draft(room.id, help, toCarol), 403);
await start(app, upload(room.id, meC.id), 403);
await tool(bob, "send_message", draft(room.id, "Личное", toCarol), true);
await chat(carol, "send", draft(room.id, "Общее"), 403);
await start(carol, upload(room.id, null), 403);
await tool(carol, "send_message", draft(room.id, "Общее", { recipientId: "@all" }), true);
const { message: group } = await chat(app, "send", draft(room.id, "Всем 🧠"));
const { message: direct } = await chat(carol, "send", draft(room.id, "Ответ", toBob));
assert.deepEqual(await history(owner), [group]);
assert.deepEqual(await history(app), [group, direct]);
assert.deepEqual(await history(carol), [group, direct]);
await chat(carol, "inviteCode", ref, 403);
const delegated = await chat(app, "inviteCode", ref);
await chat(app, "revoke", ref, 403);
assert.equal((await chat(outsider, "preview", { token: delegated.code })).room.id, room.id);
await chat(owner, "revoke", ref);
await chat(outsider, "join", { token: delegated.code }, 404);
console.log("PASS 04  Общая и личная отправка, персональные исключения, выдача и отзыв приглашения");

const outstanding = await chat(app, "inviteCode", ref);
await change({ defaults, overrides: [override(meB.id, { ai: false })] });
await checkMember(app, { ...defaults, ai: false });
await chat(app, "inviteCode", ref, 403);
await chat(outsider, "join", { token: outstanding.code }, 404);
const { message: manual } = await chat(app, "send", draft(room.id, "Вручную", toCarol));
for (const text of [task, classic, help, "  [sharedgpt:codex] Задача"]) {
  await chat(app, "send", draft(room.id, text, toCarol), 403);
}
await chat(app, "assistantSend", draft(room.id, "От помощника", toCarol), 403);
await tool(bob, "send_message", draft(room.id, "От помощника", { recipientId: "@all" }), true);
await tool(bob, "transfer_file", { action: "start", ...upload(room.id, meC.id) }, true);
await start(app, { ...upload(room.id, meC.id), assistant: true }, 403);
await start(app, upload(room.id, meC.id, task), 403);
assert.deepEqual(await history(carol), [group, direct, manual]);
await change({ defaults: { ...defaults, ai: false }, overrides: [override(meB.id, { ai: true })] });
await checkMember(app, defaults);
await checkMember(carol, { ...defaults, ai: false });
await chat(carol, "send", draft(room.id, classic, toBob), 403);
await chat(app, "send", draft(room.id, task), 400);
await chat(app, "assistantSend", draft(room.id, classic, { recipientId: "@all" }), 400);
await chat(app, "send", draft(room.id, classic, toBob), 400);
await chat(app, "send", draft(room.id, task, { recipientId: meD.id }), 403);
await tool(bob, "send_message", draft(room.id, task, { recipientId: meD.id }), true);
await chat(outsider, "send", draft(room.id, task, toCarol), 403);
const { message: humanTask } = await chat(app, "send", draft(room.id, task, toCarol));
const { message: appTask } = await chat(app, "assistantSend", draft(room.id, classic, toCarol));
const { message: mcpTask } = await tool(bob, "send_message", draft(room.id, task, { ...toCarol, file }));
await chat(app, "send", draft(room.id, help), 400);
for (const invalid of ["[SharedGPT:Help] текст", "[SharedGPT:Help]\n ", " " + help, help + "\u202e"]) {
  await chat(app, "send", draft(room.id, invalid, toCarol), 400);
}
await chat(app, "send", draft(room.id, help, { ...toCarol, file }), 400);
await tool(bob, "send_message", draft(room.id, help, { ...toCarol, fileId: mcpTask.file.id }), true);
await start(app, upload(room.id, meC.id, help), 400);
const { message: helpTicket } = await tool(bob, "send_message", draft(room.id, help, toCarol));
for (const [message, text, source] of [[helpTicket, help, "ai"], [humanTask, task, "chat"], [appTask, classic, "ai"], [mcpTask, task, "ai"]]) {
  assert.equal(message.senderId, meB.id);
  assert.equal(message.recipientId, meC.id);
  assert.equal(message.source, source);
  assert.equal(message.text, text);
}
const visibleTasks = [group, direct, manual, { ...humanTask, taskStatus: "sent" }, { ...appTask, taskStatus: "sent" },
  { ...mcpTask, taskStatus: "sent" }, helpTicket];
assert.deepEqual(await history(carol), visibleTasks);
assert.deepEqual((await tool(carol, "read_messages", ref)).messages, visibleTasks);
assert.deepEqual((await tool(owner, "read_messages", ref)).messages, [group]);
await chat(owner, "history", { ...ref, before: mcpTask.id }, 404);
await chat(outsider, "history", ref, 403);
const original = { fileId: mcpTask.file.id };
await inaccessible(owner, original.fileId);
assert.deepEqual(await chat(carol, "download", original), file);
console.log("PASS 05  Адресные задачи Codex и Classic через приложение и MCP, защита личной переписки");

// Keep separate uploads so both newly submitted parts and ready-to-publish
// files must pass the latest permissions, independent of any previous failure.
const { uploadId: pending } = await start(app, upload(room.id, meC.id));
const { uploadId: ready } = await start(app, upload(room.id, meC.id));
assert.ok((await part(app, ready)).ok);
const { uploadId: viaAI } = await tool(bob, "transfer_file", { action: "start", ...upload(room.id, meC.id) });
await tool(bob, "transfer_file", { action: "part", uploadId: viaAI, part: 1, data: file.data });
await change({ defaults: { ...defaults, files: false }, overrides: [] });
await checkMember(app, { ...defaults, files: false });
await chat(app, "send", draft(room.id, "", { ...toCarol, file }), 403);
await chat(app, "assistantSend", draft(room.id, "", { ...toCarol, file }), 403);
await tool(bob, "send_message", draft(room.id, "", { ...toCarol, fileId: privateId }), true);
await start(app, upload(room.id, null), 403);
await start(app, { ...upload(room.id, meC.id), assistant: true }, 403);
await part(app, pending, 403);
await finish(app, ready, 403);
await tool(bob, "transfer_file", { action: "complete", uploadId: viaAI }, true);
for (const uploadId of [pending, ready]) {
  assert.ok((await json(app, "/api/files", { action: "abort", uploadId })).ok);
}
await tool(bob, "transfer_file", { action: "abort", uploadId: viaAI });
assert.deepEqual(await history(carol), visibleTasks);
assert.deepEqual(await chat(app, "download", original), file);
await change({ overrides: [override(meB.id, { files: true })] });
await checkMember(app, defaults);
await chat(carol, "send", draft(room.id, "", { ...toBob, file }), 403);
const { uploadId: granted } = await start(app, upload(room.id, meC.id));
await part(app, granted);
const { message: attached } = await finish(app, granted);
assert.equal(attached.recipientId, meC.id);
assert.deepEqual(await chat(carol, "download", { fileId: attached.file.id }), file);
await inaccessible(owner, attached.file.id);
console.log("PASS 06  Отзыв прав на файлы во время загрузки, отмена и повторная выдача права");

// A forward grants a new attachment ID. Its bytes must survive deletion of
// the original room without keeping the first ID accessible.
const { room: second } = await chat(app, "create", { name: "Другая комната" });
const other = { roomId: second.id };
const secondCode = await chat(app, "inviteCode", other);
await chat(outsider, "join", { token: secondCode.code });
const { message: copy } = await tool(bob, "send_message", draft(second.id, "Копия", {
  recipientId: meD.id, fileId: original.fileId,
}));
const forwarded = { fileId: copy.file.id };
assert.notEqual(forwarded.fileId, original.fileId);
assert.deepEqual(await chat(outsider, "download", forwarded), file);
await inaccessible(outsider, original.fileId);
await inaccessible(carol, forwarded.fileId);
await inaccessible(outsider, privateId);
console.log("PASS 07  Изоляция идентификаторов и прав при пересылке в другой чат");

const { uploadId: dangling } = await start(app, upload(room.id, meC.id));
await part(app, dangling);
const locked = { post: false, direct: false, files: false, ai: false, invite: false };
await change({ defaults: locked, overrides: [] });
await checkMember(app, locked);
await chat(app, "send", draft(room.id, "Запрещено"), 403);
await chat(app, "send", draft(room.id, "Запрещено", toCarol), 403);
const { message: notice } = await tool(owner, "send_message", draft(room.id, "Объявление", {
  recipientId: "@all", file,
}));
assert.deepEqual((await history(app)).at(-1), notice);
assert.deepEqual(await chat(carol, "download", { fileId: notice.file.id }), file);
const finalInvite = await chat(owner, "inviteCode", ref);
const confirmation = { ...ref, version: current.version, confirmName: current.name };
await chat(owner, "deleteRoom", { ...confirmation, confirmName: room.name }, 409);
await chat(owner, "deleteRoom", { ...confirmation, version: current.version - 1 }, 409);
await chat(app, "deleteRoom", confirmation, 403);
assert.deepEqual(await settings(owner), current);
assert.equal((await chat(outsider, "preview", { token: finalInvite.code })).room.id, room.id);
assert.ok((await chat(owner, "deleteRoom", confirmation)).ok);
for (const user of [owner, app, carol]) {
  assert.ok((await chat(user, "home")).rooms.every(r => r.id !== room.id));
  for (const action of ["history", "members", "roomSettings", "inviteCode"]) await chat(user, action, ref, 403);
  await chat(user, "send", draft(room.id, "После удаления"), 403);
  await inaccessible(user, original.fileId);
  await inaccessible(user, attached.file.id);
  await inaccessible(user, notice.file.id);
}
await chat(owner, "updateRoom", { ...ref, version: current.version, name: "Возврат" }, 403);
await chat(owner, "deleteRoom", confirmation, 403);
await chat(outsider, "preview", { token: finalInvite.code }, 404);
await chat(outsider, "join", { token: finalInvite.code }, 404);
await part(app, dangling, 404);
await finish(app, dangling, 404);
await tool(bob, "read_messages", ref, true);
await tool(bob, "send_message", draft(second.id, "", { recipientId: meD.id, ...original }), true);
assert.deepEqual((await chat(outsider, "history", other)).messages, [copy]);
assert.deepEqual(await tool(outsider, "download_file", forwarded), file);
assert.deepEqual((await chat(app, "history", folder)).messages, [privateFile]);
assert.deepEqual(await chat(app, "download", { fileId: privateId }), file);
await chat(app, "logout");
console.log("PASS 08  Удаление комнаты, закрытие доступа, сохранность отдельной копии и личной папки");
console.log(`PASS 8/8 • ${requests} HTTP • ${origin}`);
