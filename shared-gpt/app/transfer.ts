// All byte counts are JS numbers. A 4 GiB file is larger than a uint32.
export const MAX_FILE_BYTES = 4 * 1024 ** 3;
const PART_BYTES = 5 * 1024 ** 2;
const endpoint = "/api/files";

type Draft = {
  roomId: string;
  recipientId: string | null;
  text: string;
  requestId: string;
};
export type Checkpoint = { uploadId: string; sent: number };
export type Progress = {
  stage: "starting" | "sending" | "finishing" | "cancelling";
  sent: number;
  retry: number;
};

class TransferError extends Error {
  readonly status: number;
  constructor(message: string, status: number) {
    super(message);
    this.status = status;
  }
}

function pause(ms: number, signal: AbortSignal) {
  return new Promise<void>((resolve, reject) => {
    signal.throwIfAborted();
    const stop = () => { clearTimeout(timer); reject(signal.reason); };
    const timer = setTimeout(() => {
      signal.removeEventListener("abort", stop);
      resolve();
    }, ms);
    signal.addEventListener("abort", stop, { once: true });
  });
}

// The browser reads each File.slice directly. No base64 or whole-file buffers.
async function post<T>(
  body: Record<string, unknown> | Blob,
  signal: AbortSignal,
  retrying: (attempt: number) => void,
  query = "",
): Promise<T> {
  const binary = body instanceof Blob;
  const starting = !binary && body.action === "start";
  const payload = binary ? body : JSON.stringify(body);
  for (let attempt = 0; ; attempt++) {
    signal.throwIfAborted();
    try {
      const response = await fetch(endpoint + query, {
        method: "POST", cache: "no-store", credentials: "same-origin", redirect: "error",
        headers: { "Content-Type": binary ? "application/octet-stream" : "application/json" },
        body: payload,
        // Let start return its ID on cancel, so the reserved upload can be released.
        signal: starting ? AbortSignal.timeout(20000) :
          AbortSignal.any([signal, AbortSignal.timeout(binary ? 180000 : 60000)]),
      });
      if (response.status === 401) throw new TransferError("Сеанс завершён. Войдите заново.", 401);
      const result = await response.json().catch(() => null) as (T & { error?: string }) | null;
      if (!response.ok || !result || result.error) {
        throw new TransferError(result?.error || "Не удалось передать файл.", response.ok ? 502 : response.status);
      }
      return result;
    } catch (error) {
      signal.throwIfAborted();
      if (error instanceof TransferError && error.status < 500 && ![408, 409, 429].includes(error.status)) throw error;
      if (attempt === 2) throw error;
      retrying(attempt + 1);
      await pause(attempt === 0 ? 1000 : 3000, signal);
    }
  }
}

export async function discard(checkpoint?: Checkpoint) {
  if (!checkpoint) return;
  // The last part can still hold the server's write lock after a cancelled fetch.
  try {
    await post({ action: "abort", uploadId: checkpoint.uploadId }, AbortSignal.timeout(20000), () => {});
  } catch {
    // Abandoned uploads expire on the server and cannot create messages.
  }
}

export async function upload<T>(
  draft: Draft,
  file: File,
  checkpoints: Map<string, Checkpoint>,
  signal: AbortSignal,
  report: (progress: Progress) => void,
): Promise<{ message: T }> {
  if (file.size < 1 || file.size > MAX_FILE_BYTES) throw Error("Выберите непустой файл до 4 ГиБ.");
  const id = draft.requestId;
  let sent = checkpoints.get(id)?.sent ?? 0;
  let stage: Progress["stage"] = "starting";
  const progress = (retry = 0) => report({ stage, sent, retry });
  progress();
  try {
    const started = await post<{ message: T } | { uploadId: string; partSize: number }>(
      { action: "start", ...draft, name: file.name, size: file.size }, signal, progress,
    );
    if ("message" in started) {
      checkpoints.delete(id);
      return started;
    }
    const { uploadId, partSize } = started;
    if (!uploadId || partSize !== PART_BYTES) throw Error("Обновите страницу для передачи файлов.");
    // Resume only if the server still has this exact session for the same draft.
    if (checkpoints.get(id)?.uploadId !== uploadId) sent = 0;
    checkpoints.set(id, { uploadId, sent });
    signal.throwIfAborted();
    stage = "sending";
    while (sent < file.size) {
      progress();
      const part = sent / partSize + 1;
      const end = Math.min(file.size, sent + partSize);
      const query = "?" + new URLSearchParams({ uploadId, part: String(part) });
      const result = await post<{ ok: boolean }>(file.slice(sent, end), signal, progress, query);
      if (!result.ok) throw Error("Сервер не подтвердил получение части файла.");
      sent = end;
      checkpoints.set(id, { uploadId, sent });
    }
    signal.throwIfAborted();
    // Once complete has been requested the message may already be visible.
    stage = "finishing";
    progress();
    const done = await post<{ message: T }>({ action: "complete", uploadId }, signal, progress);
    if (!done.message) throw Error("Не удалось подтвердить отправку.");
    checkpoints.delete(id);
    return done;
  } catch (error) {
    if (signal.aborted && stage !== "finishing") {
      void discard(checkpoints.get(id));
      checkpoints.delete(id);
    } else if (error instanceof TransferError && [404, 410].includes(error.status)) {
      // Re-send every part if the server no longer recognises the checkpoint.
      checkpoints.delete(id);
    }
    throw error;
  }
}
