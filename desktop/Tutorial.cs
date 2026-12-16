using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SharedChat;

public partial class MainWindow
{
    // Local exercises only. The sample actions have no reference to the real command handlers.
    private sealed record Practice(string Choice, string Icon, bool Correct, string Feedback);
    private sealed record Lesson(string Topic, string Title, string Explanation, string Prompt, Practice First, Practice Second);

    private bool TutorialOpen => TutorialLayer.Visibility == Visibility.Visible;
    private Lesson[] lessons = [];
    private bool[] completedLessons = [];
    private int lessonIndex;
    private IInputElement? tutorialReturnFocus;

    private Lesson[] BuildLessons()
    {
        static string T(string ru, string en) => L.Pick(ru, en);
        return
        [
            new(T("Вход", "Sign in"), T("Два кода для разных целей", "Two codes for different purposes"),
                T("Нажмите «Войти через ChatGPT» и войдите в браузере. Вставьте одноразовый код в приложение в течение 3 минут. Никому его не передавайте.",
                  "Select “Sign in with ChatGPT” and sign in in your browser. Paste the one-time code into the app within 3 minutes. Keep it private."),
                T("Какой код подходит для входа в аккаунт?", "Which code signs you into your account?"),
                new(T("Код входа из браузера · 10 символов", "Sign-in code from your browser · 10 characters"), "\uE77B", true,
                    T("В приложении теперь нажмите «Продолжить».", "The next step in the app is “Continue”.")),
                new(T("Код чата от друга · 16 символов", "Chat code from a friend · 16 characters"), "\uE8D7", false,
                    T("Код чата пригодится после входа. Выберите код из браузера.", "Use a chat code after you sign in. Choose the code from your browser."))),

            new(T("Приглашение", "Invitations"), T("Соберите группу", "Bring your group together"),
                T("Создайте беседу кнопкой «Новый чат». Нажмите «Пригласить», создайте код чата и отправьте его нужным людям. Он действует 7 дней. Новый код отменяет прежний.",
                  "Select “New chat” to start a conversation. Choose “Invite”, create a chat code and share it with the people you want to invite. It works for 7 days. A new code replaces the old one."),
                T("Вам прислали код существующей беседы. Что выберете?", "You received a code for an existing conversation. What do you choose?"),
                new(T("Новый чат", "New chat"), "\uE710", false,
                    T("Так вы создадите другую беседу. Попробуйте войти по коду.", "That creates a different conversation. Try joining with the code.")),
                new(T("Войти по коду", "Join with a code"), "\uE8D7", true,
                    T("Проверьте название перед входом. Участники увидят ваше имя.", "Check the chat name before joining. Members will see your name."))),

            new(T("Адресат", "Recipient"), T("Выберите, кто увидит сообщение", "Choose who sees your message"),
                T("Над полем сообщения указан адресат. Нажмите на него и выберите участника для личной отправки. Перед каждым сообщением проверяйте, кому оно адресовано.",
                  "The button above the message box shows the recipient. Select it to choose a member for private delivery. Check the recipient before each message."),
                T("Учебный пример. Передайте отчёт только Анне.", "Practice. Share the report only with Anna."),
                new(T("Всем в чате", "Everyone in this chat"), "\uE716", false,
                    T("Тогда отчёт увидит вся группа. Выберите Анну.", "That would share the report with the group. Choose Anna.")),
                new(T("Лично · Анна", "Private · Anna"), "\uE77B", true,
                    T("Отчёт увидите только вы и Анна. Для общей беседы верните «Всем в чате».", "Only you and Anna would see the report. Choose “Everyone in this chat” to return to the group."))),

            new(T("Вложения", "Attachments"), T("Добавьте файл или скриншот", "Add a file or screenshot"),
                T($"Скрепка прикрепляет файл до 4 ГиБ. «Вставить» или {ShortcutText(ChatAction.Paste)} добавляет скриншот из буфера. Проверьте миниатюру, впишите подпись и выберите адресата.",
                  $"The paperclip attaches a file up to 4 GiB. “Paste” or {ShortcutText(ChatAction.Paste)} adds a screenshot from your clipboard. Review the preview, add a caption and choose a recipient."),
                T("Вы заметили на снимке личные данные. Как оставить только текст?", "You spotted private information in the screenshot. How can you keep just the text?"),
                new(T("Убрать скриншот", "Remove screenshot"), "\uE711", true,
                    T("Крестик убирает вложение. Подпись остаётся в черновике.", "The × removes the attachment and leaves the caption in your draft.")),
                new(T("Отправить", "Send"), "\uE724", false,
                    T("Отправились бы и текст, и снимок. Сначала уберите вложение.", "That would send both the text and the screenshot. Remove the attachment first."))),

            new(T("Голос и эмодзи", "Voice and emoji"), T("Запишите голосовое сообщение", "Record a voice message"),
                T("Микрофон открывает запись до пяти минут. Перед отправкой прослушайте её. Для расшифровки может понадобиться загрузка локальной модели. Эмодзи доступны по кнопке со смайликом.",
                  "Use the microphone to record up to five minutes. Listen back before sending. Transcription may require downloading a local model. Choose the smiley to add emoji."),
                T("Где начать запись? В этом упражнении микрофон выключен.", "Where do you start recording? This exercise does not use your microphone."),
                new(T("Добавить эмодзи", "Add emoji"), "\uE899", false,
                    T("Смайлик открывает палитру. Выберите микрофон.", "The smiley opens the emoji picker. Choose the microphone.")),
                new(T("Записать голосовое сообщение", "Record a voice message"), "\uE720", true,
                    T("Перед записью убедитесь, что рядом нет чужих разговоров.", "Before recording, make sure nearby conversations stay private."))),

            new(T("Беседа", "Chat controls"), T("Настройте беседу", "Manage the conversation"),
                T("В шапке чата есть «Управление». Владелец может изменить название, фон и эмодзи, а также задать общие и личные разрешения. Если кнопка недоступна, проверьте свои права.",
                  "Use “Manage chat” at the top of a conversation. The owner can change its name, background, emoji and member permissions. Check your permissions if a feature is unavailable."),
                T("Вы владелец. Где изменить права участников?", "You own this chat. Where can you change member permissions?"),
                new(T("Управление в шапке чата", "Manage chat in the header"), "\uE713", true,
                    T("Эти параметры относятся к одной беседе.", "These settings apply to this conversation.")),
                new(T("Настройки программы", "App settings"), "\uE790", false,
                    T("Здесь меняют личную тему и клавиши. Откройте управление беседой.", "App settings change your theme and shortcuts. Open the chat controls."))),

            new(T("Файлы для ИИ", "AI Files"), T("Сохраните файл лично", "Keep a file private"),
                T("В «Файлах для ИИ» нет других участников. Сохраните там документ для подключённого помощника. Для пересылки укажите точное имя файла, беседу и человека.",
                  "AI Files has no other members. Store a document there for your connected assistant. To forward it, specify the exact filename, chat and recipient."),
                T("Где подготовить файл, который группа пока не должна видеть?", "Where can you prepare a file without sharing it with the group?"),
                new(T("Файлы для ИИ", "AI Files"), "\uE8B7", true,
                    T("Файл останется в личной папке, пока вы не поделитесь им.", "The file stays in your private folder until you share it.")),
                new(T("Всем в чате", "Everyone in this chat"), "\uE716", false,
                    T("Общая отправка сразу откроет файл группе. Выберите личную папку.", "A group message would share the file immediately. Choose your private folder."))),

            new(T("Помощники", "Assistants"), T("Подключите Classic или Codex", "Connect Classic or Codex"),
                T("Кнопка «ChatGPT Classic и Codex» открывает подключение. Активная панель Classic видит ввод в окне Classic и может сразу выполнить команду отправки. Давайте точные указания и отключайте панель после работы.",
                  "Choose “ChatGPT Classic and Codex” to connect. The active Classic panel sees what you type in Classic and can carry out a send command immediately. Give specific instructions and disconnect when done."),
                T("Выберите точную команду для одного получателя.", "Choose a clear command for one person."),
                new(T("Отправь им этот файл", "Send them this file"), "\uE716", false,
                    T("Адресат неизвестен. Назовите одного участника.", "The recipient is unclear. Name one member.")),
                new(T("Отправь Анне этот файл", "Send this file to Anna"), "\uE77B", true,
                    T("Проверьте выбранный файл. Если есть тёзки, уточните адресата.", "Check the selected file. If two people share a name, identify the recipient more precisely."))),

            new(T("Задания ИИ", "AI tasks"), T("Подготовьте задание для помощника", "Prepare a task for an assistant"),
                T("В шапке беседы откройте «Задания ИИ». Выберите участника и его помощника, затем нажмите «Создать черновик». Проверьте имя и допишите задание со второй строки.",
                  "Open “AI tasks” in the chat header. Choose a member and their assistant, then select “Create draft”. Check the name and write the task on the second line."),
                T("У вас готов черновик задания. Кому его можно отправить?", "Your task draft is ready. Who can receive it?"),
                new(T("Всем участникам", "All members"), "\uE716", false,
                    T("Для задания нужен один получатель. Выберите участника.", "Each task needs a single recipient. Choose a member.")),
                new(T("Лично выбранному участнику", "Privately to the selected member"), "\uE77B", true,
                    T("Адресат решит, давать ли доступ своему помощнику.", "The recipient decides whether their assistant may process the task."))),

            new(T("Разрешения", "Permissions"), T("Управляйте доступом к ИИ", "Control access to AI"),
                T("Проверьте автора и текст личного задания до запуска. Разрешение для Codex на следующие задания без подтверждения можно отозвать кнопкой под шапкой чата.",
                  "Review the sender and the private task before running it. Use the button below the chat header to revoke permission for Codex to run future tasks without confirmation."),
                T("Вы хотите проверить каждое следующее задание. Что сделать с действующим разрешением?", "You want to review each new task. What should you do with the active permission?"),
                new(T("Отозвать разрешение", "Revoke permission"), "\uE711", true,
                    T("Новые задания потребуют отдельного решения.", "New tasks will require a separate decision.")),
                new(T("Оставить разрешение", "Keep permission"), "\uE73E", false,
                    T("Тогда следующие задания могут запускаться автоматически. Отзовите разрешение.", "New tasks could run automatically. Revoke the permission."))),

            new(T("Программа", "Preferences"), T("Сделайте программу удобнее", "Make the app your own"),
                T($"«Настройки» ({ShortcutText(ChatAction.Settings)}) меняют тему и сочетания клавиш. Сейчас отправка — {ShortcutText(ChatAction.Send)}, новая строка — {ShortcutText(ChatAction.NewLine)}. Повторить уроки можно через «Обучение» ({ShortcutText(ChatAction.Tutorial)}).",
                  $"Open “Settings” ({ShortcutText(ChatAction.Settings)}) for themes and shortcuts. Currently {ShortcutText(ChatAction.Send)} sends and {ShortcutText(ChatAction.NewLine)} adds a line. Revisit these lessons via “Tutorial” ({ShortcutText(ChatAction.Tutorial)})."),
                T("Где посмотреть, что изменилось в текущей версии?", "Where can you see what changed in this version?"),
                new(T("Новый чат", "New chat"), "\uE710", false,
                    T("Эта кнопка создаёт беседу. Откройте обновления.", "That creates a conversation. Choose updates.")),
                new(T("Обновления", "Updates"), "\uE74A", true,
                    T("Там же можно проверить наличие новой версии.", "You can also check for a newer version there.")))
        ];
    }

