// node tests/message-actions.mjs PORT
// Only an isolated, migrated Worker on loopback. Simulates four gateway accounts.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { request } from "node:http";

const port = Number(process.argv[2]);
assert.ok(process.argv.length === 3 && Number.isInteger(port) && port > 0 && port <= 65535,
  "Usage: node tests/message-actions.mjs PORT");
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
  assert.ok([expected].flat().includes(response.statusCode), `${label} (expected ${expected}) ${value.error ?? ""}`);
  if (response.statusCode !== 200) {
    assert.deepEqual(Object.keys(value), ["error"], label);
    assert.ok(typeof value.error === "string" && value.error.length, label);
  }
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
const bytes = Buffer.from("Текст тестового вложения", "utf8");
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
const { me: author } = await chat(app, "home");
const { me: recipient } = await chat(carol, "home");
const { me: other } = await chat(outsider, "home");
const browser = { ...bob, "X-SharedGPT-Viewer": encodeURIComponent(author.id) };
const staleTab = { ...bob, "X-SharedGPT-Viewer": encodeURIComponent(recipient.id) };
const { room } = await chat(owner, "create", { name: "Комната" });
const ref = { roomId: room.id };
const invite = await chat(owner, "inviteCode", ref);
for (const user of [app, carol]) await chat(user, "join", { token: invite.code });

const post = (user, input, expected) => json(user, "/api/messages", input, expected);
const target = (message, roomId = room.id) => ({
  roomId, messageId: message.id, expectedRevision: message.revision,
});
const edit = (user, message, text, expected, roomId) =>
  post(user, { action: "edit", ...target(message, roomId), text }, expected);
async function remove(user, message, expected = 200, roomId) {
  const value = await post(user, { action: "delete", ...target(message, roomId) }, expected);
  if (expected === 200) assert.deepEqual(value, { ok: true });
}
function revised(before, after, text) {
  assert.ok(Number.isSafeInteger(after.editedAt) && after.editedAt >= (before.editedAt ?? before.createdAt));
  assert.deepEqual(after, { ...before, text, revision: before.revision + 1, editedAt: after.editedAt });
  return after;
}
async function update(user, message, text, roomId) {
  const result = await edit(user, message, text, 200, roomId);
  return revised(message, result.message, text);
}
async function checkHistory(user, messages, changesVersion, roomId = room.id) {
  const history = await chat(user, "history", { roomId });
  assert.deepEqual(history.messages, messages);
  assert.equal(history.changesVersion, changesVersion);
}
const { room: second } = await chat(carol, "create", { name: "Для пересылки" });
const otherRef = { roomId: second.id };
const secondInvite = await chat(carol, "inviteCode", otherRef);
for (const user of [app, outsider]) await chat(user, "join", { token: secondInvite.code });

const groupDraft = draft(room.id, "Предварительная версия");
const { message: group } = await chat(app, "send", groupDraft);
const directDraft = draft(room.id, "Личный файл", { recipientId: recipient.id, file });
const { message: direct } = await chat(bob, "send", directDraft);
for (const message of [group, direct]) {
  assert.equal(message.senderId, author.id);
  assert.equal(message.revision, 0);
  assert.equal(message.editedAt, null);
  for (const [user, status] of [[{}, 401], [owner, 404], [carol, 404], [outsider, 403]]) {
    await edit(user, message, "Чужая правка", status);
    await remove(user, message, status);
  }
  await edit(bob, message, "Не тот чат", 404, second.id);
  await remove(app, message, 404, second.id);
}
await edit({ ...bob, origin: "https://example.invalid" }, group, "Нет доступа", 403);
await remove({ ...app, "sec-fetch-site": "cross-site" }, direct, 403);
// The active account owns both messages, but this tab last saw a different
// viewer. Neither mutation may continue until the user reloads the history.
await edit(staleTab, group, "Другой аккаунт", 401);
await remove(staleTab, direct, 401);
for (const text of ["", "  \n ", null, 42, "a\0b", "😀".repeat(6000) + "x"]) {
  await edit(app, group, text, 400);
}
const validEdit = { action: "edit", ...target(direct), text: "Изменение подписи" };
for (const invalid of [
  { expectedRevision: undefined }, { expectedRevision: -1 }, { expectedRevision: 0.5 },
  { expectedRevision: "0" }, { messageId: "" }, { roomId: undefined }, { text: undefined },
  { action: "delete" }, { action: "unknown" }, { recipientId: null }, { senderId: other.id },
  { file: null }, { fileId: direct.file.id }, { source: "ai" }, { createdAt: 1 },
]) await post(bob, { ...validEdit, ...invalid }, 400);
await checkHistory(owner, [group], 0);
await checkHistory(app, [group, direct], 0);
await checkHistory(carol, [group, direct], 0);
console.log("PASS 01  Авторство, членство, источник запроса и неизменяемые поля сообщений");

