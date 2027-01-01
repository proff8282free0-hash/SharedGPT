import {
  ApiError, bucket, database, decodeFile, encode, fileName, hash, id, message, validateDelivery, visibleFile,
  type MessageRow, type Person, type Source,
} from "./chat";
import { authorizeDelivery, changed, readRoom } from "./rooms";
import { discardObject } from "./storage";

export const partSize = 5 * 1024 * 1024;
const maxSize = 4 * 1024 ** 3;
const lifetime = 60 * 60 * 1000;
const maxPending = 4;
// Six independent 5 MiB requests overlap slow uploads. Existing clients
// clamp this hint to their own limit. Enforce it in claimPart as well.
const parallelParts = 6;
const leaseTime = 120_000;
const busy = "Загрузка уже обрабатывается. Повторите попытку.";
const conflict = "Этот запрос уже используется для другого сообщения.";
const missing = "Загрузка не найдена или истекла.";
type Upload = {
  id: string; owner: string; room_id: string; recipient: string | null;
  request_id: string; signature: string; text: string; name: string; size: number;
  file_id: string; handle: string; lease: string;
};

function key(fileId: string) {
  return "attachments/" + fileId;
}

function resume(row: Upload) {
  return bucket().resumeMultipartUpload(key(row.file_id), row.handle);
}

function lengthFor(size: number, part: number) {
  const offset = (part - 1) * partSize;
  if (!Number.isSafeInteger(part) || part < 1 || offset >= size)
    throw new ApiError(400, "Нет такой части файла.");
  return Math.min(partSize, size - offset);
}

export async function readFile(me: Person, fileId: string, part: number | null) {
  const { file_name: name, file_size: size, object_id: objectId } = await visibleFile(me, fileId);
  const length = part === null ? size : lengthFor(size, part);
  const object = part === null
    ? await bucket().get(key(objectId))
    : await bucket().get(key(objectId), { range: { offset: (part - 1) * partSize, length } });
  if (!object || object.size !== size) throw new ApiError(404, "Файл недоступен.");
  return { name, length, body: object.body };
}

export async function assistantDownload(me: Person, fileId: string, part?: number, metadataOnly = false) {
  if (typeof metadataOnly !== "boolean" || (metadataOnly && part !== undefined))
    throw new ApiError(400, "Выберите сведения о файле или номер части.");
  const { file_name: name, file_size: size, object_id: objectId } = await visibleFile(me, id(fileId));
  if (metadataOnly || (part === undefined && size > partSize)) {
    const info = { id: fileId, name, size, partSize, parts: Math.ceil(size / partSize) };
    return size > partSize
      ? { ...info, hint: "Для пересылки используйте send_message с fileId. Для чтения укажите номер части в part." }
      : info;
  }
  const length = part === undefined ? size : lengthFor(size, part);
  const object = part === undefined
    ? await bucket().get(key(objectId))
    : await bucket().get(key(objectId), { range: { offset: (part - 1) * partSize, length } });
  if (!object || object.size !== size) throw new ApiError(404, "Файл недоступен.");
  const bytes = new Uint8Array(await object.arrayBuffer());
  if (bytes.length !== length) throw new ApiError(503, "Файл получен не полностью.");
  const data = encode(bytes);
  return part === undefined ? { name, data } : { name, data, part, size, partSize };
}

// expires=0 marks a durable cleanup job. It can never obtain another write lease,
// and its reserved request id is outside the UUID space accepted from clients.
const markDiscard = "UPDATE uploads SET expires=0,request_id='discard:' || id,lease=?,lease_until=?, " +
  "text='',name='',recipient=NULL WHERE NOT EXISTS (SELECT 1 FROM messages " +
  "WHERE messages.upload_id=uploads.id OR messages.file_id=uploads.file_id OR messages.object_id=uploads.file_id) AND ";

