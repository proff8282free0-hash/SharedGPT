using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SharedChat;

internal sealed partial class ChatService
{
    // Use the ordinary server's private, permission-checked transport. A turn is
    // an AI message. Consent and cancellation must come from the human channel.
    internal async Task<ChatMessage> SendDuo(string room, string peer, DuoFrame frame, Guid key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(peer) || peer != peer.Trim() || peer.Equals("@all", StringComparison.OrdinalIgnoreCase))
            throw TaskReceipt.Conflict();
        string text = DuoProtocol.Encode(frame);
        var body = new { action = frame.Op == DuoOp.Turn ? "assistantSend" : "send",
            roomId = room, recipientId = peer, text, requestId = key };
        ct.ThrowIfCancellationRequested();
        var result = (await Request<SendResponse>(body, DeviceToken, ct)).Message;
        if (result.RecipientId != peer || result.Text != text || !DuoProtocol.TryRead(result, out _))
            throw TaskReceipt.Conflict();
        return result;
    }
}

// One in-memory consent for one ordered exchange. Never construct a running
// session by replaying chat history. Only the two explicit dialog actions start one.
internal sealed class DuoRun(ChatService client, string room, Person self, Person peer,
    long version, long changes, ChatMessage invite, DuoFrame invitation)
{
    internal readonly int Budget = invitation.Budget;
    internal readonly bool Automatic = invitation.Budget == 2 || invitation.Automatic;
    internal int Steps => Budget * 2;
    internal int Requests;
    // Local to the owning window. Never serialized as a Duo frame.
    internal DuoFiles? Files;
    internal string? LastSearch;
    internal readonly SemaphoreSlim Transport = new(1, 1);
    internal readonly List<string> Instructions = [];
    private readonly List<(ChatMessage Message, int After)> controls = [];
    internal int MyNotes => controls.Count(c => c.Message.SenderId == Self.Id &&
        DuoProtocol.TryRead(c.Message, out var item) && item.Op == DuoOp.Note);
    internal bool Received(DuoFrame frame, int ordinal) => controls.Select(c => c.Message)
        .Where(m => m.SenderId == Self.Id && DuoProtocol.TryRead(m, out var item) && item.Op == frame.Op)
        .Skip(ordinal - 1).Any(m => DuoProtocol.TryRead(m, out var item) && item == frame);
    internal bool CanAddNote => Accepted && !Done && (Paused || Answers.Count < Steps - 1) &&
        MyNotes < DuoProtocol.MaxNotes / 2;
    internal bool Paused => !Automatic && !Done && Answers.Count != 0 && !continued.Contains(Answers.Count);
    private readonly HashSet<int> continued = [];
    internal readonly ChatService Client = client;
    internal readonly string RoomId = room;
    internal readonly Person Self = self, Peer = peer;
    internal readonly long Version = version;
    internal bool SameHistory(History page) => page.ChangesVersion == changes;
    internal readonly string Session = invitation.Session;
    internal readonly string Goal = invitation.Body;
    internal readonly CancellationTokenSource Cancel = new();
    internal readonly List<string> Answers = [];
    internal readonly List<ChatMessage> Chain = [invite];
    internal bool Initiator => Self.Id == invite.SenderId;
    internal bool Accepted => Chain.Count >= 2;
    internal bool Done => Answers.Count == Steps;
    internal bool MyTurn => Accepted && !Done && !Paused && Initiator == (Answers.Count % 2 == 0);
    internal bool PeerStopped { get; private set; }

    // Accept has a per-window nonce. Two windows racing on the same account
    // share one request key, so only one gets its exact acceptance back.
    internal Guid Key(DuoOp op, int step = 0) => new(SHA256.HashData(
        Encoding.UTF8.GetBytes($"SharedGPT-Duo-1/{RoomId}/{invite.Id}/{op}/{step}")).AsSpan(0, 16));

    // Only an explicit local action can start or join a run. Elapsed time
    // (including waiting for the partner) does not invalidate that consent.
    internal static bool ReadInvitation(ChatMessage m, out DuoFrame frame) =>
        DuoProtocol.TryRead(m, out frame) && frame.Op == DuoOp.Invite &&
        m.CreatedAt > 0 && m.CreatedAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000;

    internal static void RequireAccess(History page, Person self, Person peer, long version)
    {
        if (self.Id == peer.Id || page.Settings?.Version != version ||
            page.Settings.Permissions is not { Direct: true, Ai: true } ||
            !page.Members.Contains(self) || !page.Members.Contains(peer)) throw Changed();
    }

    internal static ChatError Changed() => new(L.Pick(
        "Сеанс прерван. Проверьте участников, права чата и наличие всех шагов в переписке.",
        "Session interrupted. Check chat members, permissions and the complete sequence of steps."));

    internal void Observe(History page)
    {
        RequireAccess(page, Self, Peer, Version);
        if (!SameHistory(page)) throw Changed();
        int n = 0, control = 0, notes = 0, used = 0;
        var seen = new HashSet<string>();
        var permissions = new HashSet<(string From, int Step)>();
        foreach (var m in page.Messages)
        {
            if (!((m.SenderId == Self.Id && m.RecipientId == Peer.Id) ||
                  (m.SenderId == Peer.Id && m.RecipientId == Self.Id))) continue;
            if (!DuoProtocol.TryRead(m, out var f) || f.Session != Session) continue;
            if (!seen.Add(m.Id) || m.CreatedAt < invite.CreatedAt) throw Changed();
            if (f.Op is DuoOp.Note or DuoOp.Continue)
            {
                if (n < 2) throw Changed();
                int after = n - 2;
                if (f.Op == DuoOp.Continue)
                {
                    if (Automatic || f.Step > after || f.Step >= Steps ||
                        !permissions.Add((m.SenderId, f.Step))) throw Changed();
                    continued.Add(f.Step);
                }
                else
                {
                    if (++notes > DuoProtocol.MaxNotes) throw Changed();
                    if (control == controls.Count)
                    {
                        if (controls.Count(c => c.Message.SenderId == m.SenderId &&
                            DuoProtocol.TryRead(c.Message, out var item) && item.Op == DuoOp.Note) >= DuoProtocol.MaxNotes / 2)
                            throw Changed();
                        string role = m.SenderId == invite.SenderId ? "Initiator" : "Partner";
                        Instructions.Add($"{role} after step {after}: {f.Body}");
                    }
                }
                if (control == controls.Count) controls.Add((m, after));
                else if (controls[control] != (m, after)) throw Changed();
                control++;
                continue;
            }
            if (f.Op == DuoOp.Turn)
            {
                if (f.Budget != Budget || f.Notes > notes || f.Notes < used ||
                    (!Automatic && f.Step > 1 && !permissions.Any(p => p.Step == f.Step - 1))) throw Changed();
                used = f.Notes;
            }
            if (n < Chain.Count)
            {
                if (Chain[n++] != m) throw Changed();
                continue;
            }
            if (f.Op == DuoOp.Stop) { PeerStopped = m.SenderId == Peer.Id; throw Changed(); }
            // Only our own confirmed HTTP receipt can append a local message.
            if (m.SenderId != Peer.Id || m.CreatedAt < invite.CreatedAt || Done) throw Changed();
            if (!Accepted)
            {
                if (!Initiator || f.Op != DuoOp.Accept) throw Changed();
            }
            else
            {
                if (Paused || MyTurn || f.Op != DuoOp.Turn || f.Step != Answers.Count + 1) throw Changed();
                Answers.Add(f.Body);
            }
            Chain.Add(m);
            n++;
        }
        // Losing a pinned message or falling behind the history window fails closed.
        if (n != Chain.Count || control != controls.Count || notes != Instructions.Count) throw Changed();
    }
}

