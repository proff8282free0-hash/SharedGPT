#if SHARED_GPT_SMOKE
using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    // Two WPF clients, different loopback accounts, real Worker and D1. Only
    // the model callback is replaced. No production model fallback in smoke.
    private async Task CheckDuoExchange(ChatService other, ChatService owner, Action<string> snapshot)
    {
        DuoProtocol.SelfTest();
        static void Check(bool ok, string why)
        {
            if (!ok) throw new Exception("Duo: " + why);
        }
        static void Denied(Action operation)
        {
            try { operation(); }
            catch (ChatError) { return; }
            throw new Exception("Duo accepted an invalid history");
        }
        static async Task Until(Func<bool> done)
        {
            using var timeout = new CancellationTokenSource(12_000);
            while (!done()) await Task.Delay(30, timeout.Token);
        }
        var file = System.IO.Path.Combine(AppContext.BaseDirectory, $"Параметры {Guid.NewGuid():N}.ini");
        try
        {
            System.IO.File.WriteAllText(file, "отдельно = 1\r\nрежим = локальный\r\n", System.Text.Encoding.UTF8);
            var contents = DuoTextFile.Read(file);
            Check(contents == "отдельно = 1\r\nрежим = локальный\r\n", "UTF-8 settings file");
            var editor = new TextBox { MaxLength = 4000 };
            InsertDuoFragment(editor, contents.Split("\r\n")[1]);
            Check(editor.Text == "режим = локальный", "only selected fragment");
            System.IO.File.WriteAllBytes(file, new byte[32769]);
            try { DuoTextFile.Read(file); throw new Exception("Duo accepted oversized file"); }
            catch (System.IO.InvalidDataException) { }
            Console.WriteLine("PASS Duo local UTF-8 settings, Win32 handle, selected line only, size limit");
        }
        finally { System.IO.File.Delete(file); }
        var previous = current;
        var oldChats = chats;
        var self = account!;
        var room = await owner.Create("Совместная задача");
        var partner = (await other.Home()).Me;
        var b = new MainWindow { account = other, me = partner };
        var code = (await owner.InviteCode(room.Id)).Code;
        await other.Join(code);
        await self.Join(code);
        await OpenChat(room);
        b.SignIn.Visibility = Visibility.Collapsed;
        b.Shell.Visibility = Visibility.Visible;
        await b.OpenChat(room);
        const string goal = "Как проверить расчёт стоимости заказа со скидкой в 10%?";
        string[] answers = ["Для заказа на 500 рублей вычитаем 10%. Получаем 450 рублей.",
            "Проверьте округление копеек. Сравните результат при нулевой скидке.",
            "Считаем в копейках. При 10% получаем 45 000 копеек, при 0% сохраняем 50 000.",
            "Ожидаем 450 рублей за заказ на 500 рублей. Дополнительно проверьте границы и правило округления."];
        int calls = 0;
        Task<string> Model(bool first, string prompt, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(calls < 4 && first == (calls % 2 == 0) &&
                prompt == DuoProtocol.Prompt(goal, answers[..calls]), "wrong prompt, step or side");
            return Task.FromResult(answers[calls++]);
        }
        static void CaptureDialog(Window dialog, string file)
        {
            var panel = (FrameworkElement)dialog.Content;
            panel.UpdateLayout();
            int w = (int)Math.Ceiling(panel.ActualWidth), h = (int)Math.Ceiling(panel.ActualHeight);
            var view = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var visual = new System.Windows.Media.DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(dialog.Background, null, new Rect(0,0,w,h));
                context.DrawRectangle(new System.Windows.Media.VisualBrush(panel), null, new Rect(0,0,w,h));
            }
            view.Render(visual);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(view));
            using var stream = System.IO.File.Create(System.IO.Path.Combine(AppContext.BaseDirectory, file + ".png"));
            enc.Save(stream);
        }
        // Exercise the real enabled/visible checks and async write handler in
        // a test-only window, without touching any running desktop client.
        static async Task ExerciseReview(DuoFiles selection, DuoSuggestions reply, Func<Task> verify,
            CancellationToken ct, bool refuse)
        {
            int approvals = 0;
            async Task CheckAccess()
            {
                approvals++;
                await verify();
                if (refuse) throw new ChatError("Access withdrawn");
            }
            var view = FolderReview(selection, reply, "Иван", CheckAccess, ct);
            view.ShowActivated = false;
            view.Opacity = 0;
            view.WindowStartupLocation = WindowStartupLocation.Manual;
            view.Left = -12000; view.Top = -12000;
            try
            {
                view.Show();
                await Task.Yield();
                Check(view.Apply != null && view.Confirm != null && view.Consent != null, "approval controls");
                view.Apply!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!view.Confirm!.IsEnabled && !view.Accept.IsEnabled, "no implicit approval");
                if (!refuse) CaptureDialog(view, "duo-before-after");
                view.Consent!.IsChecked = true;
                Check(view.Confirm.IsEnabled, "approval enabled");
                view.Confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => view.Cancel.IsEnabled && view.Accept.IsEnabled);
                Check(approvals == 1 && view.Answer == null && (selection.LastBackupName != null) != refuse,
                    "visible confirmation and local permission check");
                if (refuse) Check(view.Status.Text == "Access withdrawn", "revocation in confirmation");
            }
            finally { view.Close(); }
        }
        void Attach(MainWindow client)
        {
            if (client.duoTestPick == null) return;
            var control = client.People.Children.OfType<DockPanel>().SelectMany(d => d.Children.OfType<WrapPanel>())
                .SelectMany(p => p.Children.OfType<Button>()).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "DuoFolder");
            var approve = client.People.Children.OfType<CheckBox>().Single();
            approve.IsChecked = true;
            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(approve.IsChecked == false && !client.Confirm.IsEnabled, "separate folder consent");
            if (client == this) { HideNotice(null, EventArgs.Empty); snapshot("duo-folder"); }
        }
        async Task<ChatMessage> Begin(int mode = 0)
        {
            await Refresh();
            DuoClick(this, new RoutedEventArgs());
            var picker = People.Children.OfType<ComboBox>().First();
            People.Children.OfType<ComboBox>().Last().SelectedIndex = mode;
            picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().Single(i => i.Tag as Person == partner);
            People.Children.OfType<Border>().Select(f => f.Child).OfType<TextBox>().Single().Text = goal;
            var approve = People.Children.OfType<CheckBox>().Single();
            Attach(this);
            Check(!Confirm.IsEnabled && approve.IsChecked == false, "start needs consent");
            approve.IsChecked = true;
            Check(Confirm.IsEnabled, "invite enabled");
            await confirmAction!();
            Check(duo is { Accepted: false }, "wait for peer");
            await b.Refresh();
            var invitation = b.messages.Last();
            Check(b.OpenDuoInvitation(invitation), "incoming invite");
            return invitation;
        }
        async Task Accept()
        {
            b.DuoClick(b, new RoutedEventArgs());
            var approve = b.People.Children.OfType<CheckBox>().Single();
            Attach(b);
            Check(!b.Confirm.IsEnabled && approve.IsChecked == false, "no automatic consent");
            approve.IsChecked = true;
            await b.confirmAction!();
        }
        try
        {
            duoTestModel = (p, t) => Model(true, p, t);
            b.duoTestModel = (p, t) => Model(false, p, t);
            var first = await Begin();
            var run = duo!;
            await b.Refresh();
            await Task.Delay(180);
            Check(calls == 0 && b.duo == null && (await self.Read(room.Id)).Messages.Length == 1, "no execution before acceptance");
            await Refresh();
            HideNotice(null, EventArgs.Empty);
            snapshot("duo-wait");
            Check(b.DuoOwn.Visibility == Visibility.Visible, "own task while invitation pending");
            b.DuoOwnClick(b, new RoutedEventArgs());
            Check(b.People.Children.OfType<ComboBox>().Any(), "create while invited");
            b.Dismiss();
            await Accept();
            await Until(() => duo == null && b.duo == null);
            await Refresh();
            await b.Refresh();
            var page = await self.Read(room.Id);
            Check(calls == 4 && page.Messages.Length == 6 && page.Messages.SequenceEqual(b.messages), "private exchange count " + calls);
            Check((await owner.Read(room.Id)).Messages.Length == 0, "room owner received messages");
            Check(!b.OpenDuoInvitation(first), "replay invitation");
            for (int i = 0; i < 4; i++)
            {
                var m = page.Messages[i + 2];
                Check(m.Source == "ai" && m.SenderId == (i % 2 == 0 ? me.Id : partner.Id) &&
                    m.RecipientId == (i % 2 == 0 ? partner.Id : me.Id) &&
                    DuoProtocol.TryRead(m, out var item) && item.Step == i + 1 &&
                    item.Session == run.Session && item.Body == answers[i], "returned answer");
            }
            HideNotice(null, EventArgs.Empty);
            snapshot("duo-final");
            void CheckLongSession(DuoRun original, History actual)
            {
                var old = original.Chain[0] with { CreatedAt = first.CreatedAt - (long)TimeSpan.FromDays(7).TotalMilliseconds };
                Check(DuoRun.ReadInvitation(old, out var invitation) &&
                    !DuoRun.ReadInvitation(old with { CreatedAt = 0 }, out _) &&
                    !DuoRun.ReadInvitation(old with { CreatedAt = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds() }, out _),
                    "old valid invite and invalid clocks");
                var aged = new DuoRun(self, room.Id, me, partner, original.Version, actual.ChangesVersion, old, invitation);
                using var lifetime = aged.Cancel;
                aged.Chain.AddRange(original.Chain.Skip(1));
                aged.Answers.AddRange(original.Answers);
                aged.Observe(actual with { Messages = [old, .. original.Chain.Skip(1)] });
                Check(aged.Done == original.Done && aged.Paused == original.Paused && !lifetime.IsCancellationRequested,
                    "long session remains active");
                lifetime.Cancel();
                Check(lifetime.Token.IsCancellationRequested, "long session stop");
            }
            Check(run.Done, "quick task finished");
            CheckLongSession(run, page);
            Denied(() => run.Observe(page with { Messages = page.Messages[1..] }));
            Denied(() => run.Observe(page with { Messages = [.. page.Messages, page.Messages[2]] }));
            Denied(() => run.Observe(page with { Messages = [first, page.Messages[1], page.Messages[3], page.Messages[2], .. page.Messages[4..]] }));
            Denied(() => run.Observe(page with { Settings = page.Settings! with { Permissions = page.Settings.Permissions with { Direct = false } } }));
            try
            {
                await other.SendDuo(room.Id, me.Id, new(DuoOp.Accept, run.Session, 0,
                    Guid.NewGuid().ToString("N")), run.Key(DuoOp.Accept), CancellationToken.None);
                throw new Exception("Second window claimed acceptance");
            }
            catch (ChatError error) when (error.HttpStatus == 409) { }
            Console.WriteLine("PASS Duo 2 WPF clients, 3 accounts, 4 automatic private steps, exact final reply, no replay (model simulated)");
            int started = 0, cancelled = 0;
            duoTestModel = async (_, ct) =>
            {
                started++;
                try { await Task.Delay(15_000, ct); return "late"; }
                finally { if (ct.IsCancellationRequested) cancelled++; }
            };
            await Begin();
            await Accept();
            await Until(() => started == 1);
            b.DuoClick(b, new RoutedEventArgs());
            await Until(() => duo == null && b.duo == null);
            Check(cancelled == 1 && (await self.Read(room.Id)).Messages.Length == 9, "peer stop cancels in-flight model");
            await Begin();
            await Accept();
            await Until(() => started == 2);
            var settings = (await owner.Read(room.Id)).Settings!;
            var edit = new RoomEdit(settings);
            edit.Set(me.Id, "ai", false);
            await owner.UpdateRoom(edit.Changes(room.Id, settings.Name, settings.Theme, string.Join(" ", settings.Emojis))!);
            await Until(() => duo == null && b.duo == null);
            Check(cancelled == 2 && !(await self.Read(room.Id)).Messages.Skip(6).Any(m => m.Source == "ai"), "revocation");
            Console.WriteLine("PASS Duo stop and permission change during execution, no late replies");

            // A commit succeeded but the accepting client did not receive its
            // HTTP receipt. Only its own nonce may cancel that exchange.
            settings = (await owner.Read(room.Id)).Settings!;
            edit = new RoomEdit(settings);
            edit.Set(me.Id, "ai", null);
            await owner.UpdateRoom(edit.Changes(room.Id, settings.Name, settings.Theme, string.Join(" ", settings.Emojis))!);
            await Refresh();
            await b.Refresh();
            var proposal = new DuoFrame(DuoOp.Invite, Guid.NewGuid().ToString("N"), 0, goal);
            var invite = await self.SendDuo(room.Id, partner.Id, proposal, Guid.NewGuid(), CancellationToken.None);
            await b.Refresh();
            var lost = await b.PrepareDuo(me, invite, "");
            using var cancel = lost.Cancel;
            var exact = new DuoFrame(DuoOp.Accept, proposal.Session, 0, Guid.NewGuid().ToString("N"));
            await other.SendDuo(room.Id, me.Id, exact, lost.Key(DuoOp.Accept), CancellationToken.None);
            try
            {
                await other.SendDuo(room.Id, me.Id, new(DuoOp.Stop, proposal.Session, 0, ""),
                    lost.Key(DuoOp.Accept), CancellationToken.None);
                throw new Exception("A late decline stopped the accepting window");
            }
            catch (ChatError error) when (error.HttpStatus == 409) { }
            async Task<int> Stops() => (await self.Read(room.Id)).Messages.Count(m =>
                DuoProtocol.TryRead(m, out var item) && item.Session == proposal.Session && item.Op == DuoOp.Stop);
            try
            {
                await b.ResolveUnconfirmedJoin(lost, exact with { Body = Guid.NewGuid().ToString("N") });
                throw new Exception("Duo accepted a foreign nonce");
            }
            catch (ChatError) { }
            Check(await Stops() == 0, "another window was stopped");
            await b.ResolveUnconfirmedJoin(lost, exact);
            Check(await Stops() == 1 && started == 2, "lost acceptance was not cancelled");
            Check(!DuoDeclineConfirmed(await self.Read(room.Id), invite), "stop after acceptance mistaken for decline");
            Console.WriteLine("PASS Duo lost receipt recovery, foreign nonce ignored, own committed acceptance stopped");

            var orphan = proposal with { Session = Guid.NewGuid().ToString("N") };
            var pending = await self.SendDuo(room.Id, partner.Id, orphan, Guid.NewGuid(), CancellationToken.None);
            Check(!await CancelUnconfirmedInvite(self, room.Id, me, partner, orphan with { Body = "different" }) &&
                !await CancelUnconfirmedInvite(self, room.Id, me, partner, orphan with { Session = Guid.NewGuid().ToString("N") }),
                "mismatched invitation cancelled");
            await b.Refresh();
            Check(b.OpenDuoInvitation(pending), "lost invitation should still be pending before cleanup");
            Check(await CancelUnconfirmedInvite(self, room.Id, me, partner, orphan) &&
                await CancelUnconfirmedInvite(self, room.Id, me, partner, orphan), "lost invitation not cancelled");
            await b.Refresh();
            Check(!b.OpenDuoInvitation(pending) && b.messages.Count(m => m.SenderId == me.Id &&
                m.RecipientId == partner.Id && DuoProtocol.TryRead(m, out var item) &&
                item.Session == orphan.Session && item.Op == DuoOp.Stop) == 1, "duplicate invitation cancellation");
            Check(DuoProtocol.TryRead(b.messages.Last(), out var stopped) && b.DuoCardTitle(b.messages.Last(), stopped) ==
                L.Pick("Приглашение отменено", "Invitation cancelled"), "sender cancellation title");
            Console.WriteLine("PASS Duo lost invitation receipt, exact match, one cancellation without a new invitation");

            var offered = await Begin();
            var waiting = duo!;
            var before = b.messages.Count;
            try
            {
                // A previously loaded invitation remains actionable beyond page one.
                for (int i = 0; i < DuoPageSize; i++)
                    b.messages.Add(offered with { Id = Guid.NewGuid().ToString(), Text = "ordinary message" });
                Check(b.OpenDuoInvitation(offered), "second page invitation unavailable");
                var recent = page with { Messages = b.messages.Skip(before).ToArray(), More = true };
                var loaded = await DuoHistory(recent, m => m == offered, cursor =>
                {
                    Check(cursor == recent.Messages[0].Id, "wrong invitation page cursor");
                    return Task.FromResult(page with { Messages = [offered], More = false });
                });
                Check(loaded.Messages.First() == offered && loaded.Messages.Length == DuoPageSize + 1 &&
                    recent.Messages.Length == DuoPageSize, "older invitation replaced or reordered the current page");
                for (int i = 0; i < DuoPageSize * (DuoHistoryPages - 1); i++)
                    b.messages.Add(offered with { Id = Guid.NewGuid().ToString(), Text = "older chat" });
                Check(!b.OpenDuoInvitation(offered), "offered an unverifiable invitation");
            }
            finally { b.messages.RemoveRange(before, b.messages.Count - before); }
            b.DuoClick(b, new RoutedEventArgs());
            b.Alternate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await b.Refresh();
            Check(b.OpenDuoInvitation(offered) && b.duo == null && duo == waiting, "closing sent a decline");
            b.DuoClick(b, new RoutedEventArgs());
            var decline = b.People.Children.OfType<DockPanel>().SelectMany(d => d.Children.OfType<WrapPanel>())
                .SelectMany(p => p.Children.OfType<Button>()).Single(x => x.Content as string == L.Pick("Отклонить приглашение", "Decline invitation"));
            decline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !b.working && duo == null);
            await b.Refresh();
            var refusal = b.messages.Last();
            Check(DuoDeclineConfirmed(await self.Read(room.Id), offered), "lost private decline not recoverable");
            Check(waiting.PeerStopped && !waiting.Accepted && waiting.Requests == 0 && b.duo == null &&
                !b.OpenDuoInvitation(offered) && refusal.SenderId == partner.Id &&
                refusal.RecipientId == me.Id && DuoProtocol.TryRead(refusal, out var declined) &&
                declined == new DuoFrame(DuoOp.Stop, waiting.Session, 0, "") &&
                b.DuoCardTitle(refusal, declined) == L.Pick("Приглашение отклонено", "Invitation declined"),
                "missing private decline");
            try
            {
                await other.SendDuo(room.Id, me.Id, exact with { Session = waiting.Session },
                    waiting.Key(DuoOp.Accept), CancellationToken.None);
                throw new Exception("A late acceptance overrode a decline");
            }
            catch (ChatError error) when (error.HttpStatus == 409) { }
            Check(started == 2 && (await owner.Read(room.Id)).Messages.Length == 0, "decline leaked or started a model");
            Console.WriteLine("PASS Duo second-page invite, close without sending, private decline, cross-window conflicts both ways");

            // Freeze the input of request 1 before both participants clarify the task.
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int steps = 0;
            const string own = "Keep the local configuration.";
            const string theirs = "Use integer cents.";
            Task<string> Project(bool author, string prompt, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Check(author == (steps % 2 == 0) && prompt.Contains(own) == (steps != 0) &&
                    prompt.Contains(theirs) == (steps != 0), "project prompt and timing");
                return ++steps == 1 ? gate.Task.WaitAsync(ct) : Task.FromResult("Step " + steps);
            }
            duoTestModel = (p, t) => Project(true, p, t);
            b.duoTestModel = (p, t) => Project(false, p, t);
            await Begin(3);
            var project = duo!;
            await Accept();
            var counterpart = b.duo!;
            await Until(() => steps == 1);
            Check(project.Budget == 4 && project.Automatic && counterpart.Automatic, "project agreement");
            await Task.WhenAll(
                SendDuoControl(project, new(DuoOp.Note, project.Session, 0, own)),
                b.SendDuoControl(counterpart, new(DuoOp.Note, project.Session, 0, theirs)));
            await Until(() => project.Instructions.Count == 2 && counterpart.Instructions.Count == 2);
            Check(project.Instructions.SequenceEqual(counterpart.Instructions), "same order of concurrent notes");
            gate.SetResult("Step 1");
            await Until(() => duo == null && b.duo == null);
            Check(steps == 8 && project.Done && counterpart.Done && project.Requests == 4 &&
                counterpart.Requests == 4 && project.Chain.SequenceEqual(counterpart.Chain), "automatic project result");
            for (int i = 0; i < 8; ++i)
                Check(DuoProtocol.TryRead(project.Chain[2+i], out var frame) && frame.Step == i + 1 &&
                    frame.Budget == 4 && frame.Notes == (i == 0 ? 0 : 2), "wrong included notes");
            Console.WriteLine("PASS Duo automatic project, 4+4 calls, concurrent clarifications frozen at prompt start (model simulated)");

            // Force pagination and simultaneous approval. Unrelated chat must not go into a prompt.
            int manual = 0;
            Task<string> Manual(string prompt, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Check(!prompt.Contains("unrelated-chat") && !prompt.Contains(own) && !prompt.Contains(theirs), "other chat text in prompt");
                Check(prompt.Contains("manual-clarification") == (manual != 0), "clarification at pause");
                return Task.FromResult("Stage " + ++manual);
            }
            duoTestModel = b.duoTestModel = Manual;
            await Begin(2);
            var paused = duo!;
            await Accept();
            var second = b.duo!;
            Check(!paused.Automatic && !second.Automatic && paused.Budget == 8, "default project pace");
            for (int step = 1; step <= 15; step++)
            {
                await Until(() => paused.Paused && second.Paused && paused.Answers.Count == step && second.Answers.Count == step);
                if (step == 1)
                {
                    await Task.Delay(220);
                    Check(manual == 1, "no automatic continuation");
                    CheckLongSession(paused, await self.Read(room.Id));
                    Console.WriteLine("PASS Duo quick task and paused project with seven-day-old invitations, invalid dates and explicit stop");
                    HideNotice(null, EventArgs.Empty);
                    snapshot("duo-project");
                    Check(new FrameworkElement[]{ DuoStrip, DuoNext, DuoNoteButton }.All(e =>
                        e.Visibility == Visibility.Visible && e.ActualWidth > 0 && e.ActualHeight > 0), "controls at pause");
                    for (int i = 0; i < 3; i++)
                    {
                        await SendDuoControl(paused, new(DuoOp.Note, paused.Session, 0, "manual-clarification " + i));
                        await b.SendDuoControl(second, new(DuoOp.Note, paused.Session, 0, "manual-clarification B" + i));
                    }
                    Check(!paused.CanAddNote && !second.CanAddNote, "per-participant note limit");
                    for (int i = 0; i < 13; i++)
                        await self.Send(new(room.Id, partner.Id, "unrelated-chat " + i, null, Guid.NewGuid()));
                }
                var proceed = new DuoFrame(DuoOp.Continue, paused.Session, step, "");
                if (step == 1) await Task.WhenAll(SendDuoControl(paused, proceed), b.SendDuoControl(second, proceed));
                else if (step % 2 == 1) await SendDuoControl(paused, proceed);
                else await b.SendDuoControl(second, proceed);
            }
            await Until(() => duo == null && b.duo == null);
            Check(manual == 16 && paused.Done && second.Done && paused.Requests == 8 && second.Requests == 8 &&
                paused.Chain.SequenceEqual(second.Chain) && DuoProtocol.TryRead(paused.Chain.Last(), out var final) &&
                final.Notes == 6 && final.Step == 16 && final.Body == "Stage 16", "manual project result");
            var latest = await self.Read(room.Id);
            Check(latest.More && !latest.Messages.Contains(paused.Chain[0]) &&
                (await owner.Read(room.Id)).Messages.Length == 0, "pagination and audience");
            Console.WriteLine("PASS Duo paused project, 8+8 calls, 6 clarifications, double approval, either owner, paged history, no leakage (model simulated)");
            // The folder option is independent on each device. Use distinct real
            // Windows files, then simulate local approvals and the model only.
            DuoFiles.SelfTest();
            DuoMachine.SelfTest();
            string scratch = System.IO.Path.Combine(AppContext.BaseDirectory, $"duo-{Guid.NewGuid():N}");
            string left = System.IO.Path.Combine(scratch, "а"), right = System.IO.Path.Combine(scratch, "б");
            System.IO.Directory.CreateDirectory(left);
            System.IO.Directory.CreateDirectory(right);
            var fileA = System.IO.Path.Combine(left, "owner-a.ini");
            var fileB = System.IO.Path.Combine(right, "owner-b.ini");
            DuoFiles? aFiles = null, bFiles = null;
            try
            {
                System.IO.File.WriteAllText(fileA, "private-alpha = 17\r\n");
                System.IO.File.WriteAllText(fileB, "private-beta = 17\r\n");
                // Only snapshot this test's own temporary directories, never a user's folder.
                static string[] State(string root) => System.IO.Directory.EnumerateFileSystemEntries(root)
                    .OrderBy(path => path, StringComparer.Ordinal).Select(path =>
                        System.IO.Path.GetFileName(path) + "|" + System.IO.File.GetAttributes(path) + "|" +
                        System.IO.File.GetLastWriteTimeUtc(path).Ticks + "|" + (System.IO.File.Exists(path)
                            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(path)))
                            : "<directory>")).ToArray();
                var leftBefore = State(left);
                var rightBefore = State(right);
                aFiles = DuoFiles.Read(left, [fileA]);
                bFiles = DuoFiles.Read(right, [fileB]);
                DuoSuggestions.SelfTest(aFiles);
                DuoTools.SelfTest(aFiles);
                CheckDuoFolderUi(aFiles, new("Исправление подготовлено.", 1, "private-alpha = 22\n"));
                Check(State(left).SequenceEqual(leftBefore) && State(right).SequenceEqual(rightBefore),
                    "read-only folder flow changed contents, metadata or directory entries");
                Console.WriteLine("OK two folder snapshots unchanged after read, analysis and cancelled proposal");
                Check(DuoMachineUi.ForModel(aFiles) == null, "local tools must start private");
                DuoMachineUi.SeedForCheck(aFiles);
                Check(DuoMachineUi.ForModel(aFiles) == "latest-test" && DuoMachineUi.ForModel(bFiles) == null,
                    "separate owner report");
                duoTestPick = () => aFiles;
                b.duoTestPick = () => bFiles;
                int generated = 0, reviewed = 0;
                Task<string> LocalModel(bool isA, string prompt, CancellationToken token)
                {
                    token.ThrowIfCancellationRequested();
                    int step = generated++;
                    Check(isA == (step % 2 == 0) && prompt.Contains(isA ? "private-alpha" : "private-beta") &&
                        !prompt.Contains(isA ? "private-beta" : "private-alpha") &&
                        !prompt.Contains(scratch.Split('\\').Last()) && prompt.Contains("localTools"), "private folder prompt");
                    Check(prompt.Contains("latest-test") == (step == 0), "tool report crossed participant or changed snapshot");
                    if (step >= 2)
                    {
                        Check(prompt.Contains("lastSearch") && prompt.Contains("matches"), "owner search tool");
                        Check(prompt.Contains(isA ? "private-alpha = 22" : "private-beta = 17"), "owner change only");
                    }
                    return Task.FromResult(step < 2 ?
                        "{\"answer\":\"Предлагаю уточнить настройку.\",\"search\":\"private\",\"edit\":{\"fileId\":1,\"find\":\"17\",\"replacement\":\"22\"}}" :
                        "{\"answer\":\"Проверка завершена.\"}");
                }
                duoTestModel = (p, t) => LocalModel(true, p, t);
                b.duoTestModel = (p, t) => LocalModel(false, p, t);
                async Task<string?> Approve(DuoFiles selection, DuoSuggestions reply, Func<Task> verify, CancellationToken ct)
                {
                    int step = reviewed++;
                    await verify();
                    ct.ThrowIfCancellationRequested();
                    Check(ReferenceEquals(selection, step % 2 == 0 ? aFiles : bFiles), "local reviewer");
                    if (step < 2) await ExerciseReview(selection, reply, verify, ct, step == 1);
                    return "Проверено локально " + (step + 1);
                }
                duoTestReview = b.duoTestReview = Approve;
                await Begin();
                var localRun = duo!;
                await Accept();
                await Until(() => duo == null && b.duo == null);
                Check(localRun.Done && localRun.Files == null && reviewed == 4 && generated == 4, "folder step count " + reviewed + "/" + generated);
                var frames = (await self.Read(room.Id)).Messages.TakeLast(6).ToArray();
                Check(frames.Length == 6 && !frames.Any(m => m.Text.Contains("private") || m.Text.Contains("owner-")) &&
                    frames.Skip(2).Select((m,i) => m.Text.EndsWith("Проверено локально " + (i+1))).All(x => x) &&
                    (await owner.Read(room.Id)).Messages.Length == 0, "reviewed frames only");
                Check(System.IO.File.ReadAllText(fileA) == "private-alpha = 22\r\n" &&
                    System.IO.File.ReadAllText(fileB) == "private-beta = 17\r\n" && aFiles.LastBackupName != null &&
                    bFiles.LastBackupName == null, "declined edit left intact");
                Console.WriteLine("PASS Duo folders: two isolated PCs simulated by WPF clients, local search, real write with backup, declined edit, only owner-reviewed replies");
            }
            finally
            {
                duoTestPick = b.duoTestPick = null;
                duoTestReview = b.duoTestReview = null;
                if (aFiles?.LastBackupName is { } backup) System.IO.File.Delete(System.IO.Path.Combine(left, backup));
                System.IO.File.Delete(fileA);
                System.IO.File.Delete(fileB);
                System.IO.Directory.Delete(left);
                System.IO.Directory.Delete(right);
                System.IO.Directory.Delete(scratch);
            }
        }
        finally
        {
            LeaveDuo();
            b.LeaveDuo();
            b.Close();
            duoTestModel = null;
            await owner.DeleteRoom(room.Id, (await owner.Read(room.Id)).Settings!.Version, room.Name);
            chats = oldChats;
            await SelectChat(previous);
            drafts.Remove(room.Id);
        }
    }
}
#endif
