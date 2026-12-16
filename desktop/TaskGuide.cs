using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SharedChat;

public partial class MainWindow
{
    // Keep references only while this instance of the task dialog is on screen.
    private sealed record TaskControls(Button Start, Button Codex, Button Classic, FrameworkElement? Trust,
        ComboBox Recipient, ComboBox Engine);

    private TaskControls? taskControls;
    private Action? restoreTaskGuide;

    private void BindTaskGuide(Button start, Button codex, Button classic, FrameworkElement? trust,
        ComboBox recipient, ComboBox engine)
    {
        ClearTaskGuide();
        taskControls = new(start, codex, classic, trust, recipient, engine);
        var shortcut = ShortcutText(ChatAction.Tutorial);
        var label = L.Pick("Обучение по заданиям ИИ", "AI tasks tutorial");
        start.ToolTip = $"{label} ({shortcut})";
        AutomationProperties.SetName(start, label);
        AutomationProperties.SetAcceleratorKey(start, shortcut);
        start.Click += OpenTaskGuide;
        start.Visibility = Visibility.Visible;
    }

    private void ClearTaskGuide()
    {
        if (taskControls == null) return;
        if (guide?.IsTaskGuide == true) CloseTutorial();
        taskControls.Start.Click -= OpenTaskGuide;
        taskControls.Start.Visibility = Visibility.Collapsed;
        taskControls = null;
    }

    private bool TryStartTaskGuide(KeyEventArgs e)
    {
        if (taskControls == null || Shade.Visibility != Visibility.Visible || e.Handled) return false;
        // A held Esc or Enter must not dismiss or submit the dialog when the overlay goes away.
        if (e.IsRepeat && e.Key is Key.Escape or Key.Enter or Key.Space) return e.Handled = true;
        if (KeyChord.Read(e) != preferences.Shortcuts[ChatAction.Tutorial]) return false;
        e.Handled = true;
        if (!e.IsRepeat) OpenTaskGuide(taskControls.Start, e);
        return true;
    }

    private void OpenTaskGuide(object sender, RoutedEventArgs e)
    {
        if (taskControls is not { } controls || TutorialOpen || closed || working ||
            Shade.Visibility != Visibility.Visible || !Shade.IsEnabled) return;
        if (transfer != null || classicJob != null || AgentTaskBusy || agentTrust?.Running != null)
        {
            ShowNotice(L.Pick("Дождитесь окончания передачи или задания и откройте обучение ещё раз.",
                "Wait for the transfer or task to finish, then open the tutorial again."));
            return;
        }

        controls.Recipient.IsDropDownOpen = controls.Engine.IsDropDownOpen = false;
        var width = DialogCard.Width;
        var margin = DialogCard.Margin;
        var padding = DialogCard.Padding;
        var alignment = DialogCard.HorizontalAlignment;
        double offset = DialogBodyScroll.VerticalOffset;
        void ArrangeDialog()
        {
            // Reserve a column for the callout even at the 680 x 388 minimum logical size.
            double available = LayoutRoot.ActualWidth;
            DialogCard.Width = Math.Clamp(available - 445, 342, 536);
            DialogCard.Margin = new Thickness(Math.Max(14, (available - 969) / 2), 14, 14, 14);
            DialogCard.Padding = new Thickness(DialogCard.Width < 400 ? 12 : 18);
        }
        void Resize(object s, SizeChangedEventArgs args) => ArrangeDialog();
        restoreTaskGuide = () =>
        {
            LayoutRoot.SizeChanged -= Resize;
            DialogCard.Width = width;
            DialogCard.Margin = margin;
            DialogCard.Padding = padding;
            DialogCard.HorizontalAlignment = alignment;
            // Focus and BringIntoView can still have pending requests in the inner
            // scroll viewer. Finish their layout before restoring the outer offset.
            DialogCard.UpdateLayout();
            DialogBodyScroll.ScrollToVerticalOffset(offset);
            DialogBodyScroll.UpdateLayout();
        };
        LayoutRoot.SizeChanged += Resize;
        DialogCard.HorizontalAlignment = HorizontalAlignment.Left;
        ArrangeDialog();
        StartGuide(BuildTaskSteps(controls));
    }

