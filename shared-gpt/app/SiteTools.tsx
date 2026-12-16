"use client";
import { useLanguage } from "./Language";
import { translate, translateError, localizeTool, type Locale } from "./labels";

import { useEffect } from "react";
import catalog from "../lib/mcp-tools.json";
import { taskError, taskText } from "../lib/task-text";

type Args = Record<string, unknown>;
type Person = { id: string; name: string };
type Room = Person & { isVault?: boolean; ownerId: string };
type Home = { me: Person; rooms: Room[] };
type Proposal = {
  roomId: string; recipientId: string; requestId: string; text: string;
  file?: { name: string; data?: string; text?: string }; fileId?: string;
};
type Attachment = { name: string; size: number; body?: string; format?: string; id?: string };
type Destination = { room: Room; recipient: Person | undefined };
type Approval = Destination & { size: number; received: Set<number>; busy: boolean; expires: number };
type Approvals = Map<string, Approval>;
type Registry = {
  registerTool(tool: {
    name: string; title: string; description: string; inputSchema: object;
    annotations: { readOnlyHint: boolean; untrustedContentHint: boolean };
    execute(input: unknown, options?: { signal?: AbortSignal }): Promise<unknown>;
  }, options: { signal: AbortSignal }): void | Promise<void>;
};
class Notice extends Error {}
const large = "Для вложений больше 5 МиБ передайте fileId из папки «Файлы для ИИ» или используйте transfer_file. Общий предел — 4 ГиБ.";
const maxBytes = 4294967296;
const partSize = 5242880;
const approvalLifetime = 60 * 60 * 1000;
const noApproval = "В этой вкладке нет разрешения на передачу. Попросите пользователя подтвердить её заново.";
const stale = "Аккаунт изменился. Обновите страницу и повторите запрос.";

// The same authenticated server and validated action list are used by the
// hosted plugin. Never expose a device token, pairing code or arbitrary URL.
async function call<T>(name: string, args: Args, signal: AbortSignal, userId: string): Promise<T> {
  const id = crypto.randomUUID();
  const response = await fetch("/api/site-tools", {
    method: "POST", mode: "same-origin", credentials: "same-origin", cache: "no-store",
    redirect: "error", headers: { "Content-Type": "application/json", "X-Shared-Gpt-Account": userId },
    signal: AbortSignal.any([signal, AbortSignal.timeout(name === "transfer_file" || name === "download_file" ? 180000 : 30000)]),
    body: JSON.stringify({ jsonrpc: "2.0", id, method: "tools/call", params: { name, arguments: args } }),
  });
  if (!response.ok) throw new Notice([401, 403].includes(response.status) ? stale : "Проверьте вход и обновите страницу.");
  const rpc = await response.json();
  if (!record(rpc) || rpc.id !== id || !record(rpc.result) || !Array.isArray(rpc.result.content))
    throw new Notice("Сервис не подтвердил результат.");
  const text = rpc.result.content[0]?.text;
  if (typeof text !== "string") throw new Notice("Сервис не подтвердил результат.");
  if (rpc.result.isError) throw new Notice(text);
  return JSON.parse(text);
}

function record(input: unknown): input is Args {
  return typeof input === "object" && input !== null && !Array.isArray(input);
}