public partial class MainWindow
{
    private DuoRun? duo;
    private static readonly Geometry DuoLink = Geometry.Parse("M9,14 L13,10 M7,10 L5,12 A4,4 0 0 0 11,18 L14,15 M15,12 L17,10 A4,4 0 0 0 11,4 L8,7");
    private static readonly Geometry DuoStop = Geometry.Parse("M5,5 H17 V17 H5 Z");
    private static ChatError DuoBusy() => new(L.Pick(
        "Сначала завершите текущую работу ИИ или отзовите разрешение на будущие задания.",
        "Finish the current AI task or revoke the permission for future tasks first."));

    private const int DuoHistoryPages = 4, DuoPageSize = 50;

    private bool OpenDuoInvitation(ChatMessage message)
    {
        if (me == null || message.RecipientId != me.Id || !DuoRun.ReadInvitation(message, out var f) ||
            !members.Any(person => person.Id == message.SenderId)) return false;
        int offset = messages.LastIndexOf(message);
        // Leave space for acceptance, all turns, clarifications and both members
        // pressing Continue at every pause, even on a previously loaded page.
        int turns = 2 * f.Budget;
        int reserve = 1 + turns + DuoProtocol.MaxNotes + (f.Automatic || f.Budget == 2 ? 0 : 2 * (turns - 1));
        return offset >= 0 && messages.Count - offset + reserve <= DuoHistoryPages * DuoPageSize &&
            !messages.Skip(offset + 1).Any(m => DuoProtocol.TryRead(m, out var next) &&
                next.Session == f.Session && ((m.SenderId == me.Id && m.RecipientId == message.SenderId) ||
                    (m.SenderId == message.SenderId && m.RecipientId == me.Id)));
    }

