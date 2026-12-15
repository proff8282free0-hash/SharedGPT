using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

// One in-memory grant. Only the server-ordered tail following the last known
// message is passed here. Repainting the feed or loading older pages does nothing.
internal sealed class AgentTrustSession(string roomId, string recipientId, string senderId, long since, bool autoReply = false)
{
    public const int Limit = 5;
    public const string Engine = "Codex";
    public string RoomId => roomId;
    public string RecipientId => recipientId;
    public string SenderId => senderId;
    private long cursor = since;
    private readonly HashSet<string> started = new(StringComparer.Ordinal);
    public int Remaining => Limit - started.Count;
    public bool Revoked { get; private set; }
    public bool AutoReply { get; private set; } = autoReply;
    public ChatMessage? Running { get; private set; }
    public List<(ChatMessage Message, AgentResult Result)> Replies { get; } = [];
    private readonly CancellationTokenSource stop = new();
    public CancellationToken Token => stop.Token;

    public bool Matches(string? room, string? user, ChatMessage message) =>
        !Revoked && room == roomId && user == recipientId && senderId != recipientId &&
        message.SenderId == senderId && message.File == null &&
        AgentAttempt.Eligible(message, recipientId);

    public void Advance(long timestamp) => cursor = Math.Max(cursor, timestamp);

    public bool AdvanceFrom(History snapshot, string? knownTail, Person sender)
    {
        if (Revoked || sender.Id != senderId || !snapshot.Members.Contains(sender) ||
            !snapshot.Members.Any(m => m.Id == recipientId) ||
            snapshot.Settings?.Permissions is not { Ai: true, Direct: true } ||
            string.IsNullOrEmpty(knownTail) || !snapshot.Messages.Any(m => m.Id == knownTail)) return false;
        Advance(snapshot.Messages.Max(m => m.CreatedAt));
        return true;
    }

    public ChatMessage? Take(string? room, string? user, IReadOnlyList<ChatMessage> tail, bool busy)
    {
        if (Revoked || room != roomId || user != recipientId || Remaining == 0) return null;
        long previous = cursor;
        ChatMessage? next = null;
        foreach (var message in tail)
        {
            // Consume even skipped items. Busy tasks remain available for manual review only.
            Advance(message.CreatedAt);
            if (busy || Running != null || next != null || message.CreatedAt <= previous) continue;
            if (Matches(room, user, message) && started.Add(message.Id)) next = message;
        }
        if (next != null) Running = next;
        return next;
    }

    public void Finish(ChatMessage message, AgentResult? result)
    {
        if (Revoked || Running != message) return;
        Running = null;
        if (result != null && !string.IsNullOrWhiteSpace(result.Text)) Replies.Add((message, result));
        if (Remaining == 0) AutoReply = false;
    }

    public void Revoke()
    {
        if (Revoked) return;
        Revoked = true;
        AutoReply = false;
        Running = null;
        Replies.Clear();
        stop.Cancel();
        stop.Dispose();
    }
}

public partial class MainWindow
{
    private AgentTrustSession? agentTrust;

    private bool HasAgentTrust(ChatMessage message) => agentTrust is { } grant &&
        (grant.Remaining > 0 || grant.Running == message) && grant.Matches(current?.Id, me?.Id, message);

    private bool HasTrustedTask(ChatMessage message) => agentTrust is { } grant &&
        (grant.Running?.Id == message.Id || grant.Replies.Any(r => r.Message.Id == message.Id));

    private void ReserveManualAgentTask(ChatMessage message) => agentTrust?.Advance(message.CreatedAt);

    private bool TrustStillValid(AgentTrustSession grant) =>
        !closed && account != null && !grant.Revoked && current?.Id == grant.RoomId &&
        me?.Id == grant.RecipientId && members.Any(person => person.Id == grant.SenderId) &&
        roomSettings?.Permissions is { Ai: true, Direct: true } && IsAgentConnected(AgentTrustSession.Engine);

    // Polling pauses while a dialog is open or the window is inactive. Cover the
    // entire busy interval on the server before accepting the next automatic task.
    private async Task AdvanceAgentTrustAsync(AgentTrustSession? grant)
    {
        if (grant == null || agentTrust != grant) return;
        if (account is { } client && TrustStillValid(grant))
        {
            string? knownTail = messages.LastOrDefault()?.Id;
            var sender = members.First(person => person.Id == grant.SenderId);
            try
            {
                var snapshot = await client.Read(grant.RoomId, ct: grant.Token);
                if (agentTrust != grant) return;
                if (account == client && TrustStillValid(grant) && members.Contains(sender) &&
                    grant.AdvanceFrom(snapshot, knownTail, sender)) return;
            }
            catch (Exception) when (grant.Revoked) { return; }
            catch (Exception) { /* Fail closed if server history cannot be verified. */ }
        }
        if (agentTrust != grant) return;
        RevokeAgentTrust();
        ShowNotice(L.Pick("Не удалось проверить историю и права. Разрешение отозвано.",
            "Could not verify history and permissions. Permission revoked."));
    }

