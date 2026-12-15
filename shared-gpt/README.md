# SharedGPT web service

This is the server and browser interface for [SharedGPT](../README.md). See the [API contract](../contract.md) and [component map](../docs/Project.md). For normal use, open the [hosted chat](https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/). You do not need a personal server to join a room.

## Components

- [Chat UI](app/Chat.tsx), [language preference](app/Language.tsx), [English labels](app/labels.ts) and [WebMCP integration](app/SiteTools.tsx).
- [Room access and messages](lib/chat.ts), [files](lib/files.ts), [cloud tools](app/mcp/route.ts), [Classic relay](app/api/classic/route.ts) and [database migrations](drizzle).
- The web service depends on a trusted OpenAI Sites gateway for account identity, a D1 binding named `DB` and an R2 binding named `BUCKET`. Browser requests and desktop bearer sessions use different authorization flows.

## Configuration boundary

The public source snapshot replaces the private deployment manifest with [hosting.example.json](hosting.example.json). The Vite configuration expects `.openai/hosting.json`. In an authorized build environment the example is copied to that path and the placeholder is replaced with the environment's own project ID. The actual manifest and local state are ignored by Git.

The 1.4.1 build uses Node.js 22.19 or later and the committed npm lockfile. Local tests simulate gateway identity only on loopback. A local Worker must never be exposed as a public service. The production host is part of the origin checks in both the client and the server.

## Русский

В этом каталоге находятся веб-интерфейс и сервер SharedGPT. Для входа в комнату достаточно [сайта](https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site/) или [программы для Windows](https://github.com/proff8282free0-hash/SharedGPT/releases/latest). Участникам не нужно разворачивать свой сервер.

Вместо рабочего файла `.openai/hosting.json` опубликован [образец](hosting.example.json). В среде сборки с разрешённым доступом его копируют по ожидаемому пути и указывают идентификатор собственного проекта. Авторизация веб-версии опирается на доверенный шлюз OpenAI Sites. Локальные тестовые заголовки допустимы только на loopback.

[Условия просмотра · Source notice](../NOTICE.md)