// node tests/web-images.mjs [PORT]
// Optional integration checks use only a local test worker and synthetic users.
import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { stripTypeScriptTypes } from "node:module";
import { runInNewContext } from "node:vm";
import { crc32, deflateSync } from "node:zlib";
import { eligiblePng, fetchPng, imageLimit, ImageSessionExpired, queuePreview, staticPng, visibleTo } from "../shared-gpt/app/chatImages.ts";
import { sendRestriction, splitTask, taskHeader, helpFormat } from "../shared-gpt/app/roomControls.ts";
import { applyOlderStates, messageTask, olderTaskPage, withTaskStates } from "../shared-gpt/app/taskStatus.ts";
import { english } from "../shared-gpt/app/labels.ts";

const source = name => readFileSync(new URL("../shared-gpt/app/" + name, import.meta.url), "utf8").replaceAll("\r\n", "\n");
function section(text, start, end) {
  const pos = text.indexOf(start), last = text.indexOf(end, pos);
  assert.ok(pos >= 0 && last > pos);
  return text.slice(pos, last);
}
function chunk(type, data = Buffer.alloc(0)) {
  const output = Buffer.alloc(12 + data.length);
  output.writeUInt32BE(data.length);
  output.write(type, 4, "ascii");
  data.copy(output, 8);
  output.writeUInt32BE(crc32(output.subarray(4, -4)), 8 + data.length);
  return output;
}
function header(width = 1, height = 1) {
  const data = Buffer.from([0,0,0,0,0,0,0,0,8,6,0,0,0]);
  data.writeUInt32BE(width); data.writeUInt32BE(height, 4);
  return chunk("IHDR", data);
}
const signature = Buffer.from("89504e470d0a1a0a", "hex");
const idat = chunk("IDAT", deflateSync(Buffer.from([0, 40, 54, 100, 255])));
const end = chunk("IEND");
const png = (...parts) => Buffer.concat([signature, ...parts, idat, end]);
const sample = png(header());
const file = { id: randomUUID(), name: "Screenshot-155923-00bcfa.png", size: sample.length };

const clean = staticPng(png(header(), chunk("iTXt", Buffer.from("ignored")), chunk("iCCP", Buffer.from("ignored"))));
assert.equal(clean.width, 1);
assert.equal(clean.height, 1);
assert.equal(clean.blob.type, "image/png");
assert.deepEqual(Buffer.from(await clean.blob.arrayBuffer()), sample);
assert.equal(eligiblePng(file), true);
assert.equal(eligiblePng({ ...file, name: "Снимок.png", size: imageLimit }), true);
for (const name of ["image.svg", "image.png.html", "image.PNG ", "data:image/png", "//example.invalid/a.png", "..\\a.png", "a\u202eb.png"])
  assert.equal(eligiblePng({ ...file, name }), false);
for (const size of [-1, 0, imageLimit + 1, NaN, 2 ** 32]) assert.equal(eligiblePng({ ...file, size }), false);
assert.equal(eligiblePng({ ...file, id: "https://example.invalid/test.png" }), false);
const broken = Buffer.from(sample);
broken[19] = 2;
for (const bytes of [
  png(header(0, 1)), png(header(16385, 1)), png(header(5000, 5000)), png(header(), header()),
  png(header(), chunk("acTL")), png(header(), chunk("fcTL")), png(header(), chunk("fdAT")),
  png(header(), chunk("XXXX")), sample.subarray(0, -1), Buffer.concat([sample, sample]), broken,
  Buffer.concat([signature, header(), end, end]), Buffer.from("<svg />")
]) assert.throws(() => staticPng(bytes), /PNG/);
console.log("PASS static PNG, dimensions, CRC, size and name limits, APNG refusal and metadata removal");

const sender = "sample-a", recipient = "sample-b", owner = "sample-c";
assert.ok(visibleTo(sender, sender, recipient));
assert.ok(visibleTo(recipient, sender, recipient));
assert.ok(!visibleTo(owner, sender, recipient));
assert.ok(visibleTo(owner, sender, null));