    private void EnableAgentTrust(ChatMessage message)
    {
        if (closed || current == null || account == null || message.File != null ||
            !CanReceiveAgentTask(message, AgentTrustSession.Engine)) return;
        var client = account;
        string roomId = current.Id, userId = me.Id;
        var sender = members.First(person => person.Id == message.SenderId);
        var replyConsent = ReplyConsent(true);
        var consent = new CheckBox
        {
            Content = new TextBlock { Text = L.Pick("Разрешаю обработку без новых подтверждений",
                "I allow processing without further confirmation"), TextWrapping = TextWrapping.Wrap, Foreground = Color("Ink") },
            Margin = new Thickness(0, 4, 0, 8)
        };
        Dialog(L.Pick("Разрешить следующие задачи?", "Allow future tasks?"),
            L.Pick($"Чат «{current.Name}»\nОтправитель {sender.Name} · {message.SenderId}\n\n" +
                $"Codex получит до {AgentTrustSession.Limit} новых личных задач, включая задачи от ИИ участника. " +
                "Только текст, без файлов, по одной задаче за раз. " +
                "Текущая задача и сообщения, пришедшие во время обработки, останутся для ручного просмотра. " +
                "Автор увидит статус каждой задачи. Без отдельного согласия на личный ответ результаты останутся у вас в разделе «Задания ИИ».\n\n" +
                "Разрешение заменит предыдущее. Его можно отозвать под заголовком чата. При смене чата, выходе или отключении оно сбросится.",
                $"Chat “{current.Name}”\nSender {sender.Name} · {message.SenderId}\n\n" +
                $"Codex will receive up to {AgentTrustSession.Limit} new private tasks, including tasks from this member’s AI. " +
                "Text only, no files, one task at a time. " +
                "The current task and tasks received while busy stay available for manual review. " +
                "The sender sees task progress. Results stay in AI tasks unless you opt in to private replies.\n\n" +
                "This replaces the previous permission. Revoke it under the chat title. Switching chats, signing out or disconnecting resets it."),
            L.Pick("Разрешить", "Allow"), async () =>
            {
                if (consent.IsChecked != true)
                    throw new ChatError(L.Pick("Поставьте отметку, чтобы дать разрешение.", "Check the box to give permission."));
                bool share = replyConsent.IsChecked == true;
                replyConsent.IsChecked = consent.IsChecked = false;
                // Refresh the server watermark after consent. Never trust a local clock,
                // stale history or messages that arrived while this dialog was open.
                string? knownTail = messages.LastOrDefault()?.Id;
                var baseline = await client.Read(roomId);
                var grant = new AgentTrustSession(roomId, userId, message.SenderId, message.CreatedAt, share);
                if (account != client || !TrustStillValid(grant) || !grant.Matches(current?.Id, me?.Id, message) ||
                    !CanReceiveAgentTask(message, AgentTrustSession.Engine) || !grant.AdvanceFrom(baseline, knownTail, sender))
                {
                    grant.Revoke();
                    throw new ChatError(L.Pick("Проверьте доступ к чату и подключение Codex.", "Check chat access and the Codex connection."));
                }
                RevokeAgentTrust();
                agentTrust = grant;
                Dismiss();
                UpdateAgentTrustBadge();
            });
        People.Children.Add(consent);
        People.Children.Add(replyConsent);
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
    }

    private void CheckAgentTrust(IReadOnlyList<ChatMessage> received)
    {
        if (agentTrust is not { } grant) return;
        if (!TrustStillValid(grant) || grant.Running is { } running && !CanReceiveAgentTask(running, AgentTrustSession.Engine))
        {
            RevokeAgentTrust();
            return;
        }
        grant.Replies.RemoveAll(r => !messages.Contains(r.Message));
        var task = grant.Take(current?.Id, me?.Id, received, AgentTaskBusy || Shade.IsVisible);
        if (task == null) return;
        if (!CanReceiveAgentTask(task, AgentTrustSession.Engine))
        {
            RevokeAgentTrust();
            return;
        }
        UpdateAgentTrustBadge();
        _ = ProcessTrustedTaskAsync(grant, task);
    }

