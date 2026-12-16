// node tests/site-tools.mjs 8796
// Uses the production callback code and a real loopback Worker. The browser
// registry and confirmation dialog are test doubles, not ChatGPT itself.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { stripTypeScriptTypes } from "node:module";

const port = Number(process.argv[2]);
assert.ok(Number.isInteger(port) && port > 0 && port < 65536, "Specify a loopback port");
const origin = "http://127.0.0.1:" + port;
const users = ["Author", "Recipient", "Observer"].map(name => ({
  origin, "content-type": "application/json",
  "oai-authenticated-user-id": crypto.randomUUID(),
  "oai-authenticated-user-email": name + "@example.invalid",
  "oai-authenticated-user-full-name": name,
  "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8",
}));
const [author, recipient, observer] = users;
const userId = author["oai-authenticated-user-id"];
const recipientId = recipient["oai-authenticated-user-id"];
async function chat(headers, action, args = {}) {
  const res = await fetch(origin + "/api/chat", {
    method: "POST", redirect: "error", headers, body: JSON.stringify({ action, ...args }),
  });
  assert.ok(res.ok, action + " HTTP " + res.status);
  return res.json();
}

const { room } = await chat(author, "create", { name: "WebMCP QA" });
const ref = { roomId: room.id };
const { code } = await chat(author, "inviteCode", ref);
for (const person of [recipient, observer]) await chat(person, "join", { token: code });
let account = author, sent = 0, refreshed = 0, transferCalls = 0, wrongMetadata = false;
const transport = async (path, options) => {
  assert.equal(path, "/api/site-tools");
  assert.equal(options.redirect, "error");
  assert.equal(options.credentials, "same-origin");
  assert.equal(new Headers(options.headers).get("x-shared-gpt-account"), userId);
  const { id, params } = JSON.parse(options.body);
  if (params.name === "send_message") sent++;
  if (params.name === "transfer_file") transferCalls++;
  if (wrongMetadata && params.name === "download_file" && params.arguments.metadataOnly) {
    const text = JSON.stringify({ id: "different-file", name: "wrong.txt", size: 2 });
    return Response.json({ id, result: { content: [{ type: "text", text }] } });
  }
  const headers = new Headers(options.headers);
  for (const [key, value] of Object.entries(account)) headers.set(key, value);
  return fetch(origin + path, { ...options, headers });
};

const registry = new Map();
let popup, onDialog, cleanup;
class Element {
  children = [];
  style = {};
  constructor(tag) { this.tag = tag; }
  appendChild(node) { this.children.push(node); return node; }
  setAttribute(name, value) { this[name] = value; }
  showModal() {
    popup = this;
    this.open = true;
    queueMicrotask(() => onDialog(this.children[0].children));
  }
  close() { this.open = false; this.onclose?.(); }
  remove() { popup = undefined; }
}
const browser = {
  hidden: false, body: new Element("body"),
  createElement: tag => new Element(tag),
  querySelector: () => popup,
  modelContext: {
    registerTool(tool, { signal }) {
      assert.ok(!registry.has(tool.name));
      registry.set(tool.name, tool);
      signal.addEventListener("abort", () => registry.delete(tool.name), { once: true });
    },
  },
};
const window = { dispatchEvent(event) {
  assert.equal(event.type, "shared-gpt-sent");
  assert.equal(event.detail.roomId, room.id);
  refreshed++;
} };
const read = file => readFileSync(new URL("../shared-gpt/" + file, import.meta.url), "utf8");
const source = read("app/SiteTools.tsx").replace(/^import .+$/gm, "").replace("export default function", "function");
const taskSource = read("lib/task-text.ts").replace(/^export /gm, "");
const translations = stripTypeScriptTypes(read("app/labels.ts")).replace(/^export /gm, "");
const { translate, translateError, localizeTool, browserLocale } = new Function(
  translations + "\nreturn {translate, translateError, localizeTool, browserLocale};"
)();
let locale = "ru";
const site = new Function("document", "window", "fetch", "catalog", "useEffect",
  "useLanguage", "translate", "translateError", "localizeTool",
  stripTypeScriptTypes(taskSource + "\n" + source) + "\nreturn SiteTools;")(
    browser, window, transport, JSON.parse(read("lib/mcp-tools.json")), install => { cleanup = install(); },
    () => ({locale, t: label => translate(locale, label)}), translate, translateError, localizeTool);

site({ userId: "" });
assert.equal(registry.size, 0);
site({ userId });
assert.equal(registry.size, 6);
const invoke = (name, args = {}) => registry.get(name).execute(args);
assert.equal((await invoke("list_chats")).me.id, userId);
assert.equal((await invoke("list_members", ref)).members.length, 3);
assert.deepEqual((await invoke("read_messages", ref)).messages, []);
console.log("PASS 01  Вход и регистрация шести инструментов в модели WebMCP, запросы к Worker");

