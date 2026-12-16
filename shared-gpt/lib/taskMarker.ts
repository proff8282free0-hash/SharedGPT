export type TaskEngine = "Codex" | "Classic";

// Keep the composer usable with an empty body. Only a complete, unedited
// private task can receive a receipt or a reply on the server.
export function splitTaskMarker(text: string) {
  const marker = /^\[SharedGPT:(Codex|Classic)\]\r?\n/i.exec(text);
  if (!marker) return null;
  const model: TaskEngine = marker[1].toLowerCase() === "classic" ? "Classic" : "Codex";
  return { model, body: text.slice(marker[0].length) };
}

export function personalTask(sender: string, recipient: string | null, revision: number, text: string) {
  if (!recipient || sender === recipient || revision !== 0 || text.length > 12_000) return null;
  const task = splitTaskMarker(text);
  return task?.body.trim() ? task : null;
}
