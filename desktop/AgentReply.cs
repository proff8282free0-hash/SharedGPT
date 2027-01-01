namespace SharedChat;

internal enum AgentDelivery { Local, Sent, Held, Unconfirmed, StatusUnknown }
internal sealed record AgentResult(string Text, AgentDelivery Delivery = AgentDelivery.Local, Guid? ReviewAttempt = null,
    bool ConfirmedByHistory = false, string? PendingReplyText = null)
{
    public string Notice => Delivery switch
    {
        AgentDelivery.Sent when ConfirmedByHistory => L.Pick("Точный личный ответ автору найден в переписке.",
            "The exact private reply was confirmed in the conversation."),
        AgentDelivery.Sent => L.Pick("Ответ отправлен автору лично.", "Reply sent privately to the sender."),
        AgentDelivery.Held => L.Pick("Автоответ не отправлен. Проверьте текст.", "Automatic reply withheld. Review the text."),
        AgentDelivery.Unconfirmed => L.Pick("Отправка не подтверждена. Текст сохранён для проверки. Обновите переписку и проверьте личный ответ на исходное задание. Повторная отправка недоступна.",
            "Delivery unconfirmed. The text is retained for review. Refresh the conversation and check the private reply to the original task. Resending is unavailable."),
        AgentDelivery.StatusUnknown => L.Pick("Ответ остался у вас. Не удалось подтвердить статус задания.",
            "Your reply stayed local. Task status could not be confirmed."),
        _ => L.Pick("Ответ остался у вас.", "The reply stayed on your device.")
    };
}

// One consent decision and server attempt per invocation. Only the server can
// address a task reply, using the original message and this attempt's UUID.
internal sealed class AgentAttempt(ChatMessage message, string user, bool autoReply)
{
    private readonly Guid id = Guid.NewGuid();
    private int started;

    internal static bool Eligible(ChatMessage message, string user) =>
        !string.IsNullOrWhiteSpace(user) && message.RecipientId == user && message.Text is { Length: > 0 } &&
        !string.IsNullOrWhiteSpace(message.Id) && !string.IsNullOrWhiteSpace(message.SenderId) &&
        TaskReceipt.IsTask(message, user);

    internal static string FormatReply(string engine, string answer) =>
        L.Pick($"Ответ {engine}\n", $"{engine} reply\n") + answer;

