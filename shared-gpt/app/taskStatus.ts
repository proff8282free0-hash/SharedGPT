import type { ChatMessage } from "./MessageEditor";
import { personalTask } from "../lib/taskMarker.ts";

const states = ["delivered", "accepted", "running", "completed", "failed", "replied"] as const;
export type TaskState = "sent" | typeof states[number];
export type TimelineMessage = ChatMessage & { taskState?: TaskState };

export function knownState(value: unknown): value is typeof states[number] {
  return states.some(state => value === state);
}

export function messageTask(message: ChatMessage) {
  return personalTask(message.senderId, message.recipientId, message.revision, message.text);
}

// Task states belong to the exact page returned by history. Keep server
// messages unchanged, including their revision and the edit/delete cursor.
export function withTaskStates(messages: ChatMessage[], states: Record<string, string>): TimelineMessage[] {
  return messages.map(message => {
    if (!messageTask(message)) return message;
    if (!Object.hasOwn(states, message.id)) return { ...message, taskState: "sent" };
    const state = states[message.id];
    return knownState(state) ? { ...message, taskState: state } : message;
  });
}

// A message in an off-screen page or behind a dialog has not been presented.
// The check is intentionally conservative and does not imply the person read it.
export function onScreen(body: HTMLElement) {
  if (!body.isConnected || document.visibilityState !== "visible" || !document.hasFocus() ||
      document.querySelector("dialog[open]")) return false;
  const viewport = body.closest(".timeline")?.getBoundingClientRect();
  if (!viewport) return false;
  const rect = body.getBoundingClientRect();
  const top = Math.max(0, viewport.top, rect.top), bottom = Math.min(innerHeight, viewport.bottom, rect.bottom);
  const left = Math.max(0, viewport.left, rect.left), right = Math.min(innerWidth, viewport.right, rect.right);
  if (bottom - top < 14 || right - left < 6) return false;
  return body.contains(document.elementFromPoint((left + right) / 2, (top + bottom) / 2));
}

export function watchPresentation(body: HTMLElement, confirm: (signal: AbortSignal) => Promise<void>) {
  if (typeof IntersectionObserver !== "function") return;
  const controller = new AbortController();
  const { signal } = controller;
  let intersects = false, started = false, frame = 0, retry = 0;
  function schedule() {
    if (frame || !intersects || started || signal.aborted) return;
    frame = requestAnimationFrame(() => {
      frame = 0;
      if (!intersects || signal.aborted || !onScreen(body)) return;
      started = true;
      void confirm(signal).catch(() => {
        if (signal.aborted) return;
        retry = window.setTimeout(() => { started = false; schedule(); }, 15000);
      });
    });
  }
  const observer = new IntersectionObserver(entries => {
    intersects = entries[entries.length - 1].isIntersecting;
    schedule();
  });
  observer.observe(body);
  document.addEventListener("visibilitychange", schedule, { signal });
  document.addEventListener("close", schedule, { signal, capture: true });
  body.closest(".timeline")?.addEventListener("scroll", schedule, { signal, passive: true });
  window.addEventListener("focus", schedule, { signal });
  window.addEventListener("resize", schedule, { signal });
  return () => {
    controller.abort();
    observer.disconnect();
    cancelAnimationFrame(frame);
    window.clearTimeout(retry);
  };
}

const inProgress = ["sent", "delivered", "accepted", "running"];
const waiting = [...inProgress, "failed", "completed"];
const pageSize = 50;

// Use the message following the newest visible old task as the exclusive
// cursor. Do not copy any contents, members, cursors or settings from this page.
export function olderTaskPage(rows: TimelineMessage[], timeline: HTMLElement, viewer: string) {
  const limit = rows.length - pageSize;
  if (limit <= 0 || !document.hasFocus() || document.visibilityState !== "visible") return;
  const labels = new Map<string, HTMLElement>();
  for (const label of timeline.querySelectorAll<HTMLElement>("[data-task-id]")) {
    const { taskId, state } = label.dataset;
    if (taskId && state && waiting.includes(state)) labels.set(taskId, label);
  }
  if (!labels.size) return;
  const visible = new Map<string, { row: TimelineMessage; label: HTMLElement; state: string }>();
  let end = limit;
  for (let i = limit - 1; i >= 0; i--) {
    const row = rows[i], label = labels.get(row.id);
    if (!label || !messageTask(row) || !row.taskState ||
        (row.senderId !== viewer && row.recipientId !== viewer) || !onScreen(label)) continue;
    if (!visible.size) end = i + 1;
    visible.set(row.id, { row, label, state: label.dataset.state! });
  }
  if (!visible.size) return;
  return {
    before: rows[end].id,
    changes(states: Record<string, string>) {
      const updates = new Map<TimelineMessage, TaskState>();
      for (const [id, { row, label, state }] of visible) {
        const next = states[id];
        if (!knownState(next) || next === state || label.dataset.state !== state || !onScreen(label)) continue;
        // A retry can leave failed; a reviewed reply can leave completed.
        if (state === "completed" && next !== "replied") continue;
        if (state === "failed" && next === "delivered") continue;
        if (inProgress.includes(next) && inProgress.indexOf(next) <= inProgress.indexOf(state)) continue;
        updates.set(row, next);
      }
      return updates;
    }
  };
}

export function applyOlderStates(rows: TimelineMessage[], updates: Map<TimelineMessage, TaskState>) {
  // Object identity protects statuses replaced by another read since the
  // request began. Only already loaded older rows can receive an update.
  return rows.map((row, i) => {
    const next = i < rows.length - pageSize ? updates.get(row) : undefined;
    return next ? { ...row, taskState: next } : row;
  });
}