// Race the author's browser and desktop session against one revision. Neither
// client gets to replace the winning edit with an out-of-date draft.
const alternatives = ["Исправление из программы", "Исправление с сайта"];
const attempts = await Promise.all([app, bob].map((user, i) =>
  edit(user, group, alternatives[i], [200, 409])));
const winner = attempts.findIndex(result => result.message);
assert.notEqual(winner, -1);
assert.ok(attempts[1 - winner].error);
const first = revised(group, attempts[winner].message, alternatives[winner]);
await edit(app, group, "Устаревшая версия", 409);
await remove(bob, group, 409);
await edit(owner, group, "Чужая устаревшая версия", 404);
await remove(carol, group, 404);
const final = await update(browser, first, "Новый заголовок 📌\nВторая строка");
assert.deepEqual((await chat(app, "send", groupDraft)).message, final);
await chat(app, "send", { ...groupDraft, text: final.text }, 409);
await checkHistory(owner, [final], 2);
await checkHistory(app, [final, direct], 2);
assert.deepEqual((await tool(carol, "read_messages", ref)).messages, [final, direct]);
console.log("PASS 02  Конфликт правок с двух устройств, порядок в истории и повтор исходного запроса");

const caption = await update(app, direct, "Личная подпись");
const bare = await update(bob, caption, "");
await checkHistory(carol, [final, bare], 4);
await checkHistory(owner, [final], 2);
await chat(owner, "history", { ...ref, before: bare.id }, 404);
await remove(app, caption, 409);
const original = { fileId: bare.file.id };
assert.deepEqual(await chat(carol, "download", original), file);
await inaccessible(owner, original.fileId);
const forward = draft(second.id, "Копия", { recipientId: other.id, ...original });
const { message: copy } = await tool(carol, "send_message", forward);
assert.notEqual(copy.file.id, original.fileId);
assert.equal(copy.source, "ai");
const copied = { fileId: copy.file.id };
await inaccessible(bob, copied.fileId);
await remove(app, bare);
await remove(bob, bare, 404);
await edit(app, bare, "Возврат", 404);
await chat(bob, "send", directDraft, 409);
for (const user of [app, carol]) {
  await checkHistory(user, [final], 5);
  assert.deepEqual((await chat(user, "history", { ...ref, before: bare.id })).messages, [final]);
  await inaccessible(user, original.fileId);
}
await checkHistory(owner, [final], 2);
await chat(owner, "history", { ...ref, before: bare.id }, 404);
await tool(carol, "send_message", { ...forward, requestId: randomUUID() }, true);
assert.deepEqual(await tool(outsider, "download_file", copied), file);
const amendedCopy = await update(carol, copy, "Обновлённая копия", second.id);
await checkHistory(outsider, [amendedCopy], 1, second.id);
await checkHistory(app, [], 0, second.id);
await remove(outsider, amendedCopy, 404, second.id);
await remove(carol, amendedCopy, 200, second.id);
await inaccessible(outsider, copied.fileId);
await checkHistory(outsider, [], 2, second.id);
console.log("PASS 03  Личная подпись, скрытый счётчик правок и независимая пересылка в другой чат");

