"use client";

import { useState } from "react";
import { Check, FileText, Trash2 } from "lucide-react";
import { useLanguage } from "./Language";
import { messageLimit, type RoomSettings } from "./roomControls";

export type ChatMessage = {
  id: string;
  senderId: string;
  recipientId: string | null;
  text: string;
  createdAt: number;
  file: { id: string; name: string; size: number } | null;
  source: "chat" | "ai";
  revision: number;
  editedAt: number | null;
};

const taskMarker = /\[SharedGPT:/i;

export function editable(message: ChatMessage, settings?: RoomSettings) {
  if (taskMarker.test(message.text)) return false;
  const rights = settings?.permissions;
  if (!rights) return true;
  return (message.recipientId ? rights.direct : rights.post) &&
    (!message.file || rights.files) && (message.source !== "ai" || rights.ai);
}

type Props = {
  message: ChatMessage;
  settings?: RoomSettings;
  removing: boolean;
  busy: boolean;
  close: () => void;
  save: (revision: number, text?: string) => void;
};

export function MessageEditor({ message, settings, removing, busy, close, save }: Props) {
  const { t } = useLanguage();
  const [revision] = useState(message.revision);
  const [text, setText] = useState(message.text);
  const cancel = <button className="plain" disabled={busy} onClick={close}>{t("Отменить")}</button>;
  if (revision !== message.revision || (!removing && !editable(message, settings))) {
    return <div className="stack">
      <p role="alert">{revision !== message.revision ? t("Сообщение изменилось. Обновите переписку.") : t("Владелец чата ограничил это действие.")}</p>
      {cancel}
    </div>;
  }
  const invalid = taskMarker.test(text);
  return <div className="stack message-edit">
    {message.file && <div className="message-file"><FileText/><span className="truncate">{message.file.name}</span></div>}
    {removing ? <>
      {message.text && <div className="message-excerpt">{message.text}</div>}
      <p>{t("Сообщение исчезнет из переписки у всех, кто его видел. Отменить удаление нельзя.")}</p>
      {message.file && <small>{t("Ранее скачанные и пересланные копии файла останутся у получателей.")}</small>}
      {taskMarker.test(message.text) && <small>{t("Удаление сообщения не отменяет уже принятое задание.")}</small>}
      <div className="row">{cancel}
        <button className="primary danger" disabled={busy} onClick={() => save(revision)}><Trash2/>{t("Удалить")}</button>
      </div>
    </> : <>
      <label>{message.file ? t("Подпись к файлу") : t("Текст сообщения")}
        <textarea rows={5} value={text} disabled={busy} maxLength={messageLimit} onChange={event => setText(event.target.value)}/>
      </label>
      {invalid && <small role="alert" className="room-denied">{t("Нельзя редактировать задания или превращать в них сообщения.")}</small>}
      <div className="row">{cancel}
        <button className="primary" disabled={busy || invalid || text === message.text || (!message.file && !text.trim())}
          onClick={() => save(revision, text)}><Check/>{t("Сохранить")}</button>
      </div>
    </>}
  </div>;
}