function checkArgs(name: string, input: unknown): Args {
  const schema = catalog.find(tool => tool.name === name)!.inputSchema;
  if (!record(input) || Object.keys(input).some(k => !Object.hasOwn(schema.properties, k)))
    throw new Notice("Проверьте параметры инструмента.");
  for (const key of ["roomId", "recipientId", "fileId", "before", "requestId", "uploadId"]) {
    if (!(key in input) && !schema.required?.includes(key)) continue;
    const value = input[key];
    if (typeof value !== "string" || !value || value.trim() !== value || value.length > 512)
      throw new Notice("Нужен точный идентификатор из списка чатов, участников или сообщений.");
  }
  if ("part" in input && !validNumber(input.part, Math.ceil(maxBytes / partSize))) throw new Notice("Проверьте номер части.");
  if (name === "download_file" && "metadataOnly" in input &&
      (typeof input.metadataOnly !== "boolean" || (input.metadataOnly && "part" in input)))
    throw new Notice("Выберите либо сведения о файле, либо одну часть.");
  if (name === "transfer_file") {
    const keys = input.action === "start" ? ["action", "roomId", "recipientId", "text", "requestId", "name", "size"] :
      input.action === "part" ? ["action", "uploadId", "part", "data"] :
      input.action === "complete" || input.action === "abort" ? ["action", "uploadId"] : null;
    if (!keys || keys.length !== Object.keys(input).length || keys.some(k => !Object.hasOwn(input, k)))
      throw new Notice("Нужны точные параметры действия передачи файла.");
  }
  // Freeze the values shown in the confirmation, even while the tool awaits input.
  return structuredClone(input);
}

function validNumber(n: unknown, limit: number): n is number {
  return typeof n === "number" && Number.isSafeInteger(n) && n > 0 && n <= limit;
}