    private void UpdateDuoStrip()
    {
        DuoStrip.Visibility = Vis(current is { IsVault: false });
        if (current is not { IsVault: false })
        {
            duoNeedsStatus = false;
            if (shellWidth > 0) ConfigureChatHeader(shellWidth, shellHeight);
            return;
        }
        var active = duo;
        var pending = active == null ? messages.LastOrDefault(OpenDuoInvitation) : null;
        duoNeedsStatus = active != null || pending != null;
        if (shellWidth > 0) ConfigureChatHeader(shellWidth, shellHeight);
        DuoOwn.Visibility = Vis(pending != null);
        DuoNext.Visibility = Vis(active?.Paused == true);
        DuoNext.Content = L.Pick("Дальше", "Continue");
        DuoNext.IsEnabled = DuoNoteButton.IsEnabled = active != null && !sendingControl;
        DuoNoteButton.Visibility = Vis(active?.CanAddNote == true);
        DuoNoteButton.Content = L.Pick("Уточнить", "Clarify");
        DuoOwn.Content = L.Pick("Своя задача", "New task");
        DuoSymbol.Data = active == null ? DuoLink : DuoStop;
        DuoLabel.Text = active != null ? L.Pick("Остановить", "Stop") :
            pending != null ? L.Pick("Рассмотреть", "Review invite") : L.Pick("Связать ИИ", "Link AIs");
        AutomationProperties.SetName(DuoButton, DuoLabel.Text);
        if (active != null)
        {
            var step = Math.Min(active.Steps, active.Answers.Count + 1);
            DuoHeadline.Text = L.Pick($"Ваши запросы {active.Requests}/{active.Budget} · ",
                $"Your requests {active.Requests}/{active.Budget} · ") + Display(active.Peer);
            DuoDetail.Text = !active.Accepted ? L.Pick("Ждём согласия собеседника", "Waiting for your partner’s approval")
                : active.Paused ? L.Pick($"Шаг {step - 1}/{active.Steps} готов · Нажмите «Дальше»",
                    $"Step {step - 1}/{active.Steps} ready · Press Continue")
                : L.Pick($"Шаг {step} из {active.Steps} · ", $"Step {step} of {active.Steps} · ") +
                  (active.MyTurn ? L.Pick("Работает ваш Codex", "Your Codex is working")
                    : L.Pick("Ждём второго Codex", "Waiting for the other Codex"));
        }
        else if (pending != null)
        {
            DuoHeadline.Text = L.Pick("Приглашение от ", "Invitation from ") + PersonName(pending.SenderId);
            DuoDetail.Text = L.Pick("Сначала прочитайте задачу", "Review the task before joining");
        }
        else
        {
            DuoHeadline.Text = L.Pick("Совместная задача", "Solve a task together");
            DuoDetail.Text = L.Pick("Два Codex · Быстрая задача или проект", "Two Codex assistants · Quick task or project");
        }
        DuoButton.ToolTip = DuoDetail.ToolTip = DuoHeadline.Text + "\n" + DuoDetail.Text;
    }

    private void DuoClick(object sender, RoutedEventArgs e)
    {
        if (duo != null) { LeaveDuo(); return; }
        var pending = messages.LastOrDefault(OpenDuoInvitation);
        if (pending != null) ReviewDuo(pending);
        else if (CanOpenDuo()) ShowDuoCreate();
    }

    private void DuoOwnClick(object sender, RoutedEventArgs e)
    {
        if (CanOpenDuo()) ShowDuoCreate();
    }

    private bool sendingControl;

    private void DuoNoteClick(object sender, RoutedEventArgs e)
    {
        if (duo is not { CanAddNote: true } run || sendingControl || working || Shade.IsVisible) return;
        ShowDuoNote(run.Peer, text => SendDuoControl(run, new(DuoOp.Note, run.Session, 0, text)));
    }

    private async void DuoNextClick(object sender, RoutedEventArgs e)
    {
        if (duo is not { Paused: true } run || sendingControl || working || Shade.IsVisible) return;
        try { await SendDuoControl(run, new(DuoOp.Continue, run.Session, run.Answers.Count, "")); }
        catch (ChatError ex) { if (duo == run) ShowNotice(ex.Message); }
        catch { if (duo == run) ShowNotice(DuoRun.Changed().Message); }
    }

