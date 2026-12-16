// Run against the built Worker with local migrations applied, e.g.
// node tests/loopback.mjs 8787
// Never use a deployed server. This test simulates the trusted identity gateway.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { request } from "node:http";

const port = Number(process.argv[2]);
assert.ok(Number.isInteger(port) && port > 0 && port <= 65535, "Pass a local port number");
const host = "127.0.0.1";
const origin = `http://${host}:${port}`;
const run = randomUUID();
let requests = 0;
const web = (id, name) => ({
  origin,
  "oai-authenticated-user-id": `${id}-${run}`,
  "oai-authenticated-user-email": `${id}-${run}@example.invalid`,
  "oai-authenticated-user-full-name": encodeURIComponent(name),
  "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8",
});
const alice = web("alice", "Алиса");
const bob = web("bob", "Борис");
const third = web("third", "Вера");
const anon = {};

// Fixed IP, no redirects, no HTTP proxy, no cookies, no sign-in requests.
async function post(headers, path, body) {
  const data = Buffer.from(JSON.stringify(body));
  requests++;
  const response = await new Promise((resolve, reject) => {
    const req = request({
      host, port, path, method: "POST", agent: false,
      headers: { ...headers, "content-type": "application/json", "content-length": data.length },
    }, resolve);
    req.on("error", reject);
    req.setTimeout(30000, () => req.destroy(new Error(`Timeout ${path}`)));
    req.end(data);
  });
  const chunks = [];
  for await (const chunk of response) chunks.push(chunk);
  const raw = Buffer.concat(chunks).toString();
  const label = body.action ?? body.params?.name ?? body.method;
  assert.ok(!raw.includes("@example.invalid"), `${label}: e-mail in response`);
  assert.match(response.headers["content-type"] ?? "", /application\/json/i, `${label} HTTP ${response.statusCode}`);
  return { status: response.statusCode, json: JSON.parse(raw) };
}
async function api(headers, action, args = {}, denied = false) {
  const { status, json } = await post(headers, "/api/chat", { action, ...args });
  if (denied) {
    assert.ok(status >= 400 && status < 500, `${action}: expected denial, got HTTP ${status}`);
    assert.ok(typeof json.error === "string" && json.error.length);
  } else {
    assert.ok(status >= 200 && status < 300, `${action}: HTTP ${status} ${json.error ?? ""}`);
  }
  return json;
}
const deny = (user, action, args) => api(user, action, args, true);
async function rpc(headers, method, params = {}) {
  const id = requests + 1;
  const { status, json } = await post(headers, "/mcp", { jsonrpc: "2.0", id, method, params });
  assert.equal(status, 200, method);
  assert.equal(json.id, id);
  assert.equal(json.jsonrpc, "2.0");
  assert.ok(json.result, `${method}: ${json.error?.message ?? "No result"}`);
  return json.result;
}
async function call(headers, name, args = {}, denied = false) {
  const result = await rpc(headers, "tools/call", { name, arguments: args });
  const text = result.content[0].text;
  assert.equal(!!result.isError, denied, denied ? `${name}: expected denial` : `${name}: ${text.slice(0, 100)}`);
  return denied ? null : JSON.parse(text);
}
const attach = (name, data) => ({ name, data: Buffer.from(data).toString("base64") });
const draft = (roomId, text, props = {}) => ({ roomId, requestId: randomUUID(), text, ...props });
const ids = items => items.map(item => item.id);

await deny(anon, "home");
await deny(anon, "issueCode");
await deny({ ...alice, origin: "https://example.invalid" }, "issueCode");
const old = await api(alice, "issueCode");
const current = await api(alice, "issueCode");
assert.match(current.code, /^[A-Z2-9]{10}$/);
await deny(anon, "redeem", old);
const { token } = await api(anon, "redeem", { code: current.code });
assert.ok(typeof token === "string" && token.length >= 40);
await deny(anon, "redeem", current);
const app = { authorization: `Bearer ${token}` };
await deny(app, "issueCode");
const { me: meA, rooms } = await api(app, "home");
assert.equal(meA.name, "Алиса");
assert.deepEqual(rooms, []);
assert.deepEqual((await api(alice, "home")).me, meA);
const { me: meB } = await api(bob, "home");
const { me: meC } = await api(third, "home");
console.log("PASS 01  Вход через одноразовый код, замена и запрет повтора, совпадение аккаунтов");

