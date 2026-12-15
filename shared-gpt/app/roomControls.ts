export const themes = ["default", "ocean", "forest", "sunset", "lavender"] as const;
export const rights = ["post", "direct", "files", "ai", "invite"] as const;
export type Right = typeof rights[number];
type Permissions = Record<Right, boolean>;
type Override = { userId: string; permissions: Partial<Permissions> };
export type RoomSettings = {
  name: string;
  theme: typeof themes[number];
  emojis: string[];
  version: number;
  permissions: Permissions;
  defaults?: Permissions;
  overrides?: Override[];
};
export type RoomChanges = Omit<RoomSettings, "permissions">;

export function overrideRight(list: Override[], userId: string, right: Right, value: boolean | undefined) {
  const permissions = { ...list.find(entry => entry.userId === userId)?.permissions };
  if (value === undefined) delete permissions[right];
  else permissions[right] = value;
  const next = list.filter(entry => entry.userId !== userId);
  if (Object.keys(permissions).length) next.push({ userId, permissions });
  return next;
}

export const standardEmojis = [
  "😀", "😂", "😊", "😉", "🥰", "😎", "🤔", "😅", "🤝", "👍", "👏", "🙏",
  "❤️", "💡", "🚀", "🎉", "🔥", "⭐", "✅", "👀", "💯", "✨", "🙌", "💪"
];
export const emojiLimit = 24;

// Keep family, flag and skin tone sequences intact. Older browsers can still
// add a single emoji or a space-separated list. The API validates every entry.
export function extraEmojis(raw: string, current: string[]) {
  const incoming = typeof Intl.Segmenter === "function"
    ? Array.from(new Intl.Segmenter(undefined, { granularity: "grapheme" }).segment(raw), part => part.segment.trim())
    : raw.trim().split(/\s+/);
  const items = [...new Set(incoming.filter(Boolean))];
  const single = /^\p{Extended_Pictographic}\uFE0F?$/u;
  let group: RegExp | undefined;
  try { group = new RegExp("^\\p{RGI_Emoji}$", "v"); } catch { /* Older engines rely on server validation. */ }
  if (!items.length || items.some(item => item.length > 40 || (!single.test(item) && group && !group.test(item)))) {
    return { error: "Введите эмодзи без текста." } as const;
  }
  const additions = items.filter(item => !current.includes(item) && !standardEmojis.includes(item));
  if (!additions.length) return { error: "Эти эмодзи уже есть в чате." } as const;
  if (current.length + additions.length > emojiLimit) return { error: "В чате может быть до 24 дополнительных эмодзи." } as const;
  return { emojis: [...current, ...additions] };
}

export const messageLimit = 12000;
export const taskModels = ["Codex", "Classic", "Help"] as const;
export const helpFormat = "Для заявки на помощь укажите [SharedGPT:Help] на первой строке и опишите проблему ниже. Файлы не допускаются.";
export function taskHeader(model: string) {
  return model ? "[SharedGPT:" + model + "]\n" : "";
}
export function splitTask(text: string) {
  const help = /^\[SharedGPT:Help\]\r?\n/.exec(text);
  if (help) return { model: "Help", body: text.slice(help[0].length) };
  const prefix = /^\s*\[SharedGPT:(Codex|Classic)\]\r?\n/i.exec(text);
  const model = taskModels.find(name => name.toLowerCase() === prefix?.[1].toLowerCase()) ?? "";
  return { model, body: text.slice(prefix?.[0].length ?? 0) };
}

const taskFileHint = "Для задания подойдёт текстовый файл TXT, MD, JSON или CSV в UTF-8 до 32 КиБ.";
const hiddenControl = /[\u202A-\u202E\u2066-\u2069]/u;
function unsupportedText(value: string) {
  return hiddenControl.test(value) || Array.from(value).some(char => {
    const n = char.charCodeAt(0);
    return (n < 32 && !"\t\n\r".includes(char)) || (n >= 127 && n < 160);
  });
}
function supportsTaskFile(file: File) {
  return file.size > 0 && file.size <= 32 * 1024 && file.name.length <= 255 &&
    /\.(?:txt|md|json|csv)$/i.test(file.name) && !/[<>:"/\\|?*]/.test(file.name) && !unsupportedText(file.name);
}

export async function checkTaskFile(file: File) {
  // Applies only to tasks passed to the desktop AI, never ordinary transfers.
  if (!supportsTaskFile(file)) throw Error(taskFileHint);
  try {
    const content = new TextDecoder("utf-8", { fatal: true }).decode(await file.arrayBuffer());
    if (!unsupportedText(content)) return;
  } catch { /* Report the supported format without displaying the file content. */ }
  throw Error(taskFileHint);
}

export function sendRestriction(settings: RoomSettings, to: string, text: string, file?: File) {
  const { post, direct, files, ai } = settings.permissions;
  const task = /^\s*\[SharedGPT:(?:Codex|Classic|Help)\]/i.test(text);
  if (task && !to) return "Для задания ИИ выберите одного получателя.";
  if (!to && !post) return direct ? "В этот чат можно писать только лично. Выберите получателя." : "Владелец отключил для вас отправку сообщений.";
  if (to && !direct) return "Владелец отключил для вас личные сообщения.";
  if (file && !files) return "Владелец отключил для вас отправку файлов.";
  if (task && !ai) return "Владелец отключил для вас задания ИИ.";
  if (task) {
    const { model, body } = splitTask(text);
    if (/^\s*\[SharedGPT:Help\]/i.test(text)) {
      if (model !== "Help" || file || /[\ud800-\udfff]/u.test(body)) return helpFormat;
      if (!body.trim()) return "Опишите, какая помощь нужна.";
    }
    if (!model) return "Напишите задание с новой строки после метки ИИ.";
    if (!body.trim()) return "Опишите задание для ИИ.";
    if (unsupportedText(body)) return "В тексте есть недопустимые управляющие символы.";
    if (file && !supportsTaskFile(file)) return taskFileHint;
  }
  if (text.length > messageLimit) return "Сократите сообщение до 12 000 символов.";
  return "";
}
