using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
#if SHARED_GPT_SMOKE
using System.Text.Json;
#endif

namespace SharedChat;

internal sealed partial class ChatService
{
    private sealed record TaskConfirmation(string Status, ChatMessage? Message = null);

    internal static object StatusRequest(string roomId, string messageId, string status, Guid? attemptId)
    {
        if (status == "delivered" && attemptId == null)
            return new { action = "taskStatus", roomId, messageId, status };
        if (status is not ("accepted" or "running" or "completed" or "failed") ||
            attemptId == null || attemptId == Guid.Empty)
            throw TaskReceipt.Conflict();
        return new { action = "taskStatus", roomId, messageId, status, attemptId };
    }

    internal async Task<string> TaskStatusAsync(string roomId, string messageId, string status,
        Guid? attemptId = null, CancellationToken ct = default)
    {
        var result = await Request<TaskConfirmation>(StatusRequest(roomId, messageId, status, attemptId),
            DeviceToken, ct, messageAction: true);
        // A delivery acknowledgement can race acceptance on another device.
        if (!TaskReceipt.Known(result.Status) || (status != "delivered" && result.Status != status))
            throw TaskReceipt.Conflict();
        return result.Status;
    }

    internal static object ReplyRequest(string roomId, string messageId, Guid attemptId, string text, bool reviewed = false)
    {
        int first = text.IndexOf('\n');
        if (attemptId == Guid.Empty || first < 0 || text[..first] is not ("Ответ Codex" or "Codex reply" or "Ответ Classic" or "Classic reply") ||
            string.IsNullOrWhiteSpace(text[(first + 1)..]) || text.Length > AgentExecution.TextLimit ||
            text.Contains('\0') || MessageActions.Protected(text))
            throw new ChatError(L.Pick("Проверьте текст ответа. В ответе нельзя передавать новые задания.",
                "Check the reply. A reply cannot contain new tasks."));
        // The server derives the recipient exclusively from the original private task.
        if (reviewed) return new { action = "taskReply", roomId, messageId, attemptId, text, reviewed };
        return new { action = "taskReply", roomId, messageId, attemptId, text };
    }

    internal async Task<ChatMessage> TaskReplyAsync(string roomId, string messageId, Guid attemptId,
        string text, CancellationToken ct = default, bool reviewed = false)
    {
        var result = await Request<TaskConfirmation>(ReplyRequest(roomId, messageId, attemptId, text, reviewed),
            DeviceToken, ct, messageAction: true);
        if (result.Status != "replied" || result.Message is not { Source: "ai", File: null } sent ||
            string.IsNullOrEmpty(sent.RecipientId) || sent.SenderId == sent.RecipientId ||
            string.IsNullOrWhiteSpace(sent.Id) || sent.Id == messageId || sent.Text != text ||
            sent.TaskReplyTo != messageId || sent.Revision != 0)
            throw TaskReceipt.Conflict();
        return sent;
    }

    // History carries the task link and exact text, but not the attempt UUID.
    // This confirms that the intended private reply exists, independently of
    // which device's attempt committed it. It does not send anything.
    internal Task<ChatMessage?> ConfirmTaskReplyAsync(string roomId, ChatMessage task, string user, string text,
        CancellationToken ct = default) =>
        FindTaskReplyAsync(task, user, text, (before, token) => Read(roomId, before, token), ct);