const originalFetch = globalThis.fetch;
const viewer = "sample-😀";
const signal = new AbortController().signal;
try {
  let calls = 0;
  let answer = () => new Response(sample, { headers: { "content-type": "application/octet-stream" } });
  globalThis.fetch = async (url, options) => {
    calls++;
    assert.equal(url, "/api/files?fileId=" + file.id);
    assert.equal(options.credentials, "same-origin");
    assert.equal(options.mode, "same-origin");
    assert.equal(options.redirect, "error");
    assert.equal(options.cache, "no-store");
    assert.equal(options.headers["X-SharedGPT-Viewer"], encodeURIComponent(viewer));
    return answer();
  };
  await assert.rejects(fetchPng({ ...file, id: "../invalid" }, viewer, signal));
  await assert.rejects(fetchPng({ ...file, size: imageLimit + 1 }, viewer, signal));
  await assert.rejects(fetchPng(file, viewer, AbortSignal.abort()));
  assert.equal(calls, 0);
  assert.equal((await fetchPng(file, viewer, signal)).blob.size, sample.length);
  for (const [status, data, mime, size] of [
    [200, sample, "image/svg+xml"], [200, sample, "application/octet-stream", "999999999"],
    [200, sample.subarray(1)], [200, Buffer.concat([sample, end])], [401], [403], [404], [302]
  ]) {
    const headers = { "content-type": mime ?? "application/octet-stream" };
    if (size) headers["content-length"] = size;
    answer = () => new Response(data, { status, headers });
    await assert.rejects(fetchPng(file, viewer, signal), status === 401 ? ImageSessionExpired : /PNG/);
  }
  const old = new AbortController();
  answer = () => {
    old.abort();
    return new Response(sample, { headers: { "content-type": "application/octet-stream" } });
  };
  await assert.rejects(fetchPng(file, viewer, old.signal), { name: "AbortError" });
  let ran = 0;
  const stale = new AbortController();
  const waiting = queuePreview(stale.signal, async () => { ran++; });
  stale.abort();
  await waiting;
  assert.equal(ran, 0);
} finally { globalThis.fetch = originalFetch; }
console.log("PASS same-origin requests, declared and streamed length, 401/403/404, queued and in-flight cancellation");

// Exercise the actual canvas cleanup with a simulated late decode on room change.
const ui = source("ChatImage.tsx");
const pixels = section(ui, "  useEffect(() => {\n    const controller", "  return <>");
const runEffect = async late => {
  let cleanup, complete, draws = 0, closed = 0, ready = 0, open;
  const decoding = new Promise(resolve => { open = resolve; });
  const canvas = { current: { width: 0, height: 0, getContext: () => ({ drawImage() { draws++; } }) } };
  runInNewContext(stripTypeScriptTypes(pixels), {
    setTimeout, clearTimeout, AbortController, canvas, id: file.id, name: file.name, size: file.size, viewer,
    full: false, expire: assert.fail, ImageSessionExpired, useEffect(fn) { cleanup = fn(); },
    setState(next) { assert.equal(next, "ready"); ready++; },
    async fetchPng() { return clean; },
    queuePreview(signal, work) { complete = queuePreview(signal, work); },
    createImageBitmap() { return decoding; }
  });
  await new Promise(resolve => setImmediate(resolve));
  if (late) cleanup();
  open({ width: 1, height: 1, close() { closed++; } });
  await complete;
  assert.equal(ready, late ? 0 : 1);
  assert.equal(draws, ready);
  assert.equal(closed, 1);
  if (!late) cleanup();
  assert.equal(canvas.current.width + canvas.current.height, 0);
};
await runEffect(false);
await runEffect(true);
assert.match(ui, /document\.hidden\) hide\(\)/);
const chat = source("Chat.tsx");
assert.match(chat, /key=\{JSON\.stringify\(\[me\.id,room\.id,m\.file\.id\]\)\}/);
assert.match(chat, /e\.status===401\)\{expireSession\(\)/);
console.log("PASS current and stale canvas, bitmap release, room and session cleanup");

