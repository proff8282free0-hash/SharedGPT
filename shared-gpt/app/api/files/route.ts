import { getChatGPTUser } from "../../chatgpt-auth";
import { ApiError, deviceIdentity, id, siteOrigin, type Person } from "../../../lib/chat";
import { abort, complete, partSize, putPart, readFile, start } from "../../../lib/files";

export const dynamic = "force-dynamic";
const headers = {
  "Cache-Control": "private, no-store",
  "Referrer-Policy": "no-referrer",
  "X-Content-Type-Options": "nosniff",
  "Cross-Origin-Resource-Policy": "same-origin",
};

async function identity(request: Request): Promise<Person> {
  const origin = request.headers.get("origin");
  const fetchSite = request.headers.get("sec-fetch-site");
  const url = new URL(request.url);
  const local = ["127.0.0.1", "localhost", "[::1]"].includes(url.hostname);
  if ((origin !== null && origin !== (local ? url.origin : siteOrigin)) ||
      (fetchSite !== null && fetchSite !== "same-origin" && fetchSite !== "none"))
    throw new ApiError(403, "Недопустимый источник запроса.");

  const auth = request.headers.get("authorization");
  if (auth !== null) return deviceIdentity(auth, false);
  const user = await getChatGPTUser();
  if (!user) throw new ApiError(401, "Войдите в аккаунт, чтобы продолжить.");
  return { id: user.userId, name: user.fullName || "Участник " + user.userId.slice(-5) };
}

function partNumber(value: string | null) {
  if (!value || !/^[1-9]\d{0,2}$/.test(value)) throw new ApiError(400, "Неверный номер части.");
  return Number(value);
}

// Never allocate a file-sized buffer, even for an untrusted chunked transfer.
async function boundedBody(request: Request, limit: number) {
  const declared = request.headers.get("content-length");
  const large = new ApiError(413, "Слишком большой запрос.");
  if (declared !== null && Number(declared) > limit) throw large;
  const reader = request.body?.getReader();
  if (!reader) throw new ApiError(400, "Пустой запрос.");
  const output = new Uint8Array(limit);
  let length = 0;
  while (true) {
    const chunk = await reader.read();
    if (chunk.done) break;
    if (length + chunk.value.byteLength > limit) {
      await reader.cancel();
      throw large;
    }
    output.set(chunk.value, length);
    length += chunk.value.byteLength;
  }
  if (declared !== null && Number(declared) !== length)
    throw new ApiError(400, "Данные переданы не полностью.");
  return output.subarray(0, length);
}

async function post(request: Request) {
  const me = await identity(request);
  const params = new URL(request.url).searchParams;
  const device = request.headers.has("authorization");
  if (params.has("assistant") && (params.getAll("assistant").length !== 1 || params.get("assistant") !== "1"))
    throw new ApiError(400, "Неверный режим загрузки.");
  const source = params.has("assistant") ? "ai" : "chat";
  if (source === "ai" && !device) throw new ApiError(401, "Необходим вход в программе.");
  const type = request.headers.get("content-type")?.split(";")[0].trim().toLowerCase();
  if (type === "application/octet-stream") {
    const uploadId = id(params.get("uploadId"));
    const part = partNumber(params.get("part"));
    return putPart(me, uploadId, part, await boundedBody(request, partSize), source);
  }
  if (type !== "application/json") throw new ApiError(415, "Ожидается JSON или бинарная часть файла.");

  const data = await boundedBody(request, 96 * 1024);
  let input: Record<string, unknown>;
  try {
    input = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(data));
  } catch {
    throw new ApiError(400, "Неверный формат JSON.");
  }
  if (input?.assistant !== undefined && (input.action !== "start" || typeof input.assistant !== "boolean"))
    throw new ApiError(400, "Режим загрузки задаётся при создании.");
  switch (input?.action) {
    case "start":
      if (source === "ai") throw new ApiError(400, "Передайте режим загрузки в теле запроса.");
      if (input.assistant === true && !device) throw new ApiError(401, "Необходим вход в программе.");
      return start(me, input, input.assistant === true ? "ai" : "chat");
    case "complete": return complete(me, id(input.uploadId), source);
    case "abort": return abort(me, id(input.uploadId), source);
    default: throw new ApiError(400, "Неизвестное действие.");
  }
}

function failure(error: unknown) {
  const safe = error instanceof ApiError ? error : new ApiError(503, "Ошибка передачи файла. Повторите попытку.");
  return Response.json({ error: safe.message }, { status: safe.status, headers });
}

export async function POST(request: Request) {
  try {
    return Response.json(await post(request), { headers });
  } catch (error) {
    return failure(error);
  }
}

export async function GET(request: Request) {
  try {
    const me = await identity(request);
    const params = new URL(request.url).searchParams;
    const part = params.has("part") ? partNumber(params.get("part")) : null;
    const file = await readFile(me, id(params.get("fileId")), part);
    const name = encodeURIComponent(file.name).replace(/['()*]/g, c => "%" + c.charCodeAt(0).toString(16).toUpperCase());
    return new Response(file.body, {
      status: 200,
      headers: {
        ...headers,
        "Content-Type": "application/octet-stream",
        "Content-Length": String(file.length),
        "Content-Disposition": "attachment; filename=\"download\"; filename*=UTF-8''" + name,
        "Content-Security-Policy": "default-src 'none'; sandbox",
      },
    });
  } catch (error) {
    return failure(error);
  }
}
