// node tests/task-status.mjs PORT
// Only a migrated, isolated worker on loopback. Three synthetic accounts,
// two clients for the recipient. No model sessions, prompts or real messages.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { request } from "node:http";

const port = Number(process.argv[2]);
assert.ok(process.argv.length === 3 && Number.isInteger(port) && port > 0 && port <= 65535,
  "Usage: node tests/task-status.mjs PORT");
const host = "127.0.0.1";
const origin = "http://" + host + ":" + port;
const run = randomUUID();
const web = name => ({
  origin,
  "oai-authenticated-user-id": name + "-" + run,
  "oai-authenticated-user-email": name + "-" + run + "@example.invalid",
  "oai-authenticated-user-full-name": name,
  "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8",
});
const owner = web("owner"), author = web("author"), recipient = web("recipient");
let requests = 0;

// The client only talks to the three fixed routes below, without redirects.
async function post(user, path, body, expected = 200) {
  const data = Buffer.from(JSON.stringify(body));
  requests++;
  const response = await new Promise((resolve, reject) => {
    const req = request({
      host, port, path, method: "POST", agent: false,
      headers: { ...user, "content-type": "application/json", "content-length": data.length },
    }, resolve);
    req.on("error", reject);
    req.setTimeout(30000, () => req.destroy(new Error("Local request timeout")));
    req.end(data);
  });
  const chunks = [];
  for await (const chunk of response) chunks.push(chunk);
  const label = [path, body.action ?? body.params?.name, body.status, "HTTP", response.statusCode].join(" ");
  assert.match(response.headers["content-type"] ?? "", /application\/json/i, label);
  const value = JSON.parse(Buffer.concat(chunks).toString());
  assert.ok([expected].flat().includes(response.statusCode), label + " expected " + expected + " " + (value.error ?? ""));
  if (response.statusCode !== 200) {
    assert.deepEqual(Object.keys(value), ["error"], label);
    assert.ok(typeof value.error === "string" && value.error.length > 0, label);
  }
  return value;
}
const chat = (u, action, args = {}, expected) => post(u, "/api/chat", { action, ...args }, expected);
const action = (u, args, expected) => post(u, "/api/messages", args, expected);
async function tool(u, name, args) {
  const id = randomUUID();
  const rpc = await post(u, "/mcp", {
    jsonrpc: "2.0", id, method: "tools/call", params: { name, arguments: args },
  });
  assert.equal(rpc.id, id);
  assert.equal(rpc.jsonrpc, "2.0");
  assert.ok(rpc.result && !rpc.result.isError, name);
  return JSON.parse(rpc.result.content[0].text);
}

const { code } = await chat(recipient, "issueCode");
const { token } = await chat({}, "redeem", { code });
const app = { authorization: "Bearer " + token };
const { me: sender } = await chat(author, "home");
const { me: worker } = await chat(app, "home");
const browser = { ...recipient, "X-SharedGPT-Viewer": encodeURIComponent(worker.id) };
const { room } = await chat(owner, "create", { name: "Проверка задач" });
const ref = { roomId: room.id };
const { code: invitation } = await chat(owner, "inviteCode", ref);
await chat(author, "join", { token: invitation });
const draft = (text, fields) => ({ ...ref, recipientId: worker.id, text, requestId: randomUUID(), ...fields });
const send = async (text, fields) => (await chat(author, "send", draft(text, fields))).message;
const task = "[SharedGPT:Codex]\nТестовая задача";
const answer = "Ответ Codex\nТестовый ответ";
const target = message => ({ ...ref, messageId: message.id });
const report = (message, status, attemptId) => ({ action: "taskStatus", ...target(message), status, attemptId });
const reply = (message, attemptId, text = answer) => ({ action: "taskReply", ...target(message), attemptId, text });
const remove = (user, message) => action(user, { action: "delete", ...target(message), expectedRevision: message.revision });
const history = (user, fields) => chat(user, "history", { ...ref, ...fields });
async function move(message, status, attemptId, expectedStatus = status, user = app) {
  const result = await action(user, report(message, status, attemptId));
  assert.deepEqual(result, { status: expectedStatus });
}
async function checkPrivate() {
  const view = await history(owner);
  assert.deepEqual(view.messages, []);
  assert.deepEqual(view.taskStates, {});
  assert.equal(view.changesVersion, 0);
  assert.equal(view.more, false);
  assert.deepEqual(await tool(owner, "read_messages", ref), { messages: [], more: false });
}
async function checkState(message, status, attemptId) {
  // Only reads carry taskStatus. The sparse client map omits the initial
  // "sent" state and assistant tools forward just the visible messages.
  assert.ok(!Object.hasOwn(message, "taskStatus"));
  const expected = status ? { ...message, taskStatus: status } : message;
  for (const [user, account] of [[author, author], [app, recipient]]) {
    const view = await history(user);
    assert.equal(view.taskStates[message.id], status === "sent" ? undefined : status);
    assert.deepEqual(view.messages.find(m => m.id === message.id), expected);
    assert.deepEqual(await tool(account, "read_messages", ref), { messages: view.messages, more: view.more });
    if (attemptId) assert.ok(!JSON.stringify(view).includes(attemptId));
  }
}

