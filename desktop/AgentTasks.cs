using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    private readonly HashSet<(string Account, string Room, string Engine)> agentConnections = [];
    private CancellationTokenSource? activeAgentTask;
    private bool AgentTaskBusy => activeAgentTask != null;

    private void ResetAgentTasks()
    {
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
    }

    private bool CanReceiveAgentTask(ChatMessage message, string engine) =>
        IsAgentConnected(engine) && message.RecipientId == me.Id && message.SenderId != me.Id &&
        members.Any(p => p.Id == message.SenderId) && messages.Contains(message) &&
        roomSettings?.Permissions is { Ai: true, Direct: true } rights &&
        (message.File == null || rights.Files) &&
        AgentExecution.TryParse(message.Text, out var actual, out _) && engine == actual;

    private async Task<Person> VerifyAgentPeer(string id, bool file, CancellationToken token)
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
            (file && !permissions.Files) || !history.Members.Contains(person) ||
            !history.Members.Any(p => p.Id == userId) || !members.Contains(person)) throw AgentContextChanged();
        return person;
    }

    private void OnAgentTasks(object sender, RoutedEventArgs e)
    {
        if (working || closed || account == null || current?.IsVault != false) return;
        string roomId = current.Id, userId = me.Id;
        var recipient = new ComboBox { MinHeight = 34, Margin = new Thickness(0, 5, 0, 6) };
        var help = L.Pick("Помощь на ПК · Codex", "PC help · Codex");
        var engine = new ComboBox { ItemsSource = new[] { "Codex", "Classic", help },
            SelectedIndex = ComputerHelp.HasMarker(Draft.Text) ? 2 : 0, MinHeight = 34 };
        var label = L.Pick("Задание участнику", "Send a task to");
        AutomationProperties.SetName(recipient, label);
        AutomationProperties.SetName(engine, L.Pick("Модель или тип задания", "Model or task type"));
        foreach (var member in members.Where(m => m.Id != userId))
        {
            var item = new ComboBoxItem { Content = AgentName(member), Tag = member, ToolTip = member.Id };
            recipient.Items.Add(item);
            if (selected?.Id == member.Id) recipient.SelectedItem = item;
        }
        Dialog(L.Pick("Задания ИИ", "AI tasks"),
            L.Pick($"Чат «{current.Name}». Подключите модель для входящих задач до выхода из чата. По умолчанию каждую задачу подтверждаете вы.",
                   $"Chat “{current.Name}”. Connect a model to receive tasks until you leave this chat. Each task needs your approval by default."),
            L.Pick("Создать черновик", "Create draft"), async () =>
            {
                if (recipient.SelectedItem is not ComboBoxItem { Tag: Person target } ||
                    engine.SelectedItem is not string model)
                    throw new ChatError(L.Pick("Выберите участника чата.", "Select a chat member."));
                if (roomId != current?.Id || me.Id != userId) throw AgentContextChanged();
                if (model == help && attachment != null) throw ComputerHelp.TextOnly();
                if (attachment != null) AgentExecution.CheckFile(attachment.Name, attachment.Size);
                var person = await VerifyAgentPeer(target.Id, attachment != null, CancellationToken.None);
                if (person != target) throw AgentContextChanged();
                var body = Draft.Text;
                if (AgentExecution.TryParse(body, out _, out var existing) || ComputerHelp.TryParse(body, out existing))
                    body = existing;
                else if (body.Trim() is "[SharedGPT:Codex]" or "[SharedGPT:Classic]" or ComputerHelp.Marker) body = "";
                string text = (model == help ? ComputerHelp.Marker : AgentExecution.Prefix(model)) + "\r\n" + body;
                if (text.Length > Draft.MaxLength) throw new ChatError(L.Pick(
                    "Сократите текст задания.", "Shorten the task text."));
                SetAgentDraft(person, text);
            });
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        foreach (string model in new[] { "Codex", "Classic" })
        {
            bool connected = IsAgentConnected(model);
            var action = connected ? L.Pick("Отключить", "Disconnect") : L.Pick("Подключить", "Connect");
            var toggle = new Button
            {
                Content = $"{action} {model}", Style = Look(connected ? "Soft" : "Bare"),
                Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 4)
            };
            toggle.Click += (_, _) =>
            {
                if (current?.Id != roomId || account == null || userId != me.Id || working || closed) return;
                if (connected)
                {
                    if (model == "Codex") RevokeAgentTrust();
                    agentConnections.Remove((userId, roomId, model));
                }
                else agentConnections.Add((userId, roomId, model));
                OnAgentTasks(sender, e);
            };
            People.Children.Add(toggle);
        }
        AddAgentTrustControls(People);
        People.Children.Add(new TextBlock
        {
            Text = recipient.Items.Count > 0 ? label : L.Pick("Сначала пригласите участника.", "Invite a chat member first."),
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 7, 0, 0)
        });
        People.Children.Add(recipient);
        People.Children.Add(engine);
        var hint = new TextBlock
        {
            Style = Look("Small"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0)
        };
        void DescribeTask() => hint.Text = engine.SelectedItem as string == help
            ? L.Pick("Со второй строки опишите проблему на ПК получателя. Только текст. Получатель сам решит, открыть ли запрос в своём Codex.",
                "Describe the issue on the recipient’s PC on the second line. Text only. The recipient chooses whether to open it in Codex.")
            : L.Pick("Допишите задание со второй строки. Можно приложить TXT, MD, JSON или CSV в UTF-8 до 32 КиБ.",
                "Enter the task on the second line. Optionally attach a UTF-8 TXT, MD, JSON or CSV up to 32 KiB.");
        DescribeTask();
        engine.SelectionChanged += (_, _) => DescribeTask();
        People.Children.Add(hint);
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
            model == "Codex" && !AgentAttempt.Eligible(message, me.Id)) return;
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
                OnAgentTasks(sender, e);
                ShowNotice(HasTrustedTask(message) ? L.Pick("Задание уже принято.", "Task already accepted.") :
                    L.Pick($"Подключите {model} и снова откройте задание.", $"Connect {model} and reopen the task."));
                return;
            }
            await Run(() => ReviewAgentTask(message, model, task));
        };
        container.Children.Add(review);
    }

    private void AgentPreviewText(string heading, string text)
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
    }

    private async Task ReviewAgentTask(ChatMessage message, string model, string task)
    {
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        string? contents = null;
        if (message.File is { } file)
        {
            AgentExecution.CheckFile(file.Name, file.Size);
            contents = AgentExecution.Decode(file, await account!.Download(file.Id));
        }
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        var author = members.First(p => p.Id == message.SenderId);
        var payload = AgentExecution.Prompt(task, contents);
        bool codex = model == "Codex";
        var replyConsent = codex ? ReplyConsent(false) : null;
        string details = codex
            ? L.Pick("Текст ниже получит облачная модель через ваш Codex. Расходуется ваш лимит. Автор увидит статус задания. Без отдельного согласия ответ останется у вас.",
                "Codex sends the text below to the cloud model using your quota. The sender sees task progress. Your reply stays private unless you opt in to sharing.")
            : L.Pick("Текст будет скопирован. Откройте новый диалог в Classic, вставьте его с помощью Ctrl + V и подтвердите запрос. Автокоманды будут отключены.",
                "The text will be copied. Start a new chat in Classic, paste with Ctrl + V and confirm. Automatic commands will be paused.");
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
                ReserveManualAgentTask(message);
                bool share = replyConsent?.IsChecked == true;
                if (replyConsent != null) replyConsent.IsChecked = false;
                consent.IsChecked = false;
                var trust = agentTrust;
                AgentResult result;
                try { result = await ExecuteAgentTask(message, model, payload, share, CancellationToken.None); }
                finally { await AdvanceAgentTrustAsync(trust); }
                if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
                if (!codex)
                {
                    ClassicAgentReply(message, author);
                    return;
                }
                if (result.Delivery == AgentDelivery.Sent)
                {
                    Dismiss();
                    ShowNotice(result.Notice);
                    // This foreground operation owns the window until Refresh returns.
                    try { await Refresh(); }
                    catch (ChatError ex) when (ex.Expired || ex.RoomUnavailable) { throw; }
                    catch { /* The next poll will refresh the confirmed reply. */ }
                    return;
                }
                Dialog(L.Pick("Ответ Codex", "Codex reply"), result.Notice + "\n" + L.Pick(
                    $"Проверьте ответ. Личный черновик получит адресата «{AgentName(author)}».",
                    $"Review the reply. The draft will be addressed privately to {AgentName(author)}."),
                    L.Pick("В личный черновик", "Private draft"), () => UseAgentReplyAsync(message, result.Text));
                AgentPreviewText(L.Pick("Результат", "Result"), result.Text);
            });
        AgentPreviewText(L.Pick("Задание", "Task"), task);
        if (message.File != null && contents != null) AgentPreviewText($"{message.File.Name} · {Bytes(message.File.Size)}", contents);
        People.Children.Add(consent);
        if (replyConsent != null) People.Children.Add(replyConsent);
        if (codex && message.File == null && !HasAgentTrust(message))
        {
            var allow = new Button { Style = Look("Bare"), Content = L.Pick("Разрешить будущие задачи…", "Allow future tasks…") };
            allow.Click += (_, _) => EnableAgentTrust(message);
            People.Children.Add(allow);
        }
    }

    private Task<AgentResult> RunTrustedAgentTaskAsync(ChatMessage message, AgentTrustSession grant)
    {
        if (agentTrust != grant || grant.Running != message || message.File != null || !AgentExecution.TryParse(message.Text, out var model, out var task)
            || model != "Codex") throw AgentContextChanged();
        return ExecuteAgentTask(message, model, AgentExecution.Prompt(task, null), grant.AutoReply, grant.Token);
    }

    private async Task<AgentResult> ExecuteAgentTask(ChatMessage message, string model, string payload, bool autoReply, CancellationToken token)
    {
        if (AgentTaskBusy) throw new ChatError(L.Pick("Дождитесь окончания обработки.", "Wait for the current task to finish."));
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        activeAgentTask = lifetime;
        try
        {
            var client = account!;
            string roomId = current!.Id, user = me.Id;
            var author = await VerifyAgentPeer(message.SenderId, message.File != null, lifetime.Token);
            bool Current() => account == client && current?.Id == roomId && me.Id == user &&
                members.Contains(author) && CanReceiveAgentTask(message, model);
            if (!Current()) throw AgentContextChanged();
            if (model == "Classic")
            {
                if (classicJob != null) throw new ChatError(L.Pick(
                    "Дождитесь отправки из Classic или отмените её.", "Wait for Classic delivery or cancel it first."));
                if (classicAutomatic != null)
                {
                    classicAutomatic.IsChecked = false;
                    ClearIntent();
                    classicAttachment = null;
                    if (classicAsFile != null) classicAsFile.IsChecked = false;
                    ShowClassicOptions();
                }
                Clipboard.SetText(payload);
                await EnableClassic(false);
                lifetime.Token.ThrowIfCancellationRequested();
                if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
                if (classicPeople != null)
                    classicPeople.SelectedItem = classicPeople.Items.OfType<Target>().FirstOrDefault(p => p.Id == message.SenderId);
                if (classicHint != null) classicHint.Text = L.Pick(
                    "Команды отключены. Откройте новый диалог и вставьте задание с помощью Ctrl + V.",
                    "Commands paused. Start a new chat and paste the task with Ctrl + V.");
                return new AgentResult("");
            }
            var attempt = new AgentAttempt(message, user, autoReply);
            var result = await attempt.RunAsync(Current, ct => AgentExecution.Analyze(payload, ct),
                async (status, id, ct) =>
                {
                    var recorded = await client.TaskStatusAsync(roomId, message.Id, status, id, ct);
                    if (Current() && !ct.IsCancellationRequested) ApplyTaskStatus(roomId, message.Id, recorded);
                    return recorded;
                },
                async (id, text, ct) =>
                {
                    // Codex can take time. Revalidate after execution as well
                    // as relying on the server's checks at commit time.
                    var peer = await VerifyAgentPeer(message.SenderId, message.File != null, ct);
                    ct.ThrowIfCancellationRequested();
                    if (!Current() || peer != author) throw AgentContextChanged();
                    return await client.TaskReplyAsync(roomId, message.Id, id, text, ct);
                }, lifetime.Token);
            if (result.Delivery == AgentDelivery.Sent) ApplyTaskStatus(roomId, message.Id, "replied");
            return result;
        }
        finally { activeAgentTask = null; }
    }

    private void ClassicAgentReply(ChatMessage message, Person author)
    {
        var editor = new TextBox
        {
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 90, MaxHeight = 180,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8),
            Background = Color("Tint"), Foreground = Color("Ink")
        };
        var title = L.Pick("Ответ Classic", "Classic reply");
        AutomationProperties.SetName(editor, title);
        Dialog(title, L.Pick($"Вставьте ответ из нового диалога Classic. Получатель личного черновика — {AgentName(author)}.",
            $"Paste the answer from your new Classic chat. The draft will be addressed privately to {AgentName(author)}."),
            L.Pick("В личный черновик", "Private draft"), () => UseAgentReplyAsync(message, editor.Text, "Classic"));
        People.Children.Add(editor);
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
    }

    private async Task UseAgentReplyAsync(ChatMessage message, string result, string model = "Codex")
    {
        if (string.IsNullOrWhiteSpace(result)) throw new ChatError(L.Pick("Вставьте ответ.", "Paste the answer."));
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        var person = await VerifyAgentPeer(message.SenderId, message.File != null, CancellationToken.None);
        if (!CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        if (Draft.Text.Length != 0 || attachment != null || retry != null)
            throw new ChatError(L.Pick("Сначала завершите текущий черновик.", "Finish your current draft first."));
        // A model reply must never become another task when sent.
        var text = L.Pick($"Ответ {model}\n", $"{model} reply\n") + result;
        if (text.Length > Draft.MaxLength)
            throw new ChatError(L.Pick("Ответ слишком длинный. Скопируйте нужную часть.",
                "The answer is too long. Copy the part you need."));
        SetAgentDraft(person, text);
    }
}