    private async Task SendDuoControl(DuoRun run, DuoFrame frame)
    {
        if (sendingControl || duo != run || frame.Session != run.Session ||
            frame.Op is not (DuoOp.Note or DuoOp.Continue)) throw DuoRun.Changed();
        bool note = frame.Op == DuoOp.Note;
        var token = run.Cancel.Token;
        sendingControl = true;
        UpdateDuoStrip();
        try
        {
            await run.Transport.WaitAsync(token);
            try
            {
                await ReadDuoCore(run);
                if (note && !run.CanAddNote) throw new ChatError(L.Pick(
                    "Уточнение уже нельзя добавить. Проверьте последний шаг и лимит уточнений.",
                    "Cannot add a clarification. Check the last step and the clarification limit."));
                if (!note && (!run.Paused || run.Answers.Count != frame.Step)) return;
                int ordinal = note ? run.MyNotes + 1 : 1;
                Guid key = run.Key(frame.Op, note ? ordinal : frame.Step);
                try
                {
                    var sent = await run.Client.SendDuo(run.RoomId, run.Peer.Id, frame, key, token);
                    if (sent.SenderId != run.Self.Id) throw DuoRun.Changed();
                }
                catch when (!token.IsCancellationRequested)
                {
                    // Verify a possible lost acknowledgement below. Do not retry
                    // or advance on the strength of the local click.
                }
                await ReadDuoCore(run);
                if (!run.Received(frame, ordinal) && (note || run.Paused && run.Answers.Count == frame.Step))
                    throw new ChatError(L.Pick("Нет подтверждения. Проверьте сообщения перед повтором.",
                        "No confirmation. Check the messages before retrying."));
                LocalReports.Event(note ? "duo.note" : "duo.continue");
            }
            finally { run.Transport.Release(); }
        }
        finally
        {
            sendingControl = false;
            if (!closed) UpdateDuoStrip();
        }
    }

    private bool CanOpenDuo()
    {
        if (closed || working || Shade.IsVisible || current is not { IsVault: false } || account == null) return false;
        if (AgentTaskBusy || agentTrust != null) { ShowNotice(DuoBusy().Message); return false; }
        if (roomSettings?.Permissions is not { Direct: true, Ai: true })
        {
            ShowNotice(L.Pick("Для связи нужны права на личные сообщения и ИИ.",
                "Direct messages and AI must be allowed in this chat."));
            return false;
        }
        return true;
    }

    private void ReviewDuo(ChatMessage invite)
    {
        if (!CanOpenDuo()) return;
        if (!OpenDuoInvitation(invite) || !DuoProtocol.TryRead(invite, out var f))
        {
            UpdateDuoStrip();
            ShowNotice(L.Pick("Приглашение уже недоступно.", "This invitation is no longer available."));
            return;
        }
        ShowDuoInvite(invite, f.Body);
    }

    private string DuoCardTitle(ChatMessage message, DuoFrame frame)
    {
        if (frame.Op == DuoOp.Stop)
        {
            // Before acceptance the same private Stop ends an invitation.
            // Only qualify the title when its context is visible on this PC.
            for (int i = messages.LastIndexOf(message) - 1; i >= 0; i--)
            {
                var previous = messages[i];
                if (!((previous.SenderId == message.SenderId && previous.RecipientId == message.RecipientId) ||
                    (previous.SenderId == message.RecipientId && previous.RecipientId == message.SenderId)) ||
                    !DuoProtocol.TryRead(previous, out var prior) || prior.Session != frame.Session) continue;
                if (prior.Op != DuoOp.Invite) break;
                return previous.SenderId == message.SenderId
                    ? L.Pick("Приглашение отменено", "Invitation cancelled")
                    : L.Pick("Приглашение отклонено", "Invitation declined");
            }
        }
        return DuoProtocol.Title(frame);
    }

