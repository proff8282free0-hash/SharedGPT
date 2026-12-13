import { strict as assert } from "node:assert";
import { readFile, mkdir, writeFile } from "node:fs/promises";

const path = name => new URL("../" + name, import.meta.url);
const read = name => readFile(path(name), "utf8");
const [worker, catalog, manifest] = await Promise.all([
  read("src/index.js"), read("src/mcp-tools.json"), read(".openai/hosting.json"),
]);
const config = JSON.parse(manifest);
assert.match(config.project_id ?? "", /^appgprj_[a-zA-Z0-9_-]+$/, "Укажите ID собственного закрытого сайта.");
assert.equal(config.d1, "DB");
assert.equal(config.r2, null);
assert.deepEqual(config.capabilities, ["mcp"]);
const tools = JSON.parse(catalog);
assert.deepEqual(tools.map(tool => tool.name).sort(), [
  "download_file", "list_chats", "list_members", "read_messages", "send_message", "transfer_file",
]);
assert.ok(tools.find(tool => tool.name === "send_message").inputSchema.properties.fileId);
assert.ok(tools.find(tool => tool.name === "download_file").inputSchema.properties.part);
const statement = 'import tools from "./mcp-tools.json" with { type: "json" };';
assert.ok(worker.startsWith(statement));
const source = "const tools = " + JSON.stringify(tools) + ";\n" + worker.slice(statement.length);
const esm = await import("data:text/javascript;base64," + Buffer.from(source).toString("base64"));
assert.equal(typeof esm.default?.fetch, "function", "Ожидается Worker с экспортом fetch.");
await mkdir(path("dist/server"), { recursive: true });
await mkdir(path("dist/.openai"), { recursive: true });
await writeFile(path("dist/server/index.js"), source);
await writeFile(path("dist/.openai/hosting.json"), manifest);
console.log("Worker ESM готов. Проверены манифест и экспорт fetch.");
