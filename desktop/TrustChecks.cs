#if SHARED_GPT_SMOKE
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    private static void CheckTrustedQueue(LocalLayout unusedPlan)
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new Exception("Trusted queue: " + reason);
        }
        var sender = new Person("sender", "Synthetic");
        var recipient = new Person("local", "Local");
        var rights = new RoomPermissions(true, true, true, true, false);
        var settings = new RoomSettings("room", "default", [], 7, rights);
        ChatMessage Item(int n) => new($"id-{n}", sender.Id, recipient.Id, "[SharedGPT:Codex]\nExample", 100 + n, null, "ai");
        var grant = new AgentTrustSession("room", recipient.Id, sender.Id, 100, true)
        {
            Member = sender, RoomVersion = settings.Version, AiOnly = true, Attachments = true, Layout = unusedPlan
        };
        var history = new History([recipient, sender], [Item(0), Item(1), Item(2)], false, settings);
        Check(!grant.AdvanceFrom(history with { Settings = settings with { Version = 8 } }, Item(0).Id, sender),
            "room settings changed during a manual run");
        Check(!grant.AdvanceFrom(history with { Settings = settings with { Permissions = rights with { Files = false } } },
            Item(0).Id, sender), "attachment permission withdrawn");
        Check(grant.AdvanceFrom(history, Item(0).Id, sender), "verified manual interval");
        foreach (var state in new[] { "accepted", "running", "completed", "replied", "failed", "unknown" })
            Check(!AgentTrustSession.Fresh(state), "unexpected automatic retry " + state);
        Check(AgentTrustSession.Fresh(null) && AgentTrustSession.Fresh("sent") &&
            AgentTrustSession.Fresh("delivered"), "valid delivery states");
        var states = new Dictionary<string, string> { [Item(3).Id] = "completed" };
        ChatMessage? Take(ChatMessage[] tail, bool busy = false) => grant.Take("room", recipient.Id, tail, busy,
            m => AgentTrustSession.Fresh(states.GetValueOrDefault(m.Id)));
        Check(Take([Item(1), Item(2), Item(3), Item(4)], true) == null && grant.Pending == 3,
            "new tasks survive manual interval, completed task ignored");
        Check(Take([]) == Item(1) && grant.Pending == 2, "queue order");
        states[Item(2).Id] = "failed";
        Check(Take([Item(4), Item(5)]) == null && grant.Pending == 2 && !grant.Queued(Item(2).Id),
            "failed on another device while waiting, no duplicate");
        grant.Finish(Item(1), new AgentResult("kept"));
        Check(Take([]) == Item(4), "skip stale item and preserve order");
        grant.Finish(Item(4), null);
        Check(grant.Replies.Single().Result.Text == "kept" && grant.Remaining == 3, "attempt counted, earlier result kept");
        Check(Take([Item(6), Item(7), Item(8)]) == Item(5) && grant.Pending == 2, "queue bounded by quota");
        grant.Finish(Item(5), null);
        Check(Take([]) == Item(6), "next");
        grant.Finish(Item(6), null);
        Check(Take([]) == Item(7) && unusedPlan.Armed, "final attempt");
        grant.Finish(Item(7), null);
        Check(grant.Remaining == 0 && !grant.AutoReply && !unusedPlan.Armed && Take([Item(8)]) == null,
            "quota clears unused permission");
        grant.Revoke();
        Console.WriteLine("PASS Trusted queue, manual overlap, peer status changes, quota and result retention");
    }

    private async Task CheckLocalTrust(ChatService sender, ChatService observer, Action<string> snapshot)
    {
        var profile = LocalLayout.ProfileRoot;
        var documents = Path.Combine(profile, "Documents");
        var root = Path.Combine(documents, "project");
        try
        {
            await CheckLocalTrustFixture(sender, observer, snapshot, root);
        }
        finally
        {
            // Remove only the two known synthetic files, its report and empty fixture directories.
            var from = Path.Combine(root, "Вход");
            var to = Path.Combine(root, "Архив");
            foreach (var file in new[] { Path.Combine(from, "notes.txt"), Path.Combine(to, "notes.txt"), Path.Combine(root, "отчёт.txt") })
                if (File.Exists(file)) File.Delete(file);
            foreach (var dir in new[] { from, to, root, documents, profile })
                if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }

    private async Task CheckLocalTrustFixture(ChatService sender, ChatService observer, Action<string> snapshot, string root)
    {
        static void Assert(bool value, string reason)
        {
            if (!value) throw new Exception("Trust check: " + reason);
        }
        static async Task Wait(Func<bool> done)
        {
            using var timeout = new CancellationTokenSource(12_000);
            while (!done()) await Task.Delay(25, timeout.Token);
        }
        TaskPlan.SelfTest();
        Assert(LayoutRequest.Reserved("  /apply") && LayoutRequest.Reserved("\n/check") &&
            LayoutRequest.Reserved("  \uFEFF /apply") && LayoutRequest.Reserved("\u200B/check") &&
            SetupRequest(" \uFEFF /setup") && SetupRequest("  /setup"), "reserved task typo");
        try { LayoutRequest.Parse("  /apply", "a.txt -> old/a.txt"); throw new Exception("malformed action accepted"); }
        catch (ChatError) { }
        const string sample = "Вход/notes.txt -> Архив/notes.txt";
        var check = LayoutRequest.Parse("/check", sample);
        var apply = LayoutRequest.Parse("/apply\n" + sample, null);
        var wrong = LayoutRequest.Parse("/apply\nВход/other.txt -> Архив/other.txt", null);
        var profile = LocalLayout.ProfileRoot;
        Assert(profile.StartsWith(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) + "\\", StringComparison.OrdinalIgnoreCase),
            "test profile stays inside smoke output");
        var from = Path.Combine(root, "Вход");
        var to = Path.Combine(root, "Архив");
        Directory.CreateDirectory(from);
        Directory.CreateDirectory(to);
        string a = Path.Combine(from, "notes.txt"), b = Path.Combine(to, "notes.txt");
        const string content = "fixture-only-555";
        File.WriteAllText(a, content);
        LocalLayout Prepare(bool enabled = true) => LocalLayout.Prepare(root, check.Plan, enabled, default);
        Assert(TrustedLocalFolder(root) && !Prepare(false).Armed, "nested folder within the synthetic profile");

        void RejectFolder(string path, string reason)
        {
            // The very same sample exists in these directories. Their location alone must prevent access.
            var invalidFrom = Path.Combine(path, "Вход");
            var invalidTo = Path.Combine(path, "Архив");
            var source = Path.Combine(invalidFrom, "notes.txt");
            var destination = Path.Combine(invalidTo, "notes.txt");
            try
            {
                Directory.CreateDirectory(invalidFrom);
                Directory.CreateDirectory(invalidTo);
                File.WriteAllText(source, content);
                Assert(!TrustedLocalFolder(path), "picker rejects " + reason);
                try
                {
                    _ = LocalLayout.Prepare(path, check.Plan, true, default);
                    throw new Exception("Layout accepted " + reason);
                }
                catch (ChatError) { }
                Assert(File.ReadAllText(source) == content && !File.Exists(destination), "unchanged files in " + reason);
            }
            finally
            {
                if (File.Exists(source)) File.Delete(source);
                if (File.Exists(destination)) File.Delete(destination);
                foreach (var dir in new[] { invalidFrom, invalidTo, path })
                    if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        }

        var outside = profile + "-outside";
        var appData = Path.Combine(profile, "AppData");
        try
        {
            RejectFolder(Path.Combine(outside, "project"), "sibling with matching profile prefix");
            RejectFolder(Path.Combine(profile, "shallow"), "direct child of the profile");
            RejectFolder(Path.Combine(appData, "project"), "AppData");
        }
        finally
        {
            foreach (var dir in new[] { outside, appData })
                if (Directory.Exists(dir)) Directory.Delete(dir);
        }
        Console.WriteLine("PASS Trusted profile isolation, nested folder, outside prefix sibling, shallow folder and AppData");
        CheckTrustedQueue(Prepare());
        var cancelledPlan = Prepare();
        var expired = new AgentTrustSession("room", "recipient", "sender", 0) { Layout = cancelledPlan };
        expired.Revoke();
        cancelledPlan.Process(apply, default);
        Assert(!cancelledPlan.Armed && File.Exists(a) && !File.Exists(b), "revocation disarms unused plan");
        var report = Path.Combine(root, "отчёт.txt");
        await SaveChangesReport(report, "test");
        try { await SaveChangesReport(report, "overwrite"); throw new Exception("report overwritten"); }
        catch (ChatError) { }
        Assert(File.ReadAllText(report) == "test", "report must not overwrite");
        File.Delete(report);
        var noMove = Prepare(false);
        noMove.Process(apply, default);
        Assert(File.Exists(a) && !File.Exists(b), "read only");
        var changed = Prepare();
        File.WriteAllText(a, "changed");
        changed.Process(apply, default);
        Assert(File.ReadAllText(a) == "changed" && !File.Exists(b) && !changed.Armed, "stale file and one-use permission consumed");
        File.WriteAllText(a, content);
        var conflict = Prepare();
        File.WriteAllText(b, "keep");
        conflict.Process(apply, default);
        Assert(File.ReadAllText(b) == "keep" && File.Exists(a) && Prepare().Conflicts, "no overwrite");
        File.Delete(b);
        var layout = Prepare();
        layout.Process(wrong, default);
        Assert(layout.Armed && File.Exists(a) && !File.Exists(b), "only exact plan");
        try { layout.Process(apply, new CancellationToken(true)); throw new Exception("cancellation"); }
        catch (OperationCanceledException) { }
        Assert(layout.Armed && File.Exists(a), "cancel before file operation");
        Console.WriteLine("PASS Trusted layout, exact plan, cancellation, modified source, conflict, check-only");
        var previous = current;
        var oldChats = chats;
        var self = account!;
        var room = await observer.Create("Проверка разрешений");
        var code = (await observer.InviteCode(room.Id)).Code;
        var peer = (await sender.Home()).Me;
        await sender.Join(code);
        await self.Join(code);
        await OpenChat(room);
        int calls = 0;
        try
        {
            agentConnections.Add((me.Id, room.Id, "Codex"));
            Task<ChatMessage> Issue(string body, string? attachment = null) =>
                sender.Send(new(room.Id, me.Id, "[SharedGPT:Codex]\n" + body,
                    attachment == null ? null : new FileData("sample.txt", Encoding.UTF8.GetBytes(attachment)), Guid.NewGuid()));
            var old = await Issue("/apply\n" + sample);
            await Refresh();
            // Exercise the real consent watermark and revocation without a model.
            EnableAgentTrust(peer);
            var permission = People.Children.OfType<CheckBox>().Single(x =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "TrustConsent");
            permission.IsChecked = true;
            await confirmAction!();
            var active = agentTrust ?? throw new Exception("No permission granted");
            Assert(active.AiOnly && !active.Attachments && !active.AutoReply && active.Layout == null &&
                active.Member == peer && active.RoomId == room.Id && active.Remaining == 5, "limited UI grant");
            await Refresh();
            Assert(active.Running == null && active.Remaining == 5, "permission cannot replay messages");
            RevokeAgentTrust();
            Assert(active.Revoked, "revoke UI grant");
            var grant = new AgentTrustSession(room.Id, me.Id, peer.Id, old.CreatedAt, true)
            {
                Attachments = true, AiOnly = false, Layout = layout, Member = peer, RoomVersion = roomSettings!.Version
            };
            agentTrust = grant;
            var aiOnly = new AgentTrustSession(room.Id, me.Id, peer.Id, 0, true) { AiOnly = true, Member = peer };
            Assert(!aiOnly.Matches(room.Id, me.Id, old) && aiOnly.Matches(room.Id, me.Id, old with { Source = "ai" }) &&
                !aiOnly.Matches(room.Id, me.Id, old with { Source = "ai", File = new("id","a.txt",7) }), "AI source and attachment scope");
            aiOnly.Revoke();
            Assert(!grant.Matches(room.Id, me.Id, old with { SenderId = "stranger" }) &&
                !grant.Matches(room.Id, me.Id, old with { File = new Attachment("file", "a.exe", 7) }), "user and file allowlist");
            testAssistant = async (_, prompt, started, ct) =>
            {
                Assert(!prompt.Contains(content) && !prompt.Contains(root) && !prompt.Contains("notes.txt"), "local data in model");
                await started();
                ct.ThrowIfCancellationRequested();
                calls++;
                return "Проверьте параметры.";
            };
            await Refresh();
            Assert(grant.Running == null && grant.Remaining == 5 && File.Exists(a), "no replay at grant");
            var first = await Issue("/check", sample);
            var second = await sender.SendFromClassic(room.Id, me.Id, "[SharedGPT:Codex]\n/apply\n" + sample,
                null, Guid.NewGuid(), _ => { }, CancellationToken.None);
            await Refresh();
            await Wait(() => grant.Replies.Count == 2 || grant.Revoked);
            Assert(!grant.Revoked && calls == 0 && !layout.Armed && !File.Exists(a) && File.ReadAllText(b) == content,
                "exact move from AI after queued check " + string.Join(" | ",grant.Replies.Select(r => r.Result.Text)));
            var page = await sender.Read(room.Id);
            var results = page.Messages.Where(m => m.TaskReplyTo != null).ToArray();
            Assert(results.Length == 2 && results[0].TaskReplyTo == first.Id && results[1].TaskReplyTo == second.Id &&
                results.All(m => m.RecipientId == peer.Id && !m.Text.Contains(content) && !m.Text.Contains("notes.txt") &&
                    !m.Text.Contains(root)) && (await observer.Read(room.Id)).Messages.Length == 0, "private counters only");
            var replay = await Issue("/apply", sample);
            var question = await Issue("Поясните настройки", "max=3");
            var setup = await Issue("/setup\nПомогите с установкой.");
            await Refresh();
            await Wait(() => grant.Replies.Count == 5 || grant.Revoked);
            Assert(!grant.Revoked && calls == 2 && grant.Remaining == 0 && !layout.Armed &&
                layoutHistory.Any(x => x.Room == room.Id && x.Text.Contains("notes.txt")) &&
                grant.Replies.Single(x => x.Message.Id == setup.Id).Result.ReviewAttempt != null,
                "quota, setup review, repeat and local record");
            page = await sender.Read(room.Id);
            Assert(page.Messages.Count(m => m.TaskReplyTo == replay.Id) == 1 &&
                page.Messages.Count(m => m.TaskReplyTo == question.Id) == 1 &&
                !page.Messages.Any(m => m.TaskReplyTo == setup.Id) && (await observer.Read(room.Id)).Messages.Length == 0, "no automatic installation claim");
            await Refresh();
            OnAgentTasks(this, new RoutedEventArgs());
            var changes = People.Children.OfType<Button>().Single(button => button.Content is string title &&
                title.StartsWith(L.Pick("Список изменений на этом ПК", "Changes on this PC")));
            changes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(People.Children.OfType<TextBox>().Any(box => box.Text.Contains("notes.txt")), "local change list");
            Dismiss();
            RevokeAgentTrust();
            Assert(grant.Revoked && grant.Pending == 0, "revocation");
            var manual = await Issue("Проверить настройки");
            await Refresh();
            HideNotice(null, EventArgs.Empty);
            bool sawStop = false;
            testAssistant = async (_, _, started, ct) =>
            {
                await started();
                Assert(AgentWait.Visibility == Visibility.Visible && StopAgentTask.IsEnabled && !Shell.IsEnabled && !Shade.IsEnabled,
                    "manual stop outside disabled controls");
                snapshot("stop-agent");
                StopAgentTask.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                sawStop = ct.IsCancellationRequested;
                ct.ThrowIfCancellationRequested();
                return "Never sent";
            };
            working = true;
            SetEnabled();
            try
            {
                await ExecuteAgentTask(messages.Single(m => m.Id == manual.Id), "Codex",
                    AgentExecution.Prompt("Проверить настройки", null), true, default);
                throw new Exception("Stop did not interrupt the model");
            }
            catch (ChatError) when (sawStop) { }
            finally { working = false; SetEnabled(); }
            page = await sender.Read(room.Id);
            Assert(sawStop && activeAgentTask == null && AgentWait.Visibility == Visibility.Collapsed &&
                page.TaskStates?[manual.Id] == "failed" && !page.Messages.Any(m => m.TaskReplyTo == manual.Id),
                "manual cancellation must suppress automatic reply");
            HideNotice(null, EventArgs.Empty);
            Console.WriteLine("PASS Manual Stop during generation, cancellation and no automatic reply");
            var delayed = await Issue("Подготовить ответ");
            await Refresh();
            int delayedCalls = 0;
            testAssistant = async (_, _, started, ct) =>
            {
                delayedCalls++;
                await started();
                await Task.Delay(900, ct);
                return "Готово";
            };
            var delayedReply = await ExecuteAgentTask(delayed, "Codex", AgentExecution.Prompt("Подготовить ответ", null), true, default);
            page = await sender.Read(room.Id);
            Assert(delayedCalls == 1 && delayedReply.Delivery == AgentDelivery.Sent &&
                page.Messages.Count(m => m.TaskReplyTo == delayed.Id) == 1, "idempotent running checks");
            // Stale local state: the server already has a reply. Even if the
            // client missed the receipt, do not start a new model attempt.
            var stale = new AgentTrustSession(room.Id, me.Id, peer.Id, delayed.CreatedAt - 1)
            {
                Member = peer, RoomVersion = roomSettings!.Version
            };
            agentTrust = stale;
            Assert(stale.Take(room.Id, me.Id, [delayed], false) == delayed, "simulate outdated task badge");
            var livePanel = new StackPanel();
            AddAgentTrustControls(livePanel);
            var stop = livePanel.Children[0];
            await ProcessTrustedTaskAsync(stale, delayed);
            Assert(!stale.Revoked && stale.Running == null && stale.Remaining == 4 && delayedCalls == 1 &&
                stale.Replies.Count == 0, "fresh server status blocks retry without revocation");
            Assert(((Button)stop).Content is TextBlock remainingTitle && remainingTitle.Text.Contains(L.Pick("осталось 4", "4 left")),
                "open task panel displays remaining attempts");
            // Reuse a simulated local response, without sending it a second time.
            stale.Replies.Add((delayed, delayedReply));
            UpdateAgentTrustBadge();
            Assert(livePanel.Children.Count == 2 && livePanel.Children[0] == stop &&
                ((Button)livePanel.Children[1]).ToolTip as string == delayedReply.Notice, "live result and stable revoke button");
            var loaded = messages.ToArray();
            bool hadEarlier = hasEarlier;
            try
            {
                var previousCard = (Button)livePanel.Children[1];
                // Simulate a reset to the last page after an unrelated edit.
                // Equal timestamps alone must not prove deletion or identity.
                messages.Clear();
                messages.Add(delayed with { Id = "synthetic-boundary" });
                hasEarlier = true;
                CheckAgentTrust([]);
                Assert(stale.Replies.Count == 1 && livePanel.Children.Count == 1, "off-page reply kept hidden");
                previousCard.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(refreshTrustControls != null, "detached card cannot open an unverified reply");
                messages.Insert(0, delayed);
                RecheckTrustedResults();
                Assert(stale.Replies.Single().Result == delayedReply && livePanel.Children.Count == 2 &&
                    stale.Remaining == 4 && stale.Running == null && delayedCalls == 1, "restore exact task without replay");
                messages[0] = delayed with { Text = delayed.Text + " changed" };
                RecheckTrustedResults();
                Assert(stale.Replies.Count == 0 && livePanel.Children.Count == 1, "different task with same ID removed");
                stale.Replies.Add((delayed, delayedReply));
                messages.RemoveAt(0);
                hasEarlier = false;
                RecheckTrustedResults();
                Assert(stale.Replies.Count == 0 && livePanel.Children.Count == 1, "deleted task removed after full history");
            }
            finally
            {
                messages.Clear();
                messages.AddRange(loaded);
                hasEarlier = hadEarlier;
            }
            RevokeAgentTrust();
            Assert(livePanel.Children.Count == 0, "revoke clears open task panel");
            EndTaskPanel();
            var removed = await Issue("Проверить отмену");
            await Refresh();
            bool cancelled = false;
            testAssistant = async (_, _, started, ct) =>
            {
                await started();
                await sender.DeleteMessage(room.Id, removed);
                try { await Task.Delay(TimeSpan.FromSeconds(6), ct); return "Should not reach sender"; }
                finally { cancelled = ct.IsCancellationRequested; }
            };
            try
            {
                await ExecuteAgentTask(removed, "Codex", AgentExecution.Prompt("Проверить отмену", null), true, default);
                throw new Exception("Deleted task did not stop the model");
            }
            catch (ChatError) when (cancelled) { }
            Assert(cancelled && !(await sender.Read(room.Id)).Messages.Any(m => m.TaskReplyTo == removed.Id),
                "deleted request and no late reply");
            Console.WriteLine("PASS Repeated running checks, single private reply and cancellation on deletion");
            var revoked = await Issue("Проверить права");
            await Refresh();
            cancelled = false;
            testAssistant = async (_, _, started, ct) =>
            {
                await started();
                var settings = (await observer.Read(room.Id)).Settings!;
                var edit = new RoomEdit(settings);
                edit.Set(me.Id, "ai", false);
                await observer.UpdateRoom(edit.Changes(room.Id, settings.Name, settings.Theme, string.Join(" ", settings.Emojis))!);
                try { await Task.Delay(TimeSpan.FromSeconds(6), ct); return "Should not reach sender"; }
                finally { cancelled = ct.IsCancellationRequested; }
            };
            try
            {
                await ExecuteAgentTask(revoked, "Codex", AgentExecution.Prompt("Проверить права", null), true, default);
                throw new Exception("Access change did not stop the model");
            }
            catch (ChatError) when (cancelled) { }
            page = await sender.Read(room.Id);
            Assert(cancelled && activeAgentTask == null && AgentWait.Visibility == Visibility.Collapsed &&
                !page.Messages.Any(m => m.TaskReplyTo == revoked.Id), "manual permission loss and no late reply");
            Console.WriteLine("PASS Active manual task cancelled on server permission loss while ordinary polling paused");
            Console.WriteLine("PASS Trusted 3 accounts, personal chat + AI, real Win32 move, private summaries, one-use plan, held setup, queue and quota (model simulated)");
        }
        finally
        {
            RevokeAgentTrust();
            testAssistant = null;
            if (Shade.Visibility == Visibility.Visible) Dismiss();
            layoutHistory.RemoveAll(e => e.Room == room.Id);
            await observer.DeleteRoom(room.Id, (await observer.Read(room.Id)).Settings!.Version, room.Name);
            chats = oldChats;
            await SelectChat(previous);
            drafts.Remove(room.Id);
        }
    }
}
#endif