    private void AddDuoCard(StackPanel panel, ChatMessage m, DuoFrame f)
    {
        panel.Children.Add(new TextBlock { Text = DuoCardTitle(m, f), Foreground = Color("Accent"),
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2) });
        if (f.Op is DuoOp.Invite or DuoOp.Turn or DuoOp.Note)
            panel.Children.Add(new TextBox { Text = f.Body, IsReadOnly = true, IsUndoEnabled = false,
                TextWrapping = TextWrapping.Wrap, IsTabStop = false, Margin = new Thickness(-2, 2, -2, 0) });
        if (f.Op == DuoOp.Turn)
        {
            int length = DuoProtocol.Count(f.Body);
            panel.Children.Add(new TextBlock { Foreground = Color("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Text = L.Pick($"Знаков · {length}    Уточнений в запросе · {f.Notes}",
                    $"Characters · {length}    Clarifications in prompt · {f.Notes}") });
        }
        if (f.Op == DuoOp.Turn && f.Step == 2 * f.Budget)
        {
            var copy = new Button { Style = Look("Soft"), HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 7, 0, 2), Content = L.Pick("Скопировать итог", "Copy final answer") };
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(f.Body); ShowNotice(L.Pick("Итог скопирован.", "Final answer copied.")); }
                catch (System.Runtime.InteropServices.ExternalException)
                { ShowNotice(L.Pick("Буфер обмена занят. Повторите попытку.", "Clipboard busy. Try again.")); }
            };
            panel.Children.Add(copy);
        }
        if (f.Op == DuoOp.Invite && OpenDuoInvitation(m))
        {
            var open = new Button { Style = Look("Soft"), HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 7, 0, 2), Content = L.Pick("Проверить и подключиться", "Review and join") };
            open.Click += (_, _) => ReviewDuo(m);
            panel.Children.Add(open);
        }
    }

    private async Task<DuoRun> PrepareDuo(Person target, ChatMessage? invite, string goal, int budget = 2, bool automatic = false)
    {
        if (AgentTaskBusy || agentTrust != null) throw DuoBusy();
        if (closed || account is not { } client || current is not { IsVault: false } room ||
            roomSettings is not { } settings || !members.Contains(target)) throw DuoRun.Changed();
        var self = me;
        bool Here() => !closed && client == account && current?.Id == room.Id && self == me &&
            settings.Version == roomSettings?.Version && !AgentTaskBusy && agentTrust == null;
        var page = await client.Read(room.Id);
        if (!Here()) throw DuoRun.Changed();
        DuoRun.RequireAccess(page, self, target, settings.Version);
        if (invite == null)
        {
            var proposal = new DuoFrame(DuoOp.Invite, Guid.NewGuid().ToString("N"), 0, goal.Trim(), budget, Automatic: automatic);
            try
            {
                invite = await client.SendDuo(room.Id, target.Id, proposal, Guid.NewGuid(), CancellationToken.None);
                if (!Here() || invite.SenderId != self.Id) throw DuoRun.Changed();
            }
            catch (Exception ex) when (ex is not ChatError { HttpStatus: >= 400 and < 500 and not 408 })
            {
                // A failed receipt can leave the other PC waiting forever. Never
                // recreate consent from history or repeat the invitation.
                bool stopped = await CancelUnconfirmedInvite(client, room.Id, self, target, proposal);
                throw new ChatError(stopped
                    ? L.Pick("Подтверждение потеряно. Приглашение отменено. Можно пригласить снова.",
                        "Confirmation was lost. The invitation was cancelled. You can invite again.")
                    : L.Pick("Не удалось подтвердить отправку приглашения. Проверьте переписку перед повтором.",
                        "Could not confirm the invitation. Check your conversation before trying again."));
            }
        }
        if (!DuoRun.ReadInvitation(invite, out var start))
            throw DuoRun.Changed();
        return new DuoRun(client, room.Id, self, target, settings.Version, page.ChangesVersion, invite, start);
    }

    private async Task<bool> CancelUnconfirmedInvite(ChatService client, string roomId, Person self, Person peer, DuoFrame proposal)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            bool Matches(ChatMessage m) => m.SenderId == self.Id && m.RecipientId == peer.Id &&
                DuoRun.ReadInvitation(m, out var actual) && actual == proposal;
            var page = await DuoHistory(await client.Read(roomId, ct: timeout.Token), Matches,
                before => client.Read(roomId, before, timeout.Token));
            var invite = page.Messages.SingleOrDefault(Matches);
            if (invite == null || page.Settings == null) return false;
            if (page.Messages.SkipWhile(m => m != invite).Skip(1).Any(m =>
                ((m.SenderId == self.Id && m.RecipientId == peer.Id) || (m.SenderId == peer.Id && m.RecipientId == self.Id)) &&
                DuoProtocol.TryRead(m, out var f) && f.Session == proposal.Session && f.Op == DuoOp.Stop)) return true;
            var run = new DuoRun(client, roomId, self, peer, page.Settings.Version, page.ChangesVersion, invite, proposal);
            using var lifetime = run.Cancel;
            using var transport = run.Transport;
            return await NotifyDuoStop(run);
        }
        catch { return false; }
    }

    private async Task SendDuoInvite(Person target, string goal, int budget, bool automatic, DuoFiles? files)
    {
        var run = await PrepareDuo(target, null, goal, budget, automatic);
        run.Files = files;
        StartDuo(run);
        LocalReports.Event("duo.invited");
    }

    private async Task DeclineDuoInvite(ChatMessage invite)
    {
        if (!OpenDuoInvitation(invite) ||
            members.FirstOrDefault(x => x.Id == invite.SenderId) is not Person sender) throw DuoRun.Changed();
        var run = await PrepareDuo(sender, invite, "");
        using var lifetime = run.Cancel;
        using var transport = run.Transport;
        await ReadDuo(run, joining: true);
        // Answering the same invitation from another window must be mutually
        // exclusive with joining it. An ordinary Stop has its own key later.
        var decline = new DuoFrame(DuoOp.Stop, run.Session, 0, "");
        try
        {
            var sent = await run.Client.SendDuo(run.RoomId, sender.Id, decline, run.Key(DuoOp.Accept), lifetime.Token);
            if (sent.SenderId != run.Self.Id) throw DuoRun.Changed();
        }
        catch (ChatError ex) when (ex.HttpStatus == 409)
        {
            throw new ChatError(L.Pick("На приглашение уже ответили в другом окне.",
                "Another window has already answered this invitation."));
        }
        catch (Exception ex) when (ex is not ChatError { HttpStatus: >= 400 and < 500 and not 408 })
        {
            // Do not repeat the answer or mistake an ordinary post-acceptance
            // Stop from another window for this decline.
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var page = await DuoHistory(await run.Client.Read(run.RoomId, ct: timeout.Token),
                    m => m == invite, before => run.Client.Read(run.RoomId, before, timeout.Token));
                if (run.SameHistory(page) && DuoDeclineConfirmed(page, invite)) return;
            }
            catch { /* An unknown outcome is not a confirmed decline. */ }
            throw new ChatError(L.Pick("Не удалось подтвердить отказ. Проверьте переписку перед повтором.",
                "Could not confirm your decline. Check your conversation before trying again."));
        }
    }

    private static bool DuoDeclineConfirmed(History page, ChatMessage invite)
    {
        if (!DuoRun.ReadInvitation(invite, out var invitation)) return false;
        foreach (var m in page.Messages.SkipWhile(m => m != invite).Skip(1))
        {
            if (m.SenderId == invite.RecipientId && m.RecipientId == invite.SenderId &&
                DuoProtocol.TryRead(m, out var answer) && answer.Session == invitation.Session)
                return answer.Op == DuoOp.Stop;
        }
        return false;
    }

    private async Task AcceptDuoInvite(ChatMessage invite, DuoFiles? files)
    {
        if (!OpenDuoInvitation(invite) ||
            members.FirstOrDefault(x => x.Id == invite.SenderId) is not Person sender) throw DuoRun.Changed();
        var run = await PrepareDuo(sender, invite, "");
        run.Files = files;
        var accept = new DuoFrame(DuoOp.Accept, run.Session, 0, Guid.NewGuid().ToString("N"));
        bool attempted = false;
        try
        {
            await ReadDuo(run, joining: true);
            attempted = true;
            var sent = await run.Client.SendDuo(run.RoomId, sender.Id, accept, run.Key(DuoOp.Accept), run.Cancel.Token);
            if (sent.SenderId != me?.Id || sent.Text != DuoProtocol.Encode(accept)) throw DuoRun.Changed();
            run.Chain.Add(sent);
            StartDuo(run);
        }
        catch (Exception ex)
        {
            run.Cancel.Dispose();
            if (attempted && ex is not ChatError { HttpStatus: 409 })
                await ResolveUnconfirmedJoin(run, accept);
            throw;
        }
        LocalReports.Event("duo.accepted");
    }

    private async Task ResolveUnconfirmedJoin(DuoRun run, DuoFrame accept)
    {
        // A lost receipt may hide a committed acceptance. Cancel only our own
        // nonce, never another window that won the same request key.
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            bool Matches(ChatMessage m) => m.SenderId == run.Self.Id && m.RecipientId == run.Peer.Id &&
                DuoProtocol.TryRead(m, out var actual) && actual == accept;
            var page = await DuoHistory(await run.Client.Read(run.RoomId, ct: timeout.Token), Matches,
                before => run.Client.Read(run.RoomId, before, timeout.Token));
            if (page.Messages.Any(Matches))
            {
                if (await NotifyDuoStop(run)) return;
            }
        }
        catch { /* Delivery could not be established. Never repeat acceptance. */ }
        throw new ChatError(L.Pick("Не удалось подтвердить подключение. Проверьте историю сеанса перед новой попыткой.",
            "Could not confirm the connection. Check the session history before trying again."));
    }

    private void StartDuo(DuoRun run)
    {
        if (duo != null || run.Client != account || run.Self != me || current?.Id != run.RoomId ||
            closed || run.Cancel.IsCancellationRequested) throw DuoRun.Changed();
        duo = run;
        UpdateDuoStrip();
        _ = RunDuo(run);
    }

    // Serialize local receipts with the observation of the ordered server history.
    private async Task ReadDuo(DuoRun run, bool joining = false)
    {
        await run.Transport.WaitAsync(run.Cancel.Token);
        try { await ReadDuoCore(run, joining); }
        finally { run.Transport.Release(); }
    }

    private static async Task<History> DuoHistory(History page, Func<ChatMessage, bool> found, Func<string, Task<History>> readOlder)
    {
        var history = page;
        for (int i = 1; i < DuoHistoryPages && history.More && history.Messages.Length != 0 &&
            !history.Messages.Any(found); i++)
        {
            var older = await readOlder(history.Messages[0].Id);
            if (older.ChangesVersion != page.ChangesVersion || older.Messages.Length == 0) throw DuoRun.Changed();
            history = page with { Messages = [.. older.Messages, .. history.Messages], More = older.More };
        }
        return history;
    }

    private async Task ReadDuoCore(DuoRun run, bool joining = false)
    {
        var token = run.Cancel.Token;
        void RequireCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (closed || run.Client != account || current?.Id != run.RoomId || run.Self != me ||
                !members.Contains(run.Peer) || roomSettings?.Version != run.Version ||
                roomSettings.Permissions is not { Ai: true, Direct: true } ||
                (joining ? AgentTaskBusy || agentTrust != null : duo != run)) throw DuoRun.Changed();
        }
        RequireCurrent();
        var receiptVersion = taskReceiptVersion;
        async Task<History> ReadPage(string? before = null)
        {
            // A short outage can be retried on a read, never by repeating a model call.
            try { return await run.Client.Read(run.RoomId, before, token, polling: true); }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is System.Net.Http.HttpRequestException or ChatError { Transient: true } or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                RequireCurrent();
                return await run.Client.Read(run.RoomId, before, token, polling: true);
            }
        }
        var page = await ReadPage();
        RequireCurrent();
        // A 16-step project plus concurrent approvals can cross the 50-message
        // boundary. Never send surrounding chat to Codex or replace the visible
        // feed with the older pagination window.
        var history = await DuoHistory(page, m => m.Id == run.Chain[0].Id, async before =>
        {
            var older = await ReadPage(before);
            RequireCurrent();
            DuoRun.RequireAccess(older, run.Self, run.Peer, run.Version);
            return older;
        });
        RequireCurrent();
        run.Observe(history);
        // Keep the ordinary chat up to date from this same read. A modal or
        // foreground operation owns the view until the next session check.
        if (!joining && !working && !Shade.IsVisible && activePoll == null && !TutorialOpen)
            ApplyChatPage(page, receiptVersion);
    }

