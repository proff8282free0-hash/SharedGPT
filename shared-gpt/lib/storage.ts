import { env } from "cloudflare:workers";

export class ApiError extends Error {
  constructor(public readonly status: number, message: string) {
    super(message);
  }
}

export function database() {
  if (!env.DB) throw new ApiError(503, "Хранилище чатов недоступно.");
  return env.DB;
}

export function bucket() {
  if (!env.BUCKET) throw new ApiError(503, "Хранилище файлов недоступно.");
  return env.BUCKET;
}

// Only for objects whose grants have been retired in D1. A lost complete()
// response can leave the final object present and the multipart handle gone.
export async function discardObject(fileId: string, handle: string | null) {
  const key = "attachments/" + fileId;
  const store = bucket();
  if (handle) {
    try {
      await store.resumeMultipartUpload(key, handle).abort();
    } catch (error) {
      const e = error as { code?: number; status?: number };
      if (e?.code !== 10024 && e?.status !== 404 && !(await store.head(key))) throw error;
    }
  }
  await store.delete(key);
}
