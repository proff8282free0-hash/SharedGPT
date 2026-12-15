export type PictureFile = { id: string; name: string; size: number };
export const imageLimit = 32 * 1024 * 1024;
const fileId = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;

export function eligiblePng(file: PictureFile) {
  return fileId.test(file.id) && file.name.length <= 180 && /\.png$/i.test(file.name) &&
    !/[<>:"/\\|?*\p{Cc}\u202a-\u202e\u2066-\u2069]/u.test(file.name) &&
    Number.isSafeInteger(file.size) && file.size >= 57 && file.size <= imageLimit;
}

// The API still checks current membership and message visibility on every GET.
export function visibleTo(viewer: string, sender: string, recipient: string | null) {
  return !!viewer && (recipient === null || sender === viewer || recipient === viewer);
}

function check(condition: unknown): asserts condition {
  if (!condition) throw Error("PNG");
}

const crcTable = Uint32Array.from({ length: 256 }, (_, value) => {
  for (let i = 0; i < 8; i++) value = (value >>> 1) ^ (value & 1 ? 0xedb88320 : 0);
  return value;
});
function crc(bytes: Uint8Array, start: number, end: number) {
  let result = 0xffffffff;
  for (let i = start; i < end; i++) result = crcTable[(result ^ bytes[i]) & 255] ^ (result >>> 8);
  return (result ^ 0xffffffff) >>> 0;
}

// Reassemble a static PNG before passing any bytes to a browser decoder.
// Keep only pixels, palette and transparency. No animation, external metadata,
// compressed text or embedded color profiles reach the decoder.
export function staticPng(bytes: Uint8Array<ArrayBuffer>) {
  check(bytes.length >= 57 && bytes.length <= imageLimit);
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  check(view.getUint32(0) === 0x89504e47 && view.getUint32(4) === 0x0d0a1a0a);
  const parts: BlobPart[] = [bytes.subarray(0, 8)];
  let width = 0, height = 0, color = 0, depth = 0, palette = 0;
  let transparency = false, chunks = 0, dataLength = 0, dataStarted = false, dataEnded = false;
  for (let pos = 8; pos + 12 <= bytes.length; ) {
    check(++chunks <= 8192);
    const length = view.getUint32(pos), start = pos + 8, end = start + length;
    check(end + 4 <= bytes.length && crc(bytes, pos + 4, end) === view.getUint32(end));
    const type = String.fromCharCode(...bytes.subarray(pos + 4, start));
    check(/^[A-Za-z]{2}[A-Z][A-Za-z]$/.test(type));
    check(chunks === 1 ? type === "IHDR" : type !== "IHDR");
    if (dataStarted && type !== "IDAT") dataEnded = true;
    const chunk = bytes.subarray(pos, end + 4);
    pos = end + 4;
    switch (type) {
      case "IHDR":
        check(length === 13);
        width = view.getUint32(start);
        height = view.getUint32(start + 4);
        check(width && height && width <= 16384 && height <= 16384 && width * height <= 24_000_000);
        depth = bytes[start + 8];
        color = bytes[start + 9];
        check([0, 2, 3, 4, 6].includes(color));
        check(depth === 8 || ((color === 0 || color === 3) && [1, 2, 4].includes(depth)) ||
          (color !== 3 && depth === 16));
        check(bytes[start + 10] === 0 && bytes[start + 11] === 0 && bytes[start + 12] <= 1);
        break;
      case "PLTE":
        check(!palette && !dataStarted && !transparency && color !== 0 && color !== 4 &&
          length > 0 && length <= 768 && length % 3 === 0);
        palette = length / 3;
        check(color !== 3 || palette <= 2 ** depth);
        break;
      case "tRNS":
        check(!transparency && !dataStarted &&
          ((color === 0 && length === 2) || (color === 2 && length === 6) ||
           (color === 3 && length > 0 && length <= palette)));
        transparency = true;
        break;
      case "IDAT":
        check(!dataEnded && (color !== 3 || palette));
        dataStarted = true;
        dataLength += length;
        break;
      case "IEND":
        check(length === 0 && pos === bytes.length && dataLength);
        parts.push(chunk);
        return { width, height, blob: new Blob(parts, { type: "image/png" }) };
      default:
        check(/^[a-z]/.test(type) && !["acTL", "fcTL", "fdAT"].includes(type));
        continue;
    }
    parts.push(chunk);
  }
  throw Error("PNG");
}

export class ImageSessionExpired extends Error {}

export async function fetchPng(file: PictureFile, viewer: string, signal: AbortSignal) {
  check(eligiblePng(file) && viewer);
  signal.throwIfAborted();
  const response = await fetch("/api/files?fileId=" + encodeURIComponent(file.id), {
    signal, mode: "same-origin", credentials: "same-origin", redirect: "error", cache: "no-store",
    headers: { "X-SharedGPT-Viewer": encodeURIComponent(viewer) }
  });
  const reader = response.body?.getReader();
  try {
    if (response.status === 401) throw new ImageSessionExpired();
    const declared = response.headers.get("content-length");
    check(reader && !response.redirected && response.status === 200 &&
      response.headers.get("content-type")?.split(";")[0].trim().toLowerCase() === "application/octet-stream" &&
      (declared === null || declared === String(file.size)));
    const bytes = new Uint8Array(file.size);
    let offset = 0;
    while (true) {
      signal.throwIfAborted();
      const chunk = await reader.read();
      if (chunk.done) break;
      check(offset + chunk.value.length <= bytes.length);
      bytes.set(chunk.value, offset);
      offset += chunk.value.length;
    }
    signal.throwIfAborted();
    check(offset === file.size);
    return staticPng(bytes);
  } finally {
    await reader?.cancel().catch(() => {});
  }
}

// Keep at most one large automatic decode in flight. A queued item cannot
// start a request after it leaves the viewport, the room or the account.
let pending = Promise.resolve();
export function queuePreview(signal: AbortSignal, work: () => Promise<void>) {
  const next = pending.then(() => { if (!signal.aborted) return work(); });
  pending = next.catch(() => {});
  return next;
}