    private async Task ProcessTrustedTaskAsync(AgentTrustSession grant, ChatMessage task)
    {
        AgentResult result;
        try
        {
            result = await RunTrustedAgentTaskAsync(task, grant);
            await AdvanceAgentTrustAsync(grant);
        }
        catch (OperationCanceledException) when (grant.Revoked) { return; }
        catch (Exception)
        {
            if (agentTrust != grant) return;
            // A failed access check or unavailable restricted mode must not trigger retries.
            RevokeAgentTrust();
            ShowNotice(L.Pick("Обработка остановлена. Разрешение отозвано. Откройте задачу вручную.",
                "Processing stopped. Permission revoked. Open the task manually."));
            return;
        }
        if (agentTrust != grant) return;
        if (!TrustStillValid(grant) || !CanReceiveAgentTask(task, AgentTrustSession.Engine))
        {
            RevokeAgentTrust();
            return;
        }
        grant.Finish(task, result);
        UpdateAgentTrustBadge();
        ShowNotice(result.Delivery == AgentDelivery.Sent ? result.Notice :
            result.Notice + " " + L.Pick("Откройте «Задания ИИ».", "Open AI tasks."));
    }

    private void UpdateAgentTrustBadge()
    {
        if (agentTrust is not { } grant) return;
        string sender = Short(PersonName(grant.SenderId), 16);
        string status = grant.Running != null ? L.Pick("обработка", "processing") :
            grant.Remaining == 0 ? L.Pick("лимит исчерпан", "limit reached") :
            L.Pick($"осталось {grant.Remaining}", $"{grant.Remaining} left");
        string mode = grant.AutoReply ? L.Pick("Автоответ", "Auto-reply") : "Codex";
        AgentTrustBadge.Content = L.Pick($"Отозвать · {mode} · {status} · {sender}",
            $"Revoke · {mode} · {status} · {sender}");
        AgentTrustBadge.ToolTip = L.Pick("Отозвать разрешение, остановить обработку и очистить результаты",
            "Revoke permission, stop processing and clear results");
        AgentTrustBadge.Visibility = Visibility.Visible;
    }

    private void RevokeAgentTrust()
    {
        var grant = agentTrust;
        agentTrust = null;
        AgentTrustBadge.Visibility = Visibility.Collapsed;
        AgentTrustBadge.Content = null;
        grant?.Revoke();
    }

    private void RevokeAgentTrustClick(object sender, RoutedEventArgs e)
    {
        RevokeAgentTrust();
        ShowNotice(L.Pick("Разрешение отозвано. Каждая задача требует подтверждения.",
            "Permission revoked. Each task needs confirmation."));
    }

    private void AddAgentTrustControls(StackPanel panel)
    {
        if (agentTrust is not { } grant) return;
        UpdateAgentTrustBadge();
        var revoke = new Button { Style = Look("Soft"), Content = new TextBlock { Text = AgentTrustBadge.Content.ToString() },
            ToolTip = AgentTrustBadge.ToolTip, Margin = new Thickness(0, 6, 0, 4) };
        revoke.Click += (sender, args) => { Dismiss(); RevokeAgentTrustClick(sender, args); };
        panel.Children.Add(revoke);
        foreach (var (message, result) in grant.Replies.AsEnumerable().Reverse())
        {
            AgentExecution.TryParse(message.Text, out _, out string request);
            var review = new Button { Style = Look("Bare"), HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock { Text = L.Pick("Результат · ", "Result · ") + Short(request, 60) } };
            review.Click += (_, _) =>
            {
                if (agentTrust != grant || !TrustStillValid(grant)) return;
                string sender = PersonName(message.SenderId);
                string title = L.Pick("Ответ Codex", "Codex reply");
                if (result.Delivery == AgentDelivery.Sent)
                    Dialog(title, result.Notice + " · " + sender);
                else Dialog(title, result.Notice + "\n" +
                        L.Pick($"Проверьте ответ. Личный черновик получит адресата «{sender}».",
                            $"Review the reply. The draft will be addressed privately to {sender}."),
                        L.Pick("В личный черновик", "Private draft"), async () =>
                    {
                        if (agentTrust == grant && TrustStillValid(grant) && CanReceiveAgentTask(message, AgentTrustSession.Engine))
                            await UseAgentReplyAsync(message, result.Text);
                    });
                AgentPreviewText(L.Pick("Задание", "Task"), request);
                AgentPreviewText(L.Pick("Ответ", "Reply"), result.Text);
            };
            panel.Children.Add(review);
        }
    }
}

