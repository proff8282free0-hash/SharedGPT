import { getChatGPTUser } from "../../chatgpt-auth";
import { ApiError, siteOrigin } from "../../../lib/chat";
import { classicIdentity, classicStatus, issueClassicCode, pairClassic, revokeClassic } from "../../../lib/classic";
import { callTool } from "../../../lib/tools";

const headers = {
  "Cache-Control": "private, no-store",
  "Referrer-Policy": "no-referrer",
  "X-Content-Type-Options": "nosniff",
};

const allowedTools = new Set(["list_chats", "list_members", "read_messages", "send_message", "download_file", "transfer_file"]);
const maxBytes = 8 * 1024 * 1024;

async function readInput(request: Request): Promise<Record<string, unknown>> {
  if (request.headers.get("content-type")?.split(";")[0].trim().toLowerCase() !== "application/json")
    throw new ApiError(415, "Ожидается запрос в формате JSON.");
  const large = new ApiError(413, "Слишком большой запрос.");
  const invalid = new ApiError(400, "Некорректный запрос.");
  if (Number(request.headers.get("content-length")) > maxBytes) throw large;
  const reader = request.body?.getReader();
  if (!reader) throw invalid;
  const decoder = new TextDecoder("utf-8", { fatal: true });
  let bytes = 0;
  let json = "";
  try {
    while (true) {
      const chunk = await reader.read();
      if (chunk.done) break;
      bytes += chunk.value.byteLength;
      if (bytes > maxBytes) {
        await reader.cancel();
        throw large;
      }
      json += decoder.decode(chunk.value, { stream: true });
    }
    const input: unknown = JSON.parse(json + decoder.decode());
    if (!input || typeof input !== "object" || Array.isArray(input)) throw invalid;
    return input as Record<string, unknown>;
  } catch (error) {
    throw error instanceof ApiError ? error : invalid;
  }
}

async function dispatch(request: Request) {
  const origin = request.headers.get("origin");
  const fetchSite = request.headers.get("sec-fetch-site");
  const auth = request.headers.get("authorization");
  const url = new URL(request.url);
  const local = ["127.0.0.1", "localhost", "[::1]"].includes(url.hostname);
  const trusted = local ? url.origin : siteOrigin;
  const denied = new ApiError(403, "Недопустимый источник запроса.");
  if ((origin !== null && origin !== trusted) ||
      (fetchSite !== null && fetchSite !== "same-origin" && fetchSite !== "none")) throw denied;

  const input = await readInput(request);
  const action = input.action;
  const fields = Object.keys(input);
  const invalid = new ApiError(400, "Проверьте параметры запроса.");
  if (action === "pair" || action === "call") {
    // Server-to-server only. Browser cookies and request-supplied user IDs are never identities.
    if (origin !== null || fetchSite !== null) throw denied;
    if (action === "pair") {
      if (auth !== null) throw denied;
      if (fields.some(k => k !== "action" && k !== "code")) throw invalid;
      return pairClassic(input.code);
    }
    const me = await classicIdentity(auth);
    if (fields.some(k => k !== "action" && k !== "name" && k !== "arguments") ||
        typeof input.name !== "string") throw invalid;
    if (!allowedTools.has(input.name)) {
      return { isError: true, content: [{ type: "text", text: "Такой инструмент недоступен." }] };
    }
    return callTool(me, input.name, input.arguments === undefined ? {} : input.arguments);
  }

  // Account management requires both a same-origin browser request and a verified Sites login.
  if (origin !== trusted || auth !== null) throw denied;
  if (fields.length !== 1) throw invalid;
  const user = await getChatGPTUser();
  if (!user) throw new ApiError(401, "Войдите в аккаунт ChatGPT.");
  const display = user.fullName?.trim();
  const me = { id: user.userId, name: display && !display.includes("@") ? display : "Участник " + user.userId.slice(-5) };
  switch (action) {
    case "issue": return issueClassicCode(me);
    case "status": return classicStatus(me);
    case "revoke": return revokeClassic(me);
    default: throw invalid;
  }
}

export async function POST(request: Request) {
  try {
    return Response.json(await dispatch(request), { headers });
  } catch (error) {
    const safe = error instanceof ApiError ? error : new ApiError(500, "Ошибка подключения личного плагина.");
    return Response.json({ error: safe.message }, { status: safe.status, headers });
  }
}