const proposal = () => ({
  ...ref, recipientId, text: "Личный ответ", requestId: crypto.randomUUID(),
  file: { name: "ответ.txt", text: "Содержимое файла" },
});
const send = draft => invoke("send_message", draft);
for (const recipientId of ["", null, undefined, "unknown", userId]) {
  assert.ok((await send({ ...proposal(), recipientId })).error);
}
assert.ok((await send({ ...proposal(), file: { name: "x", text: "a", data: "QQ==" } })).error);
assert.ok((await send({ ...proposal(), file: { name: "x", data: "A".repeat(6990512) } })).error);
const buttons = nodes => nodes.filter(el => el.tag === "button");
onDialog = nodes => {
  const [cancel, approve] = buttons(nodes);
  assert.ok(cancel.autofocus);
  approve.onclick({ isTrusted: false });
  assert.ok(popup.open);
  cancel.onclick();
};
assert.ok((await send(proposal())).error);
onDialog = nodes => {
  account = observer;
  buttons(nodes)[1].onclick({ isTrusted: true });
};
assert.ok((await send(proposal())).error);
account = author;
assert.equal(sent, 0);
assert.equal(refreshed, 0);
console.log("PASS 02  Отказ при неверном адресате, слишком большом файле, отмене, ненастоящем клике и смене аккаунта");

const draft = proposal();
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent?.includes("Лично для Recipient")));
  assert.ok(nodes.some(n => n.textContent?.includes("WebMCP QA")));
  assert.ok(nodes.some(n => n.value === draft.text));
  assert.ok(nodes.some(n => n.value === draft.file.text));
  draft.recipientId = "@all";
  draft.text = "Подмена";
  draft.file.text = "Подмена";
  buttons(nodes)[1].onclick({ isTrusted: true });
};
const { message } = await send(draft);
assert.equal(message.recipientId, recipientId);
assert.equal(message.text, "Личный ответ");
assert.equal(message.source, "ai");
const file = await invoke("download_file", { fileId: message.file.id });
assert.equal(Buffer.from(file.data, "base64").toString("utf8"), "Содержимое файла");
assert.deepEqual((await chat(observer, "history", ref)).messages, []);
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent === "Всем участникам чата"));
  buttons(nodes)[1].onclick({ isTrusted: true });
};
const group = await send({ ...proposal(), recipientId: "@all", text: "Всем" });
assert.equal(group.message.recipientId, null);
assert.deepEqual((await chat(observer, "history", ref)).messages, [group.message]);
assert.equal(sent, 2);
assert.equal(refreshed, 2);
onDialog = () => cleanup();
assert.ok((await send(proposal())).error);
assert.equal(sent, 2);
assert.equal(registry.size, 0);
assert.equal(popup, undefined);
console.log("PASS 03  Предпросмотр, неизменяемость данных, подтверждение, личный файл, рассылка, отзыв регистрации");

site({ userId });
const { room: vault } = await chat(author, "vault");
assert.equal(vault.isVault, true);
const vaultBytes = Buffer.from("Только моему собеседнику");
const { message: personal } = await chat(author, "send", {
  roomId: vault.id, recipientId: null, requestId: crypto.randomUUID(), text: "",
  file: { name: "личное.txt", data: vaultBytes.toString("base64") },
});
const fileId = personal.file.id;
const meta = await invoke("download_file", { fileId, metadataOnly: true });
assert.equal(meta.id, fileId);
assert.equal(meta.name, "личное.txt");
assert.equal(meta.size, vaultBytes.length);
assert.ok(!("data" in meta));
assert.ok((await invoke("download_file", { fileId, part: 0 })).error);
assert.ok((await invoke("download_file", { fileId, part: 1, metadataOnly: true })).error);
const forward = { ...ref, text: "", requestId: crypto.randomUUID(), recipientId, fileId };
onDialog = () => assert.fail("Неверное вложение показано для отправки");
assert.ok((await send({ ...proposal(), fileId })).error);
assert.ok((await send({ ...forward, fileId: crypto.randomUUID() })).error);
wrongMetadata = true;
assert.ok((await send(forward)).error);
wrongMetadata = false;
assert.equal(sent, 2);
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent?.includes(meta.name)));
  assert.ok(nodes.some(n => n.textContent?.includes(fileId)));
  assert.ok(nodes.some(n => n.textContent?.includes("Лично для Recipient")));
  assert.ok(nodes.some(n => n.textContent?.includes("WebMCP QA")));
  forward.fileId = crypto.randomUUID();
  forward.recipientId = "@all";
  buttons(nodes)[1].onclick({ isTrusted: true });
};
const forwarded = await send(forward);
assert.equal(forwarded.message.recipientId, recipientId);
assert.equal(forwarded.message.file.name, meta.name);
assert.notEqual(forwarded.message.file.id, fileId);
assert.equal((await chat(recipient, "download", { fileId: forwarded.message.file.id })).data, vaultBytes.toString("base64"));
assert.deepEqual((await chat(observer, "history", ref)).messages, [group.message]);
assert.equal(sent, 3);
assert.equal(refreshed, 3);
console.log("PASS 04  Передача из личной папки, проверка метаданных и неизменяемость выбранного файла");