async function discard(row: Upload) {
  try {
    await discardObject(row.file_id, row.handle);
    await database().prepare("DELETE FROM uploads WHERE id=? AND expires=0 AND lease=?")
      .bind(row.id, row.lease).run();
  } catch {
    // Leave this job in D1. A subsequent start can retry once the cleanup lease expires.
  }
}

async function reap(owner: string) {
  const now = Date.now();
  const expired = await database().prepare(
    markDiscard + "((owner=? AND expires>0 AND expires<=? AND lease_until<=?) OR id IN " +
    "(SELECT id FROM uploads WHERE expires<=? AND lease_until<=? ORDER BY lease_until,expires LIMIT 4)) RETURNING *"
  ).bind("discard:" + crypto.randomUUID(), now + leaseTime, owner, now, now, now, now).all<Upload>();
  for (const row of expired.results) await discard(row);
}

export async function start(me: Person, input: Record<string, unknown>, source: Source = "chat") {
  const roomId = id(input.roomId);
  const room = await readRoom(roomId, me.id);
  if (input.recipientId === undefined || (source === "ai" && typeof input.recipientId !== "string"))
    throw new ApiError(400, "Укажите адресата или весь чат.");
  const delivery = source === "ai" && input.recipientId === "@all" ? { ...input, recipientId: null } : input;
  const { requestId, recipient, text } = await validateDelivery(me, roomId, delivery);
  authorizeDelivery(room, recipient, text, source, true);
  const name = fileName(input.name);
  const size = input.size;
  if (typeof size !== "number" || !Number.isSafeInteger(size) || size < 1)
    throw new ApiError(400, "Укажите размер непустого файла в байтах.");
  if (size > maxSize) throw new ApiError(413, "Файл больше 4 ГиБ.");
  // Keep the 1.2 signature for manual retries, with a separate namespace for AI writes.
  const kind = source === "ai" ? "multipart-ai" : "multipart";
  const signature = await hash(JSON.stringify([kind, roomId, recipient, text, name, size]));

  const db = database();
  async function replay() {
    // Look up pending first: publishing moves an upload to messages in a single transaction.
    const pending = await db.prepare("SELECT id,signature FROM uploads WHERE owner=? AND request_id=?")
      .bind(me.id, requestId).first<{ id: string; signature: string }>();
    if (pending) {
      if (pending.signature !== signature) throw new ApiError(409, conflict);
      return { uploadId: pending.id, partSize, parallelParts };
    }
    const sent = await db.prepare("SELECT * FROM messages WHERE sender_id=? AND request_id=?")
      .bind(me.id, requestId).first<MessageRow>();
    if (sent && sent.signature !== signature) throw new ApiError(409, conflict);
    return sent ? { message: message(sent) } : null;
  }

  await reap(me.id);
  const prior = await replay();
  if (prior) return prior;

  const limit = new ApiError(429, "У вас уже четыре загрузки. Завершите или отмените одну из них. " +
    "Место освободится через час после передачи последней части.");
  const pending = await db.prepare("SELECT COUNT(*) AS n FROM uploads WHERE owner=? AND expires>0").bind(me.id).first<number>("n");
  if (pending !== null && pending >= maxPending) throw limit;

  const uploadId = crypto.randomUUID();
  const fileId = crypto.randomUUID();
  const remote = await bucket().createMultipartUpload(key(fileId));
  let created;
  try {
    // Check both the quota and the legacy send path inside the atomic reservation.
    created = await db.prepare(
      "INSERT INTO uploads (id,owner,room_id,recipient,text,request_id,signature,name,size,file_id,handle,expires,source) " +
      "SELECT ?,?,?,?,?,?,?,?,?,?,?,?,? WHERE (SELECT COUNT(*) FROM uploads WHERE owner=? AND expires>0)<? " +
      "AND NOT EXISTS (SELECT 1 FROM messages WHERE sender_id=? AND request_id=?) " +
      "AND EXISTS (SELECT 1 FROM rooms WHERE id=? AND settings_version=?) " +
      "ON CONFLICT(owner,request_id) DO NOTHING RETURNING id"
    ).bind(uploadId, me.id, roomId, recipient, text, requestId, signature, name, size, fileId,
      remote.uploadId, Date.now() + lifetime, source, me.id, maxPending, me.id, requestId, roomId, room.version).first();
  } catch (error) {
    // Resolve an ambiguous commit before aborting the corresponding R2 upload.
    const saved = await db.prepare("SELECT 1 FROM uploads WHERE id=?").bind(uploadId).first();
    if (!saved) await remote.abort();
    throw error;
  }
  if (created) return { uploadId, partSize, parallelParts };
  await remote.abort();
  const concurrent = await replay();
  if (concurrent) return concurrent;
  if ((await readRoom(roomId, me.id)).version !== room.version) throw changed();
  throw limit;
}

