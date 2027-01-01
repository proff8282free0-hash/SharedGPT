# SharedGPT 1.9.0 · Source map / Состав проекта

## 1.9.0 · Windows x64

При обрыве активной передачи повторяются запросы с исходными идентификаторами и теми же байтами. Код клиента находится в `desktop/TransferPipeline.cs` и `desktop/Transfers.cs`. Временная занятость сервера распознаётся по конкретному ответу 409. Изменённые данные, отсутствие прав и явная отмена не запускают новый цикл. В `bridge/Bridge.cs` и `bridge/LocalSend.cs` модуль Codex использует двоичный маршрут для частей файла. При потере подтверждения клиент повторяет завершение той же загрузки. У закрытого приложения автоматического продолжения нет.

`desktop/DownloadedFileIndex.cs` запоминает пути и контрольные суммы до 200 локальных копий для каждого аккаунта. Эти данные защищены Windows DPAPI. Открытие работает при сохранении на локальный диск по прямому пути без каталогов-ссылок. При сохранении программа вычисляет SHA-256 до переименования файла. `desktop/DownloadedFiles.cs` проверяет копию по запросу пользователя и открывает обычный документ или архив через Windows. Для программ и неизвестных типов доступен Проводник. Сценарии WPF включены в `desktop/Smoke.cs.txt`. В них запуск внешнего приложения заменён проверкой точной команды.

Version 1.9.0 uses bounded retries for active uploads. The desktop client and local Codex bridge keep the original transfer identifiers. Hosted MCP clients control their own request timeouts. Downloaded copies are local to the account and PC. Only a user click can open a verified document or reveal its location.

## Совместная работа с файлами · Collaborative file review

В «Связать ИИ» каждый владелец может добавить «Моя папка…» только для текущего задания. Код в `desktop/DuoPanel.cs` и `DuoSession.cs`. Снимки выбранных документов UTF-8 и их резервные копии обрабатывает `DuoFiles.cs`. При подключённой папке ответ собеседнику требует ручной проверки. Локальная правка, запрос инструмента и файлы не становятся полями протокола беседы. Личные данные могут попасть в пересказ, поэтому проверяйте текст. Отдельная операция .NET выполняет код доверенного проекта с правами владельца и может затронуть другие папки.

`DuoSuggestions.cs` parses the local model reply before owner review in `DuoFolderUi.cs`. `DuoTools.cs` limits diagnostics and search to approved file snapshots. `DuoMachineUi.cs` and `DuoMachine.cs` require a locally chosen .csproj and separate one-use approval for a fixed build or test. A model hint cannot select an executable, project or command. Tool summaries are opt-in. The peer receives the reviewed reply only. No desktop profile, new server route or persistent grant is needed.

## Задания ИИ · AI tasks

Список входящих и исходящих заданий открыт из «Задания ИИ». Код в `desktop/TaskInbox.cs`, правила состояний в `TaskStatus.cs`. Ответ, ожидающий личной отправки, действует в текущем окне и беседе. После сброса истории его можно открыть при повторной загрузке того же задания. Смена беседы или выход очищает местные черновики ответов. Серверный статус failed отображается как «Не завершено», поскольку сервер объединяет отмену и отказ в выполнении. Подтверждение доставки проверяется до очистки поля ввода.

The AI tasks inbox uses loaded conversation history. Loading earlier tasks rechecks matching drafts. Manual replies stay in memory only for the open conversation. The server reports both cancelled and failed tasks as failed. The UI displays Not completed. Closing a Duo invitation defers a decision, declining it sends a private stop. Uploads keep the request ID until the server confirms the message. The client treats a missing update file as unavailable.

Приглашения, совместная работа, паузы и подготовка ответа больше не ограничены по времени. Счётчик запросов учитывает каждую попытку. Оба участника должны использовать версию 1.9.0. «Остановить» прекращает сеанс, «Отозвать» прекращает обработку доверенных поручений. В ручном задании можно нажать Esc в SharedGPT до отправки ответа. Запущенный отдельно Classic может продолжить подготовку текста. После перезапуска требуется новое согласие.

