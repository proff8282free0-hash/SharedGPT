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
                var review = Feed.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                    .Single(block => block.Children.OfType<TextBox>().Any(t => t.Text == message.Text))
                    .Children.OfType<Button>().Single(b => b.Content?.ToString() ==
                        L.Pick($"Проверить задание · {engine}", $"Review task · {engine}"));
                review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var flags = People.Children.OfType<CheckBox>().ToArray();
                Assert(flags.Length == 2 && flags.All(c => c.IsChecked == false), "two independent consents");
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
                await Run(confirmAction!, true, confirmError);
                Assert(calls == 1, $"execution {source} -> {engine}, state {await State()}");
                if (!automatic)
                {
                    Assert(await State() == "completed" &&
                        !(await sender.Read(room.Id)).Messages.Any(m => m.TaskReplyTo == id), "no consent to share");
                    var editor = People.Children.OfType<TextBox>().Single(b => !b.IsReadOnly);
                    Assert(editor.Text == answer, "review result");
                    editor.Text = answer += " (проверено)";
                    snapshot("peer-result-" + engine);
                    await Run(confirmAction!, true, confirmError);
                }
                await Refresh();
                var reply = messages.Single(m => m.TaskReplyTo == id);
                Assert(await State() == "replied" && reply.Text == AgentAttempt.FormatReply(engine, answer) &&
                    reply.SenderId == me.Id && reply.RecipientId == from && reply.Source == "ai" &&
                    !TaskReceipt.IsTask(reply, from) && !TaskReceipt.IsTask(reply, me.Id), "linked reply");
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
