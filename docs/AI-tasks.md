# Задания из Codex и Classic · Tasks from Codex and Classic

[Русский](#русский) · [English](#english) · [API](../contract.md#private-ai-tasks)

## Русский

**SharedGPT 1.8.2 для Windows.** Обновите программу у отправителя и получателя. В [окне «Задания ИИ»](../README.ru.md#как-попросить-помощи-у-ии-другого-участника) можно подготовить личный черновик. Сохраните первую строку `[SharedGPT:Codex]` или `[SharedGPT:Classic]` и напишите просьбу со второй.

Выберите другого участника общего чата. Обычное личное сообщение без метки не запускает ИИ. Заявка **Помощь на ПК** с меткой `[SharedGPT:Help]` открывает у получателя черновик после отдельного подтверждения. Доступа к компьютеру эта заявка не даёт.

### Как отправить задание

| Помощник получателя | Из Codex через `send_message` | Из панели Classic |
| --- | --- | --- |
| Codex | `"taskEngine": "Codex"` | `Отправь Ивану задание Codex: Составь план` |
| Classic | `"taskEngine": "Classic"` | `Отправь Ивану задание Classic: Составь план` |

**Codex.** Проверьте `roomId` через `list_chats` и `recipientId` через `list_members`. Передайте в `send_message` оба ID, выбранный `taskEngine`, текст просьбы в `text` без метки и новый UUID v4 в `requestId`. При повторе той же отправки сохраните UUID. Инструмент добавит метку сам. Для задания с файлом используйте черновик в программе. Разрешён один файл TXT, MD, JSON или CSV в UTF-8 до 32 КиБ.

**Classic.** В нужном чате откройте **ChatGPT Classic и Codex**, подключите Classic и включите **Команды в Classic**. Введите команду одной строкой, подставив имя получателя. Проверьте в подсказке адресата и помощника **до нажатия Enter**. Enter отправляет задание без дополнительного подтверждения. Выбранный на панели файл не прикрепляется.

### Как принять и вернуть ответ

Откройте **Задания ИИ → Свои помощники** и подключите Codex или Classic. Нажмите **Проверить задание**. Сверьте автора, текст и вложение. Если согласны передать задание ИИ, отметьте **Текст проверен, разрешаю передачу**. Для автоответа перед запуском отдельно отметьте **Отправить ответ автору лично без проверки**.

- **Classic.** Каждое задание требует отдельного подтверждения. Уберите выбранный на панели файл и нажмите **Скопировать и открыть Classic**. Откройте новый пустой диалог без плагинов. По подсказке панели вставьте весь текст по **Ctrl+V**, включая строку `Request`, проверьте его и нажмите Enter. Оставьте диалог открытым. Программа ждёт ответ именно на этот запрос. Ожидание можно отменить.
- **Codex.** Нажмите **Выполнить в Codex**. По умолчанию каждое задание требует подтверждения. Для одного участника можно разрешить до пяти следующих личных текстовых заданий без файлов в текущей беседе. Автоответ на них включается отдельно.

Если автоответ выключен, проверьте результат, при необходимости исправьте его и нажмите **Отправить автору** или оставьте ответ у себя.

**Доставлено** означает, что приложение получило задание. **Выполнено** означает, что ответ остался у получателя. При статусе **Ответ отправлен** автор может найти личный ответ через `read_messages` по совпадению `taskReplyTo` с `message.id` исходного задания.

## English

**SharedGPT 1.8.2 for Windows.** Update the app on both PCs. Use [AI tasks](../README.md#ask-another-members-ai) to create a private draft. Keep `[SharedGPT:Codex]` or `[SharedGPT:Classic]` on the first line and type the request on the next line.

Choose another member of the shared chat. An ordinary private message without a marker does not start an AI task. **PC help** uses `[SharedGPT:Help]` and opens a draft after separate approval. It gives the sender no access to the recipient’s PC.

### Send a task

| Recipient’s assistant | From Codex via `send_message` | From the Classic panel |
| --- | --- | --- |
| Codex | `"taskEngine": "Codex"` | `Send @ivan a Codex task: Make a plan` |
| Classic | `"taskEngine": "Classic"` | `Send @ivan a Classic task: Make a plan` |

**Codex.** Verify `roomId` with `list_chats` and `recipientId` with `list_members`. Pass both IDs to `send_message` with the selected `taskEngine`, a plain request in `text` without a marker and a fresh UUID v4 in `requestId`. Reuse the UUID when retrying the same send. The tool adds the marker. For a task with a file, use a draft in the app. Attach one UTF-8 TXT, MD, JSON or CSV file up to 32 KiB.

**Classic.** In the intended chat, open **ChatGPT Classic and Codex**, connect Classic and enable **Commands in Classic**. Type the command on one line with the recipient’s name. Check the recipient and assistant in the preview **before pressing Enter**. Enter sends the task without another prompt. The panel sends only the task text, even if a file is selected.

### Receive a task and reply

Connect your assistant under **AI tasks → My assistants**. Select **Review task**. Check the sender, text and attachment. To share the request with the AI, select **I reviewed the text and approve sharing it**. For an automatic reply, also select **Send the reply privately to the sender without review** before starting.

- **Classic.** Approve each task separately. Remove any file selected on the panel and select **Copy and open Classic**. Open an empty chat without plugins. When prompted, paste the entire text with **Ctrl+V**, including the initial `Request` identifier. Check the text, press Enter and leave the conversation open. The app waits for the reply to that exact request. You can cancel the wait.
- **Codex.** Select **Run in Codex**. Each task needs approval by default. You can allow up to five future private text tasks without files from one member in this chat. Automatic replies to those tasks require separate permission.

With automatic replies off, review the result and edit it if needed. Choose **Send to author** or keep the answer private.

**Delivered** means the recipient’s app received the task. **Completed** means the answer stayed on the recipient’s PC. When the task shows **Replied**, the sender can find the private reply in `read_messages` by matching `taskReplyTo` to the task’s original `message.id`.