    private void OnTutorial(object sender, RoutedEventArgs e) => ShowTutorial();

    private void ShowTutorial()
    {
        if (closed || working || transfer != null || classicJob != null || AgentTaskBusy || agentTrust?.Running != null ||
            Shade.Visibility == Visibility.Visible || TutorialOpen) return;
        StartGuide();
    }

    private void StartGuide(GuideStep[]? taskSteps = null)
    {
        activePoll?.Cancel();
        HideNotice(null, EventArgs.Empty);
        tutorialReturnFocus = Keyboard.FocusedElement;
        PracticePanel.Visibility = Visibility.Collapsed;
        guide = new GuidePanel(this, taskSteps);
        TutorialLayer.Background = null;
        TutorialLayer.Children.Add(guide);
        TutorialLayer.Visibility = Visibility.Visible;
        SetEnabled();
        guide.Move(0);
    }

    private void ShowExercises()
    {
        if (!TutorialOpen || guide == null || guide.IsTaskGuide) return;
        HideGuide();
        lessons = BuildLessons();
        completedLessons = new bool[lessons.Length];
        TutorialTitle.Text = L.Pick("Обучение", "Tutorial");
        TutorialSafety.Text = L.Pick("Учебный режим. Сообщения и файлы никуда не отправляются.",
            "Practice mode. These exercises never send messages or files.");
        TutorialBack.Content = L.Pick("Назад", "Back");
        TutorialClose.ToolTip = L.Pick("Закрыть обучение (Esc)", "Close tutorial (Esc)");
        AutomationProperties.SetName(TutorialClose, (string)TutorialClose.ToolTip);
        AutomationProperties.SetName(LessonBar, L.Pick("Пройдено упражнений", "Exercises completed"));
        LessonBar.Maximum = lessons.Length;
        TutorialIndex.Children.Clear();
        for (int i = 0; i < lessons.Length; i++)
        {
            int target = i;
            var button = new Button
            {
                FontSize = 13, MinHeight = 34, Margin = new Thickness(0, 1, 0, 1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 5, 6, 5)
            };
            button.Click += (_, _) => ShowLesson(target);
            TutorialIndex.Children.Add(button);
        }
        PracticePanel.Visibility = Visibility.Visible;
        ShowLesson(0);
    }