    internal static async Task<ChatMessage?> FindTaskReplyAsync(ChatMessage task, string user, string text,
        Func<string?, CancellationToken, Task<History>> read, CancellationToken ct)
    {
        if (!AgentAttempt.Eligible(task, user)) throw TaskReceipt.Conflict();
        string? before = null;
        ChatMessage? found = null;
        var cursors = new HashSet<string>();
        long? observedChanges = null;
        long? observedSettings = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var history = await read(before, ct);
            ct.ThrowIfCancellationRequested();
            observedChanges ??= history.ChangesVersion;
            if (history.ChangesVersion != observedChanges) throw TaskReceipt.Conflict();
            if (history.Settings is not { Permissions: { Ai: true, Direct: true } rights } settings ||
                (task.File != null && !rights.Files)) throw TaskReceipt.Conflict();
            observedSettings ??= settings.Version;
            if (settings.Version != observedSettings) throw TaskReceipt.Conflict();
            if (!history.Members.Any(p => p.Id == task.SenderId) || !history.Members.Any(p => p.Id == user))
                throw TaskReceipt.Conflict();

            int original = Array.FindIndex(history.Messages, item => item.Id == task.Id);
            // Messages are returned in ascending order, with the newest page first.
            for (int i = 0; i < history.Messages.Length; i++)
            {
                var item = history.Messages[i];
                if (item.TaskReplyTo != task.Id) continue;
                if (found != null || original >= i || !AgentAttempt.MatchesReply(item, task, user, text))
                    throw TaskReceipt.Conflict();
                found = item;
            }
            if (original >= 0)
            {
                if (history.Messages[original] != task) throw TaskReceipt.Conflict();
                bool replied = history.TaskStates?.GetValueOrDefault(task.Id) == "replied";
                if (replied != (found != null)) throw TaskReceipt.Conflict();
                return found;
            }
            if (!history.More || history.Messages.Length == 0) throw TaskReceipt.Conflict();
            before = history.Messages[0].Id;
            if (string.IsNullOrWhiteSpace(before) || !cursors.Add(before)) throw TaskReceipt.Conflict();
        }
    }
}

// Receipts belong to the loaded room, independently of message equality and the trust cursor.
internal sealed class TaskReceipt(bool incoming)
{
    internal string Status { get; private set; } = "sent";
    private long changed;
    private long retryAt;
    private TextBlock? label;
    private Button? review;

    internal void BindReview(Button button)
    {
        review = button;
        Draw();
    }

    internal static bool IsTask(ChatMessage message, string viewer) =>
        message.Revision == 0 && message.TaskReplyTo == null && message.Source is "chat" or "ai" &&
        !string.IsNullOrEmpty(message.Id) && !string.IsNullOrEmpty(message.SenderId) &&
        !string.IsNullOrEmpty(message.RecipientId) && message.SenderId != message.RecipientId &&
        (message.RecipientId == viewer || message.SenderId == viewer) &&
        AgentExecution.TryParse(message.Text, out _, out string body) &&
        body.Any(ch => ch != '\uFEFF' && !char.IsWhiteSpace(ch));

    internal static ChatError Conflict() => new(L.Service("Состояние задания изменилось. Обновите переписку."));

    internal static bool Known(string status) =>
        status is "delivered" or "accepted" or "running" or "completed" or "failed" or "replied";

    internal bool NeedsReview => incoming && Status is "sent" or "delivered" or "failed";
    internal bool Pending => incoming && Status == "sent" && Environment.TickCount64 >= retryAt;
    internal void BackOff(bool permanent) =>
        retryAt = permanent ? long.MaxValue : Environment.TickCount64 + 60_000;

    internal bool VisibleAndWaiting(ScrollViewer viewport)
    {
        if (Status == "replied" || label is not { IsVisible: true, ActualHeight: > 0 } ||
            !label.IsDescendantOf(viewport)) return false;
        double top = label.TranslatePoint(default, viewport).Y;
        return top < viewport.ActualHeight && top + label.ActualHeight > 0;
    }

    internal bool Update(string status, long observed, long version)
    {
        // Ignore a read started before the newer update. A new accepted attempt may follow
        // a failure or a stalled run, but delivery must never overwrite a later status.
        if (changed > observed || !Known(status) || status == Status || Status == "replied" ||
            (Status == "completed" && status != "replied") ||
            (status == "delivered" && Status != "sent")) return false;
        Status = status;
        changed = version;
        Draw();
        return true;
    }

    internal void Bind(TextBlock target)
    {
        label = target;
        Draw();
    }