async function completed(me: Person, uploadId: string, source: Source) {
  const row = await database().prepare(
    "SELECT * FROM messages WHERE upload_id=? AND sender_id=? AND source=? " +
    "AND EXISTS (SELECT 1 FROM members WHERE members.room_id=messages.room_id AND user_id=?)"
  ).bind(uploadId, me.id, source, me.id).first<MessageRow>();
  return row ? { message: message(row) } : null;
}

// Completion remains exclusive while any of the individual part leases is live.
async function claim(me: Person, uploadId: string, source: Source) {
  const now = Date.now();
  return database().prepare(
    "UPDATE uploads SET lease=?,lease_until=? WHERE id=? AND owner=? AND source=? AND lease_until<=? AND expires>? " +
    "AND EXISTS (SELECT 1 FROM members WHERE members.room_id=uploads.room_id AND user_id=uploads.owner) " +
    "AND (recipient IS NULL OR EXISTS (SELECT 1 FROM members WHERE members.room_id=uploads.room_id AND user_id=uploads.recipient)) " +
    "RETURNING *"
  ).bind("complete:" + crypto.randomUUID(), now + leaseTime, uploadId, me.id, source, now, now).first<Upload>();
}

async function unavailable(me: Person, uploadId: string, source: Source): Promise<never> {
  // A contending request may have released its lease since the failed claim.
  const row = await database().prepare(
    "SELECT 1 FROM uploads WHERE id=? AND owner=? AND source=? AND expires>? " +
    "AND EXISTS (SELECT 1 FROM members WHERE members.room_id=uploads.room_id AND user_id=uploads.owner) " +
    "AND (recipient IS NULL OR EXISTS (SELECT 1 FROM members WHERE members.room_id=uploads.room_id AND user_id=uploads.recipient))"
  ).bind(uploadId, me.id, source, Date.now()).first();
  if (row) throw new ApiError(409, busy);
  throw new ApiError(404, missing);
}

// One atomic UPDATE grants a bounded set of independent part leases. Keep the
// existing part: prefix so abort, expiry cleanup and older workers all respect
// the same lock. Plain legacy part UUIDs and complete/discard stay exclusive.
// Values are "expiry-ms:random-uuid". No client value becomes SQL or a JSON key.
async function claimPart(me: Person, uploadId: string, part: number, source: Source) {
  lengthFor(maxSize, part);
  const now = Date.now();
  const path = "$.p" + part;
  const token = (now + leaseTime) + ":" + crypto.randomUUID();
  const row = await database().prepare(
    "WITH active AS MATERIALIZED (" +
      "SELECT json_group_object(j.key, j.value) AS locks, COUNT(*) AS n FROM uploads u, " +
      "json_each(CASE WHEN substr(u.lease,1,6)='part:{' THEN substr(u.lease,6) ELSE '{}' END) j " +
      "WHERE u.id=? AND CAST(j.value AS INTEGER)>?) " +
    "UPDATE uploads SET lease='part:' || json_set((SELECT locks FROM active),?,?), " +
      "lease_until=MAX(lease_until,?) " +
    "WHERE id=? AND owner=? AND source=? AND expires>? " +
      "AND (lease_until<=? OR substr(lease,1,6)='part:{') " +
      "AND (SELECT n FROM active)<? AND json_extract((SELECT locks FROM active),?) IS NULL " +
      "AND EXISTS (SELECT 1 FROM members WHERE members.room_id=uploads.room_id AND user_id=uploads.owner) " +
      "AND (recipient IS NULL OR EXISTS (SELECT 1 FROM members WHERE members.room_id=uploads.room_id AND user_id=uploads.recipient)) " +
      // Check replay in the lock acquisition. The claimed part cannot be
      // changed by a different lane between this read and the R2 write.
      "RETURNING *, (SELECT digest FROM upload_parts WHERE upload_id=? AND part=?) AS prior_digest"
  ).bind(uploadId, now, path, token, now + leaseTime, uploadId, me.id, source, now, now, parallelParts, path,
    uploadId, part).first<Upload & { prior_digest: string | null }>();
  if (!row) return unavailable(me, uploadId, source);
  return { row, path, token };
}

