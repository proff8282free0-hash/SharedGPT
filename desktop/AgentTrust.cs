using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

// One in-memory grant. Only the server-ordered tail following the last known
// message is passed here. Repainting the feed or loading older pages does nothing.
internal sealed class AgentTrustSession(string roomId, string recipientId, string senderId, long since, bool autoReply = false)
{
    public const int Limit = 5;
    internal bool AiOnly { get; init; }
    internal bool Attachments { get; init; }
    internal Person? Member { get; init; }
    internal long? RoomVersion { get; init; }
    internal LocalLayout? Layout { get; init; }
    private readonly Queue<ChatMessage> pending = [];
    internal int Pending => pending.Count;
    internal bool Queued(string id) => pending.Any(m => m.Id == id);
    internal static bool Supported(Attachment? file)
    {
        if (file == null) return true;
        try { AgentExecution.CheckFile(file.Name, file.Size); return true; }
        catch (ChatError) { return false; }
    }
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
        message.SenderId == senderId && (!AiOnly || message.Source == "ai") && message.EditedAt == null &&
        (message.File == null || Attachments && Supported(message.File)) &&
        AgentAttempt.Eligible(message, recipientId) &&
        AgentExecution.TryParse(message.Text, out var model, out _) && model == Engine;

    public void Advance(long timestamp) => cursor = Math.Max(cursor, timestamp);

    public bool AdvanceFrom(History snapshot, string? knownTail, Person sender)
    {
        if (Revoked || sender.Id != senderId || !snapshot.Members.Contains(sender) ||
            !snapshot.Members.Any(m => m.Id == recipientId) ||
            snapshot.Settings?.Permissions is not { Ai: true, Direct: true } rights ||
            (Member != null && (Member != sender || RoomVersion != snapshot.Settings.Version)) ||
            (Attachments && !rights.Files) ||
            string.IsNullOrEmpty(knownTail) || !snapshot.Messages.Any(m => m.Id == knownTail)) return false;
        // A member grant queues new tasks when Refresh next merges the
        // authenticated tail. A manual dialog must not consume that tail.
        // Legacy grants without a queue skip the entire busy interval.
        if (Member == null) Advance(snapshot.Messages.Max(m => m.CreatedAt));
        return true;
    }

    // A previous attempt (even a failed one) always needs manual review.
    internal static bool Fresh(string? status) => status is null or "sent" or "delivered";

    public ChatMessage? Take(string? room, string? user, IReadOnlyList<ChatMessage> tail, bool busy,
        Func<ChatMessage, bool>? available = null)
    {
        if (Revoked || room != roomId || user != recipientId || Remaining == 0) return null;
        long previous = cursor;
        if (Member != null)
        {
            // A second device can accept a task while it waits here. Discard
            // stale entries before filling slots, preserving the original order.
            if (available != null)
                for (int count = pending.Count; count > 0; count--)
                {
                    var queued = pending.Dequeue();
                    if (available(queued)) pending.Enqueue(queued);
                }
            foreach (var m in tail)
            {
                Advance(m.CreatedAt);
                if (m.CreatedAt > previous && pending.Count < Remaining && Matches(room, user, m) &&
                    !started.Contains(m.Id) && !Queued(m.Id) && (available == null || available(m))) pending.Enqueue(m);
            }
            if (busy || Running != null || !pending.TryDequeue(out var first) || !started.Add(first.Id)) return null;
            return Running = first;
        }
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
        if (Remaining == 0)
        {
            AutoReply = false;
            Layout?.Disarm();
        }
    }

    public void Revoke()
    {
        if (Revoked) return;
        Revoked = true;
        AutoReply = false;
        Layout?.Disarm();
        Running = null;
        Replies.Clear();
        pending.Clear();
        stop.Cancel();
        stop.Dispose();
    }
}

public partial class MainWindow
{
    private AgentTrustSession? agentTrust;
    private Action? refreshTrustControls;

    private bool HasAgentTrust(ChatMessage message) => agentTrust is { } grant &&
        (grant.Remaining > 0 || grant.Running == message) && grant.Matches(current?.Id, me?.Id, message);

    private bool HasTrustedTask(ChatMessage message) => agentTrust is { } grant &&
        (grant.Running?.Id == message.Id || grant.Queued(message.Id) || grant.Replies.Any(r => r.Message.Id == message.Id));

    private void ReserveManualAgentTask(ChatMessage message) => agentTrust?.Advance(message.CreatedAt);

    private bool TrustStillValid(AgentTrustSession grant) =>
        !closed && account != null && !grant.Revoked && current?.Id == grant.RoomId &&
        (grant.Member == null || members.Contains(grant.Member) && roomSettings?.Version == grant.RoomVersion) &&
        me?.Id == grant.RecipientId && members.Any(person => person.Id == grant.SenderId) &&
        roomSettings?.Permissions is { Ai: true, Direct: true } rights && (!grant.Attachments || rights.Files) &&
        IsAgentConnected(AgentTrustSession.Engine);