    private void Draw()
    {
        if (review != null)
            review.Visibility = Status is "completed" or "replied" ? Visibility.Collapsed : Visibility.Visible;
        if (label == null) return;
        var (icon, name, hint) = Describe(Status);
        label.Text = icon + "  " + name;
        label.ToolTip = hint;
        AutomationProperties.SetName(label, name);
        AutomationProperties.SetHelpText(label, hint);
    }

    internal static (string Icon, string Name, string Hint) Describe(string status) => status switch
        {
            "delivered" => ("✓✓", L.Pick("Доставлено", "Delivered"),
                L.Pick("Задание получено приложением адресата. Прочтение не подтверждено.",
                    "The recipient’s app received the task. This does not confirm it was read.")),
            "accepted" => ("●", L.Pick("Принято", "Accepted"),
                L.Pick("Задание принято. Возможны подготовка помощника и ожидание ввода в Classic.",
                    "Task accepted. The assistant may be preparing or waiting for input in Classic.")),
            "running" => ("◷", L.Pick("Выполняется", "Running"),
                L.Pick("Помощник выполняет задание.", "The assistant is working on the task.")),
            "completed" => ("✓", L.Pick("Выполнено", "Completed"),
                L.Pick("Задание выполнено. Отправка ответа автору пока не подтверждена.", "Task complete. A reply to the author has not been confirmed yet.")),
            "replied" => ("↩", L.Pick("Ответ отправлен", "Replied"),
                L.Pick("Ответ отправлен автору задания лично.", "A private reply was sent to the task author.")),
            "failed" => ("!", L.Pick("Не завершено", "Not completed"),
                L.Pick("Выполнение остановлено или произошла ошибка. Проверьте переписку перед повтором.",
                    "The task was stopped or failed. Check the conversation before retrying.")),
            _ => ("✓", L.Pick("Отправлено", "Sent"),
                L.Pick("Сервер сохранил задание. Доставка пока не подтверждена.",
                    "The server saved the task. Delivery has not yet been confirmed."))
        };
}

public partial class MainWindow
{
    private readonly Dictionary<string, TaskReceipt> taskReceipts = [];
    private long taskReceiptVersion;
    private CancellationTokenSource? activeDelivery;
    private long nextOlderTaskCheck;
    private bool checkingOlderTasks;

    private void ClearTaskReceipts()
    {
        activeDelivery?.Cancel();
        activeDelivery = null;
        nextOlderTaskCheck = 0;
        taskReceipts.Clear();
        UpdateTaskCount();
    }

    private void PruneTaskReceipts()
    {
        foreach (var (id, saved) in reviewDrafts.ToArray())
            if (!members.Any(p => p.Id == saved.Message.SenderId) ||
                !messages.Contains(saved.Message) && !MayBeOnOlderPage(saved.Message))
                reviewDrafts.Remove(id);
        if (taskReceipts.Count == 0) return;
        var loaded = messages.Select(m => m.Id).ToHashSet();
        foreach (var id in taskReceipts.Keys.Where(id => !loaded.Contains(id)).ToArray())
            taskReceipts.Remove(id);
    }

