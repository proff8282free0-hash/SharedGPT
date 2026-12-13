import { env } from "cloudflare:workers";
import { ApiError, type Person } from "./chat";

const alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
const badCode = "Код привязки неверен, уже использован или истёк. Получите новый код.";
const notConnected = "Подключите личный плагин в приложении «Общий чат GPT».";

function db() {
  if (!env.DB) throw new ApiError(503, "Хранилище подключений недоступно.");
  return env.DB;
}

function hex(bytes: Uint8Array) {
  return Array.from(bytes, b => b.toString(16).padStart(2, "0")).join("");
}

async function digest(secret: string) {
  const bytes = new TextEncoder().encode(secret);
  return hex(new Uint8Array(await crypto.subtle.digest("SHA-256", bytes)));
}

export async function issueClassicCode(me: Person) {
  const chars = Array.from(crypto.getRandomValues(new Uint8Array(16)), b => alphabet[b & 31]).join("");
  const code = "AI-" + chars.match(/.{4}/g)!.join("-");
  const expiresAt = Date.now() + 180_000;
  // Issuing a fresh code supersedes only the pending code, never the existing plugin.
  await db().prepare(
    "INSERT INTO classic_links(user_id,name,code_hash,code_until) VALUES(?,?,?,?) " +
    "ON CONFLICT(user_id) DO UPDATE SET name=excluded.name,code_hash=excluded.code_hash,code_until=excluded.code_until"
  ).bind(me.id, me.name, await digest(code), expiresAt).run();
  return { code, expiresAt };
}

export async function pairClassic(code: unknown) {
  if (typeof code !== "string" || !/^AI-(?:[A-HJ-NP-Z2-9]{4}-){3}[A-HJ-NP-Z2-9]{4}$/.test(code))
    throw new ApiError(401, badCode);
  const token = "ct_" + hex(crypto.getRandomValues(new Uint8Array(32)));
  const expiresAt = Date.now() + 30 * 86_400_000;
  // A single conditional update prevents replay and cannot revive a revoked pairing.
  const paired = await db().prepare(
    "UPDATE classic_links SET code_hash=NULL,code_until=NULL,token_hash=?,token_until=? " +
    "WHERE code_hash=? AND code_until>? RETURNING token_until"
  ).bind(await digest(token), expiresAt, await digest(code), Date.now()).first();
  if (!paired) throw new ApiError(401, badCode);
  return { token, expiresAt };
}

export async function classicStatus(me: Person) {
  const row = await db().prepare(
    "SELECT token_until FROM classic_links WHERE user_id=? AND token_hash IS NOT NULL AND token_until>?"
  ).bind(me.id, Date.now()).first<{ token_until: number }>();
  return { connected: row !== null, expiresAt: row?.token_until ?? null };
}

export async function revokeClassic(me: Person) {
  await db().prepare("DELETE FROM classic_links WHERE user_id=?").bind(me.id).run();
  return { ok: true };
}

export async function classicIdentity(auth: string | null) {
  const match = /^Bearer (ct_[0-9a-f]{64})$/.exec(auth ?? "");
  if (!match) throw new ApiError(401, notConnected);
  const me = await db().prepare(
    "SELECT user_id AS id,name FROM classic_links WHERE token_hash=? AND token_until>?"
  ).bind(await digest(match[1]), Date.now()).first<Person>();
  if (!me) throw new ApiError(401, notConnected);
  return me;
}