    // Recheck identity, rights and history continuity after a manual dialog.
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

    private void EnableAgentTrust(Person sender, string? sample = null)
    {
        if (closed || current is not { IsVault: false } room || account is not { } client ||
            !members.Contains(sender) || sender.Id == me.Id || !IsAgentConnected("Codex") ||
            AgentTaskBusy || roomSettings is not { Permissions: { Direct: true, Ai: true } } settings)
        {
            ShowNotice(L.Pick("Подключите свободный Codex и проверьте права в чате.",
                "Connect an idle Codex and check chat permissions."));
            return;
        }
        var user = me;
        bool Here() => !closed && current?.Id == room.Id && account == client && me == user &&
            IsAgentConnected("Codex") && members.Contains(sender) && !AgentTaskBusy && roomSettings?.Version == settings.Version;
        OpenTrustedPanel(sender, sample, async options =>
        {
            if (!Here()) throw AgentContextChanged();
            LocalLayout? layout = null;
            if (options.Plan != null && options.Folder != null)
            {
                layout = await Task.Run(() => LocalLayout.Prepare(options.Folder, options.Plan, options.Apply, default));
                if (!Here()) throw AgentContextChanged();
                if (!ApproveLayout(sender, layout)) throw new ChatError(L.Pick(
                    "Разрешение не выдано. Проверьте список или измените настройки.",
                    "Permission was not granted. Review the list or adjust the settings."));
            }
            if (!Here() || options.Apply && (layout == null || layout.Conflicts)) throw AgentContextChanged();
            // The grant starts after consent AND a fresh authenticated history read.
            var baseline = await client.Read(room.Id);
            if (!Here() || !baseline.Members.Contains(sender) || !baseline.Members.Contains(user) ||
                baseline.Settings is not { Permissions: { Ai: true, Direct: true } } fresh ||
                fresh.Version != settings.Version || options.Attachments && !fresh.Permissions.Files)
                throw AgentContextChanged();
            var grant = new AgentTrustSession(room.Id, user.Id, sender.Id,
                baseline.Messages.Select(m => m.CreatedAt).DefaultIfEmpty().Max(), options.Share)
            {
                AiOnly = options.AiOnly, Attachments = options.Attachments, Member = sender,
                RoomVersion = settings.Version, Layout = layout
            };
            RevokeAgentTrust();
            ApplyChatPage(baseline, taskReceiptVersion);
            if (!Here()) { grant.Revoke(); throw AgentContextChanged(); }
            agentTrust = grant;
            UpdateAgentTrustBadge();
        });
    }

    // A history reset can temporarily drop the original task from the loaded
    // page. Keep its reply private until that exact message is visible again.
    // Loading an older page must not advance the task cursor or run the queue.
    private void RecheckTrustedResults()
    {
        if (agentTrust is not { } grant) return;
        if (!TrustStillValid(grant))
        {
            RevokeAgentTrust();
            return;
        }
        grant.Replies.RemoveAll(r => !messages.Contains(r.Message) && !MayBeOnOlderPage(r.Message));
        refreshTrustControls?.Invoke();
    }

