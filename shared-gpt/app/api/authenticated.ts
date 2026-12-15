import { getChatGPTUser } from "../chatgpt-auth";
import { ApiError, deviceIdentity, siteOrigin, type Person } from "../../lib/chat";

export async function identity(request: Request): Promise<Person> {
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

// Never allocate a file-sized buffer, even for an untrusted chunked transfer.
export async function boundedBody(request: Request, limit: number) {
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
