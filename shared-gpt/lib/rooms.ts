import { z } from "zod";
import { ApiError, database, discardObject } from "./storage";
import type { Source } from "./chat";

const rights = z.strictObject({
  post: z.boolean(), direct: z.boolean(), files: z.boolean(), ai: z.boolean(), invite: z.boolean(),
});
const all = { post: true, direct: true, files: true, ai: true, invite: true };
const initial = { theme: "default", emojis: [], defaults: { ...all, invite: false }, overrides: [] };
const maxEmoji = 24;
const maxOverrides = 200;
// RGI includes multi-code-point flags, skin tones and ZWJ sequences. Also
// accept pictographs pasted without the optional emoji presentation selector.
const emoji = new RegExp("^(?:\\p{RGI_Emoji}|\\p{Extended_Pictographic}\\uFE0F?)$", "v");
const options = z.strictObject({
  theme: z.enum(["default", "ocean", "forest", "sunset", "lavender"]),
  emojis: z.array(z.string().max(40).regex(emoji)).max(maxEmoji)
    .refine(items => new Set(items).size === items.length),
  defaults: rights,
  overrides: z.array(z.strictObject({
    userId: z.string().min(1).max(256),
    permissions: rights.partial().refine(value => Object.keys(value).length > 0),
  })).max(maxOverrides),
});
const target = { roomId: z.string(), version: z.number().int().nonnegative() };
const update = options.partial().extend({
  action: z.literal("updateRoom"), ...target,
  name: z.string().max(64).regex(/^[^\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069\ud800-\udfff]+$/u)
    .trim().min(1).optional(),
});
const deletion = z.strictObject({ action: z.literal("deleteRoom"), ...target, confirmName: z.string() });
type Options = z.infer<typeof options>;
type Row = {
  id: string; name: string; owner_id: string; vault_owner: string | null;
  settings_version: number; settings: string;
};
export type RoomAccess = {
  id: string; name: string; version: number; vault: boolean; owner: boolean;
  options: Options; permissions: Options["defaults"];
};

function invalid() {
  return new ApiError(400, "Проверьте название, тему, эмодзи и права участников.");
}

export function changed() {
  return new ApiError(409, "Настройки чата изменились. Обновите чат и повторите попытку.");
}

function effective(settings: Options, userId: string) {
  const override = settings.overrides.find(entry => entry.userId === userId);
  return { ...settings.defaults, ...override?.permissions };
}

export async function readRoom(roomId: string, userId: string): Promise<RoomAccess> {
  const row = await database().prepare(
    "SELECT r.id,r.name,r.owner_id,r.vault_owner,r.settings_version,r.settings FROM rooms r " +
    "JOIN members m ON r.id=m.room_id WHERE r.id=? AND m.user_id=? AND (r.vault_owner IS NULL OR r.vault_owner=m.user_id)"
  ).bind(roomId, userId).first<Row>();
  if (!row) throw new ApiError(403, "Нет доступа к этому чату.");
  const settings = options.parse({ ...initial, ...JSON.parse(row.settings) });
  const owner = row.owner_id === userId;
  return {
    id: row.id, name: row.name, version: row.settings_version, vault: row.vault_owner !== null, owner,
    options: settings, permissions: owner ? all : effective(settings, userId),
  };
}

export function settingsFor(room: RoomAccess) {
  const { name, version, permissions } = room;
  const { theme, emojis, defaults, overrides } = room.options;
  return { name, version, theme, emojis, permissions, ...(room.owner ? { defaults, overrides } : {}) };
}

// These are independent write permissions. A personal task with an attachment
// requires direct + ai + files even if submitted through the legacy chat API.
export function authorizeDelivery(room: RoomAccess, recipient: string | null, text: string, source: Source, file: boolean) {
  const help = /^\s*\[SharedGPT:Help\]/i.test(text);
  if (help && (file || !/^\[SharedGPT:Help\]\r?\n/.test(text) ||
      !text.slice(text.indexOf("\n") + 1).trim() || /[\u202A-\u202E\u2066-\u2069\p{Cs}]/u.test(text) ||
      Array.from(text).some(ch => {
        const n = ch.charCodeAt(0);
        return (n < 32 && !"\t\n\r".includes(ch)) || (n >= 127 && n < 160);
      }))) {
    throw new ApiError(400, "Для заявки на помощь укажите [SharedGPT:Help] на первой строке и опишите проблему ниже. Файлы не допускаются.");
  }
  const task = help || /^\s*\[SharedGPT:(?:Codex|Classic)\]/i.test(text);
  if (task && !recipient) throw new ApiError(400, "Для задания ИИ выберите одного получателя.");
  const p = room.permissions;
  if (!(recipient ? p.direct : p.post) || (file && !p.files) || ((source === "ai" || task) && !p.ai))
    throw new ApiError(403, "Владелец чата ограничил это действие.");
}

function restrictsInvites(old: Options, next: Options) {
  if (old.defaults.invite && !next.defaults.invite) return true;
  return [...old.overrides, ...next.overrides].some(({ userId }) =>
    effective(old, userId).invite && !effective(next, userId).invite
  );
}