await deny(app, "create", { name: "а".repeat(65) });
const { room } = await api(app, "create", { name: "Общая работа" });
assert.equal(room.ownerId, meA.id);
const ref = { roomId: room.id };
const history = headers => api(headers, "history", ref);
async function invite(owner = app, target = ref) {
  const { url } = await api(owner, "invite", target);
  const token = new URL(url).searchParams.get("join");
  assert.ok(token);
  return { token };
}
const replaced = await invite();
const revoked = await invite();
await deny(bob, "join", replaced);
await api(app, "revoke", ref);
await deny(bob, "preview", revoked);
await deny(bob, "join", revoked);
const invitation = await invite();
await deny(anon, "join", invitation);
assert.equal((await api(bob, "preview", invitation)).room.id, room.id);
await deny(bob, "history", ref);
assert.equal((await api(bob, "join", invitation)).room.id, room.id);
await api(bob, "join", invitation);
assert.deepEqual(ids((await history(app)).members).sort(), [meA.id, meB.id].sort());
assert.deepEqual(ids((await api(app, "members", ref)).members).sort(), [meA.id, meB.id].sort());
await deny(bob, "invite", ref);
await deny(bob, "revoke", ref);
await deny(third, "send", draft(room.id, "Без доступа"));
await call(third, "list_members", ref, true);
await call(third, "read_messages", ref, true);
await deny(app, "send", draft(room.id, "Вне комнаты", { recipientId: meC.id }));
console.log("PASS 02  Владелец, замена и отзыв ссылки, просмотр и повторное вступление");

const shared = attach("План.txt", "Общая версия");
const binary = attach("Данные.bin", [0, 1, 2, 127, 128, 254, 255]);
const { message: group } = await api(bob, "send", draft(room.id, "", { file: shared }));
assert.equal(group.recipientId, null);
assert.equal(group.source, "chat");
await deny(third, "download", { fileId: group.file.id });
await api(third, "join", invitation);
await api(alice, "revoke", ref);
assert.deepEqual(await api(third, "download", { fileId: group.file.id }), shared);
const privatePost = draft(room.id, "Личное сообщение", { file: binary, recipientId: meB.id });
const { message: personal } = await api(app, "send", privatePost);
assert.equal(personal.senderId, meA.id);
assert.equal(personal.recipientId, meB.id);
assert.equal(personal.file.size, 7);
assert.equal((await api(app, "send", privatePost)).message.id, personal.id);
const download = { fileId: personal.file.id };
for (const user of [app, bob]) {
  assert.deepEqual(ids((await history(user)).messages), [group.id, personal.id]);
  assert.deepEqual(await api(user, "download", download), binary);
}
assert.deepEqual(ids((await history(third)).messages), [group.id]);
await deny(third, "download", download);
await deny(anon, "download", download);
await deny(app, "send", draft(room.id, "  "));
await deny(app, "send", draft(room.id, "Пустое вложение", { file: attach("empty.bin", "") }));
await deny(app, "send", draft(room.id, "Я".repeat(12001)));
console.log("PASS 03  Общие и личные файлы, три участника, повтор отправки без дубликата");

const noAddress = draft(room.id, "Решение");
await deny(app, "assistantSend", noAddress);
const directed = draft(room.id, "От локального помощника", { recipientId: meB.id, file: shared });
await deny(alice, "assistantSend", directed);
const { message: local } = await api(app, "assistantSend", directed);
assert.equal(local.source, "ai");
assert.equal(local.recipientId, meB.id);
assert.equal(local.senderId, meA.id);
await deny(third, "download", { fileId: local.file.id });
console.log("PASS 04  Адресная отправка через API локального помощника");