const unseen = report({ id: randomUUID() }, "delivered");
await action(app, unseen, 403);
await chat(app, "join", { token: invitation });
await action(app, unseen, 404);
const initial = draft(task);
const { message: first } = await chat(author, "send", initial);
const receipt = report(first, "delivered");
const attempt = randomUUID();
for (const user of [owner, author]) {
  await action(user, receipt, 404);
  await action(user, report(first, "accepted", attempt), 404);
  await action(user, reply(first, attempt), 404);
}
await action({}, receipt, 401);
await action({ ...browser, "X-SharedGPT-Viewer": encodeURIComponent(sender.id) }, receipt, 401);
await action({ ...browser, origin: "https://example.invalid" }, receipt, 403);
await action(app, { ...receipt, roomId: (await chat(app, "vault")).room.id }, 404);
await chat(owner, "history", { ...ref, before: first.id }, 404);
for (const invalid of [
  { status: "sent" }, { status: "replied" }, { status: "unknown" }, { status: "accepted" },
  { status: "failed" }, { status: "running", attemptId: "1" }, { attemptId: attempt },
  { recipientId: sender.id }, { text: "диагностика" }, { messageId: "" },
]) await action(app, { ...receipt, ...invalid }, 400);
await checkState(first, "sent");
await checkPrivate();
console.log("PASS 01  Вход через браузер и приложение, роль получателя и строгий формат статусов");

await move(first, "delivered", undefined, "delivered", browser);
await move(first, "delivered");
await checkState(first, "delivered");
await action(app, report(first, "running", attempt), 409);
await action(app, report(first, "completed", attempt), 409);
await action(app, reply(first, attempt), 409);
await move(first, "accepted", attempt);
await move(first, "accepted", attempt);
await move(first, "delivered", undefined, "accepted");
await checkState(first, "accepted", attempt);
await action(app, report(first, "completed", attempt), 409);
await action(app, report(first, "accepted", randomUUID()), 409);
await action(app, report(first, "running", randomUUID()), 409);
await action(app, reply(first, attempt), 409);
await move(first, "running", attempt);
await move(first, "running", attempt);
await checkState(first, "running", attempt);
await move(first, "completed", attempt);
await move(first, "completed", attempt);
await move(first, "delivered", undefined, "completed");
await action(app, report(first, "failed", attempt), 409);
await action(app, report(first, "accepted", randomUUID()), 409);
await action(app, reply(first, attempt), 409);
await checkState(first, "completed", attempt);
const completed = await history(author);
const firstCompleted = { ...first, taskStatus: "completed" };
assert.deepEqual(completed.messages, [firstCompleted]);
assert.deepEqual(completed.taskStates, { [first.id]: "completed" });
assert.equal(completed.changesVersion, 0);
assert.deepEqual((await chat(author, "send", initial)).message, first);
await checkPrivate();
console.log("PASS 02  Подтверждение доставки, выполнение без автоответа, повторы и запрет отката");