const help = taskHeader("Help") + "Please help";
const rights = { direct: true, files: true, post: true, ai: true, invite: false };
const permitted = { permissions: rights };
assert.deepEqual(splitTask(help), { model: "Help", body: "Please help" });
assert.equal(splitTask(help.replace("\n", "\r\n")).model, "Help");
assert.equal(sendRestriction(permitted, recipient, help), "");
assert.ok(sendRestriction(permitted, "", help));
assert.equal(sendRestriction(permitted, recipient, help, file), helpFormat);
for (const bad of [help.toLowerCase(), " " + help, help.replace("\n", " "), taskHeader("Help"), help + "\u202e", help + "\ud800", help + "x".repeat(12000)])
  assert.ok(sendRestriction(permitted, recipient, bad));
for (const right of ["ai", "direct"])
  assert.ok(sendRestriction({ permissions: { ...rights, [right]: false } }, recipient, help));
for (const name of ["ChatImage.tsx", "Chat.tsx", "MessageEditor.tsx", "roomControls.ts", "TaskProgress.tsx"]) {
  for (const match of source(name).matchAll(/"([^"\n]*[а-яё][^"\n]*)"/gi)) assert.ok(english[match[1]], match[1]);
}
console.log("PASS help requests, no broadcast or attachments, RU and EN labels");

const jobs = ["Classic", "Codex"].map(model => {
  const text = taskHeader(model).toLowerCase().replace("\n", "\r\n") + "Check";
  const job = { id: randomUUID(), senderId: sender, recipientId: recipient, revision: 0, text };
  assert.deepEqual(splitTask(text), { model, body: "Check" });
  assert.deepEqual(messageTask(job), { model, body: "Check" });
  assert.equal(english["Статус задания " + model], model + " task status");
  assert.equal(sendRestriction(permitted, recipient, text), "");
  for (const bad of [" " + text, taskHeader(model) + "\t ", text.replace("\r\n", " ")]) {
    assert.ok(sendRestriction(permitted, recipient, bad));
    assert.equal(messageTask({ ...job, text: bad }), null);
  }
  for (const invalid of [{ recipientId: null }, { recipientId: sender }, { revision: 1 }, { text: help }]) {
    const row = { ...job, ...invalid };
    assert.equal(withTaskStates([row], { [job.id]: "running" })[0], row);
  }
  return job;
});
assert.deepEqual(withTaskStates(jobs, {}).map(m => m.taskState), ["sent", "sent"]);
const [classicJob, codexJob] = jobs;
const older = withTaskStates(jobs, { [classicJob.id]: "completed", [codexJob.id]: "failed" });
const rows = [...older, ...Array.from({ length: 50 }, () => ({ id: randomUUID() }))];
const rect = () => ({ top: 0, left: 0, bottom: 60, right: 200 });
const badges = older.map(row => ({
  dataset: { taskId: row.id, state: row.taskState }, isConnected: true,
  getBoundingClientRect: rect, closest: () => ({ getBoundingClientRect: rect }), contains: () => true,
}));
const timeline = { querySelectorAll: () => badges };
const screen = {
  innerHeight: 600, innerWidth: 800,
  document: { visibilityState: "visible", hasFocus: () => true, querySelector: () => null, elementFromPoint: () => ({}) },
};
const oldScreen = Object.getOwnPropertyDescriptors(globalThis);
try {
  Object.assign(globalThis, screen);
  assert.equal(olderTaskPage(rows, timeline, owner), undefined);
  const plan = olderTaskPage(rows, timeline, recipient);
  assert.equal(plan.before, rows[2].id);
  assert.equal(plan.changes({ [classicJob.id]: "running", [codexJob.id]: "delivered" }).size, 0);
  const updates = plan.changes({ [classicJob.id]: "replied", [codexJob.id]: "accepted" });
  const updated = applyOlderStates(rows, updates);
  assert.deepEqual(updated.slice(0, 2).map(row => row.taskState), ["replied", "accepted"]);
  assert.equal(updated[2], rows[2]);
  badges[0].isConnected = false;
  assert.equal(plan.changes({ [classicJob.id]: "replied" }).size, 0);
} finally {
  for (const key of Object.keys(screen)) {
    if (oldScreen[key]) Object.defineProperty(globalThis, key, oldScreen[key]);
    else delete globalThis[key];
  }
}
console.log("PASS Classic and Codex private tasks, strict markers, older page retries and reviewed replies");

