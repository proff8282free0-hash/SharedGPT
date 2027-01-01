using System.Windows;

namespace SharedChat;

public partial class MainWindow
{
    // Only the control to point to and the instructions. No click delegates, message text or account data.
    private sealed record GuideStep(FrameworkElement Target, string Title, string Body);

    private GuideStep[] BuildGuide()
    {
        static string T(string ru, string en) => L.Pick(ru, en);
        var steps = new List<GuideStep>();
        void Add(FrameworkElement target, string title, string body)
        {
            if (target.Visibility == Visibility.Visible) steps.Add(new(target, title, body));
        }

        bool login = SignIn.Visibility == Visibility.Visible;
        if (login)
        {
            Add(LoginButton, T("Войдите через браузер", "Sign in through your browser"),
                T("После обучения нажмите «Войти через ChatGPT». В браузере войдите в свой аккаунт и нажмите «Получить код». Вернитесь в это окно.",
                  "After the tour, select “Sign in with ChatGPT”. Sign in to your account in the browser, choose “Get code” and return to this window."));
            Add(Code, T("Вставьте код входа", "Paste your sign-in code"),
                T("Скопируйте 10 символов из браузера и нажмите «Вставить» рядом с этим полем. Код действует 3 минуты. Никому его не сообщайте.",
                  "Copy the 10 characters from the browser and select “Paste” next to this box. The code expires in 3 minutes. Keep it private."));
            Add(Connect, T("Откройте свои чаты", "Open your chats"),
                T("Нажмите «Продолжить». Если друг прислал 16 символов, это приглашение в беседу. После входа выберите «Войти по коду» и вставьте приглашение там.",
                  "Choose “Continue”. A 16-character code from a friend is a chat invitation. Once signed in, choose “Join with a code” and paste it there."));
        }
        else
        {
            if (current?.IsVault == false)
            {
                Add(Recipient, T("Кто увидит сообщение?", "Who will see your message?"),
                    T("Нажмите на адресата над текстом. Для личного сообщения выберите одно имя. Чтобы снова писать группе, верните «Всем в чате». Перед отправкой проверьте, кому пишете.",
                      "Select the recipient above the message box. Choose one name for a private message. To return to the group, pick “Everyone in this chat”. Check the recipient before sending."));
            }

            if (current != null)
            {
                Add(FindInChat, T("Найдите сообщение", "Find a message"),
                    T("Нажмите на лупу и введите слово, имя или название файла. Выберите результат, чтобы перейти к нему. Для более ранних сообщений сначала загрузите историю вверху чата.",
                      "Select the magnifying glass and type a word, a name or a filename. Select a result to jump to it. For older messages, first load more history at the top of the chat."));
                Add(Draft, T("Напишите текст", "Write your message"),
                    T($"Нажмите в поле и начните печатать. Для нового абзаца используйте {ShortcutText(ChatAction.NewLine)}. Если добавите файл, этот текст станет подписью.",
                      $"Click in the box and start typing. Use {ShortcutText(ChatAction.NewLine)} for a new line. If you attach a file, this text becomes its caption."));
                if (roomSettings?.Permissions.Files != false)
                {
                    Add(AttachmentButton, T("Прикрепите файл", "Attach a file"),
                        T("Перетащите один файл из Проводника в беседу или нажмите на скрепку. Имя появится над текстом. Проверьте адресата и нажмите «Отправить». Лимит обычного вложения — 4 ГиБ.",
                          "Drag a file from File Explorer into the chat or use the paperclip. Its name appears above your text. Check the recipient and select Send. A regular attachment can be up to 4 GiB."));
                }
                Add(PasteAnswerButton, T("Вставьте из буфера", "Paste from the clipboard"),
                    roomSettings?.Permissions.Files == false
                        ? T($"Скопируйте текст и нажмите «Вставить» или {ShortcutText(ChatAction.Paste)}. В этой беседе владелец ограничил отправку файлов, в том числе снимков экрана и голосовых сообщений.",
                            $"Copy text, then select “Paste” or press {ShortcutText(ChatAction.Paste)}. The owner has restricted files in this chat, including screenshots and voice messages.")
                        : T($"Сделайте снимок экрана и нажмите «Вставить» или {ShortcutText(ChatAction.Paste)}. Проверьте миниатюру. Если видны личные данные, уберите снимок крестиком. Так же можно вставить текст.",
                            $"Take a screenshot, then select “Paste” or press {ShortcutText(ChatAction.Paste)}. Check the preview. If it shows private details, remove it with ×. You can paste text the same way."));
                Add(EmojiButton, T("Добавьте эмодзи", "Add an emoji"),
                    T("Поставьте курсор там, где нужен эмодзи. Нажмите на смайлик и выберите значок. Он появится в тексте, и вы сможете продолжить писать.",
                      "Place the cursor where you want the emoji. Select the smiley, then choose an icon. It appears in your text and you can keep typing."));
                if (roomSettings?.Permissions.Files != false)
                {
                    Add(VoiceButton, T("Запишите голос", "Record a voice message"),
                        T($"Нажмите на микрофон или {ShortcutText(ChatAction.Voice)}. Запишите до пяти минут и прослушайте запись. Расшифровка превращает речь в текст на этом ПК. При первом запуске потребуется загрузка.",
                          $"Select the microphone or press {ShortcutText(ChatAction.Voice)}. Record up to five minutes and listen back. Transcription turns speech into text on this PC. First use requires a download."));
                }
                if (current.IsVault)
                    Add(SendButton, T("Сохраните для себя", "Save for yourself"),
                        T($"Нажмите эту кнопку или {ShortcutText(ChatAction.Send)}. Запись останется в «Файлах для ИИ». Чтобы поделиться ей, откройте нужную беседу и укажите помощнику точное имя файла и адресата.",
                          $"Select this button or press {ShortcutText(ChatAction.Send)}. The item stays in AI Files. To share it, open the chat and give your assistant the exact filename and recipient."));
                else
                    Add(SendButton, T("Отправьте сообщение", "Send the message"),
                        T($"Ещё раз проверьте имя адресата, текст и вложение. Когда всё готово, нажмите на стрелку или {ShortcutText(ChatAction.Send)}. Чтобы рассмотреть отправленный снимок, откройте его и перетащите мышью при увеличении.",
                          $"Check the recipient, text and attachment. When ready, select the arrow or press {ShortcutText(ChatAction.Send)}. To examine a screenshot in the chat, open it, zoom in and drag it with the mouse."));
            }

            if (current?.IsVault == false)
            {
                Add(WallpaperButton, T("Примерьте фон для себя", "Try a background"),
                    T("Откройте «Фон» и нажимайте на картинки. Вы сразу увидите каждую в этой беседе. «Сохранить» оставит фон только для вас на этом ПК. Esc отменит выбор. Для общего фона выберите «Как в чате» и сохраните.",
                      "Open “Background” and try the pictures. Each appears in this chat immediately. “Save” keeps your choice just for you on this PC. Esc cancels. To follow the group, pick “Use chat background” and save."));
                if (current.OwnerId == me.Id)
                    Add(ManageRoomButton, T("Настройте беседу для всех", "Manage the group"),
                        T("Откройте «Управление». В оформлении можно изменить название, эмодзи и общий фон. Выберите фон и сохраните. Его увидят те, кто оставил «Как в чате». В разделе прав укажите, что разрешено участникам.",
                          "Open “Manage chat” to change the name, emoji and shared background. Pick a background and save. Members using the chat background will see it. Use permissions to choose what members can do."));
                else
                    Add(ManageRoomButton, T("Проверьте свои права", "Check your permissions"),
                        T("Если не удаётся прикрепить файл или пригласить друга, откройте «Управление». Здесь видно, что вам разрешено. Чтобы изменить права, обратитесь к владельцу беседы.",
                          "If you can’t attach a file or invite a friend, open “Manage chat” to see what’s allowed. Ask the owner to change your permissions."));
                Add(AgentTasksButton, T("Поручите задачу помощнику", "Send an AI task"),
                    T("Откройте «Задания ИИ» и нажмите «Обучение» вверху окна. Стрелки покажут, где выбрать участника и помощника. «Создать черновик» подготовит личное сообщение. Допишите задание со второй строки и отправьте.",
                      "Open “AI tasks” and select “Tutorial” at the top. Arrows show where to choose a member and an assistant. “Create draft” prepares a private message. Write the task on the second line, then send it."));
                Add(AgentTasksButton, T("Решите, кому доверять", "Choose what to allow"),
                    T("Число на кнопке показывает, сколько заданий ждут проверки. Во «Входящих» выберите задание. Проверьте автора и текст. Запуск расходует ваш лимит. Для автоответа нужно отдельное разрешение.",
                      "The number on the button shows how many tasks need review. Choose one in Inbox. Verify the sender and request. Running it uses your quota. Auto-reply needs separate permission."));
                Add(AgentTrustBadge, T("Отзовите разрешение", "Revoke permission"),
                    T("Эта кнопка под шапкой показывает действующее разрешение. Нажмите на неё, чтобы следующие задания снова требовали вашего решения.",
                      "This button below the chat header shows an active permission. Use it to require your approval again for future tasks."));
                Add(Invite, T("Пригласите друзей", "Invite friends"),
                    T("Нажмите «Пригласить», затем «Создать код чата». Войти по нему сможет любой, кто его получит. Поделитесь им только с нужными людьми. Код действует 7 дней. Новый код отменяет прежний.",
                      "Select “Invite”, then “Create code”. Anyone with the code can join, so send it only to your guests. It works for 7 days. A new code replaces the previous one."));
            }
            Add(ChatFilter, T("Найдите чат", "Find a chat"),
                T("Введите часть названия. Останутся подходящие чаты. Нажмите Enter, чтобы открыть первый, или Esc, чтобы вернуть весь список.",
                  "Type part of a name to narrow the list. Press Enter to open the first match or Esc to see all chats again."));
            Add(NewChatButton, T("Создайте свой чат", "Start your own chat"),
                T("Нажмите «Новый чат». Придумайте название, чтобы друзьям было понятно, куда их зовут. Нажмите «Создать чат». После этого кнопка «Пригласить» вверху поможет получить код для друзей.",
                  "Choose “New chat”. Pick a name your friends will recognize and select “Create chat”. Then use “Invite” at the top to get a code for your friends."));
            Add(JoinChatButton, T("Войдите по приглашению", "Join with an invitation"),
                T("Уже есть код от друга? Нажмите «Войти по коду». Вставьте 16 символов и нажмите «Проверить код». Сверьте название и выберите «Войти в чат». Другие участники увидят ваше имя.",
                  "Have a code from a friend? Choose “Join with a code”. Paste the 16 characters, select “Check code”, verify the name and choose “Join chat”. Members will see your name."));
            Add(VaultButton, T("Подготовьте файлы для ИИ", "Prepare files for AI"),
                T("Здесь личная папка. Вы и подключённый помощник можете работать с файлами, пока группа их не видит. Чтобы передать документ, назовите помощнику файл, беседу и получателя.",
                  "This is your private folder. You and your connected assistant can work with files here without sharing them with the group. To send a document, tell your assistant the filename, chat and recipient."));
            Add(HelpButton, T("Подключите помощника", "Connect an assistant"),
                T("Выберите «Подключить Codex» или «Подключить Classic» и прочитайте условия. По вашей просьбе помощник сможет отправлять сообщения и файлы. Активная панель Classic видит ваш ввод и может сразу выполнить команду отправки.",
                  "Select “Connect Codex” or “Connect Classic” and review the permissions. Your assistant can send messages and files on request. The active Classic panel sees what you type and can act on a send command immediately."));
        }

        Add(login ? SignInLanguage : ShellLanguage, T("Смените язык", "Change the language"),
            T("Нажмите «English», чтобы переключить программу на английский. На этом же месте появится «Русский». Так можно вернуться обратно.",
              "Select “Русский” to switch the app to Russian. The same button will say “English”. Select it again to switch back."));
        Add(login ? SignInSettings : SettingsButton, T("Настройте программу", "Customize the app"),
            T($"Откройте «Настройки» ({ShortcutText(ChatAction.Settings)}). Выберите тему, чтобы увидеть её сразу. Здесь же можно сменить клавиши для отправки и новой строки. Нажмите «Сохранить», когда всё устроит.",
              $"Open “Settings” ({ShortcutText(ChatAction.Settings)}). Pick a theme to preview it right away. You can also change the keys for sending and adding a line. Choose “Save” when you’re happy with the result."));
        Add(login ? SignInUpdates : ShellUpdates, T("Проверьте обновления", "Check for updates"),
            T("В «Обновлениях» можно узнать версию и прочитать, что изменилось. Если для установленной программы доступно обновление, выберите «При выходе». Закончите работу и закройте окно. Программа обновится и снова откроется.",
              "Open “Updates” for the version and release notes. If an update is available for your installed app, choose “Apply on exit”. Finish your work and close the window. The app will update and reopen."));
        Add(login ? SignInTutorial : TutorialButton, T("Попробуйте сами", "Try it yourself"),
            T($"«Упражнения» откроют учебные примеры с вариантами ответа. «Готово» вернёт вас в программу. Чтобы увидеть подсказки для конкретной беседы, откройте её и нажмите «Обучение» или {ShortcutText(ChatAction.Tutorial)}.",
              $"Choose “Exercises” to practice with sample questions or “Done” to return to the app. For tips about a particular chat, open it and choose “Tutorial” or press {ShortcutText(ChatAction.Tutorial)}."));
        return steps.ToArray();
    }
}