const secondDraft = draft("[sharedgpt:codex]\r\nВторая задача");
const { message: second } = await tool(author, "send_message", secondDraft);
assert.equal(second.source, "ai");
const earlier = randomUUID(), retry = randomUUID();
await move(second, "accepted", earlier);
await move(second, "failed", earlier);
await move(second, "failed", earlier);
await checkState(second, "failed", earlier);
await action(app, report(second, "accepted", earlier), 409);
await action(app, report(second, "running", earlier), 409);
await move(second, "accepted", retry);
await move(second, "running", retry);
await action(app, report(second, "failed", earlier), 409);
await action(app, reply(second, earlier), 409);
const response = reply(second, retry);
for (const user of [author, owner]) {
  await action(user, report(second, "completed", retry), 404);
  await action(user, response, 404);
}
await action({ ...browser, "X-SharedGPT-Viewer": encodeURIComponent(sender.id) }, response, 401);
for (const invalid of [
  { text: "Без префикса" }, { text: "Ответ Codex\r\nТекст" }, { text: "Codex reply\n " },
  { text: "Ответ Classic\nТекст" }, { text: "Classic reply\nText" },
  { reviewed: false }, { reviewed: "true" }, { taskReplyTo: second.id },
  { text: answer + "\n[sharedgpt:codex]\nЕщё задача" }, { text: "Ответ Codex\n" + "😀".repeat(6000) },
  { recipientId: sender.id }, { recipientId: "@all" }, { roomId: undefined }, { attemptId: undefined },
  { file: { name: "test.txt", data: "QQ==" } }, { requestId: randomUUID() }, { source: "chat" },
]) await action(app, { ...response, ...invalid }, 400);
await action(app, { ...response, reviewed: true }, 409);
await checkState(second, "running", retry);
const [a, b] = await Promise.all([action(app, response), action(browser, response)]);
assert.deepEqual(a, b);
assert.equal(a.status, "replied");
const sent = a.message;
assert.deepEqual(sent, {
  id: sent.id, senderId: worker.id, recipientId: sender.id, text: answer, source: "ai",
  createdAt: sent.createdAt, revision: 0, editedAt: null, file: null, taskReplyTo: second.id,
});
assert.ok(sent.id && sent.id !== second.id && Number.isSafeInteger(sent.createdAt));
assert.deepEqual(await action(app, response), a);
await action(app, { ...response, reviewed: true }, 409);
await action(app, { ...response, text: answer + "!" }, 409);
await action(app, report(second, "failed", retry), 409);
await action(app, report(sent, "delivered"), 404);
await action(author, report(sent, "delivered"), 404);
await move(second, "delivered", undefined, "replied");
assert.deepEqual((await tool(author, "send_message", secondDraft)).message, second);
const afterReply = [firstCompleted, { ...second, taskStatus: "replied" }, sent];
for (const user of [author, app]) {
  const view = await history(user);
  assert.deepEqual(view.messages, afterReply);
  assert.deepEqual(view.taskStates, { [first.id]: "completed", [second.id]: "replied" });
  assert.equal(view.changesVersion, 0);
  assert.ok(!JSON.stringify(view).includes(retry));
  const page = await history(user, { before: second.id });
  assert.deepEqual(page.messages, [firstCompleted]);
  assert.deepEqual(page.taskStates, { [first.id]: "completed" });
}
await checkPrivate();
console.log("PASS 03  Повтор после ошибки, ответ только автору, однократная доставка и приватность страницы");

// The owner can change room rules but must never learn private task data.
let version = (await chat(owner, "roomSettings", ref)).settings.version;
async function restrict(userId, permissions) {
  const overrides = userId ? [{ userId, permissions }] : [];
  const updated = await chat(owner, "updateRoom", { ...ref, version, overrides });
  version = updated.settings.version;
}
const file = { name: "test.txt", data: Buffer.from("Тестовый файл").toString("base64") };
const attached = await send(task + " с файлом", { file });
const original = randomUUID(), attemptB = randomUUID();
await restrict(sender.id, { files: false });
await move(attached, "delivered");
await action(app, report(attached, "accepted", original), 403);
await restrict(worker.id, { direct: false });
await action(app, report(attached, "accepted", original), 403);
await restrict();
await move(attached, "accepted", original);
await restrict(sender.id, { ai: false });
await action(app, report(attached, "running", original), 403);
await move(attached, "failed", original);
await restrict();
await move(attached, "accepted", attemptB);
await move(attached, "running", attemptB);
for (const [userId, permissions] of [
  [worker.id, { ai: false }], [sender.id, { direct: false }], [worker.id, { files: false }],
]) {
  await restrict(userId, permissions);
  await action(app, reply(attached, attemptB), 403);
  await action(app, report(attached, "completed", attemptB), 403);
  await checkState(attached, "running", attemptB);
}
await move(attached, "failed", attemptB);
await restrict();
await action(app, report(attached, "accepted", original), 409);
const lastAttempt = randomUUID();
await move(attached, "accepted", lastAttempt);
await move(attached, "running", lastAttempt);
const english = reply(attached, lastAttempt, "Codex reply\nLocal test");
const { message: result } = await action(browser, english);
assert.equal(result.recipientId, sender.id);
assert.equal(result.senderId, worker.id);
assert.equal(result.source, "ai");
assert.equal(result.text, english.text);
assert.equal(result.taskReplyTo, attached.id);
assert.equal(result.file, null);
const afterEnglish = [...afterReply, { ...attached, taskStatus: "replied" }, result];
assert.deepEqual((await history(app)).messages, afterEnglish);
assert.deepEqual(await chat(app, "download", { fileId: attached.file.id }), file);
await chat(owner, "download", { fileId: attached.file.id }, 404);
await checkPrivate();
console.log("PASS 04  Смена прав обеих сторон, вложение, повторная попытка и английский ответ");