const transfer = args => invoke("transfer_file", args);
const partSize = 5242880;
const begin = () => ({
  ...ref, action: "start", recipientId, text: "Две части", requestId: crypto.randomUUID(), name: "проект.bin", size: partSize + 1,
});
const testId = crypto.randomUUID();
const last = Buffer.from([253]).toString("base64");
onDialog = () => assert.fail("Неверная передача показана для подтверждения");
for (const action of ["abort", "complete", "unknown"]) assert.ok((await transfer({ action, uploadId: testId })).error);
assert.ok((await transfer({ action: "part", uploadId: testId, part: 1, data: last })).error);
assert.ok((await transfer({ ...begin(), size: 4294967297 })).error);
assert.ok((await transfer({ ...begin(), recipientId: "unknown" })).error);
assert.ok((await transfer({ ...begin(), uploadId: testId })).error);
assert.ok((await transfer({ ...begin(), name: "../avoid.bin" })).error);
onDialog = nodes => buttons(nodes)[0].onclick();
assert.ok((await transfer(begin())).error);
assert.equal(transferCalls, 0);
const startDraft = begin();
let approvals = 0;
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent?.includes("проект.bin")));
  assert.ok(nodes.some(n => n.textContent?.includes("Лично для Recipient")));
  assert.ok(nodes.some(n => n.textContent?.includes("WebMCP QA")));
  assert.ok(nodes.some(n => n.value === "Две части"));
  assert.ok(nodes.some(n => n.textContent?.includes("после загрузки")));
  startDraft.recipientId = "@all";
  startDraft.name = "подмена.bin";
  buttons(nodes)[1].onclick({ isTrusted: true });
  approvals++;
};
const { uploadId } = await transfer(startDraft);
assert.ok(uploadId);
const complete = { action: "complete", uploadId };
const tail = { action: "part", uploadId, part: 2, data: last };
assert.ok((await transfer(complete)).error);
assert.ok((await transfer({ ...complete, recipientId: "@all" })).error);
assert.ok((await transfer({ ...tail, part: 1 })).error);
assert.ok((await transfer({ ...tail, part: 3 })).error);
assert.equal(transferCalls, 1);
account = observer;
assert.ok((await transfer(tail)).error);
account = author;
assert.ok((await transfer(tail)).ok);
assert.ok((await transfer(complete)).error);
const data = Buffer.alloc(partSize, 133).toString("base64");
assert.ok((await transfer({ action: "part", uploadId, part: 1, data })).ok);
const uploaded = await transfer(complete);
assert.equal(uploaded.message.file.name, "проект.bin");
assert.equal(uploaded.message.file.size, partSize + 1);
assert.equal(uploaded.message.recipientId, recipientId);
assert.equal(uploaded.message.source, "ai");
assert.equal(approvals, 1);
assert.equal(refreshed, 4);
assert.ok((await transfer(complete)).error);
const received = await invoke("download_file", { fileId: uploaded.message.file.id, part: 2 });
assert.equal(received.data, last);
assert.equal(received.part, 2);
const originalInfo = await invoke("download_file", { fileId: uploaded.message.file.id });
assert.match(originalInfo.hint, /^Для пересылки/);
assert.deepEqual((await chat(observer, "history", ref)).messages, [group.message]);
console.log("PASS 05  Подтверждение одной передачи, 5 МиБ и ещё байт, открытие части, защита от подмены адресата и чужой сессии");

const cancelled = await transfer(begin());
assert.ok(cancelled.uploadId);
assert.ok((await transfer({ action: "abort", uploadId: cancelled.uploadId })).ok);
const callsBefore = transferCalls;
assert.ok((await transfer({ ...tail, uploadId: cancelled.uploadId })).error);
assert.ok((await transfer({ ...complete, uploadId: cancelled.uploadId })).error);
assert.equal(transferCalls, callsBefore);
const pending = await transfer(begin());
assert.ok(pending.uploadId);
cleanup();
assert.equal(registry.size, 0);
site({ userId });
assert.ok((await transfer({ ...tail, uploadId: pending.uploadId })).error);
assert.ok((await transfer({ ...complete, uploadId: pending.uploadId })).error);
assert.equal(transferCalls, callsBefore + 1);
cleanup();
assert.equal(registry.size, 0);
assert.equal(refreshed, 4);
console.log("PASS 06  Отмена и закрытие вкладки отзывают локальное разрешение, произвольный complete заблокирован");