#if SHARED_GPT_SMOKE
internal static class AgentTrustChecks
{
    public static void Run()
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException("Agent trust: " + reason);
        }
        var grant = new AgentTrustSession("room", "me", "sender", 100);
        Check(!grant.AutoReply, "automatic replies require separate consent");
        var task = new ChatMessage("id", "sender", "me", "[SharedGPT:Codex]\nSynthetic task", 101, null, "chat");
        ChatMessage? Take(ChatMessage candidate, bool busy = false) => grant.Take("room", "me", [candidate], busy);
        Check(grant.Take("other", "me", [task], false) == null, "room");
        Check(grant.Take("room", "other", [task], false) == null, "account");
        Check(Take(task with { CreatedAt = 100 }) == null, "already visible at consent");
        foreach (var invalid in new[]
        {
            task with { SenderId = "other" }, task with { SenderId = "me" },
            task with { RecipientId = null }, task with { RecipientId = "other" },
            task with { Text = "[SharedGPT:Classic]\nExample" }, task with { Text = "ordinary text" },
            task with { Text = task.Text + new string('x', AgentExecution.TextLimit) },
            task with { Source = "other" }, task with { File = new Attachment("file", "test.txt", 1) }
        }) Check(!grant.Matches("room", "me", invalid), "out of scope");
        var second = task with { Id = "second", CreatedAt = 102 };
        Check(grant.Take("room", "me", [task, second], false) == task, "fresh task");
        Check(Take(second with { CreatedAt = 103 }) == null, "already running");
        grant.Finish(task, new AgentResult("result"));
        Check(Take(task with { CreatedAt = 104 }) == null, "duplicate ID");
        Check(Take(second) == null && grant.Replies.Count == 1, "repaint");
        Check(Take(second with { CreatedAt = 105 }, true) == null, "other task running");
        grant.Advance(106);
        Check(Take(second with { CreatedAt = 106 }) == null, "manual reservation");
        for (int i = 1; i < AgentTrustSession.Limit; i++)
        {
            var next = task with { Source = "ai", Id = $"new-{i}", CreatedAt = 106 + i };
            Check(Take(next) == next, "explicitly addressed AI task");
            grant.Finish(next, null);
            Check(Take(next) == null, "failed task replay");
        }
        Check(grant.Remaining == 0 && Take(second with { CreatedAt = 200 }) == null, "quota");
        grant.Revoke();
        Check(grant.Replies.Count == 0, "clear results");
        grant = new AgentTrustSession("room", "me", "sender", 100, true);
        for (int i = 0; i < AgentTrustSession.Limit; i++)
        {
            var next = task with { Id = $"approved-{i}", CreatedAt = 101 + i };
            Check(Take(next) == next && grant.AutoReply, "approved reply within quota");
            grant.Finish(next, new AgentResult("result", AgentDelivery.Sent));
        }
        Check(!grant.AutoReply && Take(second with { CreatedAt = 200 }) == null, "automatic reply quota exhausted");
        grant.Revoke();
        var sender = new Person("sender", "Synthetic");
        var rights = new RoomPermissions(true, true, true, true, false);
        var settings = new RoomSettings("room", "default", [], 1, rights);
        var snapshot = new History([new Person("me", "Local"), sender], [task, second], false, settings);
        foreach (bool manual in new[] { false, true })
        {
            grant = new AgentTrustSession("room", "me", "sender", 100);
            if (manual) grant.Advance(task.CreatedAt);
            else Check(Take(task) == task, "before inactive interval");
            Check(!grant.AdvanceFrom(snapshot, "missing", sender), "gap in history");
            Check(!grant.AdvanceFrom(snapshot with { Settings = null }, task.Id, sender), "missing permissions");
            Check(!grant.AdvanceFrom(snapshot with { Members = [sender] }, task.Id, sender), "recipient missing");
            Check(!grant.AdvanceFrom(snapshot with { Settings = settings with { Permissions = rights with { Ai = false } } },
                task.Id, sender), "AI disabled");
            Check(grant.AdvanceFrom(snapshot, task.Id, sender), "verified closing snapshot");
            if (!manual) grant.Finish(task, new AgentResult("result"));
            Check(Take(second) == null, "message received between polls while busy");
            Check(Take(task with { Id = "after", CreatedAt = 103 }) != null, "new task after closing snapshot");
            grant.Revoke();
        }
        grant = new AgentTrustSession("room", "me", "sender", 100);
        var token = grant.Token;
        Check(Take(task) == task, "new consent");
        grant.Revoke();
        grant.Finish(task, new AgentResult("late"));
        Check(token.IsCancellationRequested && grant.Replies.Count == 0 && Take(second) == null, "revocation");
    }
}
#endif