export async function controlRoom(room: RoomAccess, userId: string, input: Record<string, unknown>) {
  if (room.vault || (!room.owner && input.action !== "roomSettings"))
    throw new ApiError(403, "Управлять настройками может только создатель чата.");
  if (input.action === "roomSettings") return { settings: settingsFor(room) };
  if (input.action === "deleteRoom") {
    const request = deletion.safeParse(input);
    if (!request.success) throw invalid();
    if (room.version !== request.data.version || room.name !== request.data.confirmName) throw changed();
    return deleteRoom(room, userId);
  }

  // The shared endpoint also allows large base64 files. Reject oversized
  // collections before doing any per-element parsing or allocating errors.
  if ((Array.isArray(input.emojis) && input.emojis.length > maxEmoji) ||
      (Array.isArray(input.overrides) && input.overrides.length > maxOverrides)) throw invalid();
  const request = update.safeParse(input);
  if (!request.success || !["name", "theme", "emojis", "defaults", "overrides"].some(k => k in request.data))
    throw invalid();
  const { name = room.name, theme, emojis, defaults, overrides, version } = request.data;
  if (room.version !== version) throw changed();
  const db = database();
  if (overrides?.length) {
    // IN counts each member only once. This also rejects duplicate overrides.
    const count = await db.prepare(
      "SELECT count(*) AS n FROM members WHERE room_id=? AND user_id<>? AND user_id IN (SELECT value FROM json_each(?))"
    ).bind(room.id, userId, JSON.stringify(overrides.map(entry => entry.userId))).first<number>("n");
    if (count !== overrides.length) throw invalid();
  }
  const current = room.options;
  const next = {
    theme: theme ?? current.theme, emojis: emojis ?? current.emojis,
    defaults: defaults ?? current.defaults, overrides: overrides ?? current.overrides,
  };
  // There is a single shared invitation. Revoke it when invite access is
  // withdrawn, without breaking it for a rename or a change of appearance.
  const revoke = restrictsInvites(current, next) ? 1 : 0;
  const saved = await db.prepare(
    "UPDATE rooms SET name=?,settings=?,settings_version=settings_version+1," +
    "invite_hash=CASE WHEN ? THEN NULL ELSE invite_hash END,invite_until=CASE WHEN ? THEN NULL ELSE invite_until END " +
    "WHERE id=? AND owner_id=? AND vault_owner IS NULL AND settings_version=? RETURNING settings_version"
  ).bind(name, JSON.stringify(next), revoke, revoke, room.id, userId, version).first<number>("settings_version");
  if (saved === null) throw changed();
  return { settings: settingsFor({ ...room, name, options: next, version: saved }) };
}

async function deleteRoom(room: RoomAccess, userId: string) {
  const db = database();
  const guard = "id=? AND owner_id=? AND vault_owner IS NULL AND settings_version=? AND name=?";
  const match = "room_id IN (SELECT id FROM rooms WHERE " + guard + ")";
  const guarded = (sql: string) => db.prepare(sql).bind(room.id, userId, room.version, room.name);
  // Each statement checks the same version in a single D1 transaction. If an
  // edit won the race, none of the child rows or upload handles can be lost.
  const results = await db.batch([
    guarded("INSERT OR IGNORE INTO discarded_files (object_id,handle,retry_at) " +
      "SELECT COALESCE(object_id,file_id),NULL,0 FROM messages WHERE file_id IS NOT NULL AND " + match),
    guarded("INSERT OR IGNORE INTO discarded_files (object_id,handle,retry_at) " +
      "SELECT file_id,handle,lease_until FROM uploads WHERE " + match),
    guarded("DELETE FROM uploads WHERE " + match), // upload_parts cascades
    guarded("DELETE FROM messages WHERE " + match),
    guarded("DELETE FROM members WHERE " + match),
    guarded("DELETE FROM rooms WHERE " + guard + " RETURNING id"),
  ]);
  if (!results[results.length - 1].results.length) throw changed();
  await reapRoomFiles();
  return { ok: true };
}

// R2 cleanup cannot participate in D1 transactions. Process a bounded batch,
// retrying on later requests after a failure or an in-flight upload lease.
export async function reapRoomFiles() {
  const db = database();
  const now = Date.now();
  try {
    const jobs = await db.prepare(
      "SELECT object_id,handle FROM discarded_files WHERE retry_at<=? ORDER BY retry_at LIMIT 6"
    ).bind(now).all<{ object_id: string; handle: string | null }>();
    await Promise.allSettled(jobs.results.map(async ({ object_id: key, handle }) => {
      // Grant the lease only after the last reference is gone. A new forward
      // must prove its source grant exists in the statement creating the copy.
      const live = "EXISTS (SELECT 1 FROM messages WHERE file_id=? OR object_id=?)";
      const claimed = await db.prepare(
        "UPDATE discarded_files SET retry_at=? WHERE object_id=? AND retry_at<=? AND NOT " + live + " RETURNING object_id"
      ).bind(now + 120_000, key, now, key, key).first();
      if (!claimed) {
        // Deleting another room with the last grant will enqueue it again.
        await db.prepare("DELETE FROM discarded_files WHERE object_id=? AND " + live).bind(key, key, key).run();
        return;
      }
      await discardObject(key, handle);
      await db.prepare("DELETE FROM discarded_files WHERE object_id=?").bind(key).run();
    }));
  } catch {
    // The durable queue will be retried. Never report a committed delete as failed.
  }
}