// Edit or delete the author's private PNG without changing its recipient.
// Only the client state is simulated here. The message-actions suite covers
// database authorization, including attempts to act for a different sender.
const selected = { id: randomUUID(), senderId: sender, recipientId: recipient, file, revision: 3, source: "chat", text: "caption" };
const editing = section(source("MessageEditor.tsx"), "const taskMarker", "type Props").replace("export function", "function");
const actions = stripTypeScriptTypes(editing + section(chat, "  const targetMessage=", "  function changeModel("));
async function change(message, user, remove, text, revision = selected.revision) {
  const state = {
    viewer: user, me: { id: user }, dialog: remove ? "deleteMessage" : "editMessage",
    rid: "current", active: { current: "current" }, value: selected.id, settings: permitted,
    historyEpoch: { current: 1 }, msgs: [message], calls: 0,
    setMsgs(fn) { state.msgs = fn(state.msgs); },
    open(dialog) { state.dialog = dialog; }, setAssignment() {}, setAssigned() {},
    run(fn) { state.pending = fn(); },
    async api(action, request, viewer, endpoint) {
      state.calls++;
      assert.equal(viewer, sender);
      assert.equal(endpoint, "/api/messages");
      assert.equal(request.roomId, "current");
      assert.equal(request.messageId, selected.id);
      assert.equal(request.expectedRevision, 3);
      assert.equal(action, remove ? "delete" : "edit");
      assert.equal(request.text, text);
      return remove ? { ok: true } : { message: { ...message, text, revision: 4 } };
    }
  };
  runInNewContext(actions, state);
  state.saveMessage(revision, text);
  await state.pending;
  return state;
}
const updated = await change(selected, sender, false, "updated");
assert.equal(updated.msgs[0].text, "updated");
assert.equal(updated.msgs[0].recipientId, recipient);
assert.equal(updated.msgs[0].file, file);
assert.equal(updated.historyEpoch.current, 2);
const removed = await change(selected, sender, true);
assert.equal(removed.msgs.length, 0);
assert.equal(removed.historyEpoch.current, 2);
assert.equal((await change(selected, recipient, true)).calls, 0);
assert.equal((await change(selected, sender, false, help)).calls, 0);
assert.equal((await change({ ...selected, text: help }, sender, false, "new")).calls, 0);
assert.equal((await change(selected, sender, false, "conflict", 2)).calls, 0);

// A newer, now empty history must unmount all pictures, including older pages.
const refresh = stripTypeScriptTypes(section(chat, "  useEffect(()=>{\n    if(!rid||!viewer)return;", "  async function run("));
const listeners = { addEventListener() {}, removeEventListener() {} };
const feed = { current: [] };
let tick, apiResult = { changesVersion: 0, members: [], messages: [selected], more: false };
runInNewContext(refresh, {
  useEffect: fn => fn(), rid: "room", active: { current: "room" }, viewer, feed, timeline: {},
  historyEpoch: { current: 0 }, changesVersion: { current: 0 }, document: listeners, window: listeners,
  requestAnimationFrame() {}, setInterval(fn) { tick = fn; }, historyReplaced() {}, expireSession: assert.fail,
  setMembers() {}, setMsgs(fn) { feed.current = fn(feed.current); }, setMore() {}, setReady() {},
  setSyncError(value) { assert.equal(value, ""); }, err: String,
  async api(action, request, user) {
    assert.equal(action, "history");
    assert.equal(request.roomId, "room");
    assert.equal(user, viewer);
    return apiResult;
  }
});
await new Promise(resolve => setImmediate(resolve));
assert.equal(feed.current[0], selected);
apiResult = { ...apiResult, changesVersion: 1, messages: [] };
await tick();
assert.equal(feed.current.length, 0);
console.log("PASS private caption edit, task and revision guards, local and remote removal of the last picture");

