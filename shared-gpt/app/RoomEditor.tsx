"use client";

import { useState } from "react";
import { Check, Palette, Plus, ShieldCheck, Trash2, X } from "lucide-react";
import { useLanguage } from "./Language";
import { emojiLimit, extraEmojis, overrideRight, rights, standardEmojis, themes, type RoomChanges, type RoomSettings } from "./roomControls";

export function EmojiTray({ emojis, choose }: { emojis: string[]; choose: (emoji: string) => void }) {
  const { t } = useLanguage();
  function grid(items: string[]) {
    return <div className="emoji-grid">{items.map(emoji =>
      <button key={emoji} onClick={() => choose(emoji)}>{emoji}</button>
    )}</div>;
  }
  return <div className="stack">
    {emojis.length > 0 && <><b>{t("Эмодзи чата")}</b>{grid(emojis)}<b>{t("Стандартные")}</b></>}
    {grid(standardEmojis.filter(emoji => !emojis.includes(emoji)))}
  </div>;
}

type EditorProps = {
  settings: RoomSettings;
  members: { id: string; name: string }[];
  busy: boolean;
  save: (changes: RoomChanges) => void;
  remove: (version: number, confirmName: string) => void;
  close: () => void;
};

export function RoomEditor({ settings, members, busy, save, remove, close }: EditorProps) {
  const { t } = useLanguage();
  const [tab, setTab] = useState<"appearance" | "access" | "delete">("appearance");
  // A poll may report a newer version while this dialog is open. Never submit
  // an old draft under that newer version or delete a newly renamed room.
  const [original] = useState(settings);
  const [name, setName] = useState(original.name);
  const [theme, setTheme] = useState(original.theme);
  const [emojis, setEmojis] = useState(original.emojis);
  const [defaults, setDefaults] = useState(original.defaults);
  const [overrides, setOverrides] = useState(original.overrides ?? []);
  const [member, setMember] = useState("");
  const [input, setInput] = useState("");
  const [error, setError] = useState("");
  const [confirmation, setConfirmation] = useState("");
  if (!defaults || !settings.defaults) return null;
  if (settings.version !== original.version) return <div className="stack">
    <p role="alert">{t("Настройки изменились. Откройте их заново, чтобы увидеть последнюю версию.")}</p>
    <button className="soft" onClick={close} disabled={busy}>{t("Закрыть")}</button>
  </div>;

  const choice = overrides.find(entry => entry.userId === member)?.permissions;
  const memberLimit = !!member && !choice && overrides.length >= 200;
  const themeNames = {
    default: t("Светлая"), ocean: t("Океан"), forest: t("Лес"), sunset: t("Закат"), lavender: t("Лаванда")
  };
  const labels = {
    post: t("Писать всем в чате"), direct: t("Писать лично"),
    files: t("Отправлять файлы"), ai: t("Писать через ИИ и отправлять задания"),
    invite: t("Создавать код приглашения")
  };
  function add() {
    const next = extraEmojis(input, emojis);
    if (!next.emojis) { setError(next.error); return; }
    setEmojis(next.emojis);
    setInput("");
    setError("");
  }
  const changed = name.trim() !== original.name || theme !== original.theme || emojis !== original.emojis ||
    defaults !== original.defaults || overrides !== original.overrides;

  return <div className="room-editor stack">
    {tab === "delete" ? <>
      <p>{t("Чат и его переписка станут недоступны всем участникам. Отменить удаление нельзя.")}</p>
      <label>{t("Для подтверждения введите название чата")}<b className="confirm-name">{original.name}</b>
        <input autoComplete="off" disabled={busy} value={confirmation} onChange={event => setConfirmation(event.target.value)} />
      </label>
      <button className="primary danger" disabled={busy || confirmation !== original.name}
        onClick={() => remove(original.version, confirmation)}><Trash2/>{t("Удалить чат для всех")}</button>
      <button className="plain" disabled={busy} onClick={() => { setTab("appearance"); setConfirmation(""); }}>{t("Отменить")}</button>
    </> : <>
      <div className="room-tabs">
        <button aria-pressed={tab === "appearance"} onClick={() => setTab("appearance")} disabled={busy}><Palette/>{t("Оформление")}</button>
        <button aria-pressed={tab === "access"} onClick={() => setTab("access")} disabled={busy}><ShieldCheck/>{t("Права")}</button>
      </div>
      {tab === "appearance" ? <>
        <label>{t("Название чата")}<input value={name} onChange={event => setName(event.target.value)} maxLength={64} disabled={busy}/></label>
        <div>
          <b>{t("Общая тема")}</b>
          <div className="room-themes">{themes.map(option =>
            <button key={option} data-room-theme={option} aria-pressed={theme === option} disabled={busy} onClick={() => setTheme(option)}>
              <span>{theme === option && <Check/>}</span>{themeNames[option]}
            </button>
          )}</div>
        </div>
        <div>
          <div className="room-count"><b>{t("Эмодзи чата")}</b><small>{emojis.length} / {emojiLimit}</small></div>
          <small>{t("Дополните стандартный набор для всех участников.")}</small>
          {emojis.length > 0 && <div className="emoji-grid removable">{emojis.map(emoji =>
            <button key={emoji} aria-label={t("Убрать эмодзи ") + emoji} disabled={busy}
              onClick={() => { setEmojis(emojis.filter(item => item !== emoji)); setError(""); }}>{emoji}<X/></button>
          )}</div>}
          <div className="emoji-input">
            <input maxLength={512} aria-label={t("Новые эмодзи")} placeholder={t("Вставьте эмодзи…")} value={input} disabled={busy}
              onKeyDown={event => { if (event.key === "Enter" && !event.nativeEvent.isComposing) { event.preventDefault(); add(); } }}
              onChange={event => { setInput(event.target.value); setError(""); }}/>
            <button className="soft" onClick={add} disabled={busy || !input.trim()}><Plus/>{t("Добавить")}</button>
          </div>
          {error && <small className="room-denied" role="alert">{t(error)}</small>}
        </div>
      </> : <>
        <label>{t("Чьи права настроить")}
          <select className="room-members" value={member} disabled={busy} onChange={event => setMember(event.target.value)}>
            <option value="">{t("По умолчанию для всех")}</option>
            {members.map(person => <option key={person.id} value={person.id}>
              {person.name} · {person.id.slice(-5)}{overrides.some(entry => entry.userId === person.id) ? t(" · особые права") : ""}
            </option>)}
          </select>
        </label>
        <small>{member ? t("Личные настройки важнее общих. Чтобы вернуть общие права, выберите «Как у всех».") :
          t("Общие правила действуют для нынешних и новых участников. У владельца всегда есть все права.")}</small>
        {memberLimit && <small className="room-denied" role="status">{t("Особые права уже заданы для 200 участников. Сначала верните кому-нибудь общие права.")}</small>}
        <div className="room-rights">{rights.map(right => {
          const value = member ? choice?.[right] : defaults[right];
          return <label key={right}>{labels[right]}
            <select disabled={busy || memberLimit} value={value === undefined ? "" : value ? "allow" : "deny"} onChange={event => {
              const next = event.target.value;
              if (member) setOverrides(overrideRight(overrides, member, right, !next ? undefined : next === "allow"));
              else setDefaults({ ...defaults, [right]: next === "allow" });
            }}>
              {member && <option value="">{defaults[right] ? t("Как у всех (да)") : t("Как у всех (нет)")}</option>}
              <option value="allow">{t("Разрешить")}</option>
              <option value="deny">{t("Запретить")}</option>
            </select>
          </label>;
        })}</div>
        {choice && <button className="soft" disabled={busy} onClick={() => setOverrides(overrides.filter(entry => entry.userId !== member))}>
          {t("Вернуть общие права")}
        </button>}
      </>}
      {tab === "access" && (!name.trim() || !!input.trim()) && <small role="status">{t("Проверьте название и добавьте введённые эмодзи во вкладке «Оформление».")}</small>}
      <button className="primary" disabled={busy || !changed || !name.trim() || !!input.trim()} onClick={() =>
        save({ version: original.version, name: name.trim(), theme, emojis, defaults, overrides })}>
        <Check/>{t("Сохранить изменения")}
      </button>
      <button className="plain danger-link" disabled={busy} onClick={() => setTab("delete")}><Trash2/>{t("Удалить чат")}</button>
    </>}
  </div>;
}
