import { sql } from "drizzle-orm";
import { index, integer, primaryKey, sqliteTable, text, uniqueIndex } from "drizzle-orm/sqlite-core";

export const rooms = sqliteTable("rooms", {
  id: text("id").primaryKey(),
  name: text("name").notNull(),
  ownerId: text("owner_id").notNull(),
  createdAt: integer("created_at").notNull(),
  inviteHash: text("invite_hash").unique(),
  inviteUntil: integer("invite_until"),
  // Ordinary rooms have NULL. A non-null owner may have exactly one private vault.
  vaultOwner: text("vault_owner").unique(),
  settingsVersion: integer("settings_version").notNull().default(0),
  settings: text("settings").notNull().default("{}"),
});

// Pending R2 cleanup survives removal of the room and contains no message data.
export const discardedFiles = sqliteTable("discarded_files", {
  objectId: text("object_id").primaryKey(),
  handle: text("handle"),
  retryAt: integer("retry_at").notNull(),
}, table => [index("discarded_retry").on(table.retryAt)]);

export const members = sqliteTable("members", {
  roomId: text("room_id").notNull().references(() => rooms.id),
  userId: text("user_id").notNull(),
  name: text("name").notNull(),
  joinedAt: integer("joined_at").notNull(),
}, table => [
  primaryKey({ columns: [table.roomId, table.userId] }),
  index("member_rooms").on(table.userId, table.joinedAt),
]);

export const messages = sqliteTable("messages", {
  // The ordering key stays internal. Public cursors reveal no private message counts.
  seq: integer("seq").primaryKey({ autoIncrement: true }),
  id: text("id").notNull().unique(),
  roomId: text("room_id").notNull().references(() => rooms.id),
  senderId: text("sender_id").notNull(),
  recipientId: text("recipient_id"),
  text: text("text").notNull(),
  createdAt: integer("created_at").notNull(),
  source: text("source").notNull(),
  requestId: text("request_id").notNull(),
  signature: text("signature").notNull(),
  fileId: text("file_id").unique(),
  // A forwarded file has its own public id and points directly to the original R2 object.
  objectId: text("object_id"),
  fileName: text("file_name"),
  fileSize: integer("file_size"),
  uploadId: text("upload_id").unique(),
  revision: integer("revision").notNull().default(0),
  editedAt: integer("edited_at"),
  deletedAt: integer("deleted_at"),
}, table => [
  index("room_history").on(table.roomId, table.seq),
  index("message_objects").on(table.objectId),
  uniqueIndex("sender_request").on(table.senderId, table.requestId),
  // Polling examines changed rows only, including private deletions visible to this reader.
  index("message_changes").on(table.roomId, table.recipientId, table.senderId, table.revision)
    .where(sql`${table.revision} > 0`),
]);

// A task's latest row owns its state. Keep old attempt ids until deletion so
// a late retry cannot reclaim a task after a newer device has taken over.
export const taskAttempts = sqliteTable("task_attempts", {
  seq: integer("seq").primaryKey({ autoIncrement: true }),
  messageId: text("message_id").notNull().references(() => messages.id, { onDelete: "cascade" }),
  attemptId: text("attempt_id").notNull(),
  status: text("status").notNull(),
  updatedAt: integer("updated_at").notNull(),
}, table => [
  uniqueIndex("task_attempt").on(table.messageId, table.attemptId),
  index("task_latest").on(table.messageId, table.seq),
]);

export const codes = sqliteTable("device_codes", {
  userId: text("user_id").primaryKey(),
  name: text("name").notNull(),
  codeHash: text("code_hash").notNull().unique(),
  expiresAt: integer("expires_at").notNull(),
}, table => [index("codes_expiry").on(table.expiresAt)]);

export const sessions = sqliteTable("device_sessions", {
  tokenHash: text("token_hash").primaryKey(),
  userId: text("user_id").notNull(),
  name: text("name").notNull(),
  expiresAt: integer("expires_at").notNull(),
}, table => [index("sessions_expiry").on(table.expiresAt)]);

// One pending pairing code and one active private plugin per account.
// Both may coexist until the code is successfully exchanged.
export const classicLinks = sqliteTable("classic_links", {
  userId: text("user_id").primaryKey(),
  name: text("name").notNull(),
  codeHash: text("code_hash").unique(),
  codeUntil: integer("code_until"),
  tokenHash: text("token_hash").unique(),
  tokenUntil: integer("token_until"),
});

// The public id is unrelated to both the R2 upload handle and the final object id.
export const uploads = sqliteTable("uploads", {
  id: text("id").primaryKey(),
  owner: text("owner").notNull(),
  source: text("source").notNull().default("chat"),
  roomId: text("room_id").notNull().references(() => rooms.id),
  recipient: text("recipient"),
  text: text("text").notNull(),
  requestId: text("request_id").notNull(),
  signature: text("signature").notNull(),
  name: text("name").notNull(),
  size: integer("size").notNull(),
  fileId: text("file_id").notNull().unique(),
  handle: text("handle").notNull(),
  expires: integer("expires").notNull(),
  lease: text("lease"),
  leaseUntil: integer("lease_until").notNull().default(0),
}, table => [
  uniqueIndex("owner_request").on(table.owner, table.requestId),
  index("uploads_expiry").on(table.expires),
  index("uploads_room").on(table.roomId),
]);

export const uploadParts = sqliteTable("upload_parts", {
  uploadId: text("upload_id").notNull().references(() => uploads.id, { onDelete: "cascade" }),
  part: integer("part").notNull(),
  digest: text("digest").notNull(),
  etag: text("etag").notNull(),
}, table => [primaryKey({ columns: [table.uploadId, table.part] })]);
