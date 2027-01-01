import { z } from "zod";
import { ApiError, bucket, database } from "./storage";
import { personalTask } from "./taskMarker";
import {
  authorizeDelivery, changed, controlRoom, readRoom, reapRoomFiles, settingsFor,
  type RoomAccess,
} from "./rooms";

export { ApiError, bucket, database } from "./storage";

export type Person = { id: string; name: string };
type Room = { id: string; name: string; ownerId: string; isVault?: true };
type Input = Record<string, unknown>;
export type Source = "chat" | "ai";
export type MessageRow = {
  id: string; sender_id: string; recipient_id: string | null;
  text: string; created_at: number; source: Source; signature: string; request_id: string;
  file_id: string | null; file_name: string | null; file_size: number | null;
  revision: number; edited_at: number | null; deleted_at: number | null;
};

export const siteOrigin = "https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site";
const day = 86_400_000;
const maxFile = 5 * 1024 * 1024;
const invalidCode = "Код неверен, уже использован или истёк. Получите новый код.";
const noAccess = "Нет доступа к этому чату.";
const signedOut = "Войдите в аккаунт, чтобы продолжить.";
const tokenPattern = /^[0-9a-f]{64}$/;
const uuidPattern = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
// Keep the original internal namespace for both engines. Only the server
// creates these keys; external sends and multipart uploads require bare UUIDs.
const replyKey = "codex:";

function hex(bytes: Uint8Array) {
  return Array.from(bytes, b => b.toString(16).padStart(2, "0")).join("");
}

function newToken() {
  return hex(crypto.getRandomValues(new Uint8Array(32)));
}

export async function hash(value: string) {
  return hex(new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value))));
}

function toPerson(user: Person): Person {
  // A display name is optional. Do not copy the auth helper's email fallback to a room.
  const name = user.name.replace(/[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]/g, "").trim();
  return { id: user.id, name: name && !name.includes("@") ? name.slice(0, 100) : "Участник " + user.id.slice(-5) };
}

export async function issueCode(user: Person | null) {
  if (!user) throw new ApiError(401, signedOut);
  const me = toPerson(user);
  const alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  const code = Array.from(crypto.getRandomValues(new Uint8Array(10)), b => alphabet[b & 31]).join("");
  const db = database();
  const now = Date.now();
  await db.batch([
    db.prepare("DELETE FROM device_codes WHERE expires_at <= ?").bind(now),
    db.prepare("DELETE FROM device_sessions WHERE expires_at <= ?").bind(now),
    db.prepare(
      "INSERT INTO device_codes (user_id,name,code_hash,expires_at) VALUES (?,?,?,?) " +
      "ON CONFLICT(user_id) DO UPDATE SET name=excluded.name,code_hash=excluded.code_hash,expires_at=excluded.expires_at"
    ).bind(me.id, me.name, await hash(code), now + 180_000),
  ]);
  return { code };
}

export async function redeem(code: unknown) {
  if (typeof code !== "string" || !/^[A-Z2-9]{10}$/.test(code))
    throw new ApiError(401, invalidCode);
  const db = database();
  // DELETE ... RETURNING consumes the code atomically even if two devices race.
  const me = await db.prepare(
    "DELETE FROM device_codes WHERE code_hash=? AND expires_at>? RETURNING user_id AS id,name"
  ).bind(await hash(code), Date.now()).first<Person>();
  if (!me) throw new ApiError(401, invalidCode);
  const token = newToken();
  await db.prepare("INSERT INTO device_sessions (token_hash,user_id,name,expires_at) VALUES (?,?,?,?)")
    .bind(await hash(token), me.id, me.name, Date.now() + 30 * day).run();
  return { token };
}

export async function deviceIdentity(authorization: string, logout: boolean) {
  const match = /^Bearer ([0-9a-f]{64})$/i.exec(authorization);
  if (!match) throw new ApiError(401, signedOut);
  const sql = logout
    ? "DELETE FROM device_sessions WHERE token_hash=? AND expires_at>? RETURNING user_id AS id,name"
    : "SELECT user_id AS id,name FROM device_sessions WHERE token_hash=? AND expires_at>?";
  const me = await database().prepare(sql).bind(await hash(match[1]), Date.now()).first<Person>();
  if (!me) throw new ApiError(401, signedOut);
  return me;
}

export function id(value: unknown) {
  if (typeof value !== "string" || !value || value.length > 256 || /[\x00-\x20\x7f]/.test(value))
    throw new ApiError(400, "Укажите корректный идентификатор.");
  return value;
}

