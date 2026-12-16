import { z } from "zod";
import { ApiError, execute, type Person } from "./chat";
import { assistantDownload, transferFile } from "./files";
import { taskError, taskText } from "./task-text";

const identifier = z.string().min(1).max(512).refine(value => value.trim() === value);
const attachment = z.object({
  name: z.string().min(1),
  data: z.string().min(1).max(6990508).optional(),
  text: z.string().min(1).max(30000).optional(),
}).strict().refine(value => (value.text === undefined) !== (value.data === undefined));
const delivery = z.object({
  roomId: identifier,
  recipientId: identifier,
  text: z.string().max(12000),
  requestId: z.string().uuid(),
});
const send = delivery.extend({
  taskEngine: z.enum(["Codex", "Classic"]).optional(),
  file: attachment.optional(),
  fileId: identifier.optional(),
}).strict().refine(value => !value.file || !value.fileId);
const part = z.number().int().min(1).max(820);
const download = z.object({
  fileId: identifier, part: part.optional(), metadataOnly: z.boolean().optional(),
}).strict().refine(value => !(value.part && value.metadataOnly));
// Expose one portable, flat schema to clients, then enforce exactly the
// fields belonging to the current step. Later steps cannot change delivery.
const transfer = z.discriminatedUnion("action", [
  delivery.extend({
    action: z.literal("start"),
    name: z.string().min(1).max(180),
    size: z.number().int().min(1).max(4294967296),
  }).strict(),
  z.object({
    action: z.literal("part"), uploadId: identifier, part,
    data: z.string().min(1).max(6990508),
  }).strict(),
  z.object({ action: z.literal("complete"), uploadId: identifier }).strict(),
  z.object({ action: z.literal("abort"), uploadId: identifier }).strict(),
]);

function utf8ToBase64(text: string) {
  const bytes = new TextEncoder().encode(text);
  let binary = "";
  for (let i = 0; i < bytes.length; i += 8192) {
    binary += String.fromCharCode(...bytes.subarray(i, i + 8192));
  }
  return btoa(binary);
}

// Keep this allowlist independent of browser actions. Never accept arbitrary
// actions, account credentials or caller-selected identity from the model.
async function runTool(me: Person, name: string, args: unknown) {
  const run = (input: Record<string, unknown>) => execute(me, input, "ai");
  switch (name) {
    case "list_chats": {
      z.object({}).strict().parse(args);
      return success(await run({ action: "home" }));
    }
    case "list_members": {
      const { roomId } = z.object({ roomId: identifier }).strict().parse(args);
      return success(await run({ action: "members", roomId }));
    }
    case "read_messages": {
      const query = z.object({ roomId: identifier, before: identifier.optional() }).strict().parse(args);
      const history = await run({ action: "history", ...query });
      if (!("messages" in history)) return failure("История недоступна.");
      return success({ messages: history.messages, more: history.more });
    }
    case "download_file": {
      const { fileId, part, metadataOnly } = download.parse(args);
      return success(await assistantDownload(me, fileId, part, metadataOnly));
    }
    case "send_message": {
      const parsed = send.parse(args);
      const { roomId, recipientId, file, fileId, requestId } = parsed;
      const text = Object.hasOwn(parsed, "taskEngine") ? taskText(parsed) : parsed.text;
      if (text === undefined) return failure(taskError);
      const result = await run({
        action: "send", roomId, text, requestId,
        recipientId: recipientId === "@all" ? null : recipientId,
        ...(fileId ? { fileId } : { file: file ? { name: file.name, data: file.data ?? utf8ToBase64(file.text!) } : null }),
      });
      return success(result);
    }
    case "transfer_file":
      return success(await transferFile(me, transfer.parse(args)));
    default:
      return failure("Такой инструмент недоступен.");
  }
}

function success(value: unknown) {
  return { content: [{ type: "text", text: JSON.stringify(value) }] };
}

function failure(text: string) {
  return { isError: true, content: [{ type: "text", text }] };
}

export async function callTool(me: Person | null, name: string, args: unknown) {
  if (!me) return failure("Войдите в ChatGPT и подключите «Общий чат GPT».");
  try {
    return await runTool(me, name, args);
  } catch (e) {
    if (e instanceof ApiError) return failure(e.message);
    if (e instanceof z.ZodError) {
      if (name === "transfer_file")
        return failure("Проверьте действие и его параметры. Для start укажите roomId, recipientId, text, requestId, name и size до 4 ГиБ. Для part нужны uploadId, part и data. Для complete и abort нужен только uploadId.");
      if (name === "download_file")
        return failure("Укажите fileId. Для чтения части используйте part от 1 до 820, для просмотра сведений без скачивания — metadataOnly.");
      if (name === "send_message" && args && typeof args === "object" && Object.hasOwn(args, "taskEngine"))
        return failure(taskError);
      if (name === "send_message")
        return failure("Для отправки нужны roomId, recipientId, text и UUID запроса. Для пересылки укажите fileId, для нового вложения — file с именем и ровно одним из полей data или text.");
      return failure("Проверьте параметры инструмента и используйте точные идентификаторы.");
    }
    return failure("Не удалось выполнить запрос. При повторной отправке сохраните исходный requestId.");
  }
}