async function localChecks(port) {
  assert.ok(Number.isInteger(port) && port > 0 && port <= 65535);
  const { request } = await import("node:http");
  const host = "127.0.0.1";
  const run = randomUUID();
  const account = name => ({
    origin: "http://" + host + ":" + port,
    "oai-authenticated-user-id": name + "-" + run,
    "oai-authenticated-user-email": name + "-" + run + "@example.invalid",
    "oai-authenticated-user-full-name": name,
    "oai-authenticated-user-full-name-encoding": "percent-encoded-utf-8"
  });
  const a = account("author"), b = account("recipient"), c = account("owner"), d = account("outside");
  const expected = (user, viewerId) => ({ ...user, "X-SharedGPT-Viewer": encodeURIComponent(viewerId) });
  async function local(user, path, body, status = 200) {
    const headers = { ...user };
    const data = body && Buffer.from(JSON.stringify(body));
    if (data) {
      headers["content-type"] = "application/json";
      headers["content-length"] = data.length;
    }
    const response = await new Promise((resolve, reject) => {
      const req = request({ host, port, path, headers, method: data ? "POST" : "GET", agent: false }, resolve);
      req.on("error", reject);
      req.setTimeout(30000, () => req.destroy(new Error("Local request timeout")));
      req.end(data);
    });
    const chunks = [];
    for await (const chunk of response) chunks.push(chunk);
    const bytes = Buffer.concat(chunks);
    assert.equal(response.statusCode, status, (body?.action ?? "GET") + " HTTP " + response.statusCode);
    if (!data && status === 200) {
      assert.equal(response.headers["content-type"], "application/octet-stream");
      assert.match(response.headers["cache-control"], /private.*no-store/);
      assert.equal(response.headers["cross-origin-resource-policy"], "same-origin");
      assert.equal(response.headers["x-content-type-options"], "nosniff");
      return bytes;
    }
    assert.match(response.headers["content-type"], /application\/json/);
    return JSON.parse(bytes.toString());
  }
  const chat = (user, action, args = {}, status = 200) => local(user, "/api/chat", { action, ...args }, status);
  const author = (await chat(a, "home")).me.id;
  const destination = (await chat(b, "home")).me.id;
  const { room } = await chat(c, "create", { name: "Synthetic pictures" });
  const roomId = room.id;
  const { code } = await chat(c, "inviteCode", { roomId });
  for (const user of [a, b]) await chat(user, "join", { token: code });
  const { message } = await chat(a, "send", {
    roomId, requestId: randomUUID(), text: "", recipientId: destination,
    file: { name: file.name, data: sample.toString("base64") }
  });
  const path = "/api/files?fileId=" + encodeURIComponent(message.file.id);
  for (const [user, viewerId] of [[a, author], [b, destination]]) {
    const viewer = expected(user, viewerId);
    const { messages } = await chat(viewer, "history", { roomId });
    assert.equal(messages.length, 1);
    assert.equal(messages[0].file.id, message.file.id);
    assert.ok(eligiblePng(messages[0].file));
    assert.deepEqual(await local(viewer, path), sample);
  }
  assert.equal((await chat(c, "history", { roomId })).messages.length, 0);
  for (const user of [c, d]) await local(user, path, undefined, 404);
  await local({}, path, undefined, 401);
  // Both accounts belong to the same room and can see the same message.
  // Even here stale requests from a previous browser account must fail.
  await local(expected(b, author), path, undefined, 401);
  await chat(expected(b, author), "history", { roomId }, 401);
  const { settings } = await chat(c, "roomSettings", { roomId });
  await chat(c, "deleteRoom", { roomId, version: settings.version, confirmName: settings.name });
  await local(expected(b, destination), path, undefined, 404);
  console.log("PASS loopback PNG delivery and access checks for sender, recipient, owner, outsider, logout, account switch and room deletion");
}
assert.ok(process.argv.length <= 3, "Usage: node tests/web-images.mjs [PORT]");
if (process.argv.length === 3) await localChecks(Number(process.argv[2]));
