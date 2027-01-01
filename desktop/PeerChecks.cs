#if SHARED_GPT_SMOKE
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    // Only the model and the UIA input source are simulated. The sender, API, recipient,
    // status changes, consent dialog and private response all use the real local implementation.
    private Func<string, string, Func<Task>, CancellationToken, Task<string>>? testAssistant;

    private async Task CheckPeers(HttpClient http, int port, string testId, ChatService sender, string from,
        ChatService owner, Action<string> snapshot)
    {
        static void Assert(bool ok, string step)
        {
            if (!ok) throw new Exception("Peer test: " + step);
        }
        async Task<JsonElement> Call(string name, object args)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp");
            req.Headers.Add("oai-authenticated-user-id", testId);
            req.Headers.Add("oai-authenticated-user-email", testId + "@example.invalid");
            req.Headers.Add("oai-authenticated-user-full-name", Uri.EscapeDataString("Иван"));
            req.Headers.Add("oai-authenticated-user-full-name-encoding", "percent-encoded-utf-8");
            req.Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/call",
                @params = new { name, arguments = args } });
            using var response = await http.SendAsync(req);
            response.EnsureSuccessStatusCode();
            var rpc = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
            Assert(!rpc.TryGetProperty("isError", out var error) || !error.GetBoolean(), name);
            return JsonSerializer.Deserialize<JsonElement>(rpc.GetProperty("content")[0].GetProperty("text").GetString()!);
        }
        string example = $"Request {Guid.NewGuid():N} Body";
        var preview = new ClassicWindows.Request("/?temporary-chat=true", "doc", example, []) { IsPrivateTask = true };
        Assert(ClassicWindows.PromptMatches(preview, example) &&
            !ClassicWindows.PromptMatches(preview with { Before = ["old"] }, example) &&
            !ClassicWindows.PromptMatches(preview with { Page = "/c/old" }, example) &&
            !ClassicWindows.PromptMatches(preview, "unrelated") &&
            !ClassicWindows.PromptMatches(preview with { Prompt = "Body" }, "Body"), "Classic new prompt binding");
        var blank = preview with { Page = "/" };
        bool Rebase(ClassicWindows.Request start, string page = "/?temporary-chat=true", int count = 0,
            string? bound = null, bool foreground = true, bool busy = false) =>
            ClassicWindows.CanRebaseEmptyTask(start, page, count, bound, foreground, busy);
        Assert(Rebase(blank) && !Rebase(blank with { IsPrivateTask = false }) && !Rebase(blank, count: 1) &&
            !Rebase(blank, bound: "started") && !Rebase(blank, foreground: false) && !Rebase(blank, busy: true) &&
            !Rebase(blank, "/c/previous") && !Rebase(blank with { Prompt = "unrelated" }),
            "temporary chat only before the first turn");
        var local = preview with { Page = "/c/local-chatgpt%3Atest?temporary-chat=true" };
        const string saved = "/c/first?temporary-chat=true";
        bool Follow(ClassicWindows.Request start, string document = "doc", string page = saved, string[]? ids = null,
            string? turn = "turn", string? prior = null) =>
            ClassicWindows.CanFollowSavedTask(start, document, page, ids ?? ["turn"], turn, prior);
        Assert(Follow(local, turn: null) && Follow(local, prior: local.Page) && Follow(local, prior: saved) &&
            !Follow(local, document: "other") && !Follow(local, page: "/c/first") &&
            !Follow(local, page: "/c/local-chatgpt:other?temporary-chat=true") &&
            !Follow(local, prior: "/c/different?temporary-chat=true") && !Follow(local, turn: "old") &&
            !Follow(local, ids: []) && !Follow(local, ids: ["a", "b"]) &&
            !Follow(local with { IsPrivateTask = false }) && !Follow(local with { Prompt = "unrelated" }) &&
            !Follow(local with { Before = ["old"] }) && !Follow(preview), "persist local task only on its original turn");
        var client = account!;
        var previous = current;
        var oldChats = chats;
        var room = await owner.Create("Проверка двух помощников");
        var code = (await owner.InviteCode(room.Id)).Code;
        await sender.Join(code);
        await client.Join(code);
        await OpenChat(room);
        try
        {
            var pending = new List<(string Source, string Engine, string Query, string Id)>();
            var targets = new[] { "Codex", "Classic" };
            foreach (var source in targets)
            foreach (var engine in targets)
            {
                string query = $"Тест {source} для {engine}";
                var requestId = Guid.NewGuid();
                string id;
                if (source == "Codex")
                {
                    var args = new { roomId = room.Id, recipientId = me.Id, taskEngine = engine, text = query, requestId };
                    var sent = (await Call("send_message", args)).GetProperty("message");
                    id = sent.GetProperty("id").GetString()!;
                    Assert((await Call("send_message", args)).GetProperty("message").GetProperty("id").GetString() == id,
                        "MCP replay");
                }
                else
                {
                    var command = ClassicCommand.Parse($"Отправь Марии задание {engine}: {query}")!;
                    var target = command.Resolve((await sender.Read(room.Id)).Members, from);
                    Assert(target.Id == me.Id, "wrong target");
                    var sent = await sender.SendFromClassic(room.Id, target.Id, command.TaskText(), null,
                        requestId, _ => { }, CancellationToken.None);
                    id = sent.Id;
                    Assert(await sender.SendFromClassic(room.Id, target.Id, command.TaskText(), null,
                        requestId, _ => { }, CancellationToken.None) == sent, "Classic replay");
                }
                pending.Add((source, engine, query, id));
            }
            await Refresh();
            Assert(messages.Count == 4 && taskReceipts.Count == 4, "four unique private tasks");
            Assert(TaskCount.Visibility == Visibility.Visible && TaskCountLabel.Text == "4", "pending task count");
            snapshot("task-counter");
            // A trust queue reserves both Codex tasks, but must not hide either Classic task.
            var queue = new AgentTrustSession(room.Id, me.Id, from, 0) { Member = members.Single(p => p.Id == from) };
            agentTrust = queue;
            queue.Take(room.Id, me.Id, messages, true);
            UpdateAgentTrustBadge();
            Assert(queue.Pending == 2 && TaskCountLabel.Text == "2", "exclude reserved tasks from review count");
            ShowTaskInbox(true);
            Assert(People.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                .Count(s => !s.Children.OfType<Button>().Any() && s.Children.OfType<TextBlock>()
                    .Any(t => t.Text.EndsWith(L.Pick("В очереди", "Queued")))) == 2, "queue cards");
            RevokeAgentTrust();
            Dismiss();
            Assert(TaskCountLabel.Text == "4", "restore review count after revoke");
            ShowTaskInbox(false);
            Assert(!People.Children.OfType<Border>().Any(), "received tasks in sent list");
            People.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single().Children.OfType<Button>()
                .First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(People.Children.OfType<Border>().Count() == 4, "inbox direction");
            var connect = People.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                .First().Children.OfType<Button>().Single();
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(People.Children.OfType<CheckBox>().Count(c => c.IsChecked == false) == 2 &&
                agentConnections.Count == 1, "connect and review without consent or launch");
            Dismiss();
            foreach (string model in targets) agentConnections.Add((me.Id, room.Id, model));
            // Finish in reverse order, with two pending tasks per engine and the same recipient.
            foreach (var (source, engine, query, id) in pending.AsEnumerable().Reverse())
            {
                var message = messages.Single(m => m.Id == id);
                Assert(message.Source == "ai" && message.SenderId == from && message.RecipientId == me.Id &&
                    message.Text == AgentExecution.Prefix(engine) + "\n" + query && message.File == null, "exact payload");
                await client.TaskStatusAsync(room.Id, id, "delivered");
                await Refresh();
                Assert(taskReceipts[id].Status == "delivered", "receipt");
                var bubble = Feed.Children.OfType<Border>().Single(b => b.Tag as string == id);
                var block = (StackPanel)bubble.Child;
                var title = block.Children.OfType<TextBlock>().Single(t =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "TaskMessageTitle");
                var visibleBody = block.Children.OfType<TextBox>().Single(t =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "TaskMessageBody");
                Assert(title.Text == L.Pick($"Задание для {engine}", $"Task for {engine}") + " · #" + id[..Math.Min(id.Length, 8)] &&
                    title.ToolTip as string == id, $"{source} -> {engine} task title");
                Assert(visibleBody.IsReadOnly && visibleBody.Text == query &&
                    !block.Children.OfType<TextBox>().Any(t => t.Text == message.Text), $"{source} -> {engine} task body");
                Assert(messages.Single(m => m.Id == id) == message &&
                    message.Text == AgentExecution.Prefix(engine) + "\n" + query &&
                    visibleBody.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() ==
                        L.Pick("Копировать исходное сообщение", "Copy original message")),
                    $"{source} -> {engine} raw payload retained and available for copying");
                var review = block.Children.OfType<Button>().Single(b => b.Content?.ToString() ==
                    L.Pick($"Проверить задание · {engine}", $"Review task · {engine}"));
                review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var flags = People.Children.OfType<CheckBox>().ToArray();
                Assert(flags.Length == 2 && flags.All(c => c.IsChecked == false) && !Confirm.IsEnabled,
                    "two independent consents and disabled execution");
                flags[1].IsChecked = true;
                Assert(!Confirm.IsEnabled, "automatic return permission alone cannot start execution");
                flags[1].IsChecked = false;
                if (source == "Codex") snapshot("peer-review-" + engine);
                int calls = 0;
                var automatic = source == "Codex";
                var answer = "Результат " + query;
                async Task<string?> State() => (await sender.Read(room.Id)).TaskStates?[id];
                testAssistant = async (actual, prompt, started, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    Assert(actual == engine && prompt == AgentExecution.Prompt(query, null), "model or prompt");
                    Assert(await State() == "accepted", "acceptance before model turn");
                    await started();
                    Assert(await State() == "running", "running after start");
                    calls++;
                    return answer;
                };
                await Run(confirmAction!, true, confirmError);
                Assert(calls == 0 && await State() == "delivered", "unchecked consent");
                flags[0].IsChecked = true;
                flags[1].IsChecked = automatic;
                Assert(Confirm.IsEnabled, "text approval enables execution");
                await Run(confirmAction!, true, confirmError);
                Assert(calls == 1, $"execution {source} -> {engine}, state {await State()}");
                if (!automatic)
                {
                    Assert(await State() == "completed" &&
                        !(await sender.Read(room.Id)).Messages.Any(m => m.TaskReplyTo == id), "no consent to share");
                    Assert(await client.ConfirmTaskReplyAsync(room.Id, message, me.Id,
                        AgentAttempt.FormatReply(engine, answer)) == null, "completed task has no confirmed private reply");
                    var editor = People.Children.OfType<TextBox>().Single(b => !b.IsReadOnly);
                    Assert(editor.Text == answer, "review result");
                    editor.Text = answer += " (проверено)";
                    snapshot("peer-result-" + engine);
                    Dismiss();
                    Assert(reviewDrafts.TryGetValue(id, out var localDraft) && localDraft.Result.Text == answer,
                        "manual draft survives closing the result");
                    var loaded = messages.ToArray();
                    var states = taskReceipts.ToDictionary(pair => pair.Key, pair => pair.Value.Status);
                    var older = hasEarlier;
                    hasEarlier = true;
                    messages.Clear();
                    messages.Add(new ChatMessage("later", from, me.Id, "Later", message.CreatedAt + 1, null, "chat"));
                    RenderFeed(false);
                    Assert(reviewDrafts.ContainsKey(id) && TaskCount.Visibility == Visibility.Collapsed,
                        "unrelated edit evicted older draft or exposed hidden task");
                    ShowTaskInbox(true);
                    Assert(!People.Children.OfType<Border>().Any() && People.Children.OfType<Button>().Any(b =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "LoadOlderTasks"),
                        "older source must be loaded before reopening private result");
                    Dismiss();
                    messages.Clear();
                    messages.AddRange(loaded);
                    hasEarlier = older;
                    RenderFeed(false);
                    foreach (var (key, status) in states) ApplyTaskStatus(room.Id, key, status);
                    Assert(reviewDrafts[id].Result.Text == answer && TaskCount.Visibility == Visibility.Visible,
                        "restored older source must recover its exact draft");
                    try { EnsureReadyToUpdate(); throw new Exception("update could lose pending reply"); }
                    catch (ChatError) { }
                    OnAgentTasks(this, new RoutedEventArgs());
                    var shortcuts = People.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single(grid =>
                        grid.Children.OfType<Button>().Any(b =>
                            System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "OpenTaskInbox"));
                    Button Item(string key) => shortcuts.Children.OfType<Button>().Single(b =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(b) == key);
                    Assert(shortcuts.Columns == 2 && shortcuts.Children.Count == 2 && Item("OpenTaskSent").IsEnabled,
                        "both inbox and sent shortcuts in equal columns");
                    snapshot("task-panel-inbox-" + engine);
                    Item("OpenTaskInbox").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    snapshot("task-inbox-" + engine);
                    var reopen = People.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                        .SelectMany(c => c.Children.OfType<Button>()).Single(b =>
                            System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Inbox-" + id);
                    reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(People.Children.OfType<TextBox>().Single(b => !b.IsReadOnly).Text == answer &&
                        calls == 1 && await State() == "completed", "reopen exact edited reply without model call");
                    if (engine == "Classic")
                    {
                        // Simulate an interrupted manual send: the server committed, but
                        // the local review only retained the exact attempted text and UUID.
                        var pendingReply = reviewDrafts[id].Result;
                        string wireText = AgentAttempt.FormatReply(engine, answer);
                        Dismiss();
                        await client.TaskReplyAsync(room.Id, id, pendingReply.ReviewAttempt!.Value, wireText, reviewed: true);
                        reviewDrafts[id] = (message, pendingReply with { PendingReplyText = wireText });
                        ReviewAgentResult(message, engine, reviewDrafts[id].Result);
                        Assert(People.Children.OfType<TextBox>().Any(b => b.IsReadOnly && b.Text == answer) &&
                            !People.Children.OfType<TextBox>().Any(b => !b.IsReadOnly) && Confirm.IsEnabled,
                            "ambiguous manual reply stays exact and can check delivery");
                    }
                    Confirm.Focus();
                    await Run(confirmAction!, true, confirmError);
                }
                await Refresh();
                Assert(!reviewDrafts.ContainsKey(id) && calls == 1, "reply consumed exactly once");
                var reply = messages.Single(m => m.TaskReplyTo == id);
                Assert(await State() == "replied" && reply.Text == AgentAttempt.FormatReply(engine, answer) &&
                    reply.SenderId == me.Id && reply.RecipientId == from && reply.Source == "ai" &&
                    !TaskReceipt.IsTask(reply, from) && !TaskReceipt.IsTask(reply, me.Id), "linked reply");
                Assert(await client.ConfirmTaskReplyAsync(room.Id, message, me.Id, reply.Text) == reply,
                    "private linked reply confirmed via server history without another send");
                bool refused = false;
                try { await client.ConfirmTaskReplyAsync(room.Id, message, me.Id, reply.Text + " changed"); }
                catch (ChatError) { refused = true; }
                Assert(refused, "history must not confirm different reply text");
                var history = (await Call("read_messages", new { roomId = room.Id })).GetProperty("messages");
                Assert(history.EnumerateArray().Single(m => m.TryGetProperty("taskReplyTo", out var link) &&
                    link.GetString() == id).GetProperty("id").GetString() == reply.Id, "reply visible to sender's MCP");
                var hidden = await owner.Read(room.Id);
                Assert(hidden.Messages.Length == 0 && hidden.TaskStates?.Count == 0, "room owner saw private data");
                Console.WriteLine($"PASS peer {source} -> {engine} {(automatic ? "auto" : "reviewed")} " +
                    "linked, private, retry-safe, simulated model");
            }
            Assert(messages.Count == 8 && taskReceipts.Count == 4 && (await sender.Read(room.Id)).Messages.Length == 8,
                "one answer per task");
            Assert(TaskCount.Visibility == Visibility.Collapsed && reviewDrafts.Count == 0, "counter after replies");
            Console.WriteLine("PASS Task inbox tabs, count, connect without execution, edited drafts reopened, no repeat model calls");
            snapshot("peer-results");
        }
        finally
        {
            testAssistant = null;
            if (Shade.Visibility == Visibility.Visible) Dismiss();
            await owner.DeleteRoom(room.Id, (await owner.Read(room.Id)).Settings!.Version, room.Name);
            chats = oldChats;
            await SelectChat(previous);
            drafts.Remove(room.Id);
        }
    }
}
#endif
