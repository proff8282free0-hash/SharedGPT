// node tests/web-paste.mjs [web-project-folder]
// Run the actual composer handlers with synthetic paste events, in-memory
// state and a recording upload stub. No browser, clipboard or server required.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {stripTypeScriptTypes} from "node:module";
import {join} from "node:path";
import {createContext, runInContext} from "node:vm";

const read = file => readFileSync(join(process.argv[2] ?? "shared-gpt", "app", file), "utf8");
const source = read("Chat.tsx").replaceAll("\r\n", "\n");
const section = (start, end) => {
  const first = source.indexOf(start), last = source.indexOf(end, first);
  assert.ok(first >= 0 && last > first, "Missing section " + start);
  return source.slice(first, last);
};
assert.match(source, /<textarea[^>]+onPaste=\{paste\}/);
assert.match(source, /onClick=\{removeFile\}/);
assert.match(source, /onClick=\{send\}/);
const sent = [], revoked = [];
const state = createContext({
  File, AbortController, crypto, MAX_FILE_BYTES: 4 * 1024 ** 3,
  active: {}, box: {}, request: {current: ""}, drafts: {current: new Map()},
  checkpoints: {current: new Map()}, controller: {}, busy: false, room: undefined,
  requestAnimationFrame() {}, run(fn) { state.pending = fn(); },
  async upload(draft, file) { sent.push({draft, file}); return {message: {id: "ok"}}; },
  window: {Image: class { set src(value) { this.onload(); } }},
  URL: {createObjectURL: () => "blob:test", revokeObjectURL: url => revoked.push(url)},
  useEffect: fn => { state.cleanup = fn(); },
});
for (const name of ["room","text","file","to","nav","assigned","ready","msgs","members",
                    "more","syncError","error","progress","preview"]) {
  state["set" + name[0].toUpperCase() + name.slice(1)] = value => {
    state[name] = typeof value === "function" ? value(state[name]) : value;
  };
}
const handlers = section("const rasterImage=", "function AttachmentIcon") +
  section("function editDraft(", "function cancelUpload(") +
  section("function select(r:Room)", "const onHomeLoaded=") +
  section("function send(){", "const warning=error?");
runInContext(stripTypeScriptTypes(handlers), state);
const en = runInContext(stripTypeScriptTypes(read("labels.ts")).replace(/^export /gm, "") + "\nenglish", state);
const image = new File(["sample"], "image.png", {type:"image/png"});
const doc = new File(["doc"], "notes.txt", {type:"text/plain"});
const item = {kind:"file", type:image.type, getAsFile:()=>image};
const text = {kind:"string", type:"text/plain"};
function paste(items, files = [], types = []) {
  const event = {clipboardData:{items, files, types}, defaultPrevented:false,
    preventDefault() { this.defaultPrevented = true; }};
  state.paste(event);
  return event.defaultPrevented;
}

state.select({id:"A"});
state.to = "recipient";
state.text = "caption";
assert.equal(paste([text]), false);
assert.equal(paste([{kind:"string", type:"text/html"}]), false);
assert.equal(state.file, undefined);
assert.equal(paste([], [], ["Files"]), true);
assert.ok(en[state.error]);
state.busy = true;
assert.equal(paste([item]), false);
assert.equal(state.file, undefined);
state.busy = false;
for (const bad of [[item,item], [{...item, getAsFile:()=>null}],
                   [{...item, getAsFile:()=>{throw Error("denied")}}]]) {
  assert.equal(paste(bad), true);
  assert.ok(en[state.error]);
  assert.equal(state.file, undefined);
}
for (const size of [0, state.MAX_FILE_BYTES+1]) {
  assert.equal(paste([], [{type:image.type, name:image.name, size}]), true);
  assert.ok(en[state.error]);
  assert.equal(state.file, undefined);
}
state.attach(doc);
assert.equal(paste([text]), false);
assert.equal(paste([item]), true);
assert.equal(state.file, doc);
assert.ok(en[state.error]);
state.removeFile();
assert.equal(paste([item]), true);
assert.equal(state.file, image);
state.removeFile();
assert.equal(state.file, undefined);
assert.equal(state.text, "caption");
assert.equal(state.to, "recipient");
assert.equal(paste([text,item], [image]), true);
assert.equal(state.file, image);
runInContext(stripTypeScriptTypes(section("useEffect(()=>{\n    if(!rasterImage", "return preview?.")), state);
assert.equal(state.preview.url, "blob:test");
state.cleanup();
assert.deepEqual(revoked, ["blob:test"]);
state.select({id:"B"});
assert.equal(state.file, undefined);
assert.equal(state.to, "");
assert.equal(state.text, "");
assert.equal(paste([], [image]), true);
state.removeFile();
state.select({id:"A"});
assert.equal(state.file, image);
assert.equal(state.text, "caption");
assert.equal(state.to, "recipient");
assert.equal(sent.length, 0);
state.rid = state.room.id;
state.ready = true;
state.send();
await assert.rejects(state.pending, /Выберите получателя заново/);
assert.equal(sent.length, 0);
assert.equal(state.file, image);
state.members = [{id:state.to}];
state.send();
await state.pending;
assert.equal(sent.length, 1);
assert.equal(sent[0].draft.roomId, "A");
assert.equal(sent[0].draft.recipientId, "recipient");
assert.equal(sent[0].draft.text, "caption");
assert.equal(sent[0].file, image);
assert.equal(state.file, undefined);
assert.equal(state.text, "");
console.log("PASS web paste handlers, preview cleanup, room drafts and explicit private upload stub");