Invitations, collaboration, pauses and reply generation have no time limit. Each model attempt counts toward the agreed budget of 2, 4 or 8 per participant. Up to five new tasks are allowed per grant. Stop ends a joint session. Revoke withdraws trust. For manual tasks, Stop or Esc in SharedGPT cancels waiting before delivery. Classic itself can keep generating. Consent is held only in memory.

Красная кнопка «Связать ИИ» использует личные сообщения Duo. Управление находится в `desktop/DuoSession.cs`, правила в `DuoProtocol.cs`, окна в `DuoPanel.cs` и `DuoNote.cs`. Для доверенных задач отдельного участника используются `AgentTrust.cs`, `TrustedPanel.cs` и `TrustedWork.cs`. Разрешение действует в открытой беседе для выбранного участника до пяти новых заданий, отзыва или выхода. Признак `ai` не различает приложения отправителя.

Команды `/check` и `/apply` принимаются в теле личной задачи Codex. Текст образца разбирает `TaskPlan.cs`. Доступ к файлам есть только у обработчика заранее выбранного локального плана в `LocalLayout.cs`. Подробный список остаётся у владельца. Сценарий `/setup` даёт инструкции. Выполненное вручную отмечает владелец в `SetupChecklist.cs`. Проверки находятся в `TrustChecks.cs`, `DuoChecks.cs` и `Smoke.cs.txt`. Для совместной работы обновите обе стороны до 1.9.0. Устаревший клиент может отправить команду и текст образца модели.

Both participants need 1.9.0 for trusted layout tasks. The sender account and chat determine the grant. An AI-origin flag cannot prove the sending application. Only an exact, previously approved local layout can move documents once. The sender can receive a summary. Setup instructions and reports require the device owner's participation.

## Стабильный выпуск · Stable release

Пофайловое обновление 1.9.0 рассчитано на установленные 1.7.2, 1.8.0, 1.8.1 и 1.8.2. Переносимые копии, включая Preview, обновляются через установщик или полный ZIP. Если модуль Codex занят, завершите работу и закройте Codex перед повтором обновления. Подпись манифеста обновления и подпись издателя Authenticode оформляются отдельно.

Installed 1.7.2, 1.8.0, 1.8.1 and 1.8.2 are patch baselines. Portable builds, including previews, use Setup or the full ZIP. Finish Codex work and close Codex if its module is busy. Manifest signatures are separate from Windows publisher signatures.