// An existing delivery must never be repurposed as an actionable task.
const markers = ["[SharedGPT:Codex]", "[SharedGPT:Classic]", "[SharedGPT:Help]"];
for (const marker of markers) {
  const task = draft(room.id, marker + "\nТестовое задание", { recipientId: recipient.id });
  const { message } = await chat(bob, "send", task);
  await edit(app, message, "Обычное сообщение", 400);
  await edit(app, message, marker + "\nИзменённый текст", 400);
  await edit(app, final, task.text, 400);
  await remove(carol, message, 404);
  await remove(app, message);
  await chat(bob, "send", task, 409);
}
await edit(app, final, "Текст [sharedgpt:codex] Задание", 400);
await checkHistory(owner, [final], 2);
await checkHistory(carol, [final], 8);
assert.deepEqual((await tool(bob, "read_messages", ref)).messages, [final]);
console.log("PASS 04  Задания нельзя изменить или создать правкой, автор может удалить своё задание");

const { settings } = await chat(owner, "roomSettings", ref);
let version = settings.version;
async function restrict(permissions) {
  const result = await chat(owner, "updateRoom", {
    ...ref, version, defaults: { ...settings.defaults, ...permissions },
  });
  version = result.settings.version;
}
const requestFile = upload(room.id, null, "Файл по частям");
const { uploadId } = await start(app, requestFile);
assert.ok((await part(app, uploadId)).ok);
const { message: attached } = await finish(app, uploadId);
const revisedFile = await update(bob, attached, "Другая подпись");
assert.deepEqual((await start(app, requestFile)).message, revisedFile);
assert.deepEqual((await finish(app, uploadId)).message, revisedFile);
assert.deepEqual(await chat(owner, "download", { fileId: revisedFile.file.id }), file);
await restrict({ files: false });
await edit(app, revisedFile, "Нет права на файлы", 403);
await remove(bob, revisedFile);
await restrict({});
await start(app, requestFile, 409);
await finish(app, uploadId, 409);
for (const user of [owner, carol, app]) await inaccessible(user, revisedFile.file.id);
await checkHistory(owner, [final], 4);
await checkHistory(app, [final], 10);
console.log("PASS 05  Подпись файла из загрузки по частям, отзыв права и запрет повторной публикации");

const { message: privateNote } = await chat(bob, "send",
  draft(room.id, "Личное сообщение", { recipientId: recipient.id }));
for (const marker of markers) await edit(app, privateNote, marker + "\nНовое задание", 400);
const { message: assistant } = await chat(app, "assistantSend",
  draft(room.id, "От помощника", { recipientId: "@all" }));
assert.equal(assistant.source, "ai");
await restrict({ post: false });
await edit(app, final, "Нет права писать всем", 403);
const personal = await update(bob, privateNote, "Личная правка");
await restrict({ direct: false, ai: false });
await edit(bob, personal, "Нет права личной переписки", 403);
await edit(app, assistant, "Нет права ИИ", 403);
await checkHistory(owner, [final, assistant], 4);
await checkHistory(carol, [final, personal, assistant], 11);
await remove(app, personal);
await remove(app, assistant);
await restrict({ post: false });
await remove(browser, final);
await restrict({});
await chat(app, "send", groupDraft, 409);
await checkHistory(owner, [], 6);
await checkHistory(carol, [], 14);
await checkHistory(app, [], 14);
assert.deepEqual((await tool(owner, "read_messages", ref)).messages, []);
console.log("PASS 06  Новые права проверяются при изменении, удаление автором остаётся доступным");

const { room: vault } = await chat(app, "vault");
const vaultDraft = draft(vault.id, "Материалы", { file });
const { message: saved } = await chat(app, "send", vaultDraft);
await edit(owner, saved, "Доступ закрыт", 403, vault.id);
await remove(carol, saved, 403, vault.id);
const updated = await update(bob, saved, "😀".repeat(6000), vault.id);
await checkHistory(app, [updated], 1, vault.id);
assert.deepEqual(await tool(bob, "download_file", { fileId: saved.file.id }), file);
await remove(app, updated, 200, vault.id);
await inaccessible(bob, saved.file.id);
await checkHistory(app, [], 2, vault.id);
await chat(bob, "send", vaultDraft, 409);