    private void AddTaskBadge(StackPanel body, ChatMessage message)
    {
        if (current?.IsVault != false || !TaskReceipt.IsTask(message, me.Id)) return;
        bool incoming = message.RecipientId == me.Id;
        if (!taskReceipts.TryGetValue(message.Id, out var receipt))
            taskReceipts.Add(message.Id, receipt = new TaskReceipt(incoming));
        var label = new TextBlock { Foreground = Color("Accent"), FontSize = 12, FontWeight = FontWeights.SemiBold };
        receipt.Bind(label);
        body.Children.Add(new Border
        {
            Child = label, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 7, 0, 1), HorizontalAlignment = HorizontalAlignment.Left,
            Background = Color(incoming ? "Tint" : "Surface")
        });
    }

    private void ApplyTaskStatus(string roomId, string messageId, string status)
    {
        if (closed || current?.Id != roomId || account == null) return;
        UpdateTaskBadge(messageId, status, taskReceiptVersion);
    }

    private void UpdateTaskBadge(string messageId, string status, long observed)
    {
        if (taskReceipts.TryGetValue(messageId, out var receipt) &&
            receipt.Update(status, observed, taskReceiptVersion + 1))
        {
            taskReceiptVersion++;
            if (status == "replied") reviewDrafts.Remove(messageId);
            UpdateTaskCount();
        }
    }

    private void MergeTaskReceipts(History page, long observed)
    {
        if (page.TaskStates != null)
            foreach (var message in page.Messages)
                if (page.TaskStates.TryGetValue(message.Id, out string? state))
                    UpdateTaskBadge(message.Id, state, observed);
    }

    // At most one extra page on a regular poll. It only supplies badge data and never
    // advances the trust cursor, rerenders the feed or dispatches tasks or receipts.
    private async Task RefreshOlderTaskBadges(ChatService client, string room, int limit, CancellationToken ct)
    {
        if (!OpenForDelivery || working || AgentTaskBusy || activeDelivery != null || checkingOlderTasks ||
            taskReceipts.Count == 0 || ct.IsCancellationRequested || Environment.TickCount64 < nextOlderTaskCheck) return;
        for (int i = limit - 1; i >= 0; i--)
        {
            if (!taskReceipts.TryGetValue(messages[i].Id, out var receipt) || !receipt.VisibleAndWaiting(Scroller)) continue;
            checkingOlderTasks = true;
            nextOlderTaskCheck = Environment.TickCount64 + 20_000;
            long observed = taskReceiptVersion;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var page = await client.Read(room, messages[i + 1].Id, timeout.Token);
                if (!timeout.IsCancellationRequested && OpenForDelivery && client == account &&
                    current?.Id == room && page.ChangesVersion == changesVersion)
                    MergeTaskReceipts(page, observed);
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch { LocalReports.Event("status.failed"); }
            finally { checkingOlderTasks = false; }
            return;
        }
    }

    private bool OpenForDelivery => !closed && IsActive && IsVisible && WindowState != WindowState.Minimized &&
        Conversation.IsVisible && !Shade.IsVisible && !TutorialOpen;

    // Only the active conversation acknowledges delivery. Background API reads, account
    // verification, previews and inactive windows never send a receipt.
    private void ConfirmTaskDelivery()
    {
        if (activeDelivery != null || checkingOlderTasks || !OpenForDelivery || account == null || current?.IsVault != false)
            return;
        var pending = taskReceipts.Where(p => p.Value.Pending).Take(4).Select(p => p.Key).ToArray();
        if (pending.Length == 0) return;
        activeDelivery = new CancellationTokenSource();
        _ = DeliverTasks(account, current.Id, pending, activeDelivery);
    }

    private async Task DeliverTasks(ChatService client, string room, string[] ids, CancellationTokenSource batch)
    {
        try
        {
            foreach (var id in ids)
            {
                if (!OpenForDelivery || activeDelivery != batch || account != client || current?.Id != room) return;
                if (!taskReceipts.TryGetValue(id, out var receipt) || !receipt.Pending) continue;
                long observed = taskReceiptVersion;
                try
                {
                    var state = await client.TaskStatusAsync(room, id, "delivered", ct: batch.Token);
                    if (batch.IsCancellationRequested || activeDelivery != batch || client != account || current?.Id != room) return;
                    UpdateTaskBadge(id, state, observed);
                }
                catch (Exception) when (batch.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    receipt.BackOff(ex is ChatError { Transient: false });
                    LocalReports.Event("status.failed");
                }
            }
        }
        finally
        {
            if (activeDelivery == batch) activeDelivery = null;
            batch.Dispose();
        }
    }