export function fileName(name: unknown) {
  if (typeof name !== "string" || !name.trim() || name.length > 180 ||
      /[\x00-\x1f\x7f\\/:*?"<>|\u202a-\u202e\u2066-\u2069]|[. ]$|[\ud800-\udfff]/u.test(name) ||
      /^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *(?:\.|$)/i.test(name))
    throw new ApiError(400, "Недопустимое имя файла.");
  return name;
}

function attachment(file: unknown) {
  if (file == null) return null;
  if (typeof file !== "object" || Array.isArray(file)) throw new ApiError(400, "Некорректный файл.");
  const { data } = file as Input;
  const name = fileName((file as Input).name);
  const bytes = decodeFile(data);
  if (!bytes.length) throw new ApiError(400, "Выберите непустой файл.");
  return { name, data: data as string, bytes };
}

export function decodeFile(data: unknown) {
  if (typeof data !== "string" || data.length % 4 !== 0 || /[^A-Za-z0-9+/=]/.test(data))
    throw new ApiError(400, "Неверная кодировка файла.");
  if (data.length > 4 * Math.ceil(maxFile / 3)) throw new ApiError(413, "Файл больше 5 МБ.");
  let binary: string;
  try {
    binary = atob(data);
  } catch {
    throw new ApiError(400, "Неверная кодировка файла.");
  }
  if (binary.length > maxFile) throw new ApiError(413, "Файл больше 5 МБ.");
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < bytes.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}

export function encode(bytes: Uint8Array) {
  // Chunks except the last end on a 3-byte boundary, so no intermediate '='.
  const parts: string[] = [];
  const step = 3 * 8192;
  for (let i = 0; i < bytes.length; i += step)
    parts.push(btoa(String.fromCharCode(...bytes.subarray(i, i + step))));
  return parts.join("");
}

export function message(row: MessageRow) {
  // A retry of the original request or multipart completion must not return a deleted message.
  if (row.deleted_at != null) throw new ApiError(409, "Сообщение недоступно.");
  const taskId = row.source === "ai" && row.recipient_id && row.sender_id !== row.recipient_id &&
    row.request_id?.startsWith(replyKey) ? row.request_id.slice(replyKey.length) : "";
  return {
    id: row.id, senderId: row.sender_id, recipientId: row.recipient_id, text: row.text,
    createdAt: row.created_at, source: row.source,
    ...(uuidPattern.test(taskId) ? { taskReplyTo: taskId } : {}),
    revision: row.revision, editedAt: row.edited_at,
    file: row.file_id ? { id: row.file_id, name: row.file_name, size: row.file_size } : null,
  };
}

// Apply the same visibility rule to history, pagination cursors and file lookups.
const visible = "(recipient_id IS NULL OR sender_id=? OR recipient_id=?)";

export async function visibleFile(me: Person, fileId: string) {
  // Authorize by public message attachment, then resolve the internal R2 key.
  // A forward is a separate grant and never grants access to the original message.
  const row = await database().prepare(
    "SELECT file_name,file_size,COALESCE(object_id,file_id) AS object_id FROM messages WHERE file_id=? AND " + visible +
    " AND EXISTS (SELECT 1 FROM members m JOIN rooms r ON r.id=m.room_id WHERE m.room_id=messages.room_id " +
    "AND m.user_id=? AND (r.vault_owner IS NULL OR r.vault_owner=m.user_id))"
  ).bind(fileId, me.id, me.id, me.id).first<{ file_name: string; file_size: number; object_id: string }>();
  if (!row) throw new ApiError(404, "Файл недоступен.");
  return row;
}

async function download(me: Person, fileId: string) {
  const row = await visibleFile(me, fileId);
  if (row.file_size > maxFile)
    throw new ApiError(413, "Файл больше 5 МиБ. Скачайте его в программе «Общий чат GPT» или на сайте.");
  const object = await bucket().get("attachments/" + row.object_id);
  if (!object || object.size !== row.file_size) throw new ApiError(404, "Файл не найден.");
  return { name: row.file_name, data: encode(new Uint8Array(await object.arrayBuffer())) };
}

export async function requireMember(roomId: string, userId: string) {
  const member = await database().prepare(
    "SELECT 1 FROM members m JOIN rooms r ON r.id=m.room_id WHERE m.room_id=? AND m.user_id=? " +
    "AND (r.vault_owner IS NULL OR r.vault_owner=m.user_id)"
  ).bind(roomId, userId).first();
  if (!member) throw new ApiError(403, noAccess);
}

function taskEngine(row: MessageRow) {
  return personalTask(row.sender_id, row.recipient_id, row.revision, row.text)?.model;
}

async function history(me: Person, room: RoomAccess, input: Input) {
  const roomId = room.id;
  const db = database();
  const members = (await db.prepare("SELECT user_id AS id,name FROM members WHERE room_id=? ORDER BY joined_at,user_id")
    .bind(roomId).all<Person>()).results;
  if (input.action === "members") return { members };

  let before: number | null = null;
  if (input.before != null) {
    // Keep an old cursor usable even after its author has removed the content.
    before = await db.prepare("SELECT seq FROM messages WHERE id=? AND room_id=? AND " + visible)
      .bind(id(input.before), roomId, me.id, me.id).first<number>("seq");
    if (before == null) throw new ApiError(404, "Сообщение недоступно.");
  }
  // One snapshot for the page and the invalidation counter. Private changes
  // must never invalidate another participant's pages or reveal activity.
  const [page, changes] = await db.batch([
    db.prepare("SELECT messages.*,(SELECT status FROM task_attempts WHERE message_id=messages.id " +
      "ORDER BY seq DESC LIMIT 1) AS task_status FROM messages WHERE room_id=? AND deleted_at IS NULL AND " + visible +
      " AND (? IS NULL OR seq<?) ORDER BY seq DESC LIMIT 51")
      .bind(roomId, me.id, me.id, before, before),
    db.prepare("SELECT COALESCE(SUM(revision),0) AS version FROM messages WHERE room_id=? AND revision>0 AND " + visible)
      .bind(roomId, me.id, me.id),
  ]);
  const rows = page.results as (MessageRow & { task_status: string | null })[];
  const visiblePage = rows.slice(0, 50).reverse();
  // Both read_messages bridges forward only messages. Keep the sparse receipt
  // map for the clients and never expose an attempt id or the lookahead row.
  const taskStates: Record<string, string> = {};
  const messages = visiblePage.map(row => {
    const data = message(row);
    if (room.vault || !taskEngine(row)) return data;
    if (row.task_status) taskStates[row.id] = row.task_status;
    return { ...data, taskStatus: row.task_status ?? "sent" };
  });
  const changesVersion = (changes.results[0] as { version: number }).version;
  return { members, messages, more: rows.length > 50, changesVersion, taskStates };
}

const messageTarget = { roomId: z.string(), messageId: z.string() };
const target = { ...messageTarget, expectedRevision: z.number().int().nonnegative() };
const change = z.discriminatedUnion("action", [
  z.strictObject({ action: z.literal("edit"), ...target, text: z.string() }),
  z.strictObject({ action: z.literal("delete"), ...target }),
]);

export async function changeMessage(me: Person, input: unknown) {
  const parsed = change.safeParse(input);
  if (!parsed.success) throw new ApiError(400, "Некорректный запрос.");
  const data = parsed.data;
  const messageId = id(data.messageId);
  const room = await readRoom(id(data.roomId), me.id);
  const db = database();
  const own = "id=? AND room_id=? AND sender_id=? AND deleted_at IS NULL";
  const row = await db.prepare("SELECT * FROM messages WHERE " + own)
    .bind(messageId, room.id, me.id).first<MessageRow>();
  if (!row) throw new ApiError(404, "Сообщение недоступно.");
  const conflict = new ApiError(409, "Сообщение изменилось. Обновите переписку.");
  if (row.revision !== data.expectedRevision) throw conflict;

  // Recheck the author, membership, room policy and revision in the write itself.
  const guard = own + " AND revision=? AND EXISTS (SELECT 1 FROM members m JOIN rooms r ON r.id=m.room_id " +
    "WHERE m.room_id=messages.room_id AND m.user_id=messages.sender_id AND r.settings_version=? " +
    "AND (r.vault_owner IS NULL OR r.vault_owner=m.user_id))";
  const args = [messageId, room.id, me.id, data.expectedRevision, room.version];
  if (data.action === "edit") {
    // Match the native and browser composers' UTF-16 limit, including surrogate pairs.
    if (data.text.length > 12_000 || /[\x00\ud800-\udfff]/u.test(data.text))
      throw new ApiError(400, "Допускается до 12 000 символов.");
    const task = /\[SharedGPT:/i;
    if (task.test(row.text) || task.test(data.text))
      throw new ApiError(400, "Нельзя редактировать задания или превращать в них сообщения.");
    if (!row.file_id && !data.text.trim()) throw new ApiError(400, "Напишите сообщение или прикрепите файл.");
    authorizeDelivery(room, row.recipient_id, data.text, row.source, row.file_id !== null);
    const updated = await db.prepare(
      "UPDATE messages SET text=?,revision=revision+1,edited_at=MAX(?,created_at,COALESCE(edited_at,0)) WHERE " + guard +
      " AND (recipient_id IS NULL OR EXISTS (SELECT 1 FROM members WHERE room_id=messages.room_id " +
      "AND user_id=messages.recipient_id)) RETURNING *"
    ).bind(data.text, Date.now(), ...args).first<MessageRow>();
    if (!updated) throw conflict;
    return { message: message(updated) };
  }

  // Retain the idempotency keys and cursor, but erase the body, original
  // signature and all file grants. Enqueue cleanup in the same transaction.
  const [, , removed] = await db.batch([
    db.prepare("DELETE FROM task_attempts WHERE message_id IN (SELECT id FROM messages WHERE " + guard + ")")
      .bind(...args),
    db.prepare("INSERT OR IGNORE INTO discarded_files (object_id,handle,retry_at) " +
      "SELECT COALESCE(object_id,file_id),NULL,0 FROM messages WHERE file_id IS NOT NULL AND " + guard)
      .bind(...args),
    db.prepare("UPDATE messages SET text='',signature='',file_id=NULL,file_name=NULL,file_size=NULL,object_id=NULL," +
      "revision=revision+1,edited_at=NULL,deleted_at=? WHERE " + guard + " RETURNING id")
      .bind(Date.now(), ...args),
  ]);
  if (!removed.results.length) throw conflict;
  if (row.file_id) await reapRoomFiles();
  return { ok: true };
}

// Delivery has no attempt id. The empty key is reserved for that initial receipt.
const attemptId = z.string().uuid().toLowerCase();
const taskChange = z.union([
  z.strictObject({ action: z.literal("taskStatus"), ...messageTarget, status: z.literal("delivered") }),
  z.strictObject({ action: z.literal("taskStatus"), ...messageTarget, attemptId,
    status: z.enum(["accepted", "running", "completed", "failed"]) }),
  z.strictObject({ action: z.literal("taskReply"), ...messageTarget, attemptId, text: z.string(),
    reviewed: z.literal(true).optional() }),
]);
const takeoverDelay = 5 * 60_000;

export async function changeTask(me: Person, input: unknown) {
  const parsed = taskChange.safeParse(input);
  if (!parsed.success) throw new ApiError(400, "Некорректный запрос.");
  const data = parsed.data;
  const messageId = id(data.messageId);
  const room = await readRoom(id(data.roomId), me.id);
  const db = database();
  const task = await db.prepare(
    "SELECT * FROM messages WHERE id=? AND room_id=? AND recipient_id=? AND sender_id<>recipient_id " +
    "AND revision=0 AND deleted_at IS NULL"
  ).bind(messageId, room.id, me.id).first<MessageRow>();
  const engine = task && taskEngine(task);
  if (room.vault || !task || !engine)
    throw new ApiError(404, "Сообщение недоступно.");

  const author = await readRoom(room.id, task.sender_id);
  if (author.version !== room.version) throw changed();
  if (data.action === "taskReply" || (data.status !== "delivered" && data.status !== "failed")) {
    authorizeDelivery(author, me.id, task.text, task.source, !!task.file_id);
    authorizeDelivery(room, task.sender_id, "", "ai", !!task.file_id);
  }
  const conflict = new ApiError(409, "Состояние задания изменилось. Обновите переписку.");
  const now = Date.now();
  // Every mutation selects the *current* attempt inside its D1 transaction.
  // Recheck both memberships, immutable task and the policy used above.
  const current = " FROM messages m JOIN rooms r ON r.id=m.room_id " +
    "LEFT JOIN task_attempts a ON a.seq=(SELECT seq FROM task_attempts WHERE message_id=m.id ORDER BY seq DESC LIMIT 1) " +
    "WHERE m.id=? AND m.room_id=? AND m.sender_id=? AND m.recipient_id=? AND m.revision=0 AND m.deleted_at IS NULL " +
    "AND r.vault_owner IS NULL AND r.settings_version=? " +
    "AND EXISTS (SELECT 1 FROM members WHERE room_id=m.room_id AND user_id=m.sender_id) " +
    "AND EXISTS (SELECT 1 FROM members WHERE room_id=m.room_id AND user_id=m.recipient_id)";
  const args = [messageId, room.id, task.sender_id, me.id, room.version];
  if (data.action === "taskStatus") {
    const delivery = data.status === "delivered";
    const key = delivery ? "" : data.attemptId;
    let write: D1PreparedStatement;
    if (delivery || data.status === "accepted") {
      // Old UUIDs stay reserved even after failure or takeover. Receipt retries
      // never move the state backwards or renew an in-flight attempt's lease.
      const allowed = delivery ? " AND a.seq IS NULL" :
        " AND (a.seq IS NULL OR a.status IN ('delivered','failed') OR " +
        "(a.status IN ('accepted','running') AND a.updated_at<=?))";
      write = db.prepare("INSERT INTO task_attempts (message_id,attempt_id,status,updated_at) " +
        "SELECT m.id,?,?,?" + current + allowed + " ON CONFLICT(message_id,attempt_id) DO NOTHING")
        .bind(key, data.status, now, ...args, ...(delivery ? [] : [now - takeoverDelay]));
    } else {
      const from = data.status === "running" ? "a.status='accepted'" :
        data.status === "failed" ? "a.status IN ('accepted','running')" : "a.status='running'";
      write = db.prepare("UPDATE task_attempts SET status=?,updated_at=? WHERE seq=(SELECT a.seq" +
        current + " AND a.attempt_id=? AND " + from + ")").bind(data.status, now, ...args, key);
    }
    const [, latest] = await db.batch<{ status: string; attempt_id: string }>([
      write, db.prepare("SELECT a.status,a.attempt_id" + current).bind(...args),
    ]);
    const state = latest.results[0];
    if (!state?.status || (!delivery && (state.attempt_id !== key || state.status !== data.status))) throw conflict;
    return { status: state.status };
  }

  const prefix = ["Ответ " + engine + "\n", engine + " reply\n"].find(p => data.text.startsWith(p));
  if (!prefix || !data.text.slice(prefix.length).trim() || data.text.length > 12_000 ||
      /[\x00\ud800-\udfff]/u.test(data.text) || /\[SharedGPT:/i.test(data.text))
    throw new ApiError(400, "Некорректный запрос.");

  // Ordinary sends require a UUID. This server-only request key reserves one
  // reply per task across *all* attempts, including a retry after a lost response.
  const requestId = replyKey + messageId;
  const requiredStatus = data.reviewed ? "completed" : "running";
  // Preserve legacy signatures, but never treat a manual confirmation and
  // an automatic send as retries of one another, even for identical text.
  const signature = await hash(JSON.stringify(data.reviewed
    ? [data.attemptId, data.text, "reviewed"] : [data.attemptId, data.text]));
  const replyId = crypto.randomUUID();
  const [, , result] = await db.batch<MessageRow>([
    db.prepare("INSERT INTO messages (id,room_id,sender_id,recipient_id,text,created_at,source,request_id,signature) " +
      "SELECT ?,m.room_id,m.recipient_id,m.sender_id,?,?,'ai',?,?" + current +
      " AND a.attempt_id=? AND a.status=? ON CONFLICT(sender_id,request_id) DO NOTHING")
      .bind(replyId, data.text, now, requestId, signature, ...args, data.attemptId, requiredStatus),
    db.prepare("UPDATE task_attempts SET status='replied',updated_at=? WHERE message_id=? AND attempt_id=? " +
      "AND status=? AND EXISTS (SELECT 1 FROM messages WHERE id=? AND request_id=?)")
      .bind(now, messageId, data.attemptId, requiredStatus, replyId, requestId),
    db.prepare("SELECT * FROM messages WHERE sender_id=? AND request_id=? AND signature=? AND revision=0 " +
      "AND deleted_at IS NULL AND EXISTS (SELECT 1" + current + " AND a.attempt_id=? AND a.status='replied')")
      .bind(me.id, requestId, signature, ...args, data.attemptId),
  ]);
  if (!result.results[0]) throw conflict;
  return { message: message(result.results[0]), status: "replied" };
}

export async function validateDelivery(me: Person, roomId: string, input: Input) {
  const requestId = id(input.requestId).toLowerCase();
  if (!uuidPattern.test(requestId)) throw new ApiError(400, "Нужен UUID запроса.");
  const recipient = input.recipientId == null ? null : id(input.recipientId);
  if (recipient === me.id) throw new ApiError(400, "Укажите другого участника.");
  if (recipient) await requireMember(roomId, recipient);

  const text = input.text;
  if (typeof text !== "string" || text.length > 12_000 || text.includes("\0"))
    throw new ApiError(400, "Допускается до 12 000 символов.");
  return { requestId, recipient, text };
}

const ownFileRequest = z.strictObject({
  action: z.literal("forwardOwnFile"), fileId: z.string().regex(uuidPattern),
  roomId: z.string(), recipientId: z.string().nullable(), requestId: z.string(), text: z.string(),
});

// Only the authenticated desktop route accepts this action. Never resolve a
// client-supplied storage key or use an attachment merely shared with the user.
export async function forwardOwnFile(me: Person, input: Input) {
  const parsed = ownFileRequest.safeParse(input);
  if (!parsed.success) throw new ApiError(400, "Проверьте параметры повторной отправки файла.");
  const { fileId } = parsed.data;
  const roomId = id(parsed.data.roomId);
  const room = await readRoom(roomId, me.id);
  const { requestId, recipient, text } = await validateDelivery(me, roomId, parsed.data);
  authorizeDelivery(room, recipient, text, "chat", true);
  const signature = await hash(JSON.stringify(["forwardOwnFile", roomId, recipient, text, fileId]));
  const db = database();

  // Acquire a separate grant in the statement that checks the source, both
  // memberships, destination policy and recipient. A delete or multipart start
  // can win before this statement, but cannot interleave with it.
  const [, sent, pending] = await db.batch<MessageRow>([
    db.prepare(
      "INSERT INTO messages (id,room_id,sender_id,recipient_id,text,created_at,source,request_id,signature,file_id,file_name,file_size,object_id) " +
      "SELECT ?,?,?,?,?,?,'chat',?,?,?,s.file_name,s.file_size,COALESCE(s.object_id,s.file_id) " +
      "FROM messages s JOIN rooms r ON r.id=s.room_id JOIN members m ON m.room_id=r.id AND m.user_id=s.sender_id " +
      "WHERE s.file_id=? AND s.sender_id=? AND s.source='chat' AND s.deleted_at IS NULL " +
      "AND (r.vault_owner IS NULL OR r.vault_owner=m.user_id) " +
      "AND EXISTS (SELECT 1 FROM rooms d JOIN members dm ON dm.room_id=d.id WHERE d.id=? AND d.settings_version=? " +
      "AND dm.user_id=s.sender_id AND (d.vault_owner IS NULL OR d.vault_owner=dm.user_id) " +
      "AND (? IS NULL OR (d.vault_owner IS NULL AND EXISTS (SELECT 1 FROM members WHERE room_id=d.id AND user_id=?)))) " +
      "AND NOT EXISTS (SELECT 1 FROM uploads WHERE owner=? AND request_id=?) " +
      "ON CONFLICT(sender_id,request_id) DO NOTHING"
    ).bind(crypto.randomUUID(), roomId, me.id, recipient, text, Date.now(), requestId, signature, crypto.randomUUID(),
      fileId, me.id, roomId, room.version, recipient, recipient, me.id, requestId),
    db.prepare("SELECT * FROM messages WHERE sender_id=? AND request_id=?").bind(me.id, requestId),
    db.prepare("SELECT 1 FROM uploads WHERE owner=? AND request_id=?").bind(me.id, requestId),
  ]);
  // Check for a prior commit even if the original grant has since disappeared.
  // Only an unclaimed request may fall back to uploading bytes with the same ID.
  const row = sent.results[0];
  if (pending.results.length || (row && row.signature !== signature))
    throw new ApiError(409, "Этот запрос уже используется для другой отправки.");
  if (row) return { message: message(row) };
  if ((await readRoom(roomId, me.id)).version !== room.version) throw changed();
  if (recipient) await requireMember(roomId, recipient);
  return { missingReference: true };
}

async function send(me: Person, room: RoomAccess, input: Input, source: Source) {
  const roomId = room.id;
  const { requestId, recipient, text } = await validateDelivery(me, roomId, input);
  authorizeDelivery(room, recipient, text, source, input.file != null || input.fileId != null);
  if (input.fileId != null && (source !== "ai" || input.file != null))
    throw new ApiError(400, "Для пересылки через ИИ укажите только идентификатор вложения.");
  const ref = input.fileId == null ? null : id(input.fileId);
  const forwarded = ref ? await visibleFile(me, ref) : null;
  const file = attachment(input.file);
  if (!text.trim() && !file && !forwarded) throw new ApiError(400, "Напишите сообщение или прикрепите файл.");

  const db = database();
  const signature = await hash(JSON.stringify(ref
    ? ["forward", roomId, recipient, source, text, ref]
    : [roomId, recipient, source, text, file?.name, file ? await hash(file.data) : null]));
  function replay(row: MessageRow) {
    if (row.signature !== signature) throw new ApiError(409, "Этот запрос уже использован для другого сообщения.");
    return { message: message(row) };
  }
  const find = () => db.prepare("SELECT * FROM messages WHERE sender_id=? AND request_id=?")
    .bind(me.id, requestId).first<MessageRow>();
  const existing = await find();
  if (existing) return replay(existing);

  const fileId = file || forwarded ? crypto.randomUUID() : null;
  const key = "attachments/" + fileId;
  async function retireFile() {
    if (!file) return;
    // The original room may already be gone after a lost commit response.
    // The cleanup lease checks forwards in every room before touching R2.
    await db.prepare("INSERT OR IGNORE INTO discarded_files (object_id,handle,retry_at) VALUES (?,NULL,0)")
      .bind(fileId).run();
    await reapRoomFiles();
  }
  if (file) await bucket().put(key, file.bytes);
  let row: MessageRow | null;
  try {
    row = await db.prepare(
      "INSERT INTO messages (id,room_id,sender_id,recipient_id,text,created_at,source,request_id,signature,file_id,file_name,file_size,object_id) " +
      "SELECT ?,?,?,?,?,?,?,?,?,?,?,?,? WHERE NOT EXISTS (SELECT 1 FROM uploads WHERE owner=? AND request_id=?) " +
      "AND EXISTS (SELECT 1 FROM rooms WHERE id=? AND settings_version=?) " +
      "AND (? IS NULL OR EXISTS (SELECT 1 FROM messages WHERE file_id=?)) " +
      "ON CONFLICT(sender_id,request_id) DO NOTHING RETURNING *"
    ).bind(crypto.randomUUID(), roomId, me.id, recipient, text, Date.now(), source, requestId, signature,
      fileId, file?.name ?? forwarded?.file_name ?? null, file?.bytes.length ?? forwarded?.file_size ?? null,
      forwarded?.object_id ?? null, me.id, requestId, roomId, room.version, ref, ref).first<MessageRow>();
  } catch (error) {
    // A response may be lost after commit. Never delete an attachment referenced by a committed row.
    const committed = await find();
    if (committed?.file_id !== fileId) await retireFile();
    if (committed) return replay(committed);
    throw error;
  }
  if (row) return { message: message(row) };

  // Another request with the same id won the race. Its object uses a different, random key.
  await retireFile();
  const winner = await find();
  if (winner) return replay(winner);
  if ((await readRoom(roomId, me.id)).version !== room.version) throw changed();
  if (ref) await visibleFile(me, ref);
  throw new ApiError(409, "Этот запрос уже используется для загрузки файла.");
}

function newRoomCode() {
  const alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  // 16 independent groups of five random bits, without modulo bias.
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), b => alphabet[b & 31]).join("");
}

async function viaInvitation(me: Person, token: unknown, join: boolean) {
  const invalid = new ApiError(404, "Приглашение неверно, истекло или было отозвано.");
  if (typeof token !== "string" || token.length > 256) throw invalid;
  // Preserve existing URL credentials byte-for-byte. Normalize only a room code.
  let credential = token;
  if (!tokenPattern.test(token)) {
    const compact = token.replace(/[\s-]/g, "");
    if (!/^[A-HJ-NP-Z2-9]{16}$/i.test(compact)) throw invalid;
    credential = compact.toUpperCase();
  }
  const db = database();
  const digest = await hash(credential);
  const now = Date.now();
  const room = await db.prepare("SELECT id,name,owner_id AS ownerId FROM rooms WHERE vault_owner IS NULL AND invite_hash=? AND invite_until>?")
    .bind(digest, now).first<Room>();
  if (!room) throw invalid;
  if (join) {
    // Re-check the credential in the write itself, so revocation between SELECT and INSERT wins.
    const joined = await db.prepare(
      "INSERT INTO members (room_id,user_id,name,joined_at) " +
      "SELECT id,?,?,? FROM rooms WHERE id=? AND vault_owner IS NULL AND invite_hash=? AND invite_until>? " +
      "ON CONFLICT(room_id,user_id) DO UPDATE SET name=excluded.name RETURNING room_id"
    ).bind(me.id, me.name, now, room.id, digest, Date.now()).first();
    if (!joined) throw invalid;
  }
  return { room };
}

export async function execute(user: Person | null, input: Input, source: Source) {
  if (!user) throw new ApiError(401, signedOut);
  const me = toPerson(user);
  const db = database();
  const action = input.action;
  if (source === "ai" && !["home", "members", "history", "send", "download"].includes(String(action)))
    throw new ApiError(403, "Для этого действия откройте приложение.");

  if (action === "home") {
    if (source === "chat") await reapRoomFiles();
    const records = (await db.prepare(
      "SELECT r.id,r.name,r.owner_id AS ownerId,r.vault_owner IS NOT NULL AS vault FROM rooms r JOIN members m ON r.id=m.room_id " +
      "WHERE m.user_id=? AND (r.vault_owner IS NULL OR r.vault_owner=m.user_id) ORDER BY m.joined_at DESC,r.id"
    ).bind(me.id).all<Room & { vault: number }>()).results;
    const rooms: Room[] = records.map(({ vault, ...room }) => vault ? { ...room, isVault: true } : room);
    return { me, rooms };
  }
  if (action === "vault") {
    // The unique vault_owner index resolves concurrent creates from different devices.
    const now = Date.now();
    const [, , result] = await db.batch<Room>([
      db.prepare("INSERT INTO rooms (id,name,owner_id,created_at,vault_owner) VALUES (?,?,?,?,?) " +
        "ON CONFLICT(vault_owner) DO NOTHING").bind(crypto.randomUUID(), "Файлы для ИИ", me.id, now, me.id),
      db.prepare("INSERT INTO members (room_id,user_id,name,joined_at) SELECT id,owner_id,?,? FROM rooms " +
        "WHERE vault_owner=? AND owner_id=? ON CONFLICT(room_id,user_id) DO NOTHING").bind(me.name, now, me.id, me.id),
      db.prepare("SELECT id,name,owner_id AS ownerId FROM rooms WHERE vault_owner=? AND owner_id=?").bind(me.id, me.id),
    ]);
    if (!result.results[0]) throw new ApiError(503, "Не удалось открыть личную папку.");
    return { room: { ...result.results[0], isVault: true } };
  }
  if (action === "create") {
    if (typeof input.name !== "string" || !input.name.trim() || input.name.length > 64 ||
        /[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]/.test(input.name))
      throw new ApiError(400, "Укажите название чата длиной до 64 символов.");
    const room = { id: crypto.randomUUID(), name: input.name.trim(), ownerId: me.id };
    const now = Date.now();
    await db.batch([
      db.prepare("INSERT INTO rooms (id,name,owner_id,created_at) VALUES (?,?,?,?)")
        .bind(room.id, room.name, me.id, now),
      db.prepare("INSERT INTO members (room_id,user_id,name,joined_at) VALUES (?,?,?,?)")
        .bind(room.id, me.id, me.name, now),
    ]);
    return { room };
  }
  if (action === "preview" || action === "join") return viaInvitation(me, input.token, action === "join");
  if (action === "download") return download(me, id(input.fileId));

  const roomId = id(input.roomId);
  const room = await readRoom(roomId, me.id);
  if (action === "roomSettings" || action === "updateRoom" || action === "deleteRoom")
    return controlRoom(room, me.id, input);
  if (action === "invite" || action === "inviteCode" || action === "revoke") {
    if (room.vault || (action === "revoke" && !room.owner))
      throw new ApiError(403, "Управлять приглашениями может только создатель чата.");
    if (!room.permissions.invite) throw new ApiError(403, "Владелец чата ограничил это действие.");
    const token = action === "invite" ? newToken() : action === "inviteCode" ? newRoomCode() : null;
    const expiresAt = token ? Date.now() + 7 * day : null;
    const updated = await db.prepare(
      "UPDATE rooms SET invite_hash=?,invite_until=? WHERE id=? AND settings_version=? AND vault_owner IS NULL RETURNING id"
    ).bind(token ? await hash(token) : null, expiresAt, roomId, room.version).first();
    if (!updated) throw changed();
    if (!token) return { ok: true };
    if (action === "inviteCode") return { code: token.match(/.{4}/g)!.join("-"), expiresAt };
    return { url: siteOrigin + "/?join=" + token };
  }
  if (action === "members" || action === "history") {
    const data = await history(me, room, input);
    if (action === "history" && source === "chat" && !room.vault)
      return { ...data, settings: settingsFor(room) };
    return data;
  }
  if (action === "send") return send(me, room, input, source);
  throw new ApiError(400, "Неизвестное действие.");
}