// An authenticated desktop can resend its own bytes. Neither a visible message
// from another participant nor a copy made by the AI is an upload by this app.
assert.equal((await chat(app, "home")).canForwardOwnFile, true);
assert.equal((await chat(bob, "home")).canForwardOwnFile, undefined);
const inVault = await start(app, upload(vault.id, null));
await part(app, inVault.uploadId);
const { message: own } = await finish(app, inVault.uploadId);
const repeat = draft(room.id, "Повтор", { recipientId: recipient.id, fileId: own.file.id });
const resend = (input, expected) => chat(app, "forwardOwnFile", input, expected);
for (const user of [{}, bob]) await chat(user, "forwardOwnFile", repeat, 401);
await chat(app, "send", repeat, 400);
for (const invalid of [{ recipientId: undefined }, { file }, { source: "ai" }, { fileId: null }])
  await resend({ ...repeat, ...invalid }, 400);
await resend({ ...repeat, recipientId: other.id }, 403);
for (const permissions of [{ files: false }, { direct: false }, { ai: false }]) {
  await restrict(permissions);
  await resend({ ...repeat, text: permissions.ai === false ? "[SharedGPT:Codex]\nВопрос" : repeat.text }, 403);
}
await restrict({});
const missing = { missingReference: true };
for (const recipientId of [null, author.id]) {
  const { message: theirs } = await chat(carol, "send", draft(room.id, "", { recipientId, file }));
  await chat(app, "download", { fileId: theirs.file.id });
  assert.deepEqual(await resend({ ...repeat, fileId: theirs.file.id }), missing);
  const { message: aiCopy } = await chat(app, "assistantSend",
    draft(vault.id, "", { recipientId: "@all", fileId: theirs.file.id }));
  assert.deepEqual(await resend({ ...repeat, fileId: aiCopy.file.id }), missing);
}
const [a, b] = await Promise.all([resend(repeat), resend(repeat)]);
assert.deepEqual(a, b);
assert.equal(a.message.source, "chat");
assert.equal(a.message.recipientId, recipient.id);
assert.notEqual(a.message.file.id, own.file.id);
await inaccessible(owner, a.message.file.id);
await resend({ ...repeat, recipientId: null }, 409);
await start(app, { ...upload(room.id, recipient.id), requestId: repeat.requestId }, 409);
const pending = upload(room.id, recipient.id);
const reserved = await start(app, pending);
await resend({ ...repeat, requestId: pending.requestId }, 409);
await json(app, "/api/files", { action: "abort", uploadId: reserved.uploadId });
const racing = upload(room.id, recipient.id);
const [started, copiedAgain] = await Promise.all([
  start(app, racing, [200, 409]),
  resend({ ...repeat, requestId: racing.requestId }, [200, 409]),
]);
assert.notEqual(!!started.uploadId, !!copiedAgain.message);
if (started.uploadId) await json(app, "/api/files", { action: "abort", uploadId: started.uploadId });
else await remove(app, copiedAgain.message);
await remove(app, own, 200, vault.id);
assert.deepEqual(await resend(repeat), a);
assert.deepEqual(await chat(carol, "download", { fileId: a.message.file.id }), file);
const stale = { ...repeat, requestId: randomUUID() };
assert.deepEqual(await resend(stale), missing);
const retry = await start(app, { ...upload(room.id, recipient.id), requestId: stale.requestId });
assert.ok(retry.uploadId);
await json(app, "/api/files", { action: "abort", uploadId: retry.uploadId });
const next = await resend(draft(vault.id, "", { recipientId: null, fileId: a.message.file.id }));
await remove(app, a.message);
await resend(repeat, 409);
await inaccessible(carol, a.message.file.id);
assert.deepEqual(await chat(app, "download", { fileId: next.message.file.id }), file);
await remove(app, next.message, 200, vault.id);
await chat(app, "logout");
await edit(app, saved, "После выхода", 401, vault.id);
await resend(repeat, 401);
console.log("PASS 07  Личная папка, граница 12 000 UTF-16, отзыв доступа при удалении и выходе");
console.log("PASS 08  Повтор своего файла, личная доставка, права, дубликаты и удаление исходника");
console.log(`PASS 8/8 • ${requests} HTTP • ${origin}`);
