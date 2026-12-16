"use client";

import { useEffect, useRef, useState } from "react";
import { Check, CheckCheck, CircleCheck, CircleAlert, ClipboardCheck, Clock, Reply } from "lucide-react";
import { useLanguage } from "./Language";
import { knownState, watchPresentation, type TaskState } from "./taskStatus";
import type { TaskEngine } from "../lib/taskMarker";

type Props = {
  viewer: string;
  roomId: string;
  messageId: string;
  model: TaskEngine;
  body: string;
  state?: TaskState;
  confirm: boolean;
  delivered: (roomId: string, messageId: string, viewer: string, signal: AbortSignal) => Promise<{ status: string }>;
  expire: () => void;
};

export function TaskProgress({ viewer, roomId, messageId, model, body, state, confirm, delivered, expire }: Props) {
  const { t } = useLanguage();
  const content = useRef<HTMLDivElement>(null);
  const [receipt, setReceipt] = useState<TaskState>();
  useEffect(() => {
    // A missing taskStates property on an older server never enables a write.
    if (!confirm || state !== "sent" || receipt || !content.current) return;
    return watchPresentation(content.current, async signal => {
      try {
        const { status } = await delivered(roomId, messageId, viewer, signal);
        if (!signal.aborted && knownState(status)) setReceipt(status);
      } catch (error) {
        if (signal.aborted) return;
        if (error instanceof Error && "status" in error && typeof error.status === "number") {
          if (error.status === 401) expire();
          if (error.status >= 400 && error.status < 500 && error.status !== 429) return;
        }
        throw error;
      }
    });
  }, [confirm, state, receipt, delivered, expire, viewer, roomId, messageId]);

  const current = state && state !== "sent" ? state : receipt ?? "sent";
  const labels = {
    sent: t("Отправлено"), delivered: t("Доставлено"), accepted: t("Принято"),
    running: t("Выполняется"), completed: t("Выполнено"), replied: t("Ответ отправлен"), failed: t("Ошибка")
  };
  const Icon = {
    sent: Check, delivered: CheckCheck, accepted: ClipboardCheck, running: Clock,
    completed: CircleCheck, replied: Reply, failed: CircleAlert
  }[current];
  return <>
    <div ref={content} className="body">{body}</div>
    <div className="task-progress" data-stage={current} role="status"
      aria-label={model === "Classic" ? t("Статус задания Classic") : t("Статус задания Codex")}>
      <span data-task-id={messageId} data-state={current}><Icon aria-hidden="true"/>{labels[current]}</span>
      {current === "delivered" && <small>{t("Задание получено приложением адресата. Прочтение не подтверждено.")}</small>}
      {current === "completed" && <small>{t("Ответ остался на компьютере получателя.")}</small>}
    </div>
  </>;
}