    private void ShowLesson(int index)
    {
        lessonIndex = index;
        var lesson = lessons[index];
        LessonTitle.Text = lesson.Title;
        LessonProgress.Text = L.Pick($"Шаг {index + 1} из {lessons.Length}", $"Step {index + 1} of {lessons.Length}");
        LessonExplanation.Text = lesson.Explanation;
        LessonPrompt.Text = lesson.Prompt;
        LessonFeedback.Visibility = Visibility.Collapsed;
        TutorialBack.IsEnabled = index > 0;
        LessonActions.Children.Clear();
        foreach (var choice in new[] { lesson.First, lesson.Second })
        {
            var row = new DockPanel();
            row.Children.Add(new TextBlock { Text = choice.Icon, Style = Look("Glyph"), Margin = new Thickness(0, 0, 10, 0) });
            row.Children.Add(new TextBlock { Text = choice.Choice });
            var button = new Button
            {
                Content = row, Style = Look("Soft"), Background = Color("Surface"),
                BorderBrush = Color("Outline"), Foreground = Color("Ink"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 5)
            };
            AutomationProperties.SetName(button, choice.Choice);
            button.Click += (_, _) =>
            {
                if (!TutorialOpen || lessonIndex != index) return;
                foreach (Button option in LessonActions.Children)
                {
                    option.Background = Color("Surface");
                    option.BorderBrush = Color("Outline");
                }
                button.Background = Color("Tint");
                button.BorderBrush = Color("Accent");
                LessonFeedback.Text = (choice.Correct ? L.Pick("Верно. ", "Correct. ") : L.Pick("Попробуйте ещё раз. ", "Try again. ")) + choice.Feedback;
                LessonFeedback.Visibility = Visibility.Visible;
                if (choice.Correct) completedLessons[index] = true;
                UpdateTutorialProgress();
                TutorialScroll.UpdateLayout();
                LessonFeedback.BringIntoView();
                if (choice.Correct) TutorialNext.Focus();
            };
            LessonActions.Children.Add(button);
        }
        UpdateTutorialProgress();
        TutorialScroll.ScrollToTop();
        LessonTitle.Focus();
        ((Button)TutorialIndex.Children[index]).BringIntoView();
    }

