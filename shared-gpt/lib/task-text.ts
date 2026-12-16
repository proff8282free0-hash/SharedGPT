// The WebMCP confirmation and the hosted tools must agree on the exact message.
// Call only when taskEngine was explicitly supplied. Legacy text is sent unchanged.
export const taskError = "Для задания укажите Codex или Classic, одного получателя и UUID v4. Нужен текст без маркеров и вложений, до 12 000 символов вместе с заголовком.";

export function taskText(args: Record<string, unknown>): string | undefined {
  const { taskEngine, text, recipientId, requestId } = args;
  if ((taskEngine !== "Codex" && taskEngine !== "Classic") ||
      typeof recipientId !== "string" || !recipientId || recipientId.length > 256 || recipientId === "@all" ||
      recipientId.trim() !== recipientId || /[\x00-\x20\x7f]/.test(recipientId) ||
      typeof requestId !== "string" || !/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(requestId) ||
      "file" in args || "fileId" in args || typeof text !== "string" || !text.trim() ||
      /\[SharedGPT:|[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069\ud800-\udfff]/iu.test(text))
    return undefined;
  const message = "[SharedGPT:" + taskEngine + "]\n" + text;
  return message.length <= 12000 ? message : undefined;
}