#if SHARED_GPT_SMOKE
    private Func<DuoFiles?>? duoTestPick;
    private Func<DuoFiles, DuoSuggestions, Func<Task>, CancellationToken, Task<string?>>? duoTestReview;
    private Func<string, CancellationToken, Task<string>>? duoTestModel;
    private static readonly TimeSpan DuoInterval = TimeSpan.FromMilliseconds(70);
#else
    private static readonly TimeSpan DuoInterval = TimeSpan.FromSeconds(3);
#endif

    // The local review dialog runs a nested WPF message loop. While it is open
    // we must still observe cancellation, revoked permissions and stale tasks.
    private async Task<string> ReviewLocalStep(DuoRun run, DuoFiles files, string output)
    {
        bool again = run.Answers.Count + 3 <= run.Steps;
        var reply = DuoSuggestions.Parse(files, output, again);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(run.Cancel.Token);
        var token = lifetime.Token;
        int expected = run.Answers.Count;
        async Task Verify()
        {
            token.ThrowIfCancellationRequested();
            await ReadDuo(run);
            token.ThrowIfCancellationRequested();
            if (duo != run || !run.MyTurn || expected != run.Answers.Count || run.Files != files)
                throw DuoRun.Changed();
            await Task.Run(files.Verify, token);
            token.ThrowIfCancellationRequested();
            if (duo != run || !run.MyTurn || expected != run.Answers.Count || run.Files != files)
                throw DuoRun.Changed();
        }
        await Verify();
        async Task Watch()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(DuoInterval, token);
                    await Verify();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch
            {
                lifetime.Cancel();
                throw;
            }
        }
        var watcher = Watch();
        string? text;
        try
        {
#if SHARED_GPT_SMOKE
            text = await (duoTestReview ?? throw new InvalidOperationException("No local review stub"))
                (files, reply, Verify, token);
#else
            text = ReviewFolderReply(files, reply, AgentName(run.Peer), Verify, token);
#endif
        }
        finally
        {
            lifetime.Cancel();
            await watcher;
        }
        run.Cancel.Token.ThrowIfCancellationRequested();
        if (text == null) throw new ChatError(L.Pick("Проверка отменена. Ответ не отправлен.",
            "Review cancelled. Reply not sent."));
        if (!DuoSuggestions.IsAnswer(files, text)) throw DuoRun.Changed();
        files.Verify();
        run.LastSearch = reply.Search is { } query && again ?
            System.Text.Json.JsonSerializer.Serialize(new { query, result = DuoTools.Search(files, query) }) : null;
        return text;
    }

    private async Task<string> AskDuo(DuoRun run)
    {
        if (run.Requests >= run.Budget || !run.MyTurn) throw DuoRun.Changed();
        string prompt = DuoProtocol.Prompt(run.Goal, run.Answers, run.Budget, run.Instructions);
        if (run.Files is { } local)
        {
            local.Verify();
            var info = DuoMachineUi.ForModel(local);
            string? tools = info == null && run.LastSearch == null ? null :
                System.Text.Json.JsonSerializer.Serialize(new { ownerReport = info, lastSearch = run.LastSearch });
            prompt = DuoSuggestions.Prompt(local, prompt, tools);
        }
        run.Requests++;
        UpdateDuoStrip();
        using var step = CancellationTokenSource.CreateLinkedTokenSource(run.Cancel.Token);
#if SHARED_GPT_SMOKE
        var model = (duoTestModel ?? throw new InvalidOperationException("No local model stub"))(prompt, step.Token);
#else
        var model = AgentExecution.Analyze(preferences.Copy(), prompt, step.Token);
#endif
        try
        {
            // The partner can stop us even while the CLI is still working.
            while (!model.IsCompleted)
            {
                var delay = Task.Delay(DuoInterval, step.Token);
                if (await Task.WhenAny(model, delay) == model) break;
                await delay;
                await ReadDuo(run);
            }
            string answer = (await model).Trim().Replace("\r\n", "\n").Replace("\t", "    ");
            if (run.Files is { } source) answer = await ReviewLocalStep(run, source, answer);
            if (answer.Length > DuoProtocol.AnswerLimit)
                throw new ChatError(L.Pick($"Ответ Codex длиннее {DuoProtocol.AnswerLimit} знаков. Отправка остановлена. Попробуйте разделить задачу.",
                    $"The Codex reply exceeded {DuoProtocol.AnswerLimit} characters. Sending stopped. Try splitting the task."));
            return answer;
        }
        finally
        {
            if (!model.IsCompleted)
            {
                step.Cancel();
                try { await model; } catch { /* Preserve the original cancellation or validation error. */ }
            }
        }
    }

    private async Task RunDuo(DuoRun run)
    {
        var token = run.Cancel.Token;
        string result = L.Pick("Сеанс завершён. Итог находится в личном сообщении.", "Done. The final answer is in your private messages.");
        bool notifyPeer = false;
        try
        {
            await Task.Yield();
            while (true)
            {
                await ReadDuo(run);
                if (run.Done) break;
                UpdateDuoStrip();
                if (!run.MyTurn) { await Task.Delay(DuoInterval, token); continue; }
                int used = run.Instructions.Count;
                var answer = await AskDuo(run);
                await run.Transport.WaitAsync(token);
                try
                {
                    await ReadDuoCore(run);
                    if (!run.MyTurn) throw DuoRun.Changed();
                    run.Files?.Verify();
                    var frame = new DuoFrame(DuoOp.Turn, run.Session, run.Answers.Count + 1, answer, run.Budget, used);
                    var sent = await run.Client.SendDuo(run.RoomId, run.Peer.Id, frame, run.Key(DuoOp.Turn, frame.Step), token);
                    token.ThrowIfCancellationRequested();
                    if (duo != run || sent.SenderId != run.Self.Id) throw DuoRun.Changed();
                    run.Chain.Add(sent);
                    run.Answers.Add(answer);
                    LocalReports.Event("duo.turn");
                }
                finally { run.Transport.Release(); }
            }
            if (DuoProtocol.TryRead(run.Chain[^1], out var final) && final.Notes < run.Instructions.Count)
                result = L.Pick("Итог готов. Последние уточнения поступили после начала итогового запроса.",
                    "Done. Late clarifications arrived after the final request started.");
            LocalReports.Event("duo.complete");
        }
        catch (Exception ex)
        {
            notifyPeer = !run.PeerStopped;
            LocalReports.Event(run.PeerStopped || token.IsCancellationRequested ? "duo.cancelled" : "duo.failed");
            result = run.PeerStopped && !run.Accepted && run.Initiator
                ? L.Pick("Собеседник отклонил приглашение.", "Your partner declined the invitation.")
                : run.PeerStopped ? L.Pick("Собеседник остановил сеанс.", "Your partner stopped the session.")
                : token.IsCancellationRequested ? L.Pick("Совместная работа остановлена.", "Session stopped.")
                : ex is ChatError error ? error.Message
                : L.Pick("Связь прервалась. Сеанс остановлен. Проверьте последние сообщения.",
                    "Connection lost. Session stopped. Check the last messages.");
        }
        finally
        {
            if (duo == run)
            {
                run.Files = null;
                run.LastSearch = null;
                duo = null;
                if (notifyPeer && !closed && account == run.Client) _ = NotifyDuoStop(run);
                if (!closed && account == run.Client && current?.Id == run.RoomId)
                {
                    UpdateDuoStrip();
                    ShowNotice(result);
                    _ = Poll();
                }
            }
            run.Cancel.Dispose();
        }
    }

    private async Task<bool> NotifyDuoStop(DuoRun run)
    {
        // A stop is best effort. Never resume if the notification fails.
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var sent = await run.Client.SendDuo(run.RoomId, run.Peer.Id, new(DuoOp.Stop, run.Session, 0, ""),
                run.Key(DuoOp.Stop), timeout.Token);
            if (sent.SenderId != run.Self.Id) throw DuoRun.Changed();
            return true;
        }
        catch
        {
            if (!closed && account == run.Client && current?.Id == run.RoomId && duo == null)
                ShowNotice(L.Pick("Сеанс остановлен на этом ПК. Доставку сигнала остановки подтвердить не удалось.",
                    "Stopped on this PC. Could not confirm delivery of the stop message."));
            return false;
        }
    }

    private void LeaveDuo()
    {
        if (duo is not { } run) return;
        duo = null;
        run.Cancel.Cancel();
        if (!closed) UpdateDuoStrip();
        _ = NotifyDuoStop(run);
    }
}