    private void UpdateTutorialProgress()
    {
        int count = completedLessons.Count(value => value);
        LessonBar.Value = count;
        LessonCount.Text = L.Pick($"Пройдено {count} из {lessons.Length}", $"Completed {count} of {lessons.Length}");
        for (int i = 0; i < lessons.Length; i++)
        {
            var button = (Button)TutorialIndex.Children[i];
            button.Style = Look(i == lessonIndex ? "Soft" : "Bare");
            string mark = completedLessons[i] ? "✓" : (i + 1).ToString();
            button.Content = new TextBlock { Text = $"{mark}   {lessons[i].Topic}" };
            AutomationProperties.SetName(button, lessons[i].Topic + (completedLessons[i] ? L.Pick(", пройдено", ", completed") : ""));
        }
        TutorialNext.Content = lessonIndex == lessons.Length - 1 ? L.Pick("Завершить", "Finish")
            : completedLessons[lessonIndex] ? L.Pick("Далее", "Next") : L.Pick("Пропустить", "Skip");
    }

    private void PreviousLesson(object sender, RoutedEventArgs e)
    {
        if (lessonIndex > 0) ShowLesson(lessonIndex - 1);
    }

    private void NextLesson(object sender, RoutedEventArgs e)
    {
        if (lessonIndex + 1 < lessons.Length) ShowLesson(lessonIndex + 1);
        else CloseTutorial();
    }