const server = await rpc(anon, "server/discover");
assert.ok(server.supportedVersions.includes("2026-07-28"));
const init = await rpc(anon, "initialize", {
  protocolVersion: "2025-11-25", capabilities: {}, clientInfo: { name: "loopback", version: "1" },
});
assert.ok(init.capabilities.tools);
const { tools } = await rpc(anon, "tools/list");
assert.equal(tools.length, 6);
const taskSchema = tools.find(t => t.name === "send_message").inputSchema;
assert.deepEqual(taskSchema.properties.taskEngine.enum, ["Codex", "Classic"]);
assert.equal(taskSchema.required.includes("taskEngine"), false);
assert.match(tools.find(t => t.name === "read_messages").description, /taskReplyTo/);
for (const name of ["list_chats", "list_members", "read_messages", "send_message", "download_file", "transfer_file"]) {
  assert.ok(tools.some(tool => tool.name === name && tool.inputSchema), name);
}
await call(anon, "list_chats", {}, true);
await call(app, "list_chats", {}, true);
assert.deepEqual(ids((await call(bob, "list_chats")).rooms), [room.id]);
assert.deepEqual(ids((await call(bob, "list_members", ref)).members).sort(), [meA.id, meB.id, meC.id].sort());
assert.deepEqual(await call(bob, "download_file", download), binary);
await call(third, "download_file", download, true);
await call(bob, "send_message", noAddress, true);
const reply = draft(room.id, "Решение для Алисы", {
  recipientId: meA.id, file: { name: "Решение.txt", text: "Формула 2 × 3" },
});
const { message: answer } = await call(bob, "send_message", reply);
assert.equal(answer.source, "ai");
assert.equal(answer.senderId, meB.id);
assert.equal(answer.recipientId, meA.id);
assert.equal((await call(bob, "send_message", reply)).message.id, answer.id);
assert.deepEqual(await api(app, "download", { fileId: answer.file.id }), attach(reply.file.name, reply.file.text));
await call(third, "download_file", { fileId: answer.file.id }, true);
assert.deepEqual(ids((await history(app)).messages), [group.id, personal.id, local.id, answer.id]);
const { message: all } = await call(alice, "send_message", draft(room.id, "Для всех", {
  recipientId: "@all", file: binary,
}));
assert.equal(all.recipientId, null);
assert.deepEqual(await call(third, "download_file", { fileId: all.file.id }), binary);
assert.deepEqual(ids((await call(third, "read_messages", ref)).messages), [group.id, all.id]);
console.log("PASS 05  MCP discovery, шесть инструментов, выбор получателя, доступ к истории и файлам");

const pages = [];
for (let i = 0; i < 50; i++) {
  const { message } = await api(app, "send", draft(room.id, `Сообщение ${i}`));
  pages.push(message.id);
}
const latest = await history(third);
assert.deepEqual(ids(latest.messages), pages);
assert.equal(latest.more, true);
const previous = await api(third, "history", { ...ref, before: pages[0] });
assert.deepEqual(ids(previous.messages), [group.id, all.id]);
assert.equal(previous.more, false);
console.log("PASS 06  История по 50 сообщений, порядок и приватность на предыдущей странице");

const limit = 5 * 1024 * 1024;
const max = attach("Предел.bin", Buffer.alloc(limit, 17));
const { message: large } = await api(app, "send", draft(room.id, "", { file: max, recipientId: meB.id }));
assert.equal(large.file.size, limit);
assert.ok((await api(bob, "download", { fileId: large.file.id })).data === max.data);
await deny(app, "send", draft(room.id, "", { file: attach("Лишний.bin", Buffer.alloc(limit + 1)) }));
console.log("PASS 07  Файл 5 МиБ передан без изменений, превышение лимита отклонено");

await api(app, "logout");
await deny(app, "home");
await deny(app, "download", download);
assert.deepEqual(ids((await api(alice, "home")).rooms), [room.id]);
console.log("PASS 08  Выход отзывает токен устройства и сохраняет аккаунт");

// A second room keeps all original link-based scenarios independent.
const { room: team } = await api(alice, "create", { name: "Приглашение по коду" });
const teamRef = { roomId: team.id };
const issueRoomCode = async () => {
  const started = Date.now();
  const { code, expiresAt } = await api(alice, "inviteCode", teamRef);
  assert.match(code, /^[A-HJ-NP-Z2-9]{4}(?:-[A-HJ-NP-Z2-9]{4}){3}$/);
  const issued = expiresAt - 7 * 86400000;
  assert.ok(Number.isSafeInteger(expiresAt) && issued >= started - 1000 && issued <= Date.now() + 1000);
  return { token: code };
};
async function invalidInvitation(user, credential) {
  await deny(user, "preview", credential);
  await deny(user, "join", credential);
}
const legacy = await invite(alice, teamRef);
assert.equal((await api(bob, "preview", legacy)).room.id, team.id);
const firstCode = await issueRoomCode();
await invalidInvitation(bob, legacy);
assert.equal((await api(bob, "preview", firstCode)).room.id, team.id);
const nextLink = await invite(alice, teamRef);
await invalidInvitation(bob, firstCode);
assert.equal((await api(bob, "preview", nextLink)).room.id, team.id);
const replacedCode = await issueRoomCode();
await invalidInvitation(bob, nextLink);
const revokedCode = await issueRoomCode();
await invalidInvitation(bob, replacedCode);
await api(alice, "revoke", teamRef);
await invalidInvitation(bob, revokedCode);
console.log("PASS 09  Формат кода чата, семь суток, взаимная замена кода и ссылки, отзыв");