// Two clients accepting different attempts, then different answers. Both races
// must produce one winner regardless of scheduling.
const contested = await send(task + " с двух устройств");
const clients = [app, browser];
async function race(bodies) {
  const results = await Promise.all(bodies.map((body, i) => action(clients[i], body, [200, 409])));
  const wins = results.filter(r => !r.error);
  assert.equal(wins.length, 1);
  return { winner: wins[0], index: results.indexOf(wins[0]) };
}
const contenders = [randomUUID(), randomUUID()];
const accepted = await race(contenders.map(id => report(contested, "accepted", id)));
assert.deepEqual(accepted.winner, { status: "accepted" });
const current = contenders[accepted.index];
await action(app, report(contested, "running", contenders[1 - accepted.index]), 409);
await move(contested, "running", current);
const candidates = [reply(contested, current), reply(contested, current, answer + " B")];
const { winner, index } = await race(candidates);
assert.equal(winner.status, "replied");
assert.equal(winner.message.text, candidates[index].text);
assert.deepEqual(await action(app, candidates[index]), winner);
await action(browser, candidates[1 - index], 409);
await checkState(contested, "replied", current);
assert.deepEqual((await history(author)).messages, [
  ...afterEnglish, { ...contested, taskStatus: "replied" }, winner.message,
]);
const finishing = await send(task + " с отменой");
const finishId = randomUUID();
await move(finishing, "accepted", finishId);
await move(finishing, "running", finishId);
const terminal = await race([report(finishing, "failed", finishId), reply(finishing, finishId)]);
assert.equal(terminal.winner.status, terminal.index === 0 ? "failed" : "replied");
await checkState(finishing, terminal.winner.status, finishId);
assert.equal((await history(author)).messages.length, 8 + terminal.index);
await checkPrivate();
console.log("PASS 05  Гонки двух попыток, разных ответов и завершения с ошибкой");

for (const text of [
  "Обычное сообщение", "[SharedGPT:Classic] Текст", "[SharedGPT:Help]\nТекст",
  "[SharedGPT:Codex] Без переноса", " " + task, "[SharedGPT:Codex]\n  ",
  " [SharedGPT:Classic]\nТекст", "[SharedGPT:Classic]\r\n \t", "[SharedGPT:Classic] \nТекст",
]) {
  const message = await send(text);
  await action(app, report(message, "delivered"), 404);
  await action(app, report(message, "accepted", randomUUID()), 404);
  await checkState(message, undefined);
}
// A retry after a manual edit must neither restore the first text nor send
// a duplicate. Deletion likewise invalidates the first response.
const edited = await action(app, {
  action: "edit", ...target(result), expectedRevision: 0, text: "Исправлено вручную",
});
const afterEdit = (await history(author)).messages;
await action(app, english, 409);
assert.deepEqual(afterEdit.find(m => m.id === result.id), edited.message);
assert.equal(edited.message.taskReplyTo, attached.id);
assert.deepEqual((await history(author)).messages, afterEdit);
await checkState(attached, "replied", lastAttempt);
await remove(app, sent);
await action(app, response, 409);
await checkState(second, "replied", retry);
const deleted = await send(task + " для удаления");
const deletedId = randomUUID();
await move(deleted, "accepted", deletedId);
await move(deleted, "running", deletedId);
await remove(author, deleted);
await action(app, report(deleted, "delivered"), 404);
await action(app, reply(deleted, deletedId), 404);
for (const user of [author, app]) {
  const view = await history(user);
  assert.equal(view.changesVersion, 3);
  assert.deepEqual(view.messages, afterEdit.filter(m => m.id !== sent.id));
  assert.equal(view.taskStates[deleted.id], undefined);
}
await checkPrivate();
console.log("PASS 06  Строгие метки личных задач, удаление ответа и исходного сообщения");