    internal static bool ValidReply(string text)
    {
        if (text.Length > AgentExecution.TextLimit || text.Contains('\0') || MessageActions.Protected(text)) return false;
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsSurrogatePair(text, i)) return false;
            i++;
        }
        return true;
    }

    internal static bool MatchesReply(ChatMessage sent, ChatMessage task, string user, string text) =>
        sent.SenderId == user && sent.RecipientId == task.SenderId && sent.Source == "ai" &&
        sent.Text == text && sent.File == null && sent.TaskReplyTo == task.Id && sent.Revision == 0 &&
        !string.IsNullOrWhiteSpace(sent.Id) && sent.Id != task.Id;

    public async Task<AgentResult> RunAsync(Func<bool> current, Func<Func<Task>, CancellationToken, Task<string>> analyze,
        Func<string, Guid, CancellationToken, Task<string>> status,
        Func<Guid, string, CancellationToken, Task<ChatMessage>> reply, CancellationToken ct,
        Func<bool>? stillInRoom = null, Func<string, CancellationToken, Task<ChatMessage?>>? confirm = null)
    {
        void EnsureCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (!current()) throw new OperationCanceledException();
        }
        bool CanReviewLocally(Exception ex) =>
            ex is not (ChatError { Expired: true } or ChatError { RoomUnavailable: true }) &&
            !ct.IsCancellationRequested && current();
        async Task RecordAsync(string value, CancellationToken token)
        {
            try
            {
                if (await status(value, id, token) != value)
                    throw new ChatError(L.Pick("Статус задания изменился.", "The task status changed."));
            }
            catch
            {
                if (!token.IsCancellationRequested) LocalReports.Event("status.failed");
                throw;
            }
        }

        if (!Eligible(message, user) || !AgentExecution.TryParse(message.Text, out var engine, out _) || Interlocked.Exchange(ref started, 1) != 0)
            throw new ChatError(L.Pick("Задание недоступно.", "Task unavailable."));
        bool accepted = false;
        string result;
        try
        {
            EnsureCurrent();
            await RecordAsync("accepted", ct);
            accepted = true;
            LocalReports.Event("task.accepted");
            EnsureCurrent();
            bool running = false;
            async Task Started()
            {
                EnsureCurrent();
                if (running) throw TaskReceipt.Conflict();
                await RecordAsync("running", ct);
                LocalReports.Event("task.running");
                EnsureCurrent();
                running = true;
            }
            result = await analyze(Started, ct);
            EnsureCurrent();
            if (!running) throw TaskReceipt.Conflict();
            if (string.IsNullOrWhiteSpace(result))
                throw new ChatError(L.Pick($"{engine} не вернул ответ.", $"{engine} returned an empty reply."));
            LocalReports.Event("task.result-ready");
        }
        catch (Exception ex)
        {
            LocalReports.Event(ex is OperationCanceledException ? "task.cancelled" : "task.failed");
            // A revoked grant may stop a run in the same room. Report a failure
            // only while this account is still allowed to see the exact task.
            if (accepted && (stillInRoom ?? current)())
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await RecordAsync("failed", timeout.Token); }
                catch { /* Preserve the original local failure. */ }
            }
            throw;
        }

        AgentDelivery delivery = AgentDelivery.Local;
        bool historyClear = false;
        if (autoReply)
        {
            string text = FormatReply(engine, result);
            if (ValidReply(text))
            {
                EnsureCurrent();
                try
                {
                    var sent = await reply(id, text, ct);
                    EnsureCurrent();
                    if (!MatchesReply(sent, message, user, text))
                        throw new ChatError(L.Pick("Ответ не подтверждён.", "Reply not confirmed."));
                    LocalReports.Event("reply.sent");
                    return new AgentResult(result, AgentDelivery.Sent);
                }
                catch (Exception ex) when (CanReviewLocally(ex))
                {
                    // A lost response can mean the reply arrived. A read may confirm
                    // the private reply, but cannot attribute it to this UUID (history
                    // intentionally excludes attempt identifiers). Never send again here.
                    delivery = AgentDelivery.Unconfirmed;
                    if (confirm != null)
                    {
                        EnsureCurrent();
                        LocalReports.Event("reply.check-history");
                        try
                        {
                            var found = await confirm(text, ct);
                            EnsureCurrent();
                            if (found != null && MatchesReply(found, message, user, text))
                            {
                                LocalReports.Event("reply.confirmed-history");
                                return new AgentResult(result, AgentDelivery.Sent, ConfirmedByHistory: true);
                            }
                            historyClear = found == null;
                            LocalReports.Event("reply.history-unconfirmed");
                        }
                        catch (Exception readError) when (CanReviewLocally(readError))
                        {
                            LocalReports.Event("reply.history-unconfirmed");
                        }
                    }
                }
            }
            else delivery = AgentDelivery.Held;
            LocalReports.Event(delivery == AgentDelivery.Held ? "reply.held" : "reply.unconfirmed");
        }

        EnsureCurrent();
        try
        {
            await RecordAsync("completed", ct);
            // The server can confirm this exact UUID as completed only while it
            // has not committed a reply. This lets the user review the saved text.
            LocalReports.Event("task.completed");
            if (delivery == AgentDelivery.Unconfirmed && historyClear)
            {
                delivery = AgentDelivery.Held;
                LocalReports.Event("reply.held");
            }
        }
        catch (Exception ex) when (CanReviewLocally(ex))
        {
            // If taskReply committed, completed is rejected. Keep the warning
            // until the user can check history, and keep the result for review.
            if (delivery is AgentDelivery.Local or AgentDelivery.Held) delivery = AgentDelivery.StatusUnknown;
        }
        EnsureCurrent();
        // A reviewed reply can only commit against this exact completed attempt. Never
        // fall back to a normal chat message if the outcome of an automatic send is unknown.
        return new AgentResult(result, delivery, delivery is AgentDelivery.Local or AgentDelivery.Held ? id : null);
    }
}

