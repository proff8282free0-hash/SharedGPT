import type {Metadata} from "next";
import {headers} from "next/headers";
import {browserLocale, translate} from "./labels";
import {LanguageProvider} from "./Language";
import "./globals.css";

export async function generateMetadata(): Promise<Metadata> {
  const locale = browserLocale((await headers()).get("accept-language"));
  return {
  title:translate(locale, "Общий чат GPT"),
  description:translate(locale, "Переписка, файлы и решения в чатах по приглашению. Вход через ChatGPT."),
  icons:{icon:"/favicon.svg"},
  referrer:"no-referrer"
  };
}
export default async function Layout({children}:{children:React.ReactNode}) {
  const initial = browserLocale((await headers()).get("accept-language"));
  return <html lang={initial}><body><LanguageProvider initial={initial}>{children}</LanguageProvider></body></html>
}