// Guard against a concurrent abort or a replacement lease. Never restore an
// earlier snapshot of the other lanes, even when this particular part failed.
const partOwned = "CASE WHEN substr(lease,1,6)='part:{' THEN json_extract(substr(lease,6),?) END=?";
async function releasePart(uploadId: string, path: string, token: string, progressed: boolean) {
  await database().prepare(
    "WITH remaining AS MATERIALIZED (" +
      "SELECT json_remove(substr(lease,6),?) AS locks FROM uploads WHERE id=? AND " + partOwned + ") " +
    "UPDATE uploads SET lease=(SELECT CASE WHEN locks<>'{}' THEN 'part:' || locks END FROM remaining), " +
      "lease_until=COALESCE((SELECT MAX(CAST(j.value AS INTEGER)) FROM remaining, json_each(remaining.locks) j),0), " +
      "expires=COALESCE(?,expires) WHERE id=? AND EXISTS (SELECT 1 FROM remaining)"
  ).bind(path, uploadId, path, token, progressed ? Date.now() + lifetime : null, uploadId).run();
}

export async function putPart(me: Person, uploadId: string, part: number, bytes: Uint8Array<ArrayBuffer>, source: Source = "chat") {
  const { row, path, token } = await claimPart(me, uploadId, part, source);
  const db = database();
  let progressed = false;
  try {
    const room = await readRoom(row.room_id, me.id);
    authorizeDelivery(room, row.recipient, row.text, source, true);
    const expected = lengthFor(row.size, part);
    if (bytes.length !== expected)
      throw new ApiError(bytes.length > expected ? 413 : 400, "Размер части не совпадает с заявленным.");
    const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
    const fingerprint = btoa(String.fromCharCode(...digest));
    if (row.prior_digest !== null) {
      if (row.prior_digest !== fingerprint) throw new ApiError(409, "Эта часть уже загружена с другими данными.");
      return { ok: true };
    }

    const { etag } = await resume(row).uploadPart(part, bytes).catch(async (error) => {
      if (!await db.prepare("SELECT 1 FROM uploads WHERE id=? AND " + partOwned).bind(row.id, path, token).first())
        return unavailable(me, uploadId, source);
      throw error;
    });
    const saved = await db.prepare(
      "INSERT INTO upload_parts (upload_id,part,digest,etag) SELECT id,?,?,? FROM uploads WHERE id=? AND " + partOwned + " " +
      "AND EXISTS (SELECT 1 FROM rooms WHERE id=uploads.room_id AND settings_version=?) RETURNING part"
    ).bind(part, fingerprint, etag, row.id, path, token, room.version).first();
    if (!saved) {
      if ((await readRoom(row.room_id, me.id)).version !== room.version) throw changed();
      throw new ApiError(409, busy);
    }
    progressed = true;
    return { ok: true };
  } finally {
    await releasePart(row.id, path, token, progressed);
  }
}

