import { getChatGPTUser } from "../../chatgpt-auth";
import { POST as mcp } from "../../mcp/route";
import { siteOrigin } from "../../../lib/chat";

// Only the logged-in page may use the browser transport. The hosted MCP has its own gateway.
export async function POST(request: Request) {
  const url = new URL(request.url);
  const local = ["127.0.0.1", "localhost", "[::1]"].includes(url.hostname);
  if (request.headers.has("authorization") || request.headers.get("origin") !== (local ? url.origin : siteOrigin))
    return new Response(null, { status: 403, headers: { "Cache-Control": "no-store" } });
  const identity = await getChatGPTUser();
  if (!identity || identity.userId !== request.headers.get("x-shared-gpt-account"))
    return new Response(null, { status: 403, headers: { "Cache-Control": "no-store" } });
  return mcp(request);
}