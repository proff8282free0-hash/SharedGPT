namespace SharedChat;

internal enum AgentDelivery { Local, Sent, Held, Unconfirmed, StatusUnknown }
internal sealed record AgentResult(string Text, AgentDelivery Delivery = AgentDelivery.Local, Guid? ReviewAttempt = null)
{
    public string Notice => Delivery switch
    {
        AgentDelivery.Sent => L.Pick("Ответ отправлен автору лично.", "Reply sent privately to the sender."),
        AgentDelivery.Held => L.Pick("Автоответ не отправлен. Проверьте текст.", "Automatic reply withheld. Review the text."),
        AgentDelivery.Unconfirmed => L.Pick("Отправка не подтверждена. Перед ручной отправкой проверьте историю.",
            "Delivery unconfirmed. Check the chat history before sending manually."),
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

    public async Task<AgentResult> RunAsync(Func<bool> current, Func<Func<Task>, CancellationToken, Task<string>> analyze,
        Func<string, Guid, CancellationToken, Task<string>> status,
        Func<Guid, string, CancellationToken, Task<ChatMessage>> reply, CancellationToken ct)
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
            LocalReports.Event("task.completed");
        }
        catch (Exception ex)
        {
            LocalReports.Event(ex is OperationCanceledException ? "task.cancelled" : "task.failed");
            // A revoked grant may stop a run in the same room. Report a failure
            // only while this account is still allowed to see the exact task.
            if (accepted && current())
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await RecordAsync("failed", timeout.Token); }
                catch { /* Preserve the original local failure. */ }
            }
            throw;
        }

        AgentDelivery delivery = AgentDelivery.Local;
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
                    if (sent.SenderId != user || sent.RecipientId != message.SenderId || sent.Source != "ai" ||
                        sent.Text != text || sent.File != null || sent.TaskReplyTo != message.Id || string.IsNullOrWhiteSpace(sent.Id))
                        throw new ChatError(L.Pick("Ответ не подтверждён.", "Reply not confirmed."));
                    LocalReports.Event("reply.sent");
                    return new AgentResult(result, AgentDelivery.Sent);
                }
                catch (Exception ex) when (CanReviewLocally(ex))
                {
                    // A lost response can mean the reply arrived. Never retry
                    // with a fresh ID or fall back to the general chat endpoint.
                    delivery = AgentDelivery.Unconfirmed;
                }
            }
            else delivery = AgentDelivery.Held;
            LocalReports.Event("reply.failed");
        }

        EnsureCurrent();
        try { await RecordAsync("completed", ct); }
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

        foreach (string scenario in new[] { "local", "send", "refused", "failed", "cancel", "switched", "unsafe",
            "oversize", "timeout", "wrong-peer", "status-error", "trusted", "trusted-local", "revoke",
            "running-refused", "empty", "no-access", "trusted-timeout" })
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
                    state == "completed" && scenario is "status-error" or "timeout") throw new ChatError("Synthetic conflict");
                return Task.FromResult(state);
            }
            Task<ChatMessage> Reply(Guid id, string text, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                events.Add("reply");
                Check(current && consent && id == attemptId, "permission and attempt");
                Check(text == L.Pick("Ответ Codex\n", "Codex reply\n") + answer, "only the final answer");
                if (scenario is "timeout" or "trusted-timeout") throw new TaskCanceledException("Synthetic network timeout");
                if (scenario == "no-access") throw new ChatError("Synthetic access failure", roomUnavailable: true);
                return Task.FromResult(new ChatMessage("reply", "me", scenario == "wrong-peer" ? "other" : "sender",
                    text, 102, null, "ai", TaskReplyTo: task.Id));
            }
            Task<AgentResult> Run() => attempt.RunAsync(() => current, Analyze, Status, Reply, stop.Token);
            if (scenario is "refused" or "failed" or "cancel" or "switched" or "revoke" or "running-refused" or "empty" or "no-access")
                await ExpectStop(Run);
            else
            {
                AgentResult result = await Run();
                var expected = scenario switch
                {
                    "send" or "trusted" => AgentDelivery.Sent,
                    "unsafe" or "oversize" => AgentDelivery.Held,
                    "wrong-peer" or "timeout" or "trusted-timeout" => AgentDelivery.Unconfirmed,
                    "status-error" => AgentDelivery.StatusUnknown,
                    _ => AgentDelivery.Local
                };
                Check(result.Text == answer && result.Delivery == expected, scenario + " result");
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
                _ => "accepted running analyze completed"
            };
            Check(string.Join(" ", events) == sequence, scenario + " sequence");
            grant.Revoke();
            Check(!grant.AutoReply && grant.Replies.Count == 0, "clear consent and results");
        }
    }
}
#endif
