import { getChatGPTUser } from "../../chatgpt-auth";
import { checkViewer } from "../checkViewer";
import { ApiError, deviceIdentity, execute, forwardOwnFile, id, issueCode, redeem, siteOrigin } from "../../../lib/chat";
import { assistantDownload, transferFile } from "../../../lib/files";

const headers = {
  "Cache-Control": "private, no-store",
  "Referrer-Policy": "no-referrer",
  "X-Content-Type-Options": "nosniff",
};

async function readInput(request: Request): Promise<Record<string, unknown>> {
  const origin = request.headers.get("origin");
  const url = new URL(request.url);
  const local = ["127.0.0.1", "localhost", "[::1]"].includes(url.hostname);
  const fetchSite = request.headers.get("sec-fetch-site");
  // Native clients have no Origin. Cross-origin browser requests must never inherit a web login.
  if ((origin !== null && origin !== (local ? url.origin : siteOrigin)) ||
      (fetchSite !== null && fetchSite !== "same-origin" && fetchSite !== "none"))
    throw new ApiError(403, "Недопустимый источник запроса.");
  if (request.headers.get("content-type")?.split(";")[0].trim().toLowerCase() !== "application/json")
    throw new ApiError(415, "Ожидается запрос в формате JSON.");

  // Budget includes base64 and JSON escaping. Enforce it for chunked bodies, too.
  const limit = 8 * 1024 * 1024;
  const tooLarge = new ApiError(413, "Слишком большой запрос. Прикрепите файл до 5 МБ.");
  const invalid = new ApiError(400, "Некорректный запрос.");
  if (Number(request.headers.get("content-length")) > limit) throw tooLarge;
  const reader = request.body?.getReader();
  if (!reader) throw invalid;
  const decoder = new TextDecoder("utf-8", { fatal: true });
  let size = 0;
  let json = "";
  try {
    while (true) {
      const chunk = await reader.read();
      if (chunk.done) break;
      size += chunk.value.byteLength;
      if (size > limit) {
        await reader.cancel();
        throw tooLarge;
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
  const input = await readInput(request);
  const auth = request.headers.get("authorization");
  if (auth !== null) {
    // Even a malformed or expired token must never fall back to the browser account.
    const me = await deviceIdentity(auth, input.action === "logout");
    if (input.action === "history") checkViewer(request, me.id);
    if (input.action === "logout") return { ok: true };
    if (input.action === "home") return { ...await execute(me, input, "chat"), canForwardOwnFile: true };
    if (input.action === "forwardOwnFile") return forwardOwnFile(me, input);
    if (input.action === "issueCode" || input.action === "redeem")
      throw new ApiError(403, "Повторно войдите через браузер.");
    if (input.action === "assistantTransfer") {
      if (!input.transfer || typeof input.transfer !== "object" || Array.isArray(input.transfer))
        throw new ApiError(400, "Укажите параметры передачи.");
      return transferFile(me, input.transfer as Record<string, unknown>);
    }
    if (input.action === "assistantDownload") {
      if ((input.part !== undefined && typeof input.part !== "number") ||
          (input.metadataOnly !== undefined && typeof input.metadataOnly !== "boolean"))
        throw new ApiError(400, "Неверные параметры чтения файла.");
      return assistantDownload(me, id(input.fileId), input.part, input.metadataOnly);
    }
    if (input.action === "assistantSend") {
      if (typeof input.recipientId !== "string" || !input.recipientId)
        throw new ApiError(400, "Выберите получателя.");
      return execute(me, { ...input, action: "send", recipientId: input.recipientId === "@all" ? null : input.recipientId }, "ai");
    }
    return execute(me, input, "chat");
  }

  if (input.action === "redeem") return redeem(input.code);
  const user = await getChatGPTUser();
  const me = user ? { id: user.userId, name: user.fullName || "Участник " + user.userId.slice(-5) } : null;
  if (input.action === "history") checkViewer(request, me?.id);
  if (input.action === "issueCode") return issueCode(me);
  if (input.action === "assistantSend" || input.action === "assistantTransfer" ||
      input.action === "assistantDownload" || input.action === "forwardOwnFile" || input.action === "logout")
    throw new ApiError(401, "Необходим вход в программе.");
  return execute(me, input, "chat");
}

export async function POST(request: Request) {
  try {
    return Response.json(await dispatch(request), { headers });
  } catch (error) {
    const safe = error instanceof ApiError ? error : new ApiError(500, "Не удалось выполнить запрос. Попробуйте ещё раз.");
    return Response.json({ error: safe.message }, { status: safe.status, headers });
  }
}
