using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    // Private to the signed-in window and the open conversation. Never save a
    // reply, an attempt identifier or the source message to the user's disk.
    private readonly Dictionary<string, (ChatMessage Message, AgentResult Result)> reviewDrafts = [];

    private static string ReplyStorageHint(AgentTrustSession? grant) => grant != null
        ? L.Pick(" Изменения хранятся до отзыва разрешения.", " Edits are kept until permission is revoked.")
        : L.Pick(" До смены чата или выхода ответ можно открыть в «Задания ИИ» → «Входящие».",
            " Reopen this reply in AI tasks → Inbox until you change chats or exit.");

    private void AddDiscardReply(ChatMessage message)
    {
        var discard = new Button
        {
            Style = Look("Bare"), HorizontalAlignment = HorizontalAlignment.Left,
            Content = L.Pick("Удалить местную копию ответа…", "Discard local reply…")
        };
        discard.Click += (_, _) =>
        {
            if (!reviewDrafts.TryGetValue(message.Id, out var saved) || saved.Message != message) return;
            Dialog(L.Pick("Удалить ответ?", "Discard reply?"),
                L.Pick("Вернуть текст будет нельзя. Задание останется в переписке.",
                    "You won’t be able to recover the text. The task will stay in the conversation.") +
                    (saved.Result.PendingReplyText == null ? "" : L.Pick(" Уже доставленный ответ останется у автора.",
                        " A reply that was already delivered stays with the sender.")),
                L.Pick("Удалить", "Discard"), () =>
                {
                    reviewDrafts.Remove(message.Id);
                    UpdateTaskCount();
                    Dismiss();
                    return Task.CompletedTask;
                }, secondary: () =>
                {
                    if (reviewDrafts.ContainsKey(message.Id) && AgentExecution.TryParse(message.Text, out var model, out _))
                        ReviewAgentResult(message, model, saved.Result);
                    return Task.CompletedTask;
                });
            Alternate.Focus();
        };
        People.Children.Add(discard);
    }

    private async Task RefreshAfterReply(bool declined = false)
    {
        // Delivery was confirmed already. A failed subsequent read must not
        // suggest that the author needs to generate or send the reply again.
        try { await Refresh(); }
        catch (ChatError ex) when (ex.Expired || ex.RoomUnavailable) { throw; }
        catch
        {
            ShowNotice(declined ? L.Pick("Отказ отправлен. Переписка обновится при восстановлении связи.",
                "Invitation declined. The conversation will refresh when the connection returns.")
                : L.Pick("Ответ отправлен. Переписка обновится при восстановлении связи.",
                "Reply sent. The conversation will refresh when the connection returns."));
        }
    }

    // An unrelated edit can reset the visible history to its newest page.
    // Keep an older draft private until its exact source has been loaded again.
    private bool MayBeOnOlderPage(ChatMessage message) =>
        hasEarlier && messages.Count != 0 && message.CreatedAt <= messages[0].CreatedAt &&
        !messages.Any(m => m.Id == message.Id);

    // Only count incoming tasks the local user can act on. This is not a
    // read receipt, and reviewing a draft never submits it to the model.
    private void UpdateTaskCount()
    {
        int count = agentTrust == null
            ? taskReceipts.Count(pair => pair.Value.NeedsReview || reviewDrafts.ContainsKey(pair.Key))
            : messages.Count(m => taskReceipts.TryGetValue(m.Id, out var receipt) &&
                (receipt.NeedsReview || reviewDrafts.ContainsKey(m.Id)) && !HasTrustedTask(m));
        TaskCount.Visibility = Vis(count > 0);
        TaskCountLabel.Text = count > 99 ? "99+" : count.ToString();
        string hint = count == 0 ? L.Pick("Задания ИИ в этой беседе", "AI tasks in this chat")
            : L.Pick($"Ждут проверки · {count}. Откройте «Входящие».", $"For review · {count}. Open Inbox.");
        AgentTasksButton.ToolTip = hint;
        AutomationProperties.SetHelpText(AgentTasksButton, hint);
    }

    private static bool IsVisibleTask(ChatMessage message, string viewer, bool incoming) =>
        !string.IsNullOrEmpty(viewer) && (incoming ? message.RecipientId == viewer : message.SenderId == viewer) &&
        (TaskReceipt.IsTask(message, viewer) || message.Revision == 0 && message.TaskReplyTo == null &&
            !string.IsNullOrEmpty(message.SenderId) && !string.IsNullOrEmpty(message.RecipientId) &&
            ComputerHelp.IsFor(message, message.RecipientId));

    private IEnumerable<ChatMessage> LoadedTasks(bool incoming) => messages.AsEnumerable().Reverse()
        .Where(m => IsVisibleTask(m, me.Id, incoming));

    private void AddInboxShortcut()
    {
        var links = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2,
            Margin = new Thickness(0, 0, 0, 12) };
        foreach (bool incoming in new[] { true, false })
        {
            string label = incoming ? L.Pick("Входящие", "Inbox") : L.Pick("Исходящие", "Sent");
            string text = label + " · " + LoadedTasks(incoming).Count();
            var link = new Button { Style = Look("Soft"), Margin = incoming ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0),
                Padding = new Thickness(8, 6, 8, 6),
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } };
            AutomationProperties.SetAutomationId(link, incoming ? "OpenTaskInbox" : "OpenTaskSent");
            AutomationProperties.SetName(link, text);
            link.Click += (_, _) => ShowTaskInbox(incoming);
            links.Children.Add(link);
        }
        People.Children.Add(links);
    }

    private void ShowTaskInbox(bool incoming)
    {
        if (closed || working || TutorialOpen || current?.IsVault != false || account == null) return;
        var room = current.Id;
        var user = me.Id;
        var items = LoadedTasks(incoming).OrderByDescending(m => reviewDrafts.ContainsKey(m.Id))
            .ThenByDescending(m => taskReceipts.GetValueOrDefault(m.Id)?.NeedsReview == true && !HasTrustedTask(m))
            .ToList();
        Dialog(incoming ? L.Pick("Входящие задания", "Incoming tasks") : L.Pick("Исходящие задания", "Sent tasks"),
            L.Pick($"Чат «{current.Name}»", $"Chat “{current.Name}”") +
            (hasEarlier ? L.Pick(" · Показаны задания из загруженной части переписки.", " · Showing tasks in loaded messages.") : ""));
        PeopleScroll.Visibility = Visibility.Visible;
        var width = DialogCard.MaxWidth;
        var height = PeopleScroll.MaxHeight;
        resetTaskPanel = () => { DialogCard.MaxWidth = width; PeopleScroll.MaxHeight = height; };
        DialogCard.MaxWidth = 544;
        PeopleScroll.MaxHeight = double.PositiveInfinity;
        var tabs = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0,0,0,8) };
        Button? activeTab = null;
        foreach (bool direction in new[] {true, false})
        {
            string label = direction ? L.Pick("Входящие", "Inbox") : L.Pick("Исходящие", "Sent");
            var tab = new Button {
                Content = new TextBlock { Text = label + " · " + LoadedTasks(direction).Count(),
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }, Margin = new Thickness(2),
                Padding = new Thickness(6,7,6,7)
            };
            if (direction != incoming) tab.Style = Look("Soft");
            else activeTab = tab;
            AutomationProperties.SetAutomationId(tab, direction ? "IncomingTasks" : "SentTasks");
            AutomationProperties.SetName(tab, label + " · " + LoadedTasks(direction).Count());
            AutomationProperties.SetItemStatus(tab, direction == incoming ? L.Pick("Открыто", "Selected") : "");
            tab.Click += (_, _) => ShowTaskInbox(direction);
            tabs.Children.Add(tab);
        }
        People.Children.Add(tabs);
        var back = new Button { Style = Look("Soft"), Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(2, 0, 2, 10), Content = L.Pick("Новое задание и настройки", "New task and settings") };
        AutomationProperties.SetAutomationId(back, "BackToTaskPanel");
        back.Click += OnAgentTasks;
        People.Children.Add(back);
        if (hasEarlier)
        {
            var more = new Button { Style = Look("Bare"), Margin = new Thickness(0,0,0,6),
                Content = L.Pick("Загрузить более ранние задания", "Load earlier tasks") };
            AutomationProperties.SetAutomationId(more, "LoadOlderTasks");
            more.Click += async (_, _) =>
            {
                if (room != current?.Id || user != me.Id || !hasEarlier || working) return;
                await LoadEarlierMessages();
                if (current?.Id == room && user == me?.Id && People.Children.Contains(more)) ShowTaskInbox(incoming);
            };
            People.Children.Add(more);
        }
        if (items.Count == 0)
            People.Children.Add(new TextBlock { Text = L.Pick("В этом списке пока нет заданий.", "No tasks in this list yet."),
                Foreground = Color("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,12) });
        foreach (var m in items)
        {
            bool help = ComputerHelp.TryParse(m.Text, out string helpText);
            if (!AgentExecution.TryParse(m.Text, out var model, out var task) && !help) continue;
            if (help)
            {
                model = L.Pick("Помощь на ПК", "PC help");
                task = helpText;
            }
            var saved = reviewDrafts.GetValueOrDefault(m.Id);
            bool draft = saved.Message == m;
            var status = taskReceipts.GetValueOrDefault(m.Id)?.Status ?? "sent";
            var peer = PersonName(incoming ? m.SenderId : m.RecipientId!);
            var card = new StackPanel();
            bool trusted = incoming && HasTrustedTask(m);
            var state = help ? L.Pick("Заявка на открытие черновика", "Draft request")
                : draft && saved.Result.PendingReplyText != null ? L.Pick("Проверить отправку", "Check delivery")
                : draft ? L.Pick("Ответ у вас", "Local reply")
                : trusted && agentTrust!.Queued(m.Id) ? L.Pick("В очереди", "Queued")
                : trusted && agentTrust!.Running?.Id == m.Id ? L.Pick("Обработка", "Processing")
                : trusted && status != "replied" ? L.Pick("Результат в «Заданиях ИИ»", "Result in AI tasks")
                : incoming && status is "sent" or "delivered" ? L.Pick("Ждёт проверки", "For review")
                : TaskReceipt.Describe(status).Name;
            card.Children.Add(new TextBlock { Text = model + " · " + state, Foreground = Color("Accent"),
                TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
            card.Children.Add(new TextBlock { Text = peer + " · " +
                DateTimeOffset.FromUnixTimeMilliseconds(m.CreatedAt).ToLocalTime().ToString("dd.MM HH:mm"),
                Foreground = Color("Muted"), FontSize = 13, TextWrapping = TextWrapping.Wrap });
            card.Children.Add(new TextBlock { Text = Short(task.Replace('\n',' ').Replace('\r',' '), 96),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,0) });
            if (incoming && help)
            {
                AddComputerHelpButton(card, m);
                if (card.Children.OfType<Button>().LastOrDefault() is { } review)
                {
                    review.HorizontalAlignment = HorizontalAlignment.Stretch;
                    AutomationProperties.SetAutomationId(review, "Inbox-" + m.Id);
                }
            }
            else if (incoming && !help && (draft || status is "sent" or "delivered" or "failed") && !trusted)
            {
                bool connect = !IsAgentConnected(model);
                string action = draft ? L.Pick("Открыть ответ", "Open reply") : L.Pick("Проверить задание", "Review task");
                if (connect) action = draft ? L.Pick($"Подключить {model} и открыть ответ", $"Connect {model} and open reply")
                    : L.Pick($"Подключить {model} и проверить", $"Connect {model} and review");
                var open = new Button { Style = Look("Soft"), Content = new TextBlock { Text = action,
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }, Margin = new Thickness(0,7,0,0),
                    Padding = new Thickness(10,6,10,6) };
                AutomationProperties.SetName(open, action);
                AutomationProperties.SetAutomationId(open, "Inbox-" + m.Id);
                open.Click += async (_, _) => await Run(async () =>
                {
                    if (current?.Id != room || user != me.Id || !messages.Contains(m) || HasTrustedTask(m) ||
                        AgentTaskBusy || !members.Any(p => p.Id == m.SenderId)) throw AgentContextChanged();
                    if (connect) agentConnections.Add((user, room, model));
                    if (!CanReceiveAgentTask(m, model))
                    {
                        if (connect) agentConnections.Remove((user, room, model));
                        throw AgentContextChanged();
                    }
                    if (draft)
                    {
                        if (!reviewDrafts.TryGetValue(m.Id, out var entry) || entry.Message != m) throw AgentContextChanged();
                        ReviewAgentResult(m, model, entry.Result);
                    }
                    else
                    {
                        LocalReports.Event("task.review");
                        await ReviewAgentTask(m, model, task);
                    }
                }, failureCode: "task.review-error");
                card.Children.Add(open);
            }
            People.Children.Add(new Border { Background = Color("Canvas"), CornerRadius = new CornerRadius(10),
                BorderBrush = Color("Outline"), BorderThickness = new Thickness(1), Child = card,
                Padding = new Thickness(12,9,12,9), Margin = new Thickness(0,2,0,7) });
        }
        PeopleScroll.ScrollToTop();
        DialogBodyScroll.ScrollToTop();
        activeTab?.Focus();
    }
#if SHARED_GPT_SMOKE
    internal static void CheckTaskInboxDirections()
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException("Task inbox " + reason);
        }
        var help = new ChatMessage("help", "alice", "bob", "[SharedGPT:Help]\nCheck my settings", 1, null, "ai");
        var codex = help with { Id = "task", Text = "[SharedGPT:Codex]\nCheck the document" };
        foreach (var item in new[] { help, codex })
        {
            Check(IsVisibleTask(item, "bob", true) && IsVisibleTask(item, "alice", false), "correct private direction");
            Check(!IsVisibleTask(item, "alice", true) && !IsVisibleTask(item, "bob", false) &&
                !IsVisibleTask(item, "other", true) && !IsVisibleTask(item, "other", false), "unrelated or wrong direction");
        }
        foreach (var invalid in new[] { help with { RecipientId = null }, help with { SenderId = "" },
            help with { RecipientId = "alice" }, help with { Source = "other" }, help with { Revision = 1 },
            help with { TaskReplyTo = "task" }, help with { Text = "[SharedGPT:Help]\n " },
            help with { File = new Attachment("f", "doc.txt", 1) } })
            Check(!IsVisibleTask(invalid, "alice", false) && !IsVisibleTask(invalid, "bob", true), "invalid help request");
        Check(!TaskReceipt.IsTask(help, "bob") && !AgentExecution.TryParse(help.Text, out _, out _),
            "help stays outside task receipt and auto-execution");
        Console.WriteLine("OK private inbox directions and PC help exclusion from tracked execution");
    }
#endif

}
