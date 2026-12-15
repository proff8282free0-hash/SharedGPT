import { ApiError } from "../../lib/chat";

// An account switch in another tab must not merge two users' histories or
// previews. This comparison can only deny access. Authentication still comes
// exclusively from the gateway or the existing desktop session.
export function checkViewer(request: Request, viewerId: string | undefined) {
  const expected = request.headers.get("X-SharedGPT-Viewer");
  if (expected !== null && (!viewerId || expected !== encodeURIComponent(viewerId)))
    throw new ApiError(401, "Сеанс завершён. Обновите страницу для входа.");
}
