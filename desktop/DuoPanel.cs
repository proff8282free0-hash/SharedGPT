using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    private void ShowDuoCreate() => OpenDuoPanel(null, "");

    private void ShowDuoInvite(ChatMessage invite, string goal) => OpenDuoPanel(invite, goal);

    private static string DuoModeLabel(int budget, bool automatic)
    {
        string title = budget switch
        {
            2 => L.Pick("Быстрая задача", "Quick task"),
            4 => L.Pick("Проект", "Project"),
            8 => L.Pick("Сложный проект", "Complex project"),
            _ => throw AgentContextChanged()
        };
        var pace = budget == 2 || automatic
            ? L.Pick("авто", "automatic")
            : L.Pick("с паузами", "step by step");
        return L.Pick($"{title} · {pace} · до {budget} запросов у каждого",
            $"{title} · {pace} · up to {budget} requests each");
    }

    private void OpenDuoPanel(ChatMessage? invite, string goal)
    {
        if (closed || TutorialOpen || account == null || current?.IsVault != false) return;
        var client = account;
        string roomId = current.Id, userId = me.Id;
        bool creating = invite == null;
        bool IsPeer(Person p) => !string.IsNullOrWhiteSpace(p.Id) && !p.Id.Any(char.IsWhiteSpace) && p.Id != userId &&
            !string.Equals(p.Id, "@all", StringComparison.OrdinalIgnoreCase);
        var peers = members.Where(IsPeer).ToArray();
        var author = invite == null ? null : peers.FirstOrDefault(p => p.Id == invite.SenderId);
        int invitedBudget = 2;
        bool invitedAutomatic = false;
        if (invite != null)
        {
            if (author == null || invite.RecipientId != userId || !DuoProtocol.TryRead(invite, out var parsed) ||
                parsed.Op != DuoOp.Invite || parsed.Body != goal)
            {
                ShowNotice(AgentContextChanged().Message);
                return;
            }
            invitedBudget = parsed.Budget;
            invitedAutomatic = parsed.Automatic;
        }

        var recipient = new ComboBox
        {
            Style = Look("TaskChoice"), IsEnabled = peers.Length != 0,
            Tag = peers.Length > 0 ? L.Pick("Выберите участника", "Choose a member")
                : L.Pick("Сначала пригласите участника в чат", "Invite someone to the chat first")
        };
        var mode = new ComboBox { Style = Look("TaskChoice") };
        // The quick task always runs to completion. The automatic flag applies only to project modes.
        (int Budget, bool Automatic)[] options = [(2, false), (4, false), (8, false), (4, true), (8, true)];
        (int Budget, bool Automatic) Options() => !creating ? (invitedBudget, invitedAutomatic)
            : mode.SelectedIndex >= 0 ? options[mode.SelectedIndex] : default;
        var task = new TextBox
        {
            IsReadOnly = !creating, Text = goal, MaxLength = DuoProtocol.GoalLimit,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 54, MaxHeight = 140
        };
        var approval = new CheckBox
        {
            IsChecked = false, Margin = new Thickness(0, 10, 0, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        var approvalText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        approvalText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        approval.Content = approvalText;

        DuoFiles? selected = null;
        Person? Partner() => creating ? (recipient.SelectedItem as ComboBoxItem)?.Tag as Person : author;
        string NormalizedGoal() => task.Text.Replace("\r\n", "\n").Trim();
        bool GoalValid() => (!creating || task.Text.Length <= DuoProtocol.GoalLimit) && DuoProtocol.IsGoal(NormalizedGoal());
        bool CurrentPanel() => !closed && account == client && me?.Id == userId &&
            current is { IsVault: false } && current.Id == roomId && People.Children.Contains(approval);

        async Task Submit()
        {
            if (!CurrentPanel() || Partner() is not Person peer || !IsPeer(peer) ||
                !peers.Contains(peer) || !members.Contains(peer) ||
                roomSettings?.Permissions is not { Ai: true, Direct: true })
            {
                approval.IsChecked = false;
                Confirm.IsEnabled = approval.IsEnabled = false;
                throw AgentContextChanged();
            }
            var (budget, automatic) = Options();
            if (!DuoProtocol.IsBudget(budget) || !GoalValid() || approval.IsChecked != true)
                throw new ChatError(L.Pick("Проверьте задачу и подтвердите участие.", "Review the task and confirm your consent."));
            // Consent is for this exact task, participant and attempt only.
            approval.IsChecked = false;
            selected?.Verify();
            if (invite == null) await SendDuoInvite(peer, NormalizedGoal(), budget, automatic, selected);
            else
            {
                if (peer.Id != invite.SenderId || invite.RecipientId != userId ||
                    task.Text.Replace("\r\n", "\n") != goal || !messages.Contains(invite)) throw AgentContextChanged();
                await AcceptDuoInvite(invite, selected);
            }
            if (CurrentPanel()) Dismiss();
        }

        Dialog(creating ? L.Pick("Связать ИИ · два Codex", "Connect AI · two Codex assistants")
                : L.Pick("Приглашение к совместной работе", "Invitation to work together"),
            creating ? L.Pick($"Чат «{current.Name}». Старт после согласия обоих участников.",
                $"Chat “{current.Name}”. Starts after both members agree.")
                : L.Pick($"Чат «{current.Name}». Вас приглашает {AgentName(author!)}.",
                    $"Chat “{current.Name}”. Invited by {AgentName(author!)}."),
            creating ? L.Pick("Отправить приглашение", "Send invitation") : L.Pick("Принять и начать", "Accept and start"),
            Submit, alternate: creating ? L.Pick("Отмена", "Cancel") : L.Pick("Закрыть", "Close"));
        confirmError = "task.execute-error";
        var width = DialogCard.MaxWidth;
        var height = PeopleScroll.MaxHeight;
        var padding = DialogCard.Padding;
        var style = Alternate.Style;
        resetTaskPanel = () =>
        {
            DialogCard.MaxWidth = width;
            DialogCard.Padding = padding;
            PeopleScroll.MaxHeight = height;
            Alternate.Style = style;
            Confirm.ClearValue(IsEnabledProperty);
        };
        DialogCard.MaxWidth = 652;
        DialogCard.Padding = new Thickness(22, 16, 22, 16);
        Alternate.Style = Look("Soft");
        PeopleScroll.MaxHeight = double.PositiveInfinity;
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        DialogBodyScroll.ScrollToTop();

        TextBlock Line(string text, string brush = "Ink")
        {
            var line = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
            line.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return line;
        }
        TextBlock Label(string text)
        {
            var label = Line(text);
            label.FontWeight = FontWeights.SemiBold;
            label.Margin = new Thickness(0, 0, 0, 5);
            return label;
        }

        if (creating)
        {
            string target = L.Pick("Кому отправить приглашение", "Who to invite");
            AutomationProperties.SetName(recipient, target);
            foreach (var member in peers)
                recipient.Items.Add(new ComboBoxItem { Content = AgentName(member), Tag = member, ToolTip = member.Id });
            // A one-to-one room has just one destination. Never infer a partner from the chat draft in a group.
            if (peers.Length == 1) recipient.SelectedIndex = 0;
            People.Children.Add(Label(target));
            recipient.Margin = new Thickness(0, 0, 0, 10);
            People.Children.Add(recipient);
            string modeLabel = L.Pick("Режим работы · без ограничения по времени", "Work mode · no time limit");
            AutomationProperties.SetName(mode, modeLabel);
            foreach (var (budget, automatic) in options)
                mode.Items.Add(new ComboBoxItem { Content = DuoModeLabel(budget, automatic), Tag = budget });
            mode.SelectedIndex = 0;
            mode.Margin = new Thickness(0, 0, 0, 8);
            People.Children.Add(Label(modeLabel));
            People.Children.Add(mode);
        }
        else
        {
            var modeSummary = Line(DuoModeLabel(invitedBudget, invitedAutomatic) + L.Pick(" · без ограничения по времени", " · no time limit"), "Accent");
            modeSummary.FontWeight = FontWeights.SemiBold;
            var badge = new Border
            {
                Child = modeSummary, CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10)
            };
            badge.SetResourceReference(Border.BackgroundProperty, "Tint");
            People.Children.Add(badge);
        }

        string prompt = creating ? L.Pick("Что нужно решить?", "What would you like to solve?")
            : L.Pick("Задача от участника", "Task from the other member");
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var count = Line("", "Muted");
        DockPanel.SetDock(count, Dock.Right);
        heading.Children.Add(count);
        var taskLabel = Label(prompt);
        taskLabel.Margin = new Thickness(0, 0, 12, 0);
        heading.Children.Add(taskLabel);
        People.Children.Add(heading);
        AutomationProperties.SetName(task, prompt);
        var editor = new Border
        {
            Style = Look("Round"), Child = task, Padding = new Thickness(11, 8, 11, 8), Margin = new Thickness(0, 0, 0, 6)
        };
        editor.SetResourceReference(Border.BackgroundProperty, creating ? "Canvas" : "Tint");
        People.Children.Add(editor);

        // The text excerpt is shared with both assistants. A local folder is a separate choice.
        var actions = new WrapPanel();
        if (invite == null)
        {
            var excerpt = DuoFileButton(task);
            excerpt.Content = L.Pick("Текст из файла…", "Text from file…");
            excerpt.ToolTip = L.Pick("Вставить фрагмент UTF-8 до 32 КиБ прямо в задачу для обоих Codex.",
                "Insert an excerpt from a UTF-8 file up to 32 KiB into the task for both assistants.");
            actions.Children.Add(excerpt);
        }
        else
        {
            var decline = new Button
            {
                Content = L.Pick("Отклонить приглашение", "Decline invitation"), Style = Look("Soft"),
                HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4),
                ToolTip = L.Pick("Сообщить об отказе лично отправителю. «Закрыть» оставит приглашение без ответа.",
                    "Tell the sender privately that you declined. Close leaves the invitation unanswered.")
            };
            decline.Click += async (_, _) => await Run(async () =>
            {
                if (!CurrentPanel() || author == null || !members.Contains(author)) throw AgentContextChanged();
                approval.IsChecked = false;
                await DeclineDuoInvite(invite);
                if (!CurrentPanel()) return;
                Dismiss();
                ShowNotice(L.Pick("Приглашение отклонено.", "Invitation declined."));
                await RefreshAfterReply(declined: true);
            }, true, "task.execute-error");
            actions.Children.Add(decline);
        }
        var folder = new Button
        {
            Style = Look("Soft"), HorizontalAlignment = HorizontalAlignment.Left,
            MinHeight = 30, Padding = new Thickness(10,4,10,4), Margin = new Thickness(6,0,0,0),
            ToolTip = L.Pick("Разрешить своему Codex читать выбранные тексты из папки и предложить правки. Каждый ответ вы проверите сами.",
                "Let your Codex review selected texts in a folder and suggest changes. You will review each reply.")
        };
        AutomationProperties.SetAutomationId(folder, "DuoFolder");
        actions.Children.Add(folder);
        People.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { actions } });

        var warning = Line(L.Pick("Используйте обычный текст без служебных меток, табуляции и скрытых символов.",
            "Use plain text without control markers, tabs or hidden characters."), "Accent");
        warning.Margin = new Thickness(0, 0, 0, 8);
        People.Children.Add(warning);
        var plan = Line("", "Accent");
        plan.FontWeight = FontWeights.SemiBold;
        People.Children.Add(plan);
        var limits = Line("", "Muted");
        limits.Margin = new Thickness(0, 5, 0, 5);
        People.Children.Add(limits);
        People.Children.Add(Line(L.Pick("Держите чат открытым. Любой участник может нажать «Остановить».",
            "Keep this chat open. Either member can select Stop.")));
        People.Children.Add(approval);
        var phases = Line("", "Muted");
        var details = new Expander
        {
            Header = L.Pick("Как проходит задача", "How the task works"),
            IsExpanded = false, Margin = new Thickness(0, 4, 0, 2), Content = phases
        };
        details.SetResourceReference(Control.ForegroundProperty, "Ink");
        phases.Margin = new Thickness(18, 5, 0, 0);
        People.Children.Add(details);
        void Update()
        {
            if (!People.Children.Contains(approval)) return;
            if (!CurrentPanel())
            {
                Confirm.IsEnabled = approval.IsEnabled = false;
                if (approval.IsChecked == true) approval.IsChecked = false;
                return;
            }
            var partner = Partner();
            var (budget, automatic) = Options();
            bool valid = GoalValid();
            string value = creating ? task.Text : goal;
            int chars = DuoProtocol.Count(value), left = DuoProtocol.GoalLimit - value.Length;
            count.Text = chars == value.Length ? $"{chars} / {DuoProtocol.GoalLimit}" :
                L.Pick($"{chars} знаков · осталось {left} ед.", $"{chars} chars · {left} units left");
            bool permitted = roomSettings?.Permissions is { Ai: true, Direct: true };
            warning.Text = permitted
                ? L.Pick("Используйте обычный текст без служебных меток, табуляции и скрытых символов.",
                    "Use plain text without control markers, tabs or hidden characters.")
                : L.Pick("Для связи нужны права на личные сообщения и ИИ.", "Direct messages and AI must be allowed in this chat.");
            warning.Visibility = Vis(!permitted || !valid && !string.IsNullOrWhiteSpace(task.Text));
            phases.Text = budget switch
            {
                2 => L.Pick("4 шага · Решение, проверка, правки и итог.", "4 steps · Propose, review, revise and summarize."),
                4 => L.Pick("8 шагов · Сначала разбор задачи и проверка плана.", "8 steps · Start with a breakdown and plan review."),
                8 => L.Pick("16 шагов · Сравнение вариантов, риски, решение и проверка.", "16 steps · Compare options, assess risks, solve and review."),
                _ => ""
            };
            folder.Content = selected == null ? L.Pick("Моя папка…", "My folder…") :
                L.Pick($"Отключить папку · {selected.Files.Count}", $"Remove folder · {selected.Files.Count}");
            limits.Text = selected == null
                ? L.Pick("Оба участника и облачные модели видят задачу, уточнения и ответы.",
                    "Both members and cloud models see the task, notes and replies.")
                : L.Pick("Задача и ответы общие. Тексты папки получит только ваш облачный Codex. Правки на ПК требуют отдельного согласия.",
                    "Both members share the task and replies. Only your cloud Codex receives folder texts. Local edits require separate approval.");
            plan.Text = selected != null && (budget == 2 || automatic)
                ? L.Pick("Авто · ваши ответы с проверкой", "Automatic · review your replies")
                : budget == 2 || automatic
                    ? L.Pick("Два Codex отвечают по очереди без пауз.", "Both assistants take turns without pauses.")
                    : L.Pick("После шага любой из вас нажимает «Дальше».", "Either member can select Continue after a step.");
            string to = partner == null ? L.Pick("выбранному участнику", "the other member")
                : L.Pick($"участнику «{AgentName(partner)}»", AgentName(partner));
            approvalText.Text = selected != null ? L.Pick(
                $"Разрешаю до {budget} запросов моего Codex с выбранными текстами. Ответы лично {to} только после моей проверки.",
                $"Allow up to {budget} requests by my Codex with the selected texts. I will review each private reply to {to}.")
                : L.Pick(
                $"Разрешаю до {budget} запросов моего Codex на эту задачу и автоматическую отправку каждого ответа лично {to}.",
                $"For this task only, allow up to {budget} requests from my Codex and automatically send each reply privately to {to}.");
            AutomationProperties.SetName(approval, approvalText.Text);
            bool ready = partner != null && members.Contains(partner) && valid && DuoProtocol.IsBudget(budget) &&
                permitted;
            approval.IsEnabled = ready;
            if (!ready && approval.IsChecked == true) approval.IsChecked = false;
            Confirm.IsEnabled = ready && approval.IsChecked == true;
        }
        void Changed()
        {
            approval.IsChecked = false;
            Update();
        }
        folder.Click += (_, _) =>
        {
            if (!CurrentPanel()) return;
            approval.IsChecked = false;
            if (selected == null)
            {
#if SHARED_GPT_SMOKE
                var choice = duoTestPick?.Invoke();
#else
                var choice = PickDuoFiles();
#endif
                if (!CurrentPanel()) return;
                selected = choice;
            }
            else selected = null;
            Changed();
        };
        recipient.SelectionChanged += (_, _) => { selected = null; Changed(); };
        mode.SelectionChanged += (_, _) => Changed();
        task.TextChanged += (_, _) => Changed();
        approval.Checked += (_, _) => Update();
        approval.Unchecked += (_, _) => Update();
        Update();
        if (creating && peers.Length > 1) recipient.Focus();
        else task.Focus();
    }

