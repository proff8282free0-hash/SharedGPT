"use client";

import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { Languages } from "lucide-react";
import { browserLocale, translate, type Locale } from "./labels";

type Preference = Locale | "auto";
const storageKey = "shared-gpt.language";
const Language = createContext<{
  locale: Locale;
  preference: Preference;
  select: (next: Preference) => void;
}>({ locale: "en", preference: "auto", select: () => {} });

export function LanguageProvider({ initial, children }: { initial: Locale; children: ReactNode }) {
  const [system, setSystem] = useState(initial);
  const [preference, setPreference] = useState<Preference>("auto");
  const locale = preference === "auto" ? system : preference;
  function select(next: Preference) {
    setPreference(next);
    try {
      if (next === "auto") localStorage.removeItem(storageKey);
      else localStorage.setItem(storageKey, next);
    } catch { /* Continue in this tab when storage is disabled. */ }
  }
  useEffect(() => {
    function detect() { setSystem(browserLocale(navigator.language)); }
    function readPreference() {
      try {
        const saved = localStorage.getItem(storageKey);
        setPreference(saved === "en" || saved === "ru" ? saved : "auto");
      } catch { /* Fall back to the browser language. */ }
    }
    function sync(e: StorageEvent) { if (e.key === storageKey || e.key === null) readPreference(); }
    detect(); readPreference();
    window.addEventListener("languagechange", detect);
    window.addEventListener("storage", sync);
    return () => {
      window.removeEventListener("languagechange", detect);
      window.removeEventListener("storage", sync);
    };
  }, []);
  useEffect(() => {
    document.documentElement.lang = locale;
    document.title = translate(locale, "Общий чат GPT");
    const description = document.querySelector('meta[name="description"]');
    description?.setAttribute("content", translate(locale, "Переписка, файлы и решения в чатах по приглашению. Вход через ChatGPT."));
  }, [locale]);
  return <Language.Provider value={{ locale, preference, select }}>{children}</Language.Provider>;
}

export function useLanguage() {
  const { locale } = useContext(Language);
  const t = (label: string) => translate(locale, label);
  const format = locale === "ru" ? "ru-RU" : "en-US";
  const size = (n: number) => n < 1024 ? n + t(" Б") : n < 1048576 ? Math.ceil(n / 1024) + t(" КиБ") :
    n < 1073741824 ? (n / 1048576).toLocaleString(format, { maximumFractionDigits: 1 }) + t(" МиБ") :
    (n / 1073741824).toLocaleString(format, { maximumFractionDigits: 2 }) + t(" ГиБ");
  const day = (ms: number) => new Date(ms).toLocaleDateString(format, {day: "numeric", month: "long", year: "numeric"});
  return { locale, t, format, size, day };
}

export function LanguagePicker() {
  const { locale, preference, select } = useContext(Language);
  const label = translate(locale, "Язык");
  return <label className="lang-picker" title={label}>
    <Languages aria-hidden="true"/>
    <select aria-label={label} value={preference} onChange={e => select(e.target.value as Preference)}>
      <option value="auto">{translate(locale, "Как в браузере")}</option>
      <option value="ru" lang="ru">Русский</option>
      <option value="en" lang="en">English</option>
    </select>
  </label>;
}