const activeCode = await issueRoomCode();
const compact = activeCode.token.replaceAll("-", "");
const login = await api(bob, "issueCode");
await invalidInvitation(bob, { token: login.code });
await invalidInvitation(anon, activeCode);
await deny(anon, "redeem", { code: activeCode.token });
await deny(anon, "redeem", { code: compact });
const sessionB = await api(anon, "redeem", login);
const appB = { authorization: `Bearer ${sessionB.token}` };
assert.deepEqual((await api(appB, "home")).me, meB);
assert.equal((await api(appB, "preview", { token: compact })).room.id, team.id);
await deny(appB, "history", teamRef);
await call(bob, "read_messages", teamRef, true);
const spaced = { token: "  " + activeCode.token.toLowerCase().replaceAll("-", " - ") + "  " };
assert.equal((await api(appB, "join", spaced)).room.id, team.id);
await api(bob, "join", { token: compact.toLowerCase() });
for (const user of [appB, bob]) {
  for (const action of ["inviteCode", "invite", "revoke"]) await deny(user, action, teamRef);
}
assert.equal((await api(third, "join", activeCode)).room.id, team.id);
await api(alice, "revoke", teamRef);
assert.deepEqual(ids((await api(appB, "members", teamRef)).members).sort(), [meA.id, meB.id, meC.id].sort());
console.log("PASS 10  Вход в программу и вступление по коду разделены, участник не управляет приглашениями");

const { room: ownerOnly } = await api(alice, "create", { name: "Отдельный чат создателя" });
for (const home of [await api(appB, "home"), await call(bob, "list_chats")]) {
  assert.deepEqual(home.me, meB);
  assert.deepEqual(ids(home.rooms).sort(), [room.id, team.id].sort());
  assert.equal(home.rooms.find(r => r.id === team.id).ownerId, meA.id);
}
await deny(appB, "history", { roomId: ownerOnly.id });
await call(bob, "read_messages", { roomId: ownerOnly.id }, true);
const toAlice = (text, file) => draft(team.id, text, { recipientId: meA.id, file });
const directB = await api(appB, "send", toAlice("Ответ в программе", binary));
const codexB = await api(appB, "assistantSend", toAlice("Ответ через Codex", shared));
const classicB = await call(bob, "send_message", toAlice("Ответ через ChatGPT", binary));
const sent = [directB.message, codexB.message, classicB.message];
assert.deepEqual(sent.map(m => m.source), ["chat", "ai", "ai"]);
for (const [index, msg] of sent.entries()) {
  assert.equal(msg.senderId, meB.id);
  assert.equal(msg.recipientId, meA.id);
  const args = { fileId: msg.file.id };
  const expected = [binary, shared, binary][index];
  assert.deepEqual(await api(alice, "download", args), expected);
  assert.deepEqual(await api(appB, "download", args), expected);
  assert.deepEqual(await call(bob, "download_file", args), expected);
  await deny(third, "download", args);
  await call(third, "download_file", args, true);
}
const { message: inbound } = await api(alice, "send", draft(team.id, "Ответ участнику", {
  recipientId: meB.id, file: shared,
}));
const incoming = { fileId: inbound.file.id };
assert.deepEqual(await api(appB, "download", incoming), shared);
assert.deepEqual(await call(bob, "download_file", incoming), shared);
await deny(third, "download", incoming);
await call(third, "download_file", incoming, true);
const visible = [...sent, inbound];
assert.deepEqual((await api(alice, "history", teamRef)).messages, visible);
assert.deepEqual((await api(appB, "history", teamRef)).messages, visible);
assert.deepEqual((await call(bob, "read_messages", teamRef)).messages, visible);
assert.deepEqual((await api(third, "history", teamRef)).messages, []);
assert.deepEqual((await call(third, "read_messages", teamRef)).messages, []);
// Ownership does not grant access to personal messages between two other members.
const { message: betweenGuests } = await call(bob, "send_message", draft(team.id, "Только Вере", {
  recipientId: meC.id, file: binary,
}));
const guestFile = { fileId: betweenGuests.file.id };
assert.deepEqual((await api(third, "history", teamRef)).messages, [betweenGuests]);
assert.deepEqual(await call(third, "download_file", guestFile), binary);
assert.deepEqual((await call(alice, "read_messages", teamRef)).messages, visible);
await deny(alice, "download", guestFile);
await call(alice, "download_file", guestFile, true);
await api(appB, "logout");
await deny(appB, "history", teamRef);
assert.deepEqual((await call(bob, "read_messages", teamRef)).messages, [...visible, betweenGuests]);
console.log("PASS 11  Собственный сеанс приглашённого, личная переписка и файлы через API программы и MCP");