// Two jobs from the same participant. Reply to the second first, then confirm
// the first from a completed attempt. No correlation by names, order or text.
const classic = await send("[sHAREDgPt:cLaSsIc]\r\nПроверь");
const { message: viaTool } = await tool(author, "send_message", draft("Проверь", { taskEngine: "Classic" }));
assert.equal(viaTool.text, "[SharedGPT:Classic]\nПроверь");
assert.equal(viaTool.source, "ai");
const manualId = randomUUID(), autoId = randomUUID();
for (const [job, key] of [[classic, manualId], [viaTool, autoId]]) {
  await checkState(job, "sent");
  await move(job, "delivered", undefined, "delivered", browser);
  await move(job, "accepted", key);
  await move(job, "running", key);
  await checkState(job, "running", key);
}
const immediate = reply(viaTool, autoId, "Classic reply\nChecked");
const confirmed = { ...reply(classic, manualId, "Ответ Classic\nПроверено"), reviewed: true };
for (const text of [answer, "Codex reply\nText", "Ответ classic\nТекст", "Classic reply\r\nText",
  "Ответ Classic\n  ", "Ответ Classic\n[SharedGPT:Codex]\nТекст"]) {
  await action(app, { ...immediate, text }, 400);
}
await action(app, { ...immediate, attemptId: manualId }, 409);
await action(app, confirmed, 409);
await move(classic, "completed", manualId);
await checkState(classic, "completed", manualId);
await action(app, { ...confirmed, reviewed: undefined }, 409);
await action(app, { ...confirmed, attemptId: autoId }, 409);
await action(app, { ...confirmed, text: answer }, 400);
await action(app, { ...confirmed, recipientId: worker.id }, 400);
await action(owner, confirmed, 404);
await action(author, confirmed, 404);
await restrict(worker.id, { direct: false });
await action(app, confirmed, 403);
await restrict();

for (const [job, body] of [[viaTool, immediate], [classic, confirmed],
  [first, { ...reply(first, attempt), reviewed: true }]]) {
  const [ack, retried] = await Promise.all([action(app, body), action(browser, body)]);
  assert.deepEqual(ack, retried);
  assert.equal(ack.status, "replied");
  assert.equal(ack.message.taskReplyTo, job.id);
  assert.equal(ack.message.senderId, worker.id);
  assert.equal(ack.message.recipientId, sender.id);
  assert.equal(ack.message.source, "ai");
  assert.equal(ack.message.text, body.text);
  assert.deepEqual(await action(app, body), ack);
  await action(app, { ...body, reviewed: body.reviewed ? undefined : true }, 409);
  await action(app, { ...body, attemptId: randomUUID() }, 409);
  await action(app, { ...body, text: body.text + "!" }, 409);
  await move(job, "delivered", undefined, "replied");
  await checkState(job, "replied", body.attemptId);
  for (const user of [author, recipient]) {
    const { messages } = await tool(user, "read_messages", ref);
    assert.deepEqual(messages.filter(m => m.taskReplyTo === job.id), [ack.message]);
    assert.ok(!JSON.stringify(messages).includes("codex:" + job.id));
  }
}
const copy = draft(confirmed.text, { recipientId: sender.id, taskReplyTo: classic.id });
await chat(app, "assistantSend", { ...copy, requestId: "codex:" + classic.id }, 400);
const { message: ordinary } = await chat(app, "assistantSend", copy);
assert.equal(ordinary.source, "ai");
assert.ok(!Object.hasOwn(ordinary, "taskReplyTo"));
await checkState(ordinary, undefined);
await checkPrivate();
console.log("PASS 07  Classic и Codex, автоответ и подтверждение, привязка без дублей в истории и MCP");

// The legacy API keeps its message shape. The task just outside this page
// still has a state, but it may only be returned with its own visible page.
const old = await send(task + " перед границей страницы");
await move(old, "delivered");
let cursor;
for (let i = 0; i < 50; i++) {
  const message = await send("Страница " + i);
  cursor ??= message.id;
}
const latest = await history(app);
assert.equal(latest.messages.length, 50);
assert.equal(latest.more, true);
assert.deepEqual(latest.taskStates, {});
const older = await history(author, { before: cursor });
assert.deepEqual(older.messages.at(-1), { ...old, taskStatus: "delivered" });
assert.equal(older.taskStates[old.id], "delivered");
assert.ok(Object.keys(older.taskStates).every(id => older.messages.some(m => m.id === id)));
assert.deepEqual((await tool(recipient, "read_messages", ref)).messages, latest.messages);
assert.deepEqual((await tool(author, "read_messages", { ...ref, before: cursor })).messages, older.messages);
await checkPrivate();
await chat(app, "logout");
await action(app, report(old, "accepted", randomUUID()), 401);
await chat(owner, "deleteRoom", { ...ref, version, confirmName: room.name });
await action(browser, report(old, "delivered"), 403);
console.log("PASS 08  Пагинация, прежний формат MCP, выход с устройства и удаление комнаты");
console.log("PASS 8/8 • " + requests + " HTTP • " + origin);