    private void RestoreTaskGuide()
    {
        var restore = restoreTaskGuide;
        restoreTaskGuide = null;
        restore?.Invoke();
    }

    private GuideStep[] BuildTaskSteps(TaskControls c)
    {
        static string T(string ru, string en) => L.Pick(ru, en);
        bool codex = IsAgentConnected("Codex"), classic = IsAgentConnected("Classic");
        var steps = new List<GuideStep>
        {
            new(c.Start, T("Два способа работать вместе", "Two ways to work together"),
                T("В разделе «Свои помощники» вы решаете, кто будет помогать вам с входящими запросами. В разделе «Задание участнику» можно попросить о помощи другого человека. Для отправки подключать своего помощника не нужно.",
                  "Use “My assistants” to handle incoming requests. Use “Task for a member” to ask someone else for help. You can send a task without connecting an assistant of your own.")),
            new(c.Codex, T("Ваш Codex", "Your Codex"),
                codex
                    ? T("Codex подключён к этой беседе. В личном сообщении нажмите «Проверить задание». Сверьте автора и текст. Запуск расходует ваш лимит. Чтобы прекратить приём, нажмите «Отключить Codex».",
                        "Codex is connected to this chat. Select “Review task” in the private message. Check the sender and text. Running the task uses your quota. Choose “Disconnect Codex” to stop receiving tasks.")
                    : T("Нажмите «Подключить Codex», если хотите принимать запросы в этой беседе. В личном сообщении откройте «Проверить задание». Сверьте автора и текст. Запуск передаст текст облачной модели и использует ваш лимит.",
                        "Select “Connect Codex” to handle requests here. Open “Review task” in the private message. Check the sender and text. Running the task sends the text to the cloud model and uses your quota.")),
            new(c.Codex, T("Кто увидит ответ?", "Who sees the reply?"),
                T("При проверке задания Codex можно разрешить отправку ответа лично автору без просмотра. Если хотите прочитать и исправить ответ сами, оставьте эту отметку пустой. После выполнения выберите «В личный черновик».",
                  "When reviewing a Codex task, you can allow a private reply to the sender without previewing it. To read and edit the reply first, leave that box unchecked. Choose “Private draft” when the result is ready.")),
            new(c.Trust is { Visibility: Visibility.Visible } revoke && Shade.IsAncestorOf(revoke) ? revoke : c.Codex,
                T("Разрешение на будущие задачи", "Permission for future tasks"),
                T($"В задании без файла можно разрешить Codex принять до {AgentTrustSession.Limit} новых личных текстовых задач от одного автора. Автоответ включается отдельно. Чтобы снова проверять каждый запрос, нажмите «Отозвать» под названием чата.",
                  $"When reviewing a task without a file, you can let Codex run up to {AgentTrustSession.Limit} new private text tasks from this sender. Auto-reply needs separate approval. Choose “Revoke” below the chat title to review each request again.")),
            new(c.Classic, T("Ваш Classic", "Your Classic"),
                T((classic ? "Classic уже подключён. " : "Нажмите «Подключить Classic». ") +
                    "В сообщении проверьте задание и выберите «Скопировать и открыть Classic». В новом диалоге вставьте текст с помощью Ctrl + V и подтвердите запрос. При смене беседы оба помощника отключатся.",
                  (classic ? "Classic is connected. " : "Select “Connect Classic”. ") +
                    "Review the task in the message and select “Copy and open Classic”. Start a new conversation, paste with Ctrl + V and confirm the request. Switching chats disconnects both assistants.")),
            new(c.Recipient, T("Кому вы пишете?", "Who should receive the task?"),
                c.Recipient.Items.Count == 0
                    ? T("В списке пока нет других участников. Закройте окно заданий и пригласите человека в беседу. Когда он войдёт, снова откройте «Задания ИИ» и выберите его в поле «Кому».",
                        "There are no other members yet. Close the task window and invite someone to the chat. Once they join, reopen “AI tasks” and select their name under “To”.")
                    : T("В поле «Кому» выберите одного участника. Если имена совпадают, сверьте код рядом с именем. Задание придёт этому человеку лично. Он решает, разрешить ли обработку у себя.",
                        "Select one member under “To”. If names match, check the code next to the name. The task is sent privately. The recipient decides whether to allow processing on their side.")),
            new(c.Engine, T("Кто выполнит задание?", "Which assistant will help?"),
                T("Выберите Codex или Classic собеседника. Например, попросите составить план по заметкам. Можно прикрепить один текстовый файл TXT, MD, JSON или CSV в кодировке UTF-8 до 32 КиБ.",
                  "Choose the recipient’s Codex or Classic. For example, ask it to turn notes into a plan. You may attach one UTF-8 text file up to 32 KiB in TXT, MD, JSON or CSV format.")),
            new(c.Engine, T("Если нужна помощь на ПК", "For help with a PC"),
                T("Выберите «Помощь на ПК · Codex» и опишите проблему на компьютере получателя. Здесь принимается только текст. Собеседник сам решит, открыть ли запрос в своём Codex. Сообщение не даёт вам доступ к его компьютеру.",
                  "Choose “PC help · Codex” and describe the problem on the recipient’s computer. Use text only. The recipient decides whether to open the request in Codex. The message gives you no access to their computer.")),
            new(Confirm, T("Подготовьте черновик", "Prepare a draft"),
                T("«Создать черновик» вернёт вас в беседу. Оставьте первую строку с именем помощника как есть. Со второй строки напишите просьбу. Проверьте адресата и нажмите на стрелку отправки, когда всё готово.",
                  "“Create draft” takes you back to the chat. Keep the assistant tag on the first line. Write your request on the second line. Check the recipient, then select the send arrow when you’re ready.")),
            new(Alternate, T("Если пока не готовы", "If you need more time"),
                T("Нажмите «Отмена», чтобы вернуться в чат без нового задания. Текст, который вы уже набрали в беседе, останется на месте. Когда будете готовы, снова откройте «Задания ИИ» и выберите адресата.",
                  "Choose “Cancel” to go back to the chat without creating a task. Text you already typed in the conversation stays in place. When ready, reopen “AI tasks” and select the recipient.")),
            new(CloseShade, T("Вернитесь к настройкам", "Return to the task window"),
                T("«Вернуться» или Esc закроет подсказки и сохранит ваш выбор в окне. Чтобы выйти из самого окна без черновика, нажмите показанный крестик. Подключённые помощники останутся в этой беседе.",
                  "“Return” or Esc closes these tips and keeps your choices in the task window. To leave that window without creating a draft, use the highlighted ×. Connected assistants stay available in this chat."))
        };
        return steps.ToArray();
    }

#if SHARED_GPT_SMOKE
    internal void CheckTaskGuide(Action<string> snapshot)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var c = taskControls ?? throw new Exception("missing task tutorial");
        var view = (FrameworkElement)Content;
        var state = (current, account, selected, attachment, retry, Draft.Text, c.Recipient.SelectedItem, c.Engine.SelectedItem);
        var actions = (confirmAction, alternateAction, agentTrust);
        var connections = agentConnections.ToHashSet();
        var styles = (DialogCard.Width, DialogCard.Margin, DialogCard.Padding, DialogCard.HorizontalAlignment);
        var normal = new Size(1034, 670);
        var small = new Size(680, 388);
        void Layout(Size size)
        {
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }
        Layout(small);
        double before = DialogBodyScroll.VerticalOffset;
        DialogBodyScroll.ScrollToBottom();
        view.UpdateLayout();
        double saved = DialogBodyScroll.VerticalOffset;
        void CheckReturn()
        {
            Layout(small);
            if (TutorialOpen || guide != null || restoreTaskGuide != null || taskControls != c ||
                Shade.Visibility != Visibility.Visible || !Shade.IsEnabled || Shell.IsEnabled ||
                !connections.SetEquals(agentConnections) || actions != (confirmAction, alternateAction, agentTrust) ||
                !styles.Equals((DialogCard.Width, DialogCard.Margin, DialogCard.Padding, DialogCard.HorizontalAlignment)) ||
                Math.Abs(DialogBodyScroll.VerticalOffset - saved) > 1 ||
                state != (current, account, selected, attachment, retry, Draft.Text, c.Recipient.SelectedItem, c.Engine.SelectedItem))
                throw new Exception($"task tutorial changed dialog or draft, scroll {saved} -> {DialogBodyScroll.VerticalOffset}");
        }
        Click(c.Start);
        if (!HandleTutorialKey(Key.Right, ModifierKeys.None, false) || guide?.Index != 1 ||
            !HandleTutorialKey(Key.Left, ModifierKeys.None, false) || guide?.Index != 0 ||
            !HandleTutorialKey(Key.Escape, ModifierKeys.None, false)) throw new Exception("task tutorial shortcuts");
        CheckReturn();
        Click(c.Start);
        var tour = guide ?? throw new Exception("missing task guide");
        if (!TutorialOpen || !tour.IsTaskGuide || Shade.IsEnabled || Shell.IsEnabled || SignIn.IsEnabled ||
            PracticePanel.Visibility == Visibility.Visible || tour.Exercises.Visibility == Visibility.Visible || tour.Back.IsEnabled)
            throw new Exception("task tutorial isolation");
        var seen = new HashSet<FrameworkElement>();
        for (int i = 0; i < tour.Count; i++)
        {
            if (tour.Index != i || tour.Target.Visibility != Visibility.Visible || tour.Target.IsEnabled)
                throw new Exception($"invalid task tutorial step {i}");
            foreach (var size in new[] { normal, small })
            {
                Layout(size);
                var area = new Rect(tour.RenderSize);
                var focus = tour.FocusArea;
                var card = tour.CardArea;
                if (!area.Contains(card) || card.IntersectsWith(focus) || !area.Contains(focus) ||
                    card.Width < 230 || card.Height < 135 || focus.Width <= 8 || focus.Height <= 8)
                    throw new Exception($"task guide layout {i} {size} {focus} {card}");
                if (DialogBodyScroll.IsAncestorOf(tour.Target))
                {
                    var targetY = tour.Target.TranslatePoint(new Point(), DialogBodyScroll).Y;
                    if (targetY < -2 || targetY + tour.Target.ActualHeight > DialogBodyScroll.ActualHeight + 2)
                        throw new Exception($"task guide scroll {i} {size} y={targetY}, viewport={DialogBodyScroll.ActualHeight}");
                }
                if (size == normal && !seen.Contains(tour.Target) && (tour.Target == c.Codex || tour.Target == c.Recipient))
                    snapshot($"guide-tasks-{(tour.Target == c.Codex ? "codex" : "to")}{(L.English ? "-en" : "")}");
            }
            seen.Add(tour.Target);
            Click(tour.Next);
        }
        CheckReturn();
        if (!seen.IsSupersetOf(new FrameworkElement[] { c.Start, c.Codex, c.Classic, c.Recipient, c.Engine, Confirm, Alternate, CloseShade }))
            throw new Exception("missing task guide control");
        DialogBodyScroll.ScrollToVerticalOffset(before);
        Layout(normal);
        Console.WriteLine($"OK AI tasks tutorial {(L.English ? "EN" : "RU")}, {tour.Count} steps, 2 sizes, Esc, return, scroll and selection");
    }
#endif
}