#if SHARED_GPT_SMOKE
    // The smoke project uses loopback accounts. Never run either AI client or opt into a task.
    private async Task CheckTaskStatusExchange(ChatService author, ChatService observer, string authorId, Action<string> snapshot)
    {
        var client = account!;
        var previous = current;
        var previousChats = chats;
        var room = await client.Create("Проверка статусов");
        string ticket = (await client.InviteCode(room.Id)).Code;
        await author.Join(ticket);
        await observer.Join(ticket);
        await OpenChat(room);
        try
        {
            var task = await author.Send(new SendRequest(room.Id, me.Id, "[SharedGPT:Codex]\nПроверь итог 2 + 2.",
                null, Guid.NewGuid()));
            await Refresh();
            if (OpenForDelivery || activeDelivery != null || taskReceipts[task.Id].Status != "sent" ||
                (await author.Read(room.Id)).TaskStates?.ContainsKey(task.Id) == true)
                throw new Exception("Hidden window sent a receipt");

            var bubble = Feed.Children[Feed.Children.Count - 1];
            var body = (StackPanel)((Border)bubble).Child;
            var review = body.Children.OfType<Button>().Single(b => b.Content?.ToString() ==
                L.Pick("Проверить задание · Codex", "Review task · Codex"));
            agentConnections.Add((me.Id, room.Id, "Codex"));
            review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var consents = People.Children.OfType<CheckBox>().ToArray();
            if (Shade.Visibility != Visibility.Visible || consents.Length != 2 || consents.Any(c => c.IsChecked != false))
                throw new Exception("Manual task needs independent, unchecked consent for the private reply");
            snapshot("task-consent");
            Dismiss();

            // Explicit API calls simulate task progression without granting consent to run any model.
            if (await client.TaskStatusAsync(room.Id, task.Id, "delivered") != "delivered")
                throw new Exception("Missing task delivery");
            await Refresh();
            if (taskReceipts[task.Id].Status != "delivered") throw new Exception("Delivery badge");
            snapshot("task-delivered");
            var attempt = Guid.NewGuid();
            ApplyTaskStatus(room.Id, task.Id, await client.TaskStatusAsync(room.Id, task.Id, "accepted", attempt));
            await client.TaskStatusAsync(room.Id, task.Id, "running", attempt);
            await Refresh();
            if (taskReceipts[task.Id].Status != "running" || changesVersion != 0 ||
                Feed.Children[Feed.Children.Count - 1] != bubble || messages.Single() != task ||
                (await author.Read(room.Id)).TaskStates?[task.Id] != "running" ||
                await client.TaskStatusAsync(room.Id, task.Id, "delivered") != "running")
                throw new Exception("Status-only refresh replaced the bubble, changed identity or regressed");
            snapshot("task-running");

            const string text = "Ответ Codex\n4";
            var reply = await client.TaskReplyAsync(room.Id, task.Id, attempt, text);
            if (await client.TaskReplyAsync(room.Id, task.Id, attempt, text) != reply ||
                reply.RecipientId != authorId || reply.SenderId != me.Id)
                throw new Exception("Task reply lost idempotency or private audience");
            await Refresh();
            var peer = await author.Read(room.Id);
            var other = await observer.Read(room.Id);
            if (taskReceipts[task.Id].Status != "replied" || taskReceipts.Count != 1 ||
                peer.TaskStates?[task.Id] != "replied" || !peer.Messages.SequenceEqual(new[] { task, reply }) ||
                other.Messages.Length != 0 || other.TaskStates?.Count != 0 || peer.ChangesVersion != 0)
                throw new Exception("Reply, status or privacy mismatch");
            snapshot("task-replied");

            var sent = await client.Send(new SendRequest(room.Id, authorId, "[SharedGPT:Codex]\r\nTest", null, Guid.NewGuid()));
            var retry = Guid.NewGuid();
            await author.TaskStatusAsync(room.Id, sent.Id, "accepted", retry);
            await author.TaskStatusAsync(room.Id, sent.Id, "running", retry);
            await author.TaskStatusAsync(room.Id, sent.Id, "completed", retry);
            await Refresh();
            if (taskReceipts[sent.Id].Status != "completed" || taskReceipts[sent.Id].Pending || messages.Count != 3)
                throw new Exception("Local completion incorrectly sent a reply");
        }
        finally
        {
            if (Shade.Visibility == Visibility.Visible) Dismiss();
            var settings = (await client.Read(room.Id)).Settings!;
            await client.DeleteRoom(room.Id, settings.Version, room.Name);
            chats = previousChats;
            await SelectChat(previous);
            drafts.Remove(room.Id);
        }
        Console.WriteLine("OK private task status exchange, manual consent, silent delivery, in-place badge, reply and privacy");
    }