function validName(name: unknown): name is string {
  return typeof name === "string" && name.length <= 180 && !!name.trim() &&
    !/[\x00-\x1f\x7f\\/:*?"<>|\u202a-\u202e\u2066-\u2069]|[. ]$/.test(name) &&
    !/^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *(?:\.|$)/i.test(name);
}

function decode(data: unknown) {
  if (typeof data !== "string" || !data) throw new Notice("Нужны данные файла в Base64.");
  if (data.length > 6990508) throw new Notice(large);
  let bytes: Uint8Array;
  try {
    const decoded = atob(data);
    if (btoa(decoded) !== data) throw new Error();
    bytes = new Uint8Array(decoded.length);
    for (let i = 0; i < bytes.length; i++) bytes[i] = decoded.charCodeAt(i);
  } catch {
    throw new Notice("Проверьте кодировку файла Base64.");
  }
  if (bytes.length > partSize) throw new Notice(large);
  return bytes;
}

async function preview(args: Args, signal: AbortSignal, userId: string): Promise<Attachment | undefined> {
  const { text, file, requestId, fileId } = args;
  if (typeof text !== "string" || text.length > 12000 || text.includes("\0") || (!text.trim() && !file && !fileId && args.action !== "start")
      || typeof requestId !== "string" || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(requestId))
    throw new Notice("Проверьте текст сообщения и UUID запроса.");
  if (args.action === "start") {
    if (!validName(args.name) || !validNumber(args.size, maxBytes)) throw new Notice("Проверьте имя и размер файла до 4 ГиБ.");
    return { name: args.name, size: args.size };
  }
  if (fileId) {
    if (file !== undefined) throw new Notice("Выберите один файл для отправки.");
    const info = await call<unknown>("download_file", { fileId, metadataOnly: true }, signal, userId);
    if (!record(info) || typeof info.id !== "string" || info.id !== fileId || !validName(info.name) || !validNumber(info.size, maxBytes))
      throw new Notice("Не удалось проверить файл для отправки.");
    return { name: info.name, size: info.size, id: info.id };
  }
  if (file === undefined) return;
  if (!record(file) || Object.keys(file).some(k => !["name", "text", "data"].includes(k))
      || !validName(file.name)
      || ("text" in file) === ("data" in file)) throw new Notice("Проверьте имя и содержимое файла.");
  if (typeof file.text === "string" && file.text.length && file.text.length <= 30000)
    return { name: file.name, size: new TextEncoder().encode(file.text).length, body: file.text, format: "UTF-8" };
  if (typeof file.data !== "string" || !file.data) throw new Notice("Нужен текст файла до 30 000 символов или Base64.");
  const bytes = decode(file.data);
  try {
    const body = new TextDecoder("utf-8", { fatal: true }).decode(bytes);
    if (!body.includes("\0")) return { name: file.name, size: bytes.length, body, format: "UTF-8" };
  } catch { /* Binary data is shown as plain Base64. Never open or execute it. */ }
  return { name: file.name, size: bytes.length, body: file.data, format: "Base64" };
}

function confirmSend(
  sender: Person, room: Room, recipient: Person | undefined,
  text: string, attachment: Attachment | undefined, signal: AbortSignal, locale: Locale,
) {
  const t = (text: string) => translate(locale, text);
  if (signal.aborted || document.hidden || document.querySelector("dialog[open]"))
    throw new Notice(t("Откройте вкладку чата и закройте другие окна перед отправкой."));
  const dialog = document.createElement("dialog");
  dialog.setAttribute("aria-label", t("Проверка отправки от ИИ"));
  const content = document.createElement("section");
  content.className = "stack";
  content.style.overflowWrap = "anywhere";
  dialog.appendChild(content);
  function line(tag: "p" | "h2" | "strong" | "small" | "button", value: string) {
    const el = document.createElement(tag);
    el.textContent = value;
    content.appendChild(el);
    return el;
  }
  function show(label: string, body: string) {
    line("strong", label);
    const box = document.createElement("textarea");
    box.readOnly = true;
    box.setAttribute("aria-label", label);
    box.value = body;
    box.rows = 5;
    box.style.cssText = "display:block;background:var(--bg);border:1px solid var(--line);border-radius:12px;padding:12px;resize:vertical";
    content.appendChild(box);
  }
  line("h2", t("Проверьте отправку ИИ"));
  line("p", t("От имени ") + sender.name + " · " + sender.id.slice(-5));
  line("p", (room.isVault ? t("Папка «") + t("Файлы для ИИ") : t("Чат «") + room.name) + t("» · ") + room.id.slice(-5));
  line("strong", room.isVault ? t("В вашу личную папку") : recipient ? t("Лично для ") + recipient.name + " · " + recipient.id.slice(-5) : t("Всем участникам чата"));
  const task = /^\[SharedGPT:(Codex|Classic)\]\r?\n/i.exec(text);
  if (task) {
    line("strong", t("Задание для помощника") + " · " + (task[1].toLowerCase() === "codex" ? "Codex" : "Classic"));
    line("small", t("Задание может быть выполнено по разрешению получателя. Проверьте текст и выбранного помощника."));
  }
  if (text) show(t("Сообщение"), text);
  if (attachment) {
    line("p", t("Файл «") + attachment.name + t("» · ") + attachment.size.toLocaleString(locale === "en" ? "en-US" : "ru-RU") + t(" байт"));
    if (attachment.body !== undefined) show(t("Содержимое файла · ") + attachment.format, attachment.body);
    else if (attachment.id) line("small", t("Будет передано существующее вложение с ID ") + attachment.id + ".");
    else line("small", t("ИИ загрузит файл частями. Содержимое пока недоступно для просмотра. Подтверждение разрешает отправить этот файл сразу после загрузки без повторного запроса."));
  }
  line("small", t("Подтвердите отправку, только если сами её запросили и уверены в выборе файла и адресата."));
  const cancel = line("button", t("Отменить"));
  cancel.className = "plain";
  cancel.autofocus = true;
  const confirm = line("button", room.isVault ? t("Сохранить в папке") : recipient ? t("Отправить лично") : t("Отправить всем"));
  confirm.className = "primary";
  return new Promise<boolean>(resolve => {
    const timeout = setTimeout(stop, 90000);
    let done = false;
    function finish(approved: boolean) {
      if (done) return;
      done = true;
      clearTimeout(timeout);
      signal.removeEventListener("abort", stop);
      dialog.close();
      dialog.remove();
      resolve(approved);
    }
    function stop() { finish(false); }
    cancel.onclick = stop;
    confirm.onclick = event => {
      if (event.isTrusted && dialog.open && !document.hidden && !signal.aborted) finish(true);
    };
    dialog.onclose = stop;
    signal.addEventListener("abort", stop, { once: true });
    document.body.appendChild(dialog);
    try { dialog.showModal(); } catch { stop(); }
  });
}

function safeLabel(value: unknown): value is string {
  return typeof value === "string" && !!value.trim() && !/[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]/.test(value);
}

async function destination(home: Home, roomId: string, recipientId: string, signal: AbortSignal, userId: string): Promise<Destination> {
  if (home.me.id !== userId || !safeLabel(home.me.name)) throw new Notice(stale);
  const rooms = home.rooms.filter(r => r.id === roomId);
  const room = rooms[0];
  if (rooms.length !== 1 || !safeLabel(room.name)) throw new Notice("Чат недоступен.");
  const { members } = await call<{ members: Person[] }>("list_members", { roomId }, signal, userId);
  if (!members.some(m => m.id === userId) || (room.isVault &&
      (room.ownerId !== userId || members.length !== 1 || recipientId !== "@all"))) throw new Notice(stale);
  if (recipientId === "@all") return { room, recipient: undefined };
  const matches = members.filter(m => m.id === recipientId);
  if (recipientId === userId || matches.length !== 1 || !safeLabel(matches[0].name))
    throw new Notice("Получатель не найден. Выберите участника из списка.");
  return { room, recipient: matches[0] };
}

async function recheck(target: Destination, userId: string, signal: AbortSignal) {
  const current = await call<Home>("list_chats", {}, signal, userId);
  const now = await destination(current, target.room.id, target.recipient?.id ?? "@all", signal, userId);
  if (signal.aborted || now.room.name !== target.room.name || now.room.isVault !== target.room.isVault ||
      now.recipient?.name !== target.recipient?.name) throw new Notice("Данные адресата изменились. Подтвердите отправку заново.");
}

function refresh(roomId: string) {
  window.dispatchEvent(new CustomEvent("shared-gpt-sent", { detail: { roomId } }));
}

// Only a start confirmed by the current user in this tab creates an approval.
// The server binds the immutable destination and file metadata to the uploadId.
async function continueTransfer(args: Args, approvals: Approvals, signal: AbortSignal, userId: string) {
  const id = args.uploadId as string;
  const target = approvals.get(id);
  if (!target || target.expires <= Date.now() || target.busy) throw new Notice(noApproval);
  target.busy = true;
  try {
    if (args.action === "abort") {
      approvals.delete(id);
      return await call("transfer_file", args, signal, userId);
    }
    const count = Math.ceil(target.size / partSize);
    if (args.action === "part") {
      if (!validNumber(args.part, count) || decode(args.data).length !== Math.min(partSize, target.size - (args.part - 1) * partSize))
        throw new Notice("Размер или номер части файла не совпадает с подтверждённой передачей.");
      const result = await call<{ ok: boolean }>("transfer_file", args, signal, userId);
      if (result.ok !== true) throw new Notice("Сервис не подтвердил получение части файла.");
      if (!target.received.has(args.part)) target.expires = Date.now() + approvalLifetime;
      target.received.add(args.part);
      return result;
    }
    if (args.action !== "complete" || target.received.size !== count)
      throw new Notice("Проверьте, что через эту вкладку переданы все части подтверждённого файла.");
    await recheck(target, userId, signal);
    if (target.expires <= Date.now() || approvals.get(id) !== target) throw new Notice(noApproval);
    approvals.delete(id);
    const result = await call("transfer_file", args, signal, userId);
    refresh(target.room.id);
    return result;
  } finally {
    target.busy = false;
  }
}

async function execute(name: string, input: unknown, userId: string, signal: AbortSignal, approvals: Approvals, locale: Locale) {
  const args = checkArgs(name, input);
  if (name === "transfer_file" && args.action !== "start") return continueTransfer(args, approvals, signal, userId);
  if (name === "download_file") {
    const file = await call<unknown>(name, args, signal, userId);
    // Only the metadata hint comes from the interface. Preserve the file verbatim.
    return record(file) && typeof file.hint === "string" ? { ...file, hint: translate(locale, file.hint) } : file;
  }
  if (name !== "send_message" && name !== "list_chats" && name !== "transfer_file")
    return call(name, args, signal, userId);
  const home = await call<Home>("list_chats", {}, signal, userId);
  if (home.me.id !== userId) throw new Notice(stale);
  if (name === "list_chats") return {
    ...home,
    rooms: home.rooms.map(room => room.isVault ? { ...room, name: translate(locale, "Файлы для ИИ") } : room),
  };
  const { roomId, recipientId } = args as Proposal;
  const text = Object.hasOwn(args, "taskEngine") ? taskText(args) : (args as Proposal).text;
  if (text === undefined || (recipientId === "@all" && /^\s*\[SharedGPT:(?:Codex|Classic)\]/i.test(text)))
    throw new Notice(taskError);
  const target = await destination(home, roomId, recipientId, signal, userId);
  const attachment = await preview(args, signal, userId);
  if (!await confirmSend(home.me, target.room, target.recipient, text, attachment, signal, locale))
    throw new Notice("Отправка отменена. Не повторяйте её без новой просьбы пользователя.");
  await recheck(target, userId, signal);
  const result = await call<unknown>(name, args, signal, userId);
  if (!record(result)) throw new Notice("Сервис не подтвердил результат.");
  if (name === "transfer_file" && !result.message) {
    if (!attachment || !safeLabel(result.uploadId) || result.partSize !== partSize || signal.aborted)
      throw new Notice(noApproval);
    for (const [id, value] of approvals) if (value.expires <= Date.now()) approvals.delete(id);
    if (!approvals.has(result.uploadId)) approvals.set(result.uploadId, {
      ...target, size: attachment.size, received: new Set(), busy: false, expires: Date.now() + approvalLifetime,
    });
    return result;
  }
  if (!record(result.message) || !result.message.id) throw new Notice("Сервис не подтвердил отправку сообщения.");
  if (Object.hasOwn(args, "taskEngine") && (result.message.text !== text || result.message.senderId !== userId ||
      result.message.recipientId !== recipientId || result.message.source !== "ai" || result.message.file !== null))
    throw new Notice("Сервис не подтвердил отправку сообщения.");
  refresh(roomId);
  return result;
}

export default function SiteTools({ userId }: { userId: string }) {
  const { locale } = useLanguage();
  useEffect(() => {
    if (!userId) return;
    const registry = (document as Document & { modelContext?: Registry }).modelContext;
    if (!registry?.registerTool) return;
    const lifecycle = new AbortController();
    const approvals: Approvals = new Map();
    for (const tool of localizeTool(locale, catalog)) {
      try {
        const registered = registry.registerTool({
          name: tool.name, title: tool.title, inputSchema: tool.inputSchema,
          description: tool.description + (tool.name === "send_message" || tool.name === "transfer_file"
            ? translate(locale, " Отправку или начало передачи подтверждает человек в окне чата. Не нажимайте подтверждение самостоятельно. Все части одной передачи отправляйте в одной вкладке.") : ""),
          annotations: { readOnlyHint: tool.annotations.readOnlyHint, untrustedContentHint: true },
          async execute(input = {}, options) {
            const signal = options?.signal ? AbortSignal.any([lifecycle.signal, options.signal]) : lifecycle.signal;
            try {
              return await execute(tool.name, input, userId, signal, approvals, locale);
            } catch (error) {
              return { error: error instanceof Notice ? translateError(locale, error.message) :
                translate(locale, "Не удалось подтвердить результат. Проверьте переписку и сохраните requestId при повторе.") };
            }
          },
        }, { signal: lifecycle.signal });
        void Promise.resolve(registered).catch(() => console.warn("WebMCP", tool.name));
      } catch {
        console.warn("WebMCP", tool.name);
      }
    }
    return () => { approvals.clear(); lifecycle.abort(); };
  }, [userId, locale]);
  return null;
}