assert.equal(browserLocale("ru-RU,ru;q=0.9"), "ru");
assert.equal(browserLocale("ru"), "ru");
assert.equal(browserLocale("en-US"), "en");
assert.equal(browserLocale("fr-FR"), "en");
assert.equal(translate("en", "Общий чат GPT"), "Shared GPT Chat");
assert.equal(translate("en", "Файлы для ИИ"), "AI Files");
assert.equal(translateError("en", "Файл больше 4 ГиБ. Нажмите «Сохранить», чтобы повторить."), "The file exceeds 4 GiB. Click Save to retry.");
locale = "en";
site({ userId });
assert.equal(registry.size, 6);
assert.doesNotMatch(JSON.stringify([...registry.values()]), /[а-яё]/i);
assert.equal(registry.get("send_message").title, "Send a message or file");
const englishRooms = (await invoke("list_chats")).rooms;
assert.equal(englishRooms.find(r => r.isVault)?.name, "AI Files");
assert.equal(englishRooms.find(r => r.id === room.id)?.name, room.name);
const englishInfo = await invoke("download_file", { fileId: uploaded.message.file.id });
assert.match(englishInfo.hint, /^To forward the file, use send_message with fileId/);
assert.deepEqual(englishInfo, { ...originalInfo, hint: englishInfo.hint });
assert.equal(englishInfo.name, "проект.bin");
assert.deepEqual(await invoke("download_file", { fileId: uploaded.message.file.id, part: 2 }), received);
assert.match((await send({ ...proposal(), recipientId: "unknown" })).error, /Recipient not found/);
assert.equal((await invoke("download_file", { fileId: crypto.randomUUID() })).error, "File unavailable.");
const englishDraft = { ...proposal(), text: "Отправить", file: { name: "Файлы для ИИ", text: "Подключение Classic" } };
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent?.includes("Privately to Recipient")));
  assert.ok(nodes.some(n => n.textContent?.includes("File “Файлы для ИИ”")));
  assert.ok(nodes.some(n => n.value === englishDraft.text));
  assert.ok(nodes.some(n => n.value === englishDraft.file.text));
  assert.equal(buttons(nodes)[1].textContent, "Send privately");
  buttons(nodes)[0].onclick();
};
assert.match((await send(englishDraft)).error, /Cancelled/);
assert.deepEqual(registry.get("send_message").inputSchema.properties.taskEngine.enum, ["Codex", "Classic"]);
const taskProposal = () => ({ ...ref, recipientId, text: "Ответь только ОК", requestId: crypto.randomUUID(), taskEngine: "Classic" });
onDialog = () => assert.fail("Invalid task must not be offered for confirmation");
for (const invalid of [{ recipientId: "@all" }, { taskEngine: "" }, { taskEngine: null }, { file: englishDraft.file },
    { text: "[SharedGPT:Codex]\nDuplicate" }, { text: "x".repeat(11981) }]) {
  assert.match((await send({ ...taskProposal(), ...invalid })).error, /Specify Codex or Classic/);
}
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent === "Assistant task · Classic"));
  assert.ok(nodes.some(n => n.value === "[SharedGPT:Classic]\nОтветь только ОК"));
  buttons(nodes)[0].onclick();
};
assert.match((await send(taskProposal())).error, /Cancelled/);
assert.match((await send({ ...ref, recipientId, requestId: crypto.randomUUID(),
  text: "[SharedGPT:Classic]\nОтветь только ОК" })).error, /Cancelled/);
assert.equal(sent, 3);
cleanup();
locale = "ru";
site({ userId });
assert.equal(registry.get("list_chats").title, "Мои чаты");
const taskDraft = taskProposal();
onDialog = nodes => {
  assert.ok(nodes.some(n => n.textContent === "Задание для помощника · Classic"));
  assert.ok(nodes.some(n => n.value === "[SharedGPT:Classic]\nОтветь только ОК"));
  taskDraft.taskEngine = "Codex";
  taskDraft.recipientId = "@all";
  buttons(nodes)[1].onclick({ isTrusted: true });
};
const taskSent = await send(taskDraft);
assert.equal(taskSent.message.text, "[SharedGPT:Classic]\nОтветь только ОК");
assert.equal(taskSent.message.recipientId, recipientId);
assert.equal(sent, 4);
assert.equal(refreshed, 5);
cleanup();
console.log("PASS 07  Язык браузера, английские инструменты, ошибки и подтверждение, неизменность содержимого пользователя и возврат к русскому");