#if SHARED_GPT_SMOKE
    internal void CheckDuoPanel(Action<string> snapshot)
    {
        if (account == null || current?.IsVault != false || Shade.Visibility == Visibility.Visible || working)
            throw new Exception("Duo requires an active chat without another dialog");
        string suffix = L.English ? "-en" : "";
        var partner = members.First(x => x.Id != me.Id);
        var original = (Draft.Text, selected, attachment, retry, current, account);
        var dimensions = (DialogCard.MaxWidth, DialogCard.Padding, PeopleScroll.MaxHeight, Alternate.Style);
        var before = messages.ToArray();
        TextBox Goal() => People.Children.OfType<Border>().Select(b => b.Child).OfType<TextBox>().Single();
        CheckBox Consent() => People.Children.OfType<CheckBox>().Single();
        void CloseAndCheck()
        {
            if (alternateAction != null) throw new Exception("Duo cancellation must not have a send action");
            Alternate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (Shade.Visibility != Visibility.Collapsed || confirmAction != null || resetTaskPanel != null ||
                original != (Draft.Text, selected, attachment, retry, current, account) || !messages.SequenceEqual(before) ||
                dimensions != (DialogCard.MaxWidth, DialogCard.Padding, PeopleScroll.MaxHeight, Alternate.Style))
                throw new Exception("Duo dismissal changed a draft, the conversation or dialog styles");
        }

        var savedMembers = members;
        try
        {
            members = [me, partner];
            ShowDuoCreate();
            var pair = People.Children.OfType<ComboBox>().First();
            if (pair.SelectedItem is not ComboBoxItem { Tag: Person chosen, Content: string label } ||
                chosen != partner || label != AgentName(partner) || !AutomationProperties.GetName(Consent()).Contains(label) ||
                Consent().IsChecked != false || Confirm.IsEnabled) throw new Exception("Duo single partner or consent default");
            CloseAndCheck();

            var other = new Person(Guid.NewGuid().ToString("N"), partner.Name);
            members = [me, partner, other];
            ShowDuoCreate();
            var group = People.Children.OfType<ComboBox>().First();
            Goal().Text = "Test";
            if (group.Items.Count != 2 || group.SelectedIndex >= 0 || Consent().IsEnabled || Confirm.IsEnabled)
                throw new Exception("Duo group recipient must be explicit");
            group.SelectedIndex = 0;
            Consent().IsChecked = true;
            group.SelectedIndex = 1;
            if (Consent().IsChecked != false || Confirm.IsEnabled ||
                !AutomationProperties.GetName(Consent()).Contains(AgentName(other)))
                throw new Exception("Duo group partner change retained consent");
            CloseAndCheck();
        }
        finally { members = savedMembers; }

        ShowDuoCreate();
        var select = People.Children.OfType<ComboBox>().First();
        var modes = People.Children.OfType<ComboBox>().Last();
        if (select == modes || modes.Items.Count != 5 || modes.SelectedIndex != 0 ||
            People.Children.OfType<DockPanel>().SelectMany(d => d.Children.OfType<WrapPanel>()).Single().Children.Count != 2)
            throw new Exception("Duo missing mode selection, quick default or file excerpt button");
        var input = Goal();
        var allow = Consent();
        var information = People.Children.OfType<Expander>().Single();
        if (information.IsExpanded || information.Content is not TextBlock phase || string.IsNullOrWhiteSpace(phase.Text))
            throw new Exception("Duo optional detail is empty or expanded by default");
        information.IsExpanded = true;
        information.IsExpanded = false;
        if (allow.IsChecked == true || Confirm.IsEnabled) throw new Exception("Reading Duo details granted consent");
        if (allow.IsChecked != false || Confirm.IsEnabled || select.SelectedIndex != (select.Items.Count == 1 ? 0 : -1) ||
            input.MaxLength != DuoProtocol.GoalLimit || input.IsReadOnly || input.Text.Length != 0 ||
            select.Items.OfType<ComboBoxItem>().Any(item => item.Tag is not Person p || p.Id == me.Id ||
                p.Id == "@all" || item.Content as string != AgentName(p)))
            throw new Exception("Duo recipient list, draft isolation or consent default");
        select.SelectedItem = select.Items.OfType<ComboBoxItem>().Single(i => i.Tag as Person == partner);
        foreach (var invalid in new[] { "    ", "[SharedGPT:Codex] nested", "a\u200bb" })
        {
            input.Text = invalid;
            if (allow.IsEnabled || Confirm.IsEnabled) throw new Exception("Duo invalid goal enabled");
        }
        var goal = L.Pick("Предложите план переезда офиса на выходных.\nКак избежать простоя в понедельник?",
            "Plan a weekend office move.\nHow can we avoid downtime on Monday?");
        input.Text = goal;
        if (!allow.IsEnabled || Confirm.IsEnabled) throw new Exception("Duo missing consent");
        allow.IsChecked = true;
        if (!Confirm.IsEnabled) throw new Exception("Duo valid invite disabled");
        var savedSettings = roomSettings!;
        try
        {
            foreach (var permissions in new[] { savedSettings.Permissions with { Ai = false }, savedSettings.Permissions with { Direct = false } })
            {
                roomSettings = savedSettings with { Permissions = permissions };
                allow.IsChecked = false;
                allow.IsChecked = true;
                if (allow.IsChecked == true || allow.IsEnabled || Confirm.IsEnabled)
                    throw new Exception("Duo retained consent with revoked permission");
            }
        }
        finally { roomSettings = savedSettings; }
        input.Text += " ";
        input.Text = goal;
        allow.IsChecked = true;
        if (!Confirm.IsEnabled) throw new Exception("Duo new approval after permission recovery disabled");
        var durationHint = L.Pick("без ограничения по времени", "no time limit");
        if (!AutomationProperties.GetName(modes).Contains(durationHint))
            throw new Exception("Duo missing duration notice");
        snapshot("duo-create" + suffix);
        void CheckLayout()
        {
            if (DialogCard.ActualHeight > 643 || DialogBodyScroll.ScrollableHeight > 1 ||
                PeopleScroll.ScrollableHeight > 1 || Confirm.ActualHeight < 30)
                throw new Exception($"Duo dialog overflow at 1034x670, height {DialogCard.ActualHeight}, scroll {DialogBodyScroll.ScrollableHeight}");
        }
        CheckLayout();
        foreach (var (index, budget, automatic) in new[] { (1, 4, false), (3, 4, true), (2, 8, false), (4, 8, true), (0, 2, false) })
        {
            modes.SelectedIndex = index;
            if (modes.SelectedItem is not ComboBoxItem mode || mode.Content as string != DuoModeLabel(budget, automatic) ||
                !AutomationProperties.GetName(allow).Contains(budget.ToString()) || allow.IsChecked != false || Confirm.IsEnabled)
                throw new Exception("Duo mode changed without updating consent");
            allow.IsChecked = true;
            if (!Confirm.IsEnabled) throw new Exception("Duo valid project disabled");
            if (index == 2 || index == 4)
            {
                snapshot((automatic ? "duo-auto" : "duo-paused") + suffix);
                CheckLayout();
            }
        }
        input.Text += "!";
        if (allow.IsChecked != false || Confirm.IsEnabled) throw new Exception("Duo edit retained consent");
        allow.IsChecked = true;
        select.SelectedIndex = -1;
        if (allow.IsChecked != false || Confirm.IsEnabled) throw new Exception("Duo partner change retained consent");
        // Simulate stale UI synchronously, without invoking any network action.
        select.SelectedItem = select.Items.OfType<ComboBoxItem>().Single(i => i.Tag as Person == partner);
        try
        {
            current = null;
            allow.IsChecked = true;
            if (Confirm.IsEnabled) throw new Exception("Duo stale room accepted");
            current = original.current;
            allow.IsChecked = false;
            account = null;
            allow.IsChecked = true;
            if (Confirm.IsEnabled) throw new Exception("Duo stale account accepted");
        }
        finally { current = original.current; account = original.account; }
        CloseAndCheck();

        foreach (var (budget, automatic) in new[] { (2, false), (4, false), (8, true) })
        {
            var wire = DuoProtocol.Encode(new DuoFrame(DuoOp.Invite, Guid.NewGuid().ToString("N"), 0, goal,
                Budget: budget, Automatic: automatic));
            var request = new ChatMessage(Guid.NewGuid().ToString(), partner.Id, me.Id, wire,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null, "chat");
            ShowDuoInvite(request, goal);
            var preview = Goal();
            var approve = Consent();
            var summary = People.Children.OfType<Border>().Select(b => b.Child).OfType<TextBlock>().Single();
            if (!DialogInfo.Text.Contains(AgentName(partner)) || !preview.IsReadOnly ||
                preview.Text.Replace("\r\n", "\n") != goal || preview.VerticalScrollBarVisibility != ScrollBarVisibility.Auto ||
                !summary.Text.StartsWith(DuoModeLabel(budget, automatic)) || !summary.Text.EndsWith(durationHint) ||
                People.Children.OfType<ComboBox>().Any() ||
                People.Children.OfType<DockPanel>().SelectMany(d => d.Children.OfType<WrapPanel>()).Single().Children.OfType<Button>().First().Content as string !=
                    L.Pick("Отклонить приглашение", "Decline invitation") ||
                !AutomationProperties.GetName(approve).Contains(budget.ToString()) || Confirm.IsEnabled || approve.IsChecked != false)
                throw new Exception("Duo invite preview, fixed budget, pace or consent default");
            snapshot((budget == 2 ? "duo-invite" : $"duo-invite-{budget}") + suffix);
            CheckLayout();
            approve.IsChecked = true;
            if (!Confirm.IsEnabled) throw new Exception("Duo acceptance disabled");
            CloseAndCheck();
        }
        Console.WriteLine("OK Duo dialog " + (L.English ? "EN" : "RU") +
            ", single partner, explicit group choice, budgets, pace, consent reset, fixed invite, layout, close without sending, draft unchanged");
    }
#endif
}
