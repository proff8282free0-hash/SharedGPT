import { boundedBody, identity } from "../authenticated";
import { checkViewer } from "../checkViewer";
import { ApiError, changeMessage, changeTask } from "../../../lib/chat";

const headers = {
  "Cache-Control": "private, no-store",
  "Referrer-Policy": "no-referrer",
  "X-Content-Type-Options": "nosniff",
  "Cross-Origin-Resource-Policy": "same-origin",
};

async function post(request: Request) {
  const me = await identity(request);
  checkViewer(request, me.id);
  if (request.headers.get("content-type")?.split(";")[0].trim().toLowerCase() !== "application/json")
    throw new ApiError(415, "Ожидается запрос в формате JSON.");
  // Allow 12,000 UTF-16 code units even when JSON escapes each one.
  const body = await boundedBody(request, 96 * 1024);
  let input: unknown;
  try {
    input = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(body));
  } catch {
    throw new ApiError(400, "Неверный формат JSON.");
  }
  if (input && typeof input === "object" && "action" in input &&
      (input.action === "taskStatus" || input.action === "taskReply"))
    return changeTask(me, input);
  return changeMessage(me, input);
}

export async function POST(request: Request) {
  try {
    return Response.json(await post(request), { headers });
  } catch (error) {
    const safe = error instanceof ApiError ? error : new ApiError(500, "Не удалось выполнить запрос. Попробуйте ещё раз.");
    return Response.json({ error: safe.message }, { status: safe.status, headers });
  }
}