export async function complete(me: Person, uploadId: string, source: Source = "chat") {
  const row = await claim(me, uploadId, source);
  if (!row) return (await completed(me, uploadId, source)) ?? unavailable(me, uploadId, source);

  const db = database();
  let published = false;
  try {
    const room = await readRoom(row.room_id, me.id);
    authorizeDelivery(room, row.recipient, row.text, source, true);
    const parts = (await db.prepare("SELECT part AS partNumber,etag FROM upload_parts WHERE upload_id=? ORDER BY part")
      .bind(uploadId).all<R2UploadedPart>()).results;
    if (parts.length !== Math.ceil(row.size / partSize) || parts.some((p, i) => p.partNumber !== i + 1))
      throw new ApiError(409, "Сначала передайте все части файла.");

    // A prior attempt might have completed R2 and lost the response before the SQL commit.
    const object = await bucket().head(key(row.file_id)) ?? await resume(row).complete(parts);
    if (object.size !== row.size) throw new ApiError(409, "Размер собранного файла не совпадает с заявленным.");

    // One transaction installs the message and retires the upload (including its parts).
    // No late abort can acquire a published object through the uploads table.
    const [result] = await db.batch<MessageRow>([
      db.prepare(
        "INSERT INTO messages (id,room_id,sender_id,recipient_id,text,created_at,source,request_id,signature,file_id,file_name,file_size,upload_id) " +
        "SELECT ?,room_id,owner,recipient,text,?,source,request_id,signature,file_id,name,size,id FROM uploads " +
        "WHERE id=? AND owner=? AND lease=? " +
        "AND EXISTS (SELECT 1 FROM rooms WHERE id=uploads.room_id AND settings_version=?) RETURNING *"
      ).bind(crypto.randomUUID(), Date.now(), row.id, me.id, row.lease, room.version),
      db.prepare("DELETE FROM uploads WHERE id=? AND owner=? AND lease=? " +
        "AND EXISTS (SELECT 1 FROM messages WHERE upload_id=uploads.id)").bind(row.id, me.id, row.lease),
    ]);
    const sent = result.results[0];
    if (!sent) {
      if ((await readRoom(row.room_id, me.id)).version !== room.version) throw changed();
      return (await completed(me, uploadId, source)) ?? unavailable(me, uploadId, source);
    }
    published = true;
    return { message: message(sent) };
  } finally {
    if (!published) await db.prepare("UPDATE uploads SET lease=NULL,lease_until=0 WHERE id=? AND lease=?")
      .bind(row.id, row.lease).run();
  }
}

export async function abort(me: Person, uploadId: string, source: Source = "chat") {
  // An in-flight part cannot commit after its lease has been replaced. Keep the
  // completion lease exclusive until the message is committed or the lease expires.
  const row = await database().prepare(
    markDiscard + "id=? AND owner=? AND source=? AND expires>0 AND (lease_until<=? OR lease LIKE 'part:%') RETURNING *"
  ).bind("discard:" + crypto.randomUUID(), Date.now() + leaseTime, uploadId, me.id, source, Date.now()).first<Upload>();
  if (!row) return unavailable(me, uploadId, source);
  await discard(row);
  return { ok: true };
}

// Keep the identity, origin of the write and delivery metadata out of the model's
// control after start. The same boundary applies to the hosted and local tools.
export async function transferFile(me: Person, input: Record<string, unknown>) {
  function only(...fields: string[]) {
    if (Object.keys(input).some(k => k !== "action" && !fields.includes(k)))
      throw new ApiError(400, "Недопустимый параметр передачи.");
  }
  switch (input.action) {
    case "start":
      only("roomId", "recipientId", "text", "requestId", "name", "size");
      return start(me, input, "ai");
    case "part":
      only("uploadId", "part", "data");
      if (typeof input.part !== "number") throw new ApiError(400, "Укажите номер части.");
      return putPart(me, id(input.uploadId), input.part, decodeFile(input.data), "ai");
    case "complete":
      only("uploadId");
      return complete(me, id(input.uploadId), "ai");
    case "abort":
      only("uploadId");
      return abort(me, id(input.uploadId), "ai");
    default: throw new ApiError(400, "Неизвестное действие передачи файла.");
  }
}