#endif
}

#if SHARED_GPT_SMOKE
internal static class TaskStatusChecks
{
    internal static void Run()
    {
        static void Denied(Action operation)
        {
            try { operation(); }
            catch (ChatError) { return; }
            throw new Exception("Invalid task action accepted");
        }
        var task = new ChatMessage("id", "from", "to", "[sharedgpt:codex]\r\nCheck", 10, null, "ai");
        if (!TaskReceipt.IsTask(task with { Text = "[SharedGPT:Classic]\nTest" }, "to") ||
            !TaskReceipt.IsTask(task, "from") || !TaskReceipt.IsTask(task, "to") || TaskReceipt.IsTask(task, "other"))
            throw new Exception("Task status audience");
        foreach (var bad in new[] { task with { Revision = 1 }, task with { Text = "[SharedGPT:Help]\nTest" },
            task with { TaskReplyTo = "original" }, task with { Text = " [SharedGPT:Codex]\nTest" },
            task with { Text = "[SharedGPT:Codex]\n  " }, task with { Text = "Codex reply\nOK" },
            task with { SenderId = "to" }, task with { RecipientId = null } })
            if (TaskReceipt.IsTask(bad, "to")) throw new Exception("Not a private AI task");

        var attempt = Guid.NewGuid();
        var receipt = JsonSerializer.SerializeToElement(ChatService.StatusRequest("room", "id", "delivered", null));
        if (receipt.EnumerateObject().Count() != 4 || receipt.TryGetProperty("attemptId", out _))
            throw new Exception("Delivery must not reserve an attempt");
        var reply = JsonSerializer.SerializeToElement(ChatService.ReplyRequest("room", "id", attempt, "Codex reply\nOK"));
        if (reply.EnumerateObject().Count() != 5 || reply.GetProperty("attemptId").GetGuid() != attempt ||
            reply.TryGetProperty("recipientId", out _) || reply.GetProperty("action").GetString() != "taskReply")
            throw new Exception("Invalid private reply shape");
        Denied(() => ChatService.StatusRequest("r", "id", "delivered", attempt));
        Denied(() => ChatService.StatusRequest("r", "id", "replied", attempt));
        Denied(() => ChatService.StatusRequest("r", "id", "running", null));
        Denied(() => ChatService.StatusRequest("r", "id", "accepted", Guid.Empty));
        foreach (var text in new[] { "OK", "Codex reply\n ", "Codex reply\r\nOK",
            "Ответ Codex\n[sharedgpt:help]\nTest", "Codex reply\n" + new string('x', 12_000) })
            Denied(() => ChatService.ReplyRequest("room", "id", attempt, text));

        var local = new TaskReceipt(false);
        if (!local.Update("completed", 0, 1) || local.Update("failed", 1, 2) ||
            !local.Update("replied", 1, 2) || local.Update("completed", 2, 3))
            throw new Exception("Invalid transition after reviewing a local reply");
        var state = new TaskReceipt(true);
        var label = new TextBlock();
        state.Bind(label);
        if (!state.Pending || new TaskReceipt(false).Pending || !state.Update("running", 0, 1) ||
            state.Update("delivered", 1, 2) || state.Update("accepted", 0, 2) || state.Pending ||
            !state.Update("failed", 1, 2) || !state.Update("accepted", 2, 3) || !state.Update("replied", 3, 4) ||
            state.Update("failed", 4, 5) || !label.Text.Contains(L.Pick("Ответ отправлен", "Replied")))
            throw new Exception("Stale receipt, retry or badge update");
    }
}
#endif
