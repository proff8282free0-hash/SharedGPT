using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SharedChat;

internal sealed class StaleAgentTaskException : Exception { }

public partial class MainWindow
{
    private readonly HashSet<(string Account, string Room, string Engine)> agentConnections = [];
    private CancellationTokenSource? activeAgentTask;
    private bool AgentTaskBusy => activeAgentTask != null || duo != null;

    private void ResetAgentTasks()
    {
        LeaveDuo();
        reviewDrafts.Clear();
        agentConnections.Clear();
        RevokeAgentTrust();
        activeAgentTask?.Cancel();
    }

    private bool IsAgentConnected(string engine) => !closed && account != null && current is { IsVault: false }
        && agentConnections.Contains((me.Id, current.Id, engine));

    private static ChatError AgentContextChanged() => new(L.Pick(
        "Проверьте чат, участников, права и подключение модели.",
        "Check the chat, members, permissions and model connection."));

    private static string AgentName(Person person) => person.Name + " · " + person.Id[^Math.Min(8, person.Id.Length)..];

    private CheckBox ReplyConsent(bool future)
    {
        string label = future
            ? L.Pick("Отправлять автору ответы на следующие задачи без проверки (до 5)",
                "Send replies to the sender without review for up to 5 future tasks")
            : L.Pick("Отправить ответ автору лично без проверки",
                "Send the reply privately to the sender without review");
        var consent = new CheckBox
        {
            IsChecked = false, Margin = new Thickness(0, 4, 0, 8),
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Foreground = Color("Ink") }
        };
        AutomationProperties.SetName(consent, label);
        return consent;
    }

    private void ValidateAgentDraft(string text)
    {
        if (ComputerHelp.HasMarker(text))
        {
            if (selected == null || selected.Id == me.Id || current?.IsVault != false ||
                roomSettings?.Permissions is not { Direct: true, Ai: true })
                throw new ChatError(L.Pick("Для помощи на ПК выберите участника и проверьте права на личные задания ИИ.",
                    "Choose a member and check your permission to send private AI tasks."));
            if (attachment != null) throw ComputerHelp.TextOnly();
            if (!ComputerHelp.TryParse(text, out _)) throw ComputerHelp.InvalidRequest();
            return;
        }
        if (!(text.StartsWith(AgentExecution.Prefix("Codex"), StringComparison.OrdinalIgnoreCase) ||
              text.StartsWith(AgentExecution.Prefix("Classic"), StringComparison.OrdinalIgnoreCase))) return;
        if (selected == null || selected.Id == me.Id || current?.IsVault != false)
            throw new ChatError(L.Pick("Выберите получателя задания.", "Select a task recipient."));
        if (!AgentExecution.TryParse(text, out _, out _))
            throw new ChatError(L.Pick("Напишите задание со второй строки.", "Enter a task on the second line."));
        if (attachment != null) AgentExecution.CheckFile(attachment.Name, attachment.Size);
        if (AgentExecution.TryParse(text, out var engine, out var task) && engine == "Codex" && LayoutRequest.Reserved(task))
        {
            if (attachment == null) LayoutRequest.Parse(task, null);
            else if (task is not ("/apply" or "/check")) throw new ChatError(L.Pick(
                "Уберите текст под командой, если образец уже приложен файлом.", "Remove the inline sample if a file is attached."));
        }
    }

    private bool CanReceiveAgentTask(ChatMessage message, string engine) =>
        IsAgentConnected(engine) && message.RecipientId == me.Id && message.SenderId != me.Id &&
        members.Any(p => p.Id == message.SenderId) && messages.Contains(message) &&
        roomSettings?.Permissions is { Ai: true, Direct: true } rights &&
        (message.File == null || rights.Files) &&
        AgentExecution.TryParse(message.Text, out var actual, out _) && engine == actual;

    private async Task<Person> VerifyAgentPeer(string id, bool file, CancellationToken token,
        AgentTrustSession? grant = null, ChatMessage? unclaimed = null)
    {
        token.ThrowIfCancellationRequested();
        if (closed || account == null || current?.IsVault != false || id == me.Id ||
            members.FirstOrDefault(x => x.Id == id) is not Person person) throw AgentContextChanged();
        var client = account;
        string roomId = current.Id, userId = me.Id;
        var history = await client.Read(roomId, ct: token);
        token.ThrowIfCancellationRequested();
        if (closed || client != account || current?.Id != roomId || me.Id != userId ||
            history.Settings?.Permissions is not { Ai: true, Direct: true } permissions ||
            (file && !permissions.Files) || history.Members == null || !history.Members.Contains(person) ||
            !history.Members.Any(p => p?.Id == userId) || !members.Contains(person)) throw AgentContextChanged();
        if (grant != null)
        {
            if (grant != agentTrust || !TrustStillValid(grant) || history.Settings.Version != grant.RoomVersion)
                throw AgentContextChanged();
            // The server omits "sent" from the status map. Absence of both
            // message and status is not evidence that a task is unclaimed.
            if (unclaimed != null && (!history.Messages.Contains(unclaimed) ||
                !AgentTrustSession.Fresh(history.TaskStates?.GetValueOrDefault(unclaimed.Id))))
                throw new StaleAgentTaskException();
        }
        return person;
    }

    private void OnAgentTasks(object sender, RoutedEventArgs e)
    {
        if (working || closed || TutorialOpen || account == null || current?.IsVault != false) return;
        string roomId = current.Id, userId = me.Id;
        var recipient = new ComboBox { Style = Look("TaskChoice") };
        var help = L.Pick("Помощь на ПК · Codex", "PC help · Codex");
        var check = L.Pick("Сверить файлы · Codex", "Check file layout · Codex");
        var move = L.Pick("Перенести по образцу · Codex", "Apply file layout · Codex");
        var setup = L.Pick("Установка и настройка · Codex", "Installation and setup · Codex");
        int DraftMode()
        {
            if (ComputerHelp.HasMarker(Draft.Text)) return 2;
            if (Draft.Text.StartsWith(AgentExecution.Prefix("Classic"), StringComparison.OrdinalIgnoreCase)) return 1;
            if (!AgentExecution.TryParse(Draft.Text, out _, out var text)) return 0;
            if (SetupRequest(text)) return 5;
            if (LayoutRequest.Reserved(text))
                return LayoutRequest.CommandStart(text).StartsWith("/apply", StringComparison.OrdinalIgnoreCase) ? 4 : 3;
            return 0;
        }
        var engine = new ComboBox
        {
            Style = Look("TaskChoice"), ItemsSource = new[] { "Codex", "Classic", help, check, move, setup },
            SelectedIndex = DraftMode()
        };
        var label = L.Pick("Кому", "To");
        var modelLabel = L.Pick("Кто выполнит", "Assistant or task type");
        AutomationProperties.SetName(recipient, label);
        AutomationProperties.SetName(engine, modelLabel);
        foreach (var member in members.Where(m => m.Id != userId))
        {
            var item = new ComboBoxItem { Content = AgentName(member), Tag = member, ToolTip = member.Id };
            recipient.Items.Add(item);
            if (selected?.Id == member.Id) recipient.SelectedItem = item;
        }
        Dialog(L.Pick("Задания ИИ", "AI tasks"),
            L.Pick($"Чат «{current.Name}»", $"Chat “{current.Name}”"),
            L.Pick("Создать черновик", "Create draft"), async () =>
            {
                if (recipient.SelectedItem is not ComboBoxItem { Tag: Person target } ||
                    engine.SelectedItem is not string model)
                    throw new ChatError(L.Pick("Выберите участника чата.", "Select a chat member."));
                if (roomId != current?.Id || me.Id != userId) throw AgentContextChanged();
                int before = DraftMode();
                if (before >= 3 && engine.SelectedIndex != before &&
                    !(before is 3 or 4 && engine.SelectedIndex is 3 or 4))
                    throw new ChatError(L.Pick("Сначала закройте окно и очистите прежний черновик с вложением. Образец и задача не перенесены в другой режим.",
                        "Close this window and clear the previous draft and attachment first. The sample and task were not transferred to another mode."));
                if (model == help && attachment != null) throw ComputerHelp.TextOnly();
                if (attachment != null) AgentExecution.CheckFile(attachment.Name, attachment.Size);
                var person = await VerifyAgentPeer(target.Id, attachment != null, CancellationToken.None);
                if (person != target) throw AgentContextChanged();
                var body = Draft.Text;
                if (AgentExecution.TryParse(body, out _, out var existing) || ComputerHelp.TryParse(body, out existing))
                    body = existing;
                else if (body.Trim() is "[SharedGPT:Codex]" or "[SharedGPT:Classic]" or ComputerHelp.Marker) body = "";
                string mode = model == check ? "/check" : model == move ? "/apply" : model == setup ? "/setup" : "";
                if (mode.Length > 0)
                {
                    var lines = body.Replace("\r\n", "\n").Split('\n', 2);
                    if (lines[0] is "/check" or "/apply" or "/setup") body = lines.Length == 1 ? "" : lines[1];
                    body = mode + (body.Length == 0 && attachment != null ? "" : "\r\n" + body);
                    model = "Codex";
                }
                string text = (model == help ? ComputerHelp.Marker : AgentExecution.Prefix(model)) + "\r\n" + body;
                if (text.Length > Draft.MaxLength) throw new ChatError(L.Pick(
                    "Сократите текст задания.", "Shorten the task text."));
                SetAgentDraft(person, text);
            });
        // Keep one scroll area for the form. The header and draft controls stay reachable.
        var maxWidth = DialogCard.MaxWidth;
        var maxHeight = PeopleScroll.MaxHeight;
        var padding = DialogCard.Padding;
        var alternateStyle = Alternate.Style;
        resetTaskPanel = () =>
        {
            DialogCard.MaxWidth = maxWidth;
            DialogCard.Padding = padding;
            PeopleScroll.MaxHeight = maxHeight;
            Alternate.Style = alternateStyle;
            Alternate.ClearValue(Button.BorderBrushProperty);
            Confirm.ClearValue(IsEnabledProperty);
        };
        DialogCard.MaxWidth = 536;
        DialogCard.Padding = new Thickness(20, 16, 20, 18);
        PeopleScroll.MaxHeight = double.PositiveInfinity;
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        DialogBodyScroll.ScrollToTop();
        Alternate.Style = Look("Soft");
        Alternate.BorderBrush = Color("Outline");
        TaskGuideButton.Content = L.Pick("Обучение", "Tutorial");

        void Label(string text, double top = 0, bool heading = false)
        {
            People.Children.Add(new TextBlock
            {
                Text = text, FontSize = heading ? 17 : 14, FontWeight = FontWeights.SemiBold,
                Foreground = Color("Ink"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 5)
            });
        }
        AddInboxShortcut();
        Label(L.Pick("Новое личное задание", "New private task"), heading: true);
        Label(label, 3);
        recipient.Tag = recipient.Items.Count == 0 ? L.Pick("В чате пока только вы", "You’re the only member")
            : L.Pick("Выберите участника", "Choose a member");
        recipient.IsEnabled = recipient.Items.Count != 0;
        People.Children.Add(recipient);
        string trustLabel = L.Pick("Разрешить задания от участника…", "Allow tasks from this member…");
        var trust = new Button { Style = Look("Soft"), Margin = new Thickness(0,5,0,2),
            Content = new TextBlock { Text = trustLabel, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } };
        AutomationProperties.SetName(trust, trustLabel);
        trust.Click += (_, _) =>
        {
            if (recipient.SelectedItem is ComboBoxItem { Tag: Person member }) EnableAgentTrust(member);
        };
        Label(modelLabel, 8);
        People.Children.Add(engine);
        var hint = new TextBlock
        {
            Foreground = Color("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 19, Margin = new Thickness(0, 9, 0, 2)
        };
        void DescribeTask()
        {
            Confirm.IsEnabled = recipient.SelectedIndex >= 0;
            trust.IsEnabled = Confirm.IsEnabled;
            hint.Text = recipient.Items.Count == 0
                ? L.Pick("Сначала пригласите участника в чат.", "Invite someone to the chat first.")
                : engine.SelectedIndex is 3 or 4
                ? L.Pick("Нужны Preview 11 или новее и разрешение получателя. Образец — с третьей строки или в TXT. Старые версии могут передать текст в облако.",
                    "Requires Preview 11 or later and the recipient’s permission. Sample on line three or in a TXT file. Older versions can forward this text to the cloud.")
                : engine.SelectedIndex == 5
                ? L.Pick("Опишите программу и настройки. Владелец ПК установит и проверит программу по инструкции Codex.",
                    "Describe the app and settings. The PC owner installs and verifies it using Codex instructions.")
                : engine.SelectedItem as string == help
                ? L.Pick("В черновике опишите проблему со второй строки, без файлов. Получатель сам решит, открыть ли запрос в Codex.",
                    "Describe the issue on the second line of the draft. Text only. The recipient chooses whether to open it in Codex.")
                : L.Pick("Допишите личный черновик со второй строки, проверьте адресата и отправьте. Один файл UTF-8: TXT, MD, JSON или CSV до 32 КиБ.",
                    "Finish the private draft on line two, check the recipient and send. One UTF-8 TXT, MD, JSON or CSV file up to 32 KiB.");
        }
        DescribeTask();
        engine.SelectionChanged += (_, _) => DescribeTask();
        recipient.SelectionChanged += (_, _) => DescribeTask();
        People.Children.Add(hint);
        People.Children.Add(new Border { Background = Color("Outline"), Height = 1, Margin = new Thickness(0, 16, 0, 12) });
        Label(L.Pick("Принимать задания", "Receive tasks"), heading: true);
        var incoming = new TextBlock
        {
            Foreground = Color("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 19, Margin = new Thickness(0, 0, 0, 10)
        };
        AutomationProperties.SetLiveSetting(incoming, AutomationLiveSetting.Polite);
        People.Children.Add(incoming);
        void UpdateIncoming()
        {
            bool codexOn = IsAgentConnected("Codex"), classicOn = IsAgentConnected("Classic");
            var status = (codexOn, classicOn) switch
            {
                (true, true) => L.Pick("В этом чате подключены Codex и Classic.", "Codex and Classic are connected to this chat."),
                (true, false) => L.Pick("В этом чате подключён Codex.", "Codex is connected to this chat."),
                (false, true) => L.Pick("В этом чате подключён Classic.", "Classic is connected to this chat."),
                _ => L.Pick("Подключите помощника, чтобы принимать задания в этом чате.", "Connect an assistant to receive tasks in this chat.")
            };
            incoming.Text = status + L.Pick(" По умолчанию запуск подтверждаете вы.", " By default, you approve each task before it runs.");
        }
        UpdateIncoming();
        var connections = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        People.Children.Add(connections);
        var trustPanel = new StackPanel();
        AddAgentTrustControls(trustPanel);
        People.Children.Add(trustPanel);

        Button Connection(string model)
        {
            var button = new Button
            {
                Style = Look("Soft"), MinHeight = 40, Padding = new Thickness(5, 6, 5, 6),
                Margin = model == "Codex" ? new Thickness(0, 0, 5, 0) : new Thickness(5, 0, 0, 0)
            };
            AutomationProperties.SetAutomationId(button, "Task" + model);
            void Update()
            {
                bool connected = IsAgentConnected(model);
                string action = connected ? L.Pick("Отключить", "Disconnect") : L.Pick("Подключить", "Connect");
                string title = $"{action} {model}";
                string state = connected ? L.Pick("Подключён", "Connected") : L.Pick("Отключён", "Disconnected");
                button.Background = Color(connected ? "Canvas" : "Tint");
                button.BorderBrush = Color(connected ? "Accent" : "Outline");
                button.Foreground = Color("Accent");
                button.Content = new TextBlock { Text = title, TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap };
                button.ToolTip = L.Pick($"{model} · {state}. Нажмите, чтобы {action.ToLowerInvariant()} в этом чате.",
                    $"{model} · {state}. Select to {action.ToLowerInvariant()} in this chat.");
                AutomationProperties.SetName(button, title);
                AutomationProperties.SetItemStatus(button, state);
            }
            button.Click += (_, _) =>
            {
                if (current?.Id != roomId || account == null || userId != me.Id || working || closed || TutorialOpen) return;
                if (IsAgentConnected(model))
                {
                    if (model == "Codex")
                    {
                        RevokeAgentTrust();
                        trustPanel.Children.Clear();
                    }
                    agentConnections.Remove((userId, roomId, model));
                }
                else agentConnections.Add((userId, roomId, model));
                Update();
                UpdateIncoming();
            };
            Update();
            connections.Children.Add(button);
            return button;
        }
        var codex = Connection("Codex");
        var classic = Connection("Classic");
        People.Children.Add(trust);
        AddChangeList(People);

        BindTaskGuide(TaskGuideButton, codex, classic, trust, recipient, engine);
        if (recipient.IsEnabled) recipient.Focus();
        else codex.Focus();
    }

    private Action? resetTaskPanel;

    private void EndTaskPanel()
    {
        resetTaskPanel?.Invoke();
        resetTaskPanel = null;
    }

    private void SetAgentDraft(Person person, string text)
    {
        selected = person;
        retry = null;
        DisplayRecipient();
        Draft.Text = text;
        Draft.CaretIndex = Draft.Text.Length;
        Dismiss();
    }

    private void AddAgentTaskButton(StackPanel container, ChatMessage message)
    {
        if (ComputerHelp.HasMarker(message.Text))
        {
            AddComputerHelpButton(container, message);
            return;
        }
        if (current?.IsVault != false || message.RecipientId != me.Id || message.SenderId == me.Id ||
            !AgentExecution.TryParse(message.Text, out var model, out var task) ||
            !AgentAttempt.Eligible(message, me.Id)) return;
        var review = new Button
        {
            Content = L.Pick($"Проверить задание · {model}", $"Review task · {model}"),
            Style = Look("Soft"), HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 2), Padding = new Thickness(9, 6, 9, 6)
        };
        review.Click += async (sender, e) =>
        {
            if (HasTrustedTask(message) || !IsAgentConnected(model))
            {
                bool trusted = HasTrustedTask(message);
                if (trusted) OnAgentTasks(sender, e);
                else ShowTaskInbox(true);
                ShowNotice(trusted ? L.Pick("Задание уже принято.", "Task already accepted.") :
                    L.Pick($"У задания выберите «Подключить {model} и проверить».", $"Select Connect {model} and review on the task."));
                return;
            }
            LocalReports.Event("task.review");
            await Run(() => ReviewAgentTask(message, model, task), failureCode: "task.review-error");
        };
        if (taskReceipts.TryGetValue(message.Id, out var receipt)) receipt.BindReview(review);
        container.Children.Add(review);
    }

    private void ConfigureTaskReviewPanel()
    {
        double width = DialogCard.MaxWidth, height = PeopleScroll.MaxHeight, infoHeight = InfoScroll.MaxHeight;
        resetTaskPanel = () =>
        {
            DialogCard.MaxWidth = width;
            PeopleScroll.MaxHeight = height;
            InfoScroll.MaxHeight = infoHeight;
            Confirm.ClearValue(IsEnabledProperty);
        };
        DialogCard.MaxWidth = 544;
        PeopleScroll.MaxHeight = InfoScroll.MaxHeight = double.PositiveInfinity;
        DialogBodyScroll.ScrollToTop();
    }

    private TextBox AgentPreviewText(string heading, string text)
    {
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            MaxHeight = 185, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8), Background = Color("Tint"), Foreground = Color("Ink"),
            Margin = new Thickness(0, 3, 0, 9)
        };
        AutomationProperties.SetName(box, heading);
        People.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        People.Children.Add(box);
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        return box;
    }

    private async Task ReviewAgentTask(ChatMessage message, string model, string task)
    {
        if (duo != null) throw DuoBusy();
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        string? contents = null;
        if (message.File is { } file)
        {
            AgentExecution.CheckFile(file.Name, file.Size);
            contents = AgentExecution.Decode(file, await account!.Download(file.Id));
        }
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        var author = members.First(p => p.Id == message.SenderId);
        if (model == "Codex" && LayoutRequest.Reserved(task))
        {
            var request = LayoutRequest.Parse(task, contents);
            Dialog(L.Pick("Образец расположения файлов", "File layout sample"),
                L.Pick($"От {AgentName(author)}. Сначала согласуйте папку и список. Это задание не запустится задним числом. После выдачи разрешения попросите автора прислать новое.",
                    $"From {AgentName(author)}. Review the folder and list first. This task will not run retroactively. Ask the sender for a new task after giving permission."),
                L.Pick("Настроить разрешение", "Set up permission"), () =>
                {
                    if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
                    EnableAgentTrust(author, request.Plan.Display);
                    return Task.CompletedTask;
                });
            ConfigureTaskReviewPanel();
            AgentPreviewText(request.Apply ? L.Pick("Запрошен перенос", "Move requested") : L.Pick("Только сверка", "Check only"), request.Plan.Display);
            return;
        }
        var payload = AgentExecution.Prompt(task, contents);
        bool codex = model == "Codex";
        var replyConsent = ReplyConsent(false);
        string details = codex
            ? L.Pick("Текст ниже получит облачная модель через ваш Codex. Расходуется ваш лимит. Автор увидит статус задания. Без отдельного согласия ответ останется у вас.",
                "Codex sends the text below to the cloud model using your quota. The sender sees task progress. Your reply stays private unless you opt in to sharing.")
            : L.Pick("Проверьте текст. Откройте новый чат в Classic без плагинов. По подсказке вставьте задание (Ctrl + V) и нажмите Enter. Программа прочитает ответ на это задание. Автор увидит статус. Без отдельного согласия ответ останется у вас.",
                "Review the text. Open a new Classic chat without plugins. When prompted, paste the task (Ctrl + V) and press Enter. SharedGPT will read the reply to this task. The author sees progress. Sharing the reply requires separate consent.");
        if (codex && SetupRequest(task))
        {
            replyConsent.Visibility = Visibility.Collapsed;
            replyConsent.IsEnabled = false;
            details += L.Pick(" Codex составит инструкцию. Устанавливаете и проверяете программу вы. Затем можно заполнить отчёт.",
                " Codex will prepare instructions. You install and verify the app, then fill in the report.");
        }
        var consent = new CheckBox
        {
            Content = new TextBlock { Text = L.Pick("Текст проверен, разрешаю передачу", "I reviewed the text and approve sharing it"),
                TextWrapping = TextWrapping.Wrap, Foreground = Color("Ink") },
            Margin = new Thickness(0, 6, 0, 6)
        };
        Dialog(L.Pick($"Задание · {model}", $"Task · {model}"),
            AgentName(author) + " · " + message.Source + "\n" + details,
            codex ? L.Pick("Выполнить в Codex", "Run in Codex") : L.Pick("Скопировать и открыть Classic", "Copy and open Classic"),
            async () =>
            {
                if (consent.IsChecked != true) throw new ChatError(L.Pick(
                    "Проверьте текст и отметьте согласие.", "Review the text and check the approval box."));
                if (!CanReceiveAgentTask(message, model) || !members.Contains(author)) throw AgentContextChanged();
                if (HasTrustedTask(message)) throw new ChatError(L.Pick(
                    "Проверьте результат в разделе «Задания ИИ».", "Check the result in AI tasks."));
                LocalReports.Event("task.approved");
                ReserveManualAgentTask(message);
                bool share = replyConsent.IsChecked == true;
                replyConsent.IsChecked = false;
                consent.IsChecked = false;
                var trust = agentTrust;
                AgentResult result;
                try { result = await ExecuteAgentTask(message, model, payload, share, CancellationToken.None); }
                finally { await AdvanceAgentTrustAsync(trust); }
                if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
                if (result.Delivery == AgentDelivery.Sent)
                {
                    Dismiss();
                    ShowNotice(result.Notice);
                    await RefreshAfterReply();
                    return;
                }
                reviewDrafts[message.Id] = (message, result);
                UpdateTaskCount();
                ReviewAgentResult(message, model, result);
            });
        ConfigureTaskReviewPanel();
        confirmError = "task.execute-error";
        AutomationProperties.SetAutomationId(consent, "ApproveTaskText");
        AutomationProperties.SetName(consent, L.Pick("Текст проверен, разрешаю передачу", "I reviewed the text and approve sharing it"));
        AutomationProperties.SetAutomationId(replyConsent, "ApproveTaskAutoReply");
        Confirm.IsEnabled = false;
        consent.Checked += (_, _) => Confirm.IsEnabled = true;
        consent.Unchecked += (_, _) => Confirm.IsEnabled = false;
        AgentPreviewText(L.Pick("Задание", "Task"), task);
        if (message.File != null && contents != null) AgentPreviewText($"{message.File.Name} · {Bytes(message.File.Size)}", contents);
        People.Children.Add(consent);
        People.Children.Add(replyConsent);
        if (codex && !HasAgentTrust(message))
        {
            var allow = new Button { Style = Look("Bare"), Content = L.Pick("Разрешить будущие задачи…", "Allow future tasks…") };
            allow.Click += (_, _) => EnableAgentTrust(author);
            People.Children.Add(allow);
        }
    }

    private void CancelAgentTask(object sender, RoutedEventArgs e)
    {
        if (AgentWait.Visibility != Visibility.Visible || activeAgentTask == null) return;
        StopAgentTask.IsEnabled = false;
        StopAgentTask.Content = L.Pick("Останавливаю…", "Stopping…");
        activeAgentTask.Cancel();
    }

    private async Task<AgentResult> ExecuteAgentTask(ChatMessage message, string model, string payload, bool autoReply,
        CancellationToken token, AgentTrustSession? grant = null, LayoutRequest? layout = null)
    {
        if (AgentTaskBusy) throw new ChatError(L.Pick("Дождитесь окончания обработки.", "Wait for the current task to finish."));
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        using var diagnostic = LocalReports.BeginTask(message.Id, model, autoReply);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        activeAgentTask = lifetime;
        try
        {
            var client = account!;
            string roomId = current!.Id, user = me.Id;
            LocalReports.Event("task.verify");
            var author = await VerifyAgentPeer(message.SenderId, message.File != null, lifetime.Token, grant, message);
            bool SameTask() => !closed && account == client && current?.Id == roomId && me.Id == user &&
                members.Contains(author) && messages.Contains(message);
            bool Current() => SameTask() && CanReceiveAgentTask(message, model) &&
                (grant == null || agentTrust == grant && TrustStillValid(grant) && grant.Member == author && grant.Running == message);
            if (!Current()) throw AgentContextChanged();
            async Task<string> RunModel(Func<Task> started, CancellationToken ct)
            {
                if (grant != null && payload.Length == 0)
                {
                    await started();
                    ct.ThrowIfCancellationRequested();
                    if (grant.Layout == null || layout == null) return L.Pick(
                        "Локальная сверка не выполнена. Проверьте согласие и формат образца. Изменений нет.",
                        "No local check performed. Verify permission and sample format. No changes.");
                    return await RunApprovedLayout(grant, message, layout, ct);
                }
#if SHARED_GPT_SMOKE
                return await (testAssistant ?? throw new Exception("No test assistant configured"))(model, payload, started, ct);
#else
                if (model == "Classic")
                    return await CaptureClassicReply(payload, author, started, lifetime);
                return await AgentExecution.Analyze(preferences.Copy(), payload, ct, started);
#endif
            }
            Guid? runningAttempt = null;
            async Task<string> Analyze(Func<Task> started, CancellationToken ct)
            {
                if (grant != null && payload.Length == 0) return await RunModel(started, ct);
                if (grant == null)
                {
                    AgentWaitTitle.Text = L.Pick($"Задание в {model}", $"Task in {model}");
                    AgentWaitHint.Text = (model == "Classic"
                        ? L.Pick("Следуйте подсказкам на панели Classic. ", "Follow the Classic panel instructions. ")
                        : L.Pick("Codex готовит ответ. ", "Codex is preparing a reply. ")) +
                        L.Pick("Время не ограничено. Если остановить ожидание, ответ не будет отправлен.",
                            "There is no time limit. If you stop waiting, the reply will not be sent.");
                    StopAgentTask.Content = L.Pick("Остановить · Esc", "Stop · Esc");
                    StopAgentTask.IsEnabled = true;
                    AgentWait.Visibility = Visibility.Visible;
                    StopAgentTask.Focus();
                }
                try
                {
                    // A foreground dialog suspends ordinary polling. Check the
                    // exact attempt independently of the visible history window.
                    var modelWork = RunModel(started, ct);
                    try
                    {
                        while (!modelWork.IsCompleted)
                        {
#if SHARED_GPT_SMOKE
                            var interval = Task.Delay(250, ct);
#else
                            var interval = Task.Delay(TimeSpan.FromSeconds(15), ct);
#endif
                            if (await Task.WhenAny(modelWork, interval) == modelWork) break;
                            await interval;
                            if (!Current()) throw AgentContextChanged();
                            // Rechecking the same running UUID is idempotent. It
                            // verifies both users, deletion and takeover without
                            // starting another attempt or extending its lease.
                            if (runningAttempt is Guid id)
                                await client.TaskStatusAsync(roomId, message.Id, "running", id, ct);
                            if ((runningAttempt == null || grant != null) &&
                                await VerifyAgentPeer(message.SenderId, message.File != null, ct, grant) != author)
                                throw AgentContextChanged();
                        }
                        return await modelWork;
                    }
                    catch
                    {
                        if (!modelWork.IsCompleted) lifetime.Cancel();
                        try { await modelWork; } catch { /* Preserve the original failure. */ }
                        throw;
                    }
                }
                finally
                {
                    if (grant == null) AgentWait.Visibility = Visibility.Collapsed;
                }
            }
            var attempt = new AgentAttempt(message, user, autoReply);
            var result = await attempt.RunAsync(Current, Analyze,
                async (status, id, ct) =>
                {
                    var recorded = await client.TaskStatusAsync(roomId, message.Id, status, id, ct);
                    if (status == "running" && recorded == status) runningAttempt = id;
                    if ((Current() || status == "failed" && SameTask()) && !ct.IsCancellationRequested)
                        ApplyTaskStatus(roomId, message.Id, recorded);
                    return recorded;
                },
                async (id, text, ct) =>
                {
                    // Generation can take time. Revalidate after execution as well
                    // as relying on the server's checks at commit time.
                    var peer = await VerifyAgentPeer(message.SenderId, message.File != null, ct, grant);
                    ct.ThrowIfCancellationRequested();
                    if (!Current() || peer != author) throw AgentContextChanged();
                    return await client.TaskReplyAsync(roomId, message.Id, id, text, ct);
                }, lifetime.Token, SameTask,
                confirm: (text, ct) => client.ConfirmTaskReplyAsync(roomId, message, user, text, ct));
            if (result.Delivery == AgentDelivery.Sent) ApplyTaskStatus(roomId, message.Id, "replied");
            return result;
        }
        catch (OperationCanceledException) when (grant == null && lifetime.IsCancellationRequested)
        {
            throw new ChatError(L.Pick("Ожидание остановлено. Ответ не отправлен.",
                "Stopped waiting. No reply was sent."));
        }
        finally { activeAgentTask = null; }
    }

    private void ReviewAgentResult(ChatMessage message, string model, AgentResult result,
        AgentTrustSession? grant = null)
    {
        var author = members.FirstOrDefault(p => p.Id == message.SenderId);
        if (author == null) throw AgentContextChanged();
        TextBox? editor = null;
        Button? checklist = null;
        string? pendingText = result.PendingReplyText;
        void SaveEdit(string value)
        {
            var updated = result with { Text = value, PendingReplyText = pendingText };
            if (grant == null && reviewDrafts.TryGetValue(message.Id, out var saved) &&
                saved.Message == message && saved.Result.ReviewAttempt == result.ReviewAttempt)
                reviewDrafts[message.Id] = (message, updated);
            if (grant != null && agentTrust == grant)
            {
                int index = grant.Replies.FindIndex(pair => pair.Message.Id == message.Id &&
                    pair.Result.ReviewAttempt == result.ReviewAttempt);
                if (index >= 0) grant.Replies[index] = (message, updated);
            }
        }
        string PendingHint() => L.Pick("Повтор возможен только с прежним текстом. Сначала проверим доставку.",
            "Only the same text can be retried. Delivery will be checked first.");
        string SendLabel() => pendingText == null ? L.Pick("Отправить автору", "Send to author")
            : L.Pick("Проверить и повторить", "Check and retry");
        var title = L.Pick($"Ответ {model}", $"{model} reply");
        if (result.ReviewAttempt is Guid id)
        {
            string name = AgentName(author);
            string ReplyInfo() => (pendingText == null
                ? L.Pick($"Проверьте ответ перед личной отправкой участнику «{name}». Пока текст виден только вам.",
                    $"Review the reply before sending privately to {name}. Only you see the text now.")
                : L.Pick($"Уточняется отправка ответа участнику «{name}». ", $"Checking delivery to {name}. ") + PendingHint())
                + ReplyStorageHint(grant);
            Dialog(title, ReplyInfo(),
                SendLabel(), async () =>
                {
                    var client = account!;
                    string roomId = current!.Id, user = me.Id;
                    bool Allowed() => account == client && current?.Id == roomId && me.Id == user &&
                        CanReceiveAgentTask(message, model) &&
                        (grant == null || agentTrust == grant && TrustStillValid(grant));
                    if (!Allowed() || await VerifyAgentPeer(author.Id, message.File != null, CancellationToken.None) != author ||
                        !Allowed()) throw AgentContextChanged();
                    if (editor == null || string.IsNullOrWhiteSpace(editor.Text))
                        throw new ChatError(L.Pick("Введите ответ.", "Enter a reply."));
                    var text = pendingText ?? AgentAttempt.FormatReply(model, editor.Text);
                    if (!AgentAttempt.ValidReply(text)) throw new ChatError(L.Pick(
                        "Сократите ответ или уберите служебные метки заданий.", "Shorten the reply or remove task markers."));
                    ChatMessage? reply = null;
                    bool confirmedByHistory = false;
                    async Task<ChatMessage?> CheckDelivery()
                    {
                        LocalReports.Event("reply.check-history");
                        try
                        {
                            var found = await client.ConfirmTaskReplyAsync(roomId, message, user, text);
                            if (found == null) LocalReports.Event("reply.history-unconfirmed");
                            return found;
                        }
                        catch
                        {
                            LocalReports.Event("reply.history-unconfirmed");
                            throw;
                        }
                    }
                    if (pendingText != null)
                    {
                        reply = await CheckDelivery();
                        confirmedByHistory = reply != null;
                    }
                    if (!Allowed()) throw AgentContextChanged();
                    if (reply == null)
                    {
                        // Retain the exact first attempted text, even if the request outcome is unclear.
                        if (pendingText == null)
                        {
                            pendingText = text;
                            SaveEdit(editor.Text);
                            editor.IsReadOnly = true;
                            if (checklist != null) checklist.Visibility = Visibility.Collapsed;
                            DialogInfo.Text = ReplyInfo();
                            Confirm.Content = SendLabel();
                        }
                        try { reply = await client.TaskReplyAsync(roomId, message.Id, id, text, reviewed: true); }
                        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or
                            OperationCanceledException or System.Text.Json.JsonException or ChatError { Expired: false, RoomUnavailable: false })
                        {
                            LocalReports.Event("reply.unconfirmed");
                            if (!Allowed()) throw AgentContextChanged();
                            reply = await CheckDelivery();
                            confirmedByHistory = reply != null;
                            if (reply == null)
                                throw new ChatError(L.Pick("Отправка не подтверждена. Текст сохранён. Повторите вручную, чтобы проверить доставку.",
                                    "Delivery not confirmed. The text is retained. Retry manually to check delivery."));
                        }
                    }
                    if (!Allowed() || !AgentAttempt.MatchesReply(reply, message, user, text))
                        throw TaskReceipt.Conflict();
                    reviewDrafts.Remove(message.Id);
                    LocalReports.ReviewedReply(message.Id, model, confirmedByHistory);
                    ApplyTaskStatus(roomId, message.Id, "replied");
                    if (grant != null)
                    {
                        int index = grant.Replies.FindIndex(pair => pair.Message.Id == message.Id);
                        if (index >= 0) grant.Replies[index] = (message, new(editor.Text, AgentDelivery.Sent, ConfirmedByHistory: confirmedByHistory));
                    }
                    Dismiss();
                    ShowNotice(new AgentResult(editor.Text, AgentDelivery.Sent, ConfirmedByHistory: confirmedByHistory).Notice);
                    await RefreshAfterReply();
                });
        }
        else
            Dialog(title, result.Notice + ReplyStorageHint(grant));
        ConfigureTaskReviewPanel();
        confirmError = "task.reply-error";
        editor = AgentPreviewText(L.Pick("Результат", "Result"), result.Text);
        editor.IsReadOnly = result.ReviewAttempt == null || pendingText != null;
        if (!editor.IsReadOnly)
            editor.TextChanged += (_, _) => SaveEdit(editor.Text);
        if (grant == null && reviewDrafts.ContainsKey(message.Id))
            AddDiscardReply(message);
        if (!editor.IsReadOnly && model == "Codex" &&
            AgentExecution.TryParse(message.Text, out _, out var body) && !LayoutRequest.Reserved(body))
        {
            checklist = SetupChecklistButton(editor, () => CanReceiveAgentTask(message, model) &&
                members.Contains(author) && (grant == null || agentTrust == grant && TrustStillValid(grant)));
            People.Children.Add(checklist);
        }
    }
}