// Vault creation is explicit, never a side effect of the read-only MCP tools.
const beforeVault = await call(bob, "list_chats");
assert.ok(beforeVault.rooms.every(r => !r.isVault));
await call(bob, "list_chats", { createVault: true }, true);
await deny(anon, "vault");
const { room: vault } = await api(bob, "vault");
assert.ok(vault.isVault && vault.ownerId === meB.id);
assert.deepEqual((await api(bob, "vault")).room, vault);
assert.deepEqual((await call(bob, "list_chats")).rooms.filter(r => r.isVault), [vault]);
const folder = { roomId: vault.id };
assert.deepEqual(ids((await call(bob, "list_members", folder)).members), [meB.id]);
for (const action of ["invite", "inviteCode"]) await deny(bob, action, folder);
for (const user of [alice, third]) {
  assert.ok(!ids((await api(user, "home")).rooms).includes(vault.id));
  await deny(user, "history", folder);
  await deny(user, "members", folder);
  await deny(user, "join", { token: vault.id });
  await call(user, "read_messages", folder, true);
}
const { message: privateFile } = await api(bob, "send", draft(vault.id, "", { file: binary }));
const fileId = privateFile.file.id;
assert.deepEqual(await call(bob, "download_file", { fileId }), binary);
await call(alice, "download_file", { fileId }, true);
const reuse = draft(room.id, "Из личной папки", { fileId, recipientId: meC.id });
await call(bob, "send_message", { ...reuse, file: binary }, true);
await call(alice, "send_message", reuse, true);
const { message: copy } = await call(bob, "send_message", reuse);
assert.equal(copy.source, "ai");
assert.equal(copy.senderId, meB.id);
assert.equal(copy.recipientId, meC.id);
assert.ok(copy.file.id && copy.file.id !== fileId);
assert.ok(!JSON.stringify(copy).includes(vault.id) && !JSON.stringify(copy).includes(fileId));
assert.deepEqual(await call(third, "download_file", { fileId: copy.file.id }), binary);
await call(third, "download_file", { fileId }, true);
await call(alice, "download_file", { fileId: copy.file.id }, true);
console.log("PASS 12  Личная папка, чтение по правам и адресная передача вложения с новым ID");

const taskArgs = () => draft(team.id, "Ответь только ОК", { recipientId: meC.id, taskEngine: "Codex" });
for (const fields of [
  { taskEngine: null }, { taskEngine: "" }, { taskEngine: 1 }, { taskEngine: "codex" }, { taskEngine: "Other" },
  { recipientId: "@all" }, { recipientId: meB.id }, { recipientId: "unknown" }, { recipientId: "" },
  { requestId: "00000000-0000-1000-8000-000000000001" }, { text: "\uFEFF\n" }, { text: "X\u202e" },
  { text: "A [SharedGPT:Help]" }, { text: "[SharedGPT:Codex]\nx" }, { text: "\n[sharedgpt:classic]\r\nx" },
  { file: binary }, { fileId }, { text: "x".repeat(11983) }, { taskEngine: "Classic", text: "x".repeat(11981) },
]) await call(bob, "send_message", { ...taskArgs(), ...fields }, true);
const ownerView = (await call(alice, "read_messages", teamRef)).messages;
for (const taskEngine of ["Codex", "Classic"]) {
  const prefix = "[SharedGPT:" + taskEngine + "]\n";
  const args = { ...taskArgs(), taskEngine, text: "x".repeat(12000 - prefix.length) };
  const { message } = await call(bob, "send_message", args);
  assert.equal(message.text, prefix + args.text);
  assert.equal(message.senderId, meB.id);
  assert.equal(message.recipientId, meC.id);
  assert.equal(message.source, "ai");
  const legacy = { ...teamRef, recipientId: meC.id, requestId: args.requestId, text: message.text };
  assert.deepEqual((await call(bob, "send_message", legacy)).message, message);
  await call(bob, "send_message", { ...args, text: "Изменено" }, true);
  for (const user of [third, bob]) {
    const tail = (await call(user, "read_messages", teamRef)).messages;
    assert.deepEqual(tail.filter(m => m.id === message.id), [{ ...message, taskStatus: "sent" }]);
  }
}
assert.deepEqual((await call(alice, "read_messages", teamRef)).messages, ownerView);
console.log("PASS 13  Поле taskEngine, границы текста с заголовком, совместимость и приватность");
console.log(`PASS 13/13 • ${requests} HTTP • ${origin}`);