    private void TutorialKey(object sender, KeyEventArgs e)
    {
        if (HandleTutorialKey(e.Key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
    }

    private bool HandleTutorialKey(Key key, ModifierKeys modifiers, bool repeat)
    {
        if (repeat && key is Key.Escape or Key.Enter or Key.Space) return true;
        if (guide != null && modifiers == ModifierKeys.None && key is Key.Left or Key.Right)
        {
            if (!repeat) guide.Move(key == Key.Right ? 1 : -1);
            return true;
        }
        if (key != Key.Escape) return false;
        CloseTutorial();
        return true;
    }

    private void CloseTutorialClick(object sender, RoutedEventArgs e) => CloseTutorial();

    private void CloseTutorial()
    {
        TutorialLayer.Visibility = Visibility.Collapsed;
        HideGuide();
        TutorialIndex.Children.Clear();
        LessonActions.Children.Clear();
        lessons = [];
        completedLessons = [];
        SetEnabled();
        if (tutorialReturnFocus is UIElement { IsVisible: true, IsEnabled: true } previous) previous.Focus();
        tutorialReturnFocus = null;
        RestoreTaskGuide();
    }

#if SHARED_GPT_SMOKE
    internal void CheckTutorial(Action<string> snapshot)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var state = (current, account, selected, attachment, retry, Draft.Text, Code.Text);
        ShowTutorial();
        var view = (FrameworkElement)Content;
        string prefix = SignIn.Visibility == Visibility.Visible ? "login" : current == null ? "welcome" : current.IsVault ? "files" : "chat";
        string suffix = L.English ? "-en" : "";
        var tour = guide ?? throw new Exception("missing guide");
        if (!TutorialOpen || Shell.IsEnabled || SignIn.IsEnabled || PracticePanel.Visibility == Visibility.Visible ||
            tour.Count < 7 || tour.Back.IsEnabled) throw new Exception("guide is not isolated");
        Click(tour.Next);
        Click(tour.Back);
        if (tour.Index != 0) throw new Exception("guide back");
        bool wallpaper = false;
        for (int i = 0; i < tour.Count; i++)
        {
            if (i != tour.Index || tour.Target.Visibility != Visibility.Visible)
                throw new Exception("guide navigation");
            wallpaper |= tour.Target == WallpaperButton;
            foreach (var size in new[] { new Size(680, 388), new Size(1034, 670) })
            {
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                var area = new Rect(tour.RenderSize);
                var focus = tour.FocusArea;
                var card = tour.CardArea;
                if (!area.Contains(card) || card.IntersectsWith(focus) || !area.IntersectsWith(focus) ||
                    card.Width < 230 || card.Height < 135 || focus.Width <= 8 || focus.Height <= 8 ||
                    tour.Exercises.ActualWidth < (L.English ? 55 : 78) || tour.Back.ActualWidth < 18 || tour.Next.ActualWidth < 75)
                    throw new Exception($"guide layout {tour.Target.Name} {size} {focus} {card}");
            }
            if (i == 0 || tour.Target == WallpaperButton || tour.Target == SendButton)
                snapshot($"guide-{prefix}-{tour.Target.Name}{suffix}");
            Click(tour.Next);
        }
        if (TutorialOpen || guide != null || wallpaper != (current?.IsVault == false))
            throw new Exception("guide did not show contextual steps or finish");
        ShowTutorial();
        Click(guide!.Exercises);
        if (!TutorialOpen || Shell.IsEnabled || SignIn.IsEnabled || lessons.Length < 8)
            throw new Exception("tutorial is not isolated");
        Click(TutorialNext);
        Click(TutorialBack);
        if (lessonIndex != 0 || completedLessons.Any(done => done)) throw new Exception("skip and back lost state");
        for (int i = 0; i < lessons.Length; i++)
        {
            if (i != lessonIndex || LessonActions.Children.Count != 2 || lessons[i].First.Correct == lessons[i].Second.Correct)
                throw new Exception("invalid tutorial step");
            if (i == 2 && prefix == "login") snapshot("tutorial" + suffix);
            int answer = lessons[i].First.Correct ? 0 : 1;
            Click((Button)LessonActions.Children[1 - answer]);
            if (LessonFeedback.Visibility != Visibility.Visible || completedLessons[i]) throw new Exception("missing retry");
            Click((Button)LessonActions.Children[answer]);
            if (!completedLessons[i] || LessonBar.Value != i + 1) throw new Exception("progress was not recorded");
            Click(TutorialNext);
        }
        ShowTutorial();
        Click(guide!.Exercises);
        Click((Button)TutorialIndex.Children[2]);
        if (lessonIndex != 2 || LessonBar.Value != 0) throw new Exception("lesson selection failed");
        Click(TutorialClose);
        if (TutorialOpen || !Shell.IsEnabled || !SignIn.IsEnabled ||
            state != (current, account, selected, attachment, retry, Draft.Text, Code.Text))
            throw new Exception("tutorial changed a real draft or active session");
        Console.WriteLine($"OK interactive tutorial, retry, skip, index, return and isolation {(L.English ? "EN" : "RU")}, {prefix} guide {tour.Count} steps at two sizes");
    }
#endif
}