#if SHARED_GPT_SMOKE
internal static class AgentReplyChecks
{
    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("Agent reply: " + reason);
    }

    private static async Task ExpectStop(Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex) when (ex is ChatError or OperationCanceledException) { return; }
        throw new InvalidOperationException("Agent reply: execution was not stopped.");
    }

    public static async Task RunAsync()
    {
        var task = new ChatMessage("id", "sender", "me", "[SharedGPT:Codex]\r\nSynthetic", 101, null, "chat");
        foreach (var outside in new[] { task with { Revision = 1 }, task with { RecipientId = null },
            task with { RecipientId = "other" }, task with { SenderId = "me" },
            task with { TaskReplyTo = "prior" }, task with { Text = ComputerHelp.Marker + "\nText" } })
            Check(!AgentAttempt.Eligible(outside, "me"), "private incoming task only");

        await CheckHistoryAsync(task);
        foreach (string scenario in new[] { "local", "send", "refused", "failed", "cancel", "switched", "unsafe",
            "oversize", "timeout", "wrong-peer", "status-error", "trusted", "trusted-local", "revoke",
            "running-refused", "empty", "no-access", "trusted-timeout", "lost-confirmed", "lost-local",
            "lost-conflict", "lost-switch", "lost-no-access", "lost-edited" })
        {
            bool trusted = scenario is "trusted" or "trusted-local" or "revoke" or "trusted-timeout";
            bool consent = scenario is not ("local" or "trusted-local" or "status-error");
            var grant = new AgentTrustSession("room", "me", "sender", 100, trusted && consent);
            if (trusted) Check(grant.Take("room", "me", [task], false) == task, "reserve");
            var attempt = new AgentAttempt(task, "me", trusted ? grant.AutoReply : consent);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(grant.Token);
            var events = new List<string>();
            bool current = true;
            Guid? attemptId = null;
            string answer = scenario switch
            {
                "unsafe" => "Repost [SharedGPT:Codex]\nExample",
                "oversize" => new string('a', AgentExecution.TextLimit),
                "empty" => " ",
                _ => "Synthetic reply"
            };
            async Task<string> Analyze(Func<Task> started, CancellationToken ct)
            {
                await started();
                events.Add("analyze");
                await Task.Yield();
                if (scenario == "cancel") stop.Cancel();
                if (scenario == "revoke") grant.Revoke();
                if (scenario == "switched") current = false;
                if (scenario == "failed") throw new ChatError("Synthetic diagnostic");
                return answer;
            }
            Task<string> Status(string state, Guid id, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                events.Add(state);
                attemptId ??= id;
                Check(id == attemptId && id != Guid.Empty, "one UUID per execution");
                if (state == "accepted" && scenario == "refused" ||
                    state == "running" && scenario == "running-refused" ||
                    state == "completed" && scenario is "status-error" or "timeout" or "lost-conflict" or "lost-edited")
                    throw new ChatError("Synthetic conflict");
                return Task.FromResult(state);
            }
            Task<ChatMessage> Reply(Guid id, string text, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                events.Add("reply");
                Check(current && consent && id == attemptId, "permission and attempt");
                Check(text == L.Pick("Ответ Codex\n", "Codex reply\n") + answer, "only the final answer");
                if (scenario is "timeout" or "trusted-timeout" || scenario.StartsWith("lost-", StringComparison.Ordinal))
                    throw new TaskCanceledException("Synthetic network timeout");
                if (scenario == "no-access") throw new ChatError("Synthetic access failure", roomUnavailable: true);
                return Task.FromResult(new ChatMessage("reply", "me", scenario == "wrong-peer" ? "other" : "sender",
                    text, 102, null, "ai", TaskReplyTo: task.Id));
            }
            Task<ChatMessage?> Confirm(string text, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                events.Add("history");
                Check(current && consent, "permission to check the exact reply");
                if (scenario == "lost-switch") current = false;
                if (scenario == "lost-no-access") throw new ChatError("Synthetic access failure", roomUnavailable: true);
                if (scenario == "lost-conflict") throw TaskReceipt.Conflict();
                return Task.FromResult<ChatMessage?>(scenario is "lost-confirmed" or "lost-switch" or "lost-edited"
                    ? new ChatMessage("reply", "me", "sender", text, 102, null, "ai",
                        Revision: scenario == "lost-edited" ? 1 : 0, TaskReplyTo: task.Id)
                    : null);
            }
            Task<AgentResult> Run() => attempt.RunAsync(() => current, Analyze, Status, Reply, stop.Token,
                confirm: scenario.StartsWith("lost-", StringComparison.Ordinal) ? Confirm : null);
            if (scenario is "refused" or "failed" or "cancel" or "switched" or "revoke" or "running-refused" or "empty" or "no-access"
                or "lost-switch" or "lost-no-access")
                await ExpectStop(Run);
            else
            {
                AgentResult result = await Run();
                var expected = scenario switch
                {
                    "send" or "trusted" or "lost-confirmed" => AgentDelivery.Sent,
                    "unsafe" or "oversize" or "lost-local" => AgentDelivery.Held,
                    "wrong-peer" or "timeout" or "trusted-timeout" or "lost-conflict" or "lost-edited" => AgentDelivery.Unconfirmed,
                    "status-error" => AgentDelivery.StatusUnknown,
                    _ => AgentDelivery.Local
                };
                Check(result.Text == answer && result.Delivery == expected, scenario + " result");
                Check(result.ConfirmedByHistory == (scenario == "lost-confirmed"), scenario + " history provenance");
                Check(result.ReviewAttempt.HasValue == (expected is AgentDelivery.Local or AgentDelivery.Held),
                    scenario + " manual reply availability");
                if (trusted)
                {
                    grant.Finish(task, result);
                    Check(grant.Replies.Single().Result == result, "trusted result");
                }
            }
            await ExpectStop(Run); // No second status, model run or reply.
            string sequence = scenario switch
            {
                "refused" => "accepted",
                "running-refused" => "accepted running failed",
                "failed" or "cancel" or "revoke" or "empty" => "accepted running analyze failed",
                "switched" => "accepted running analyze",
                "send" or "trusted" or "no-access" => "accepted running analyze reply",
                "timeout" or "wrong-peer" or "trusted-timeout" => "accepted running analyze reply completed",
                "lost-confirmed" or "lost-switch" or "lost-no-access" => "accepted running analyze reply history",
                "lost-local" or "lost-conflict" or "lost-edited" => "accepted running analyze reply history completed",
                _ => "accepted running analyze completed"
            };
            Check(string.Join(" ", events) == sequence, scenario + " sequence");
            grant.Revoke();
            Check(!grant.AutoReply && grant.Replies.Count == 0, "clear consent and results");
        }
    }

    private static async Task CheckHistoryAsync(ChatMessage task)
    {
        var users = new[] { new Person("me", "Me"), new Person("sender", "Sender") };
        string text = AgentAttempt.FormatReply("Codex", "Synthetic reply");
        var linked = new ChatMessage("reply", "me", "sender", text, 102, null, "ai", TaskReplyTo: task.Id);
        var neighbor = linked with { Id = "neighbor", TaskReplyTo = "other-task" };
        var settings = new RoomSettings("Synthetic", "default", [], 1, new RoomPermissions(true, true, true, true, true));
        History Page(ChatMessage[] items, string state = "replied", bool more = false) =>
            new(users, items, more, Settings: settings, TaskStates: new() { [task.Id] = state });
        Task<ChatMessage?> Find(params History[] pages)
        {
            int calls = 0;
            return ChatService.FindTaskReplyAsync(task, "me", text, (before, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Check(calls < pages.Length && before == (calls == 0 ? null : pages[calls - 1].Messages[0].Id),
                    "history cursor");
                return Task.FromResult(pages[calls++]);
            }, CancellationToken.None);
        }

        Check(await Find(Page([task, linked, neighbor])) == linked, "exact history proof");
        Check(await Find(Page([linked, neighbor], more: true), Page([task])) == linked, "paginated history proof");
        Check(await Find(Page([task, neighbor], state: "completed")) == null, "neighbor not mistaken for task reply");
        foreach (History invalid in new[]
        {
            Page([task, neighbor]), // State alone, even with identical text elsewhere.
            Page([task, linked with { Revision = 1 }]),
            Page([task, linked with { Text = text + " edited" }]),
            Page([task, linked with { RecipientId = "other" }]),
            Page([task, linked with { SenderId = "other" }]),
            Page([task, linked with { Source = "chat" }]),
            Page([task, linked with { File = new Attachment("f", "f.txt", 1) }]),
            Page([linked]), // Deleted or missing original.
            Page([task with { Revision = 1 }, linked]),
            Page([task, linked], state: "running"),
            Page([task, linked]) with { Members = [users[0]] },
            Page([task, linked]) with { Settings = settings with { Permissions = settings.Permissions with { Ai = false } } },
            Page([linked, task]),
            Page([task, linked, linked with { Id = "duplicate" }])
        })
            await ExpectStop(() => Find(invalid));
        await ExpectStop(() => Find(Page([linked], more: true), Page([task]) with { ChangesVersion = 1 }));
        await ExpectStop(() => Find(Page([linked], more: true), Page([task]) with { Settings = settings with { Version = 2 } }));
    }
}
#endif
