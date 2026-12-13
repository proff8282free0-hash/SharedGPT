# SharedGPT 1.4 · Source map / Состав проекта

Looking for the app? [Get the Windows ZIP](https://github.com/proff8282free0-hash/SharedGPT/releases/latest) or [read the Wiki](https://github.com/proff8282free0-hash/SharedGPT/wiki).  
Программа доступна в [релизах](https://github.com/proff8282free0-hash/SharedGPT/releases/latest). [Инструкция для Windows](https://github.com/proff8282free0-hash/SharedGPT/wiki/Quick-start-RU).

## Where to look · Что где находится

| Directory | English | Русский |
| --- | --- | --- |
| [desktop](../desktop) | Windows x64 WPF client, local session, language preference, uploads and Classic panel | Программа Windows, сеанс, язык, передача файлов и панель Classic |
| [bridge](../bridge) | Local Codex MCP server, including Windows confirmation for local files | Локальный модуль Codex и подтверждение отправки с диска |
| [shared-gpt](../shared-gpt) | Web UI, authenticated routes, storage, MCP and WebMCP | Веб-приложение, проверка доступа, хранилище и инструменты ИИ |
| [classic](../classic) | Optional personal cloud relay, separate from the Windows panel | Необязательный личный облачный плагин для опытных пользователей |
| [tests](../tests) | Isolated local integration checks | Изолированные проверки на локальном сервере |
| [contract.md](../contract.md) | API objects, messages and transfer protocol | Структуры данных, сообщения и передача файлов |

## Trace a private transfer

1. [ClassicCommand.cs](../desktop/ClassicCommand.cs) resolves one other member. [ClassicMonitor.cs](../desktop/ClassicMonitor.cs) matches a preview to a new user turn. [ClassicSources.cs](../desktop/ClassicSources.cs) checks the selected card and Save As dialog.
2. [ClassicDelivery.cs](../desktop/ClassicDelivery.cs) looks up an explicitly named stored file. [Transfers.cs](../desktop/Transfers.cs) streams a local file in parts. [LocalSend.cs](../bridge/LocalSend.cs) handles the separate Codex confirmation path.
3. [Server routes](../shared-gpt/app/api) and [file logic](../shared-gpt/lib/files.ts) enforce access. A completed message gives the sender a receipt. A receipt does not indicate that the recipient opened the file.

## Проверка выпуска

Версия для Windows собрана с .NET 10 для win-x64. Для модуля Codex используется .NET Framework 4.8. [Клиент](../desktop/Connections.cs) сверяет SHA-256 модуля из того же комплекта. Контрольная сумма всего ZIP указана [отдельно](releases/SHA256SUMS.txt).

[Проверки Windows](../tests/windows.mjs) используют только loopback и тестовые учётные записи. Обычный набор охватывает API, передачу файлов, Classic, веб-инструменты, клиент и Codex. Полный сценарий проверяет передачу 4 ГиБ по 820 частям с побайтовой сверкой. Персональные сеансы, служебные базы и рабочий идентификатор развёртывания в репозиторий не входят.

## Scope of verification

The Windows 1.4 checks covered both languages, private transfers over 5 MiB, the 4 GiB size boundary, cancellation and recipient isolation. The installed Russian Classic client delivered a generated file to a test user in an isolated room. English commands were checked by automated tests. The full 4 GiB round trip ran on the 1.3 transfer backend, unchanged in 1.4.

[Source terms · Условия просмотра](../NOTICE.md)