Looking for the app? [Get the Windows installer or ZIP](https://github.com/proff8282free0-hash/SharedGPT/releases/latest) or [read the Wiki](https://github.com/proff8282free0-hash/SharedGPT/wiki).

Программа доступна в [релизах](https://github.com/proff8282free0-hash/SharedGPT/releases/latest). [Инструкция для Windows](https://github.com/proff8282free0-hash/SharedGPT/wiki/Quick-start-RU).

## Where to look · Что где находится

| Directory | English | Русский |
| --- | --- | --- |
| [desktop](../desktop) | Windows x64 WPF client, local session, language preference, uploads and Classic panel | Программа Windows, сеанс, язык, передача файлов и панель Classic |
| [installer](../installer) | Per-user setup and [release signing instructions](../installer/Releasing.md) | Установщик и [подготовка обновления](../installer/Releasing.md) |
| [bridge](../bridge) | Local Codex MCP server, including Windows confirmation for local files | Локальный модуль Codex и подтверждение отправки с диска |
| [shared-gpt](../shared-gpt) | Web UI, authenticated routes, storage, MCP and WebMCP | Веб-приложение, проверка доступа, хранилище и инструменты ИИ |
| [classic](../classic) | Optional personal cloud relay, separate from the Windows panel | Необязательный личный облачный плагин для опытных пользователей |
| [tests](../tests) | Isolated local integration checks | Изолированные проверки на локальном сервере |
| [contract.md](../contract.md) | API objects, messages and transfer protocol | Структуры данных, сообщения и передача файлов |
| [AI-tasks.md](AI-tasks.md) | Private tasks, permissions and replies in Codex and Classic | Личные задания, подтверждения и возврат ответа в Codex и Classic |

## Trace a private transfer

1. [ClassicCommand.cs](../desktop/ClassicCommand.cs) resolves one other member. [ClassicMonitor.cs](../desktop/ClassicMonitor.cs) matches a preview to a new user turn. [ClassicSources.cs](../desktop/ClassicSources.cs) checks the selected card and Save As dialog.
2. [ClassicDelivery.cs](../desktop/ClassicDelivery.cs) looks up an explicitly named stored file. [Transfers.cs](../desktop/Transfers.cs) streams a local file in parts. [LocalSend.cs](../bridge/LocalSend.cs) handles the separate Codex confirmation path.
3. [Server routes](../shared-gpt/app/api) and [file logic](../shared-gpt/lib/files.ts) enforce access. A completed message gives the sender a receipt. A receipt does not indicate that the recipient opened the file.

## Windows updates · Обновления Windows

[UpdateUi.cs](../desktop/UpdateUi.cs) shows the version and changes in Russian or English. [Updates.cs](../desktop/Updates.cs) checks the latest stable release and verifies the signed manifest. With permission, [PatchClient.cs](../desktop/PatchClient.cs) prepares compatible updates for installation on exit. The app restarts after a successful update.

В разделе «Обновления» доступны версия, список изменений и ручная проверка. Программа проверяет подписи манифестов и контрольные суммы файлов. Установленная копия с согласия пользователя применяет совместимое обновление при выходе и перезапускается. [Инструкция для выпуска](../installer/Releasing.md) описывает подготовку установщика и архива изменений.

## Проверка выпуска

Версия для Windows собрана с .NET 10 для win-x64. Для модуля Codex используется .NET Framework 4.8. [Клиент](../desktop/Connections.cs) сверяет SHA-256 модуля из того же комплекта. [Описание предыдущего выпуска 1.8.2](releases/1.8.2.md) и [его контрольные суммы](releases/SHA256SUMS.txt) находятся в папке releases. Материалы 1.9.0 публикуются по [тегу v1.9.0](https://github.com/proff8282free0-hash/SharedGPT/releases/tag/v1.9.0).

[Проверки Windows](../tests/windows.mjs) используют только loopback и тестовые учётные записи. Обычный набор охватывает API, передачу файлов, Classic, веб-инструменты, клиент и Codex. Полный сценарий проверяет передачу 4 ГиБ по 820 частям с побайтовой сверкой. Персональные сеансы, служебные базы и рабочий идентификатор развёртывания в репозиторий не входят.

В локальном тесте 1.8.2 проверены четыре направления между Codex и Classic с имитацией помощников. С тестовым отправителем три направления получили реальные ответы. В направлении Classic → Classic диалог сменился, поэтому распознавание и возврат готового ответа проверялись отдельно. Перетаскивание файлов проверялось программными событиями WPF.

## Scope of verification

In local 1.8.2 tests, simulated assistants covered all four Codex and Classic routes. With a test sender, three routes received live answers. A conversation switch interrupted Classic → Classic, so a separate check used the completed answer to verify matching and private delivery. File drops used simulated WPF events.

For 1.5.0, isolated Windows checks covered fresh setup, an upgrade from a test installer containing the 1.4.1 files, reinstallation and removal. The updater tests covered signature and checksum failures and a simulated update with the real release files. Users of the public 1.4.1 ZIP install 1.5.0 manually.

The Windows 1.4 checks covered both languages, private transfers over 5 MiB, the 4 GiB size boundary, cancellation and recipient isolation. The installed Russian Classic client delivered a generated file to a test user in an isolated room. English commands were checked by automated tests. The full 4 GiB round trip ran on the 1.3 transfer backend, unchanged in 1.4.

[Source terms · Условия просмотра](../NOTICE.md)