    private void CheckAgentTrust(IReadOnlyList<ChatMessage> received)
    {
        RecheckTrustedResults();
        if (agentTrust is not { } grant) return;
        if (grant.Running is { } running && !CanReceiveAgentTask(running, AgentTrustSession.Engine))
        {
            RevokeAgentTrust();
            return;
        }
        bool Available(ChatMessage item) => CanReceiveAgentTask(item, AgentTrustSession.Engine) &&
            AgentTrustSession.Fresh(taskReceipts.GetValueOrDefault(item.Id)?.Status);
        int pending = grant.Pending;
        var task = grant.Take(current?.Id, me?.Id, received, AgentTaskBusy || Shade.IsVisible, Available);
        if (task == null)
        {
            if (pending != grant.Pending || received.Count > 0) UpdateAgentTrustBadge();
            return;
        }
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
            if (grant.Member == null) await AdvanceAgentTrustAsync(grant);
        }
        catch (OperationCanceledException) when (grant.Revoked) { return; }
        catch (StaleAgentTaskException)
        {
            if (agentTrust != grant) return;
            // The final server check found a stale task. Keep the attempt
            // counted and preserve unrelated results for their owner's review.
            grant.Finish(task, null);
            UpdateAgentTrustBadge();
            ShowNotice(L.Pick("Задание пропущено. Оно уже обрабатывалось или недоступно.",
                "Task skipped. It was already handled or is no longer available."));
            if (grant.Pending > 0) CheckAgentTrust([]);
            return;
        }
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
        if (grant.Pending > 0) CheckAgentTrust([]);
    }

    private void UpdateAgentTrustBadge()
    {
        if (agentTrust is not { } grant) return;
        string sender = Short(PersonName(grant.SenderId), 16);
        string status = grant.Running != null ? L.Pick("обработка", "processing") :
            grant.Remaining == 0 ? L.Pick("лимит исчерпан", "limit reached") :
            L.Pick($"осталось {grant.Remaining}", $"{grant.Remaining} left");
        string mode = grant.AutoReply ? L.Pick("Автоответ", "Auto-reply") : "Codex";
        if ((grant.Remaining > 0 || grant.Running != null) && grant.Layout is { } layout)
            mode += layout.Armed ? L.Pick(" + перенос", " + move") : L.Pick(" + сверка", " + check");
        if (grant.Pending > 0) status += L.Pick($" · очередь {grant.Pending}", $" · queued {grant.Pending}");
        AgentTrustBadge.Content = L.Pick($"Отозвать · {mode} · {status} · {sender}",
            $"Revoke · {mode} · {status} · {sender}");
        AgentTrustBadge.ToolTip = L.Pick("Отозвать разрешение, остановить обработку и очистить результаты",
            "Revoke permission, stop processing and clear results");
        AgentTrustBadge.Visibility = Visibility.Visible;
        UpdateTaskCount();
        refreshTrustControls?.Invoke();
    }

    private void RevokeAgentTrust()
    {
        var grant = agentTrust;
        agentTrust = null;
        AgentTrustBadge.Visibility = Visibility.Collapsed;
        AgentTrustBadge.Content = null;
        grant?.Revoke();
        if (grant != null) UpdateTaskCount();
        refreshTrustControls?.Invoke();
        refreshTrustControls = null;
    }

    private void RevokeAgentTrustClick(object sender, RoutedEventArgs e)
    {
        RevokeAgentTrust();
        ShowNotice(L.Pick("Разрешение отозвано. Каждая задача требует подтверждения.",
            "Permission revoked. Each task needs confirmation."));
    }

    private void AddAgentTrustControls(StackPanel panel)
    {
        RecheckTrustedResults();
        if (agentTrust is not { } grant) return;
        UpdateAgentTrustBadge();
        var title = new TextBlock();
        var revoke = new Button { Style = Look("Soft"), Content = title,
            ToolTip = AgentTrustBadge.ToolTip, Margin = new Thickness(0, 6, 0, 4) };
        revoke.Click += (sender, args) =>
        {
            if (agentTrust != grant) return;
            Dismiss();
            RevokeAgentTrustClick(sender, args);
        };
        panel.Children.Add(revoke);
        // A task can finish while this dialog is open. Refresh just this
        // section and retain the revoke button used by the task guide.
        refreshTrustControls = () =>
        {
            if (agentTrust != grant) { panel.Children.Clear(); return; }
            title.Text = AgentTrustBadge.Content?.ToString() ?? "";
            if (panel.Children.Count > 1) panel.Children.RemoveRange(1, panel.Children.Count - 1);
            AddTrustedResults(panel, grant);
        };
        resetTaskPanel += () => refreshTrustControls = null;
        refreshTrustControls();
    }

    private void AddTrustedResults(StackPanel panel, AgentTrustSession grant)
    {
        foreach (var (message, result) in grant.Replies.AsEnumerable().Reverse())
        {
            bool Available() => agentTrust == grant && TrustStillValid(grant) &&
                grant.Matches(current?.Id, me?.Id, message) && CanReceiveAgentTask(message, AgentTrustSession.Engine) &&
                grant.Replies.Contains((message, result));
            if (!Available()) continue;
            AgentExecution.TryParse(message.Text, out _, out string request);
            string state = result.Delivery switch
            {
                AgentDelivery.Sent => L.Pick("Отправлено", "Sent"),
                AgentDelivery.Unconfirmed => L.Pick("Отправка не подтверждена", "Delivery unconfirmed"),
                AgentDelivery.StatusUnknown => L.Pick("Статус неизвестен", "Status unknown"),
                _ => L.Pick("На проверку", "For review")
            };
            var review = new Button { Style = Look("Bare"), HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = result.Notice, Content = new TextBlock { Text = state + " · " + Short(request, 60) } };
            review.Click += (_, _) =>
            {
                if (!Available()) return;
                ReviewAgentResult(message, AgentTrustSession.Engine, result, grant);
                AgentPreviewText(L.Pick("Задание", "Task"), request);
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
        var longGrant = new AgentTrustSession("room", "me", "sender", 100);
        var later = task with { CreatedAt = 101 + (long)TimeSpan.FromDays(7).TotalMilliseconds };
        var signal = longGrant.Token;
        Check(!signal.IsCancellationRequested && longGrant.Take("room", "me", [later], false) == later,
            "accept later work within same grant");
        longGrant.Revoke();
        Check(signal.IsCancellationRequested && longGrant.Running == null, "revocation cancels ongoing work");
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
