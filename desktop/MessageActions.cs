using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SharedChat;

internal static class MessageActions
{
    internal const int Limit = 12_000;

    internal static bool Own(ChatMessage message, string actor) =>
        !string.IsNullOrEmpty(actor) && message.SenderId == actor && !string.IsNullOrEmpty(message.Id);

    // Keep requests immutable even when their marker is embedded, malformed or mixed case.
    internal static bool Protected(string text) => text.Contains("[SharedGPT:", StringComparison.OrdinalIgnoreCase);

    internal static void Validate(ChatMessage message, string text)
    {
        if (Protected(message.Text) || Protected(text))
            throw new ChatError(L.Service("Нельзя редактировать задания или превращать в них сообщения."));
        if (text.Length > Limit) throw new ChatError(L.Service("Допускается до 12 000 символов."));
        if (message.File == null && string.IsNullOrWhiteSpace(text))
            throw new ChatError(L.Pick("Введите текст или удалите сообщение.", "Enter text or delete the message."));
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsSurrogatePair(text, i)) { i++; continue; }
            if (text[i] == '\0' || char.IsSurrogate(text[i]))
                throw new ChatError(L.Pick("Уберите недопустимый символ.", "Remove the invalid character."));
        }
    }

    internal static ChatError Changed() => new(L.Service("Сообщение изменилось. Обновите переписку."));

    internal static bool Confirmed(ChatMessage original, string text, ChatMessage? updated) =>
        updated is { EditedAt: > 0 } && updated == original with
        {
            Revision = original.Revision + 1, EditedAt = updated.EditedAt, Text = text
        };
}

internal sealed partial class ChatService
{
    internal async Task<ChatMessage> EditMessage(string roomId, ChatMessage original, string text)
    {
        MessageActions.Validate(original, text);
        var result = await Request<SendResponse>(new
        {
            action = "edit", roomId, messageId = original.Id, expectedRevision = original.Revision, text
        }, DeviceToken, messageAction: true);
        if (!MessageActions.Confirmed(original, text, result.Message)) throw MessageActions.Changed();
        return result.Message;
    }

    internal async Task DeleteMessage(string roomId, ChatMessage original)
    {
        var result = await Request<DeletionResult>(new
        {
            action = "delete", roomId, messageId = original.Id, expectedRevision = original.Revision
        }, DeviceToken, messageAction: true);
        if (!result.Ok) throw new ChatError(L.Pick("Сервер не подтвердил удаление.", "The server did not confirm deletion."));
    }
}

#if SHARED_GPT_SMOKE
internal static class MessageActionChecks
{
    internal static void Run()
    {
        static void Denied(ChatMessage message, string text)
        {
            try { MessageActions.Validate(message, text); }
            catch (ChatError) { return; }
            throw new Exception("Invalid message edit accepted");
        }
        var plain = new ChatMessage("id", "author", "reader", "Before", 10, null, "chat");
        if (!MessageActions.Own(plain, "author") || MessageActions.Own(plain, "reader"))
            throw new Exception("Message ownership");
        var caption = plain with { File = new("file", "test.txt", 3), Source = "ai" };
        MessageActions.Validate(plain, "Две строки\nTest 👋");
        MessageActions.Validate(plain, new string('a', MessageActions.Limit));
        MessageActions.Validate(caption, "");
        foreach (var invalid in new[] { "", " \r\n\t", "\0", "a\uD800", "\uDC00", new string('a', MessageActions.Limit + 1) })
            Denied(plain, invalid);
        foreach (var marker in new[] { "[SharedGPT:Help]", "[SharedGPT:Codex]", "prefix [sHAREDgPt:Classic]" })
        {
            Denied(plain with { Text = marker }, "edited");
            Denied(caption, marker);
        }
        var saved = caption with { Text = "After", Revision = 1, EditedAt = 12 };
        if (!MessageActions.Confirmed(caption, "After", saved))
            throw new Exception("Valid message update rejected");
        foreach (var wrong in new[] { saved with { Revision = 0 }, saved with { EditedAt = null },
            saved with { SenderId = "other" }, saved with { RecipientId = null }, saved with { Id = "other" },
            saved with { File = null }, saved with { Text = "replaced" }, saved with { Source = "chat" } })
            if (MessageActions.Confirmed(caption, "After", wrong)) throw new Exception("Message identity mismatch");
    }
}
#endif

public partial class MainWindow
{
    private long changesVersion;

    private void AddMessageActions(DockPanel header, ChatMessage message)
    {
        if (current != null && account != null && MessageActions.Own(message, me.Id))
        {
            var menu = new ContextMenu { Placement = PlacementMode.Bottom };
            if (!MessageActions.Protected(message.Text))
            {
                var edit = new MenuItem { Header = message.File == null
                    ? L.Pick("Изменить", "Edit") : L.Pick("Изменить подпись", "Edit caption") };
                edit.Click += (_, _) => OpenMessageAction(message, delete: false);
                menu.Items.Add(edit);
            }
            var delete = new MenuItem { Header = L.Pick("Удалить…", "Delete…") };
            delete.Click += (_, _) => OpenMessageAction(message, delete: true);
            menu.Items.Add(delete);
            string label = L.Pick("Действия с сообщением", "Message actions");
            var more = new Button
            {
                Style = Look("Bare"), Content = "…", FontSize = 17, MinHeight = 24, MinWidth = 28,
                Padding = new Thickness(4, 0, 4, 2), Margin = new Thickness(5, -2, -6, -2),
                ToolTip = label, ContextMenu = menu
            };
            AutomationProperties.SetName(more, label);
            more.Click += (_, _) =>
            {
                menu.PlacementTarget = more;
                menu.IsOpen = true;
            };
            DockPanel.SetDock(more, Dock.Right);
            header.Children.Add(more);
        }
        if (message.EditedAt is > 0)
        {
            var mark = new TextBlock
            {
                Text = L.Pick("изменено", "edited"), Style = Look("Small"), FontSize = 12,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(mark, Dock.Right);
            header.Children.Add(mark);
        }
    }

    // The composer and recipient picker belong to the next message. Use a separate editor.
    private TextBox? OpenMessageAction(ChatMessage message, bool delete)
    {
        if (working || closed || transfer != null || Shade.Visibility == Visibility.Visible ||
            TutorialOpen || account == null || current == null || !MessageActions.Own(message, me.Id) ||
            (!delete && MessageActions.Protected(message.Text))) return null;
        if (!messages.Contains(message)) { ShowNotice(MessageActions.Changed().Message); return null; }
        var client = account;
        var room = current;
        bool StillCurrent() => !closed && account == client && current?.Id == room.Id &&
            MessageActions.Own(message, me.Id) && messages.Contains(message);
        var target = room.IsVault ? L.Pick("Файлы для ИИ", "AI Files")
            : room.Name + "  ·  " + (message.RecipientId == null ? L.Pick("Всем в чате", "Everyone")
                : L.Pick("Лично · ", "Private · ") + PersonName(message.RecipientId));
        if (message.File != null) target += "\n" + message.File.Name;

        async Task Commit(string text = "")
        {
            if (!StillCurrent()) { Dismiss(); throw MessageActions.Changed(); }
            long version = changesVersion;
            ChatMessage? updated = null;
            try
            {
                if (delete) await client.DeleteMessage(room.Id, message);
                else
                {
                    if (text == message.Text) { Dismiss(); return; }
                    RequireRoomPermission(message.RecipientId != null, message.File != null, text);
                    updated = await client.EditMessage(room.Id, message, text);
                }
            }
            catch (ChatError ex) when (ex.RoomUnavailable && StillCurrent())
            {
                Dismiss();
                await HandleRoomRemoval();
                throw;
            }
            if (!StillCurrent()) return;
            var index = messages.IndexOf(message);
            bool atEnd = NearEnd;
            if (updated != null) messages[index] = updated;
            else messages.RemoveAt(index);
            // Each confirmed mutation contributes one to this viewer's history version.
            // Leave any concurrent remote changes for Refresh to reconcile.
            if (version == changesVersion) changesVersion++;
            Dismiss();
            RenderFeed(atEnd);
            ShowNotice(delete ? L.Pick("Сообщение удалено.", "Message deleted.")
                : L.Pick("Изменения сохранены.", "Changes saved."));
        }

        if (delete)
        {
            var warning = L.Pick("Сообщение исчезнет из переписки у всех, кто его видел. Отменить удаление нельзя.",
                "The message will disappear for everyone who could see it. This cannot be undone.");
            if (message.File != null) warning += L.Pick(" Сохранённые и пересланные копии файла останутся.",
                " Saved and forwarded copies of the file will remain.");
            if (MessageActions.Protected(message.Text)) warning += L.Pick(" Уже начатое задание может продолжиться.",
                " A task that has already started may continue.");
            Dialog(L.Pick("Удалить сообщение?", "Delete message?"), warning, L.Pick("Удалить", "Delete"), () => Commit());
            People.Children.Add(new TextBlock { Text = target, Style = Look("Small") });
            if (message.Text.Length > 0)
                People.Children.Add(new TextBlock { Text = Short(message.Text, 240), Margin = new Thickness(0, 7, 0, 0) });
            PeopleScroll.Visibility = Visibility.Visible;
            PeopleScroll.ScrollToTop();
            Alternate.Focus();
            return null;
        }

        var title = message.File == null ? L.Pick("Изменить сообщение", "Edit message")
            : L.Pick("Изменить подпись", "Edit caption");
        var editor = new TextBox
        {
            Text = message.Text, AcceptsReturn = true, MinHeight = 90, MaxHeight = 166,
            MaxLength = MessageActions.Limit, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        editor.PreviewKeyDown += (_, e) =>
        {
            if (preferences.Shortcuts[ChatAction.NewLine] != KeyChord.Read(e)) return;
            e.Handled = true;
            if (!e.IsRepeat) InsertLine(editor);
        };
        AutomationProperties.SetName(editor, title);
        Dialog(title, target, L.Pick("Сохранить", "Save"), () => Commit(editor.Text));
        People.Children.Add(new Border { Style = Look("Round"), Child = editor });
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        editor.Focus();
        editor.CaretIndex = editor.Text.Length;
        editor.ScrollToEnd();
        return editor;
    }

#if SHARED_GPT_SMOKE
    // Called after the private voice delivery in the isolated loopback smoke project.
    private async Task CheckMessageActions(ChatService recipient, ChatService observer, string recipientId)
    {
        var client = account!;
        string roomId = current!.Id;
        var sent = await client.Send(new SendRequest(roomId, recipientId, "Before",
            new FileData("test.txt", [65, 66, 67]), Guid.NewGuid()));
        await Refresh();
        long version = changesVersion;
        var previous = selected;
        var draft = Draft.Text;
        var savedFile = attachment;
        var retained = LocalFile.Voice(VoiceWave.Create(8_000));
        try
        {
            // Deliberately target the whole chat in the unsent draft, unlike the private message.
            selected = null;
            Draft.Text = "Unsent draft";
            attachment = retained;
            DisplayRecipient();
            DisplayFile();
            var otherHeader = new DockPanel();
            AddMessageActions(otherHeader, sent with { SenderId = recipientId });
            if (otherHeader.Children.OfType<Button>().Any()) throw new Exception("Non-author actions exposed");
            var taskHeader = new DockPanel();
            AddMessageActions(taskHeader, sent with { Text = "[SharedGPT:Help]\nTest" });
            if (taskHeader.Children.OfType<Button>().Single().ContextMenu.Items.Count != 1)
                throw new Exception("Help request has an editor");

            var editor = OpenMessageAction(sent, delete: false) ?? throw new Exception("No message editor");
            if (editor.Text != "Before" || !editor.AcceptsReturn) throw new Exception("Missing original caption");
            editor.Text = "После 👋";
            await Run(confirmAction!);
            var updated = (await recipient.Read(roomId)).Messages.Single(m => m.Id == sent.Id);
            if (!MessageActions.Confirmed(sent, editor.Text, updated) || !messages.Contains(updated) ||
                changesVersion != version + 1 || Shade.Visibility == Visibility.Visible ||
                !(await recipient.Download(sent.File!.Id)).Data.AsSpan().SequenceEqual(new byte[] { 65, 66, 67 }) ||
                (await observer.Read(roomId)).Messages.Any(m => m.Id == sent.Id))
                throw new Exception("Message edit lost privacy, caption, file or revision");
            try { await client.DeleteMessage(roomId, sent); throw new Exception("Stale revision accepted"); }
            catch (ChatError ex) when (ex.Message == MessageActions.Changed().Message) { }
            try { await recipient.DeleteMessage(roomId, updated); throw new Exception("Recipient deleted message"); }
            catch (ChatError) { }

            OpenMessageAction(updated, delete: true);
            if (Shade.Visibility != Visibility.Visible || confirmAction == null)
                throw new Exception("Missing delete confirmation");
            Dismiss();
            if (!(await recipient.Read(roomId)).Messages.Contains(updated))
                throw new Exception("Canceled delete changed the conversation");
            OpenMessageAction(updated, delete: true);
            await Run(confirmAction!);
            if (changesVersion != version + 2 || messages.Contains(updated) ||
                (await recipient.Read(roomId)).Messages.Any(m => m.Id == sent.Id) ||
                selected != null || Draft.Text != "Unsent draft" || attachment != retained)
                throw new Exception("Delete failed or modified the composer");
            try { await recipient.Download(sent.File.Id); throw new Exception("Deleted attachment is still available"); }
            catch (ChatError) { }
            Console.WriteLine("OK own message edit, file integrity, private audience, conflict, cancel, delete and retained draft");
        }
        finally
        {
            if (Shade.Visibility == Visibility.Visible) Dismiss();
            Draft.Text = draft;
            selected = previous;
            attachment = savedFile;
            DisplayRecipient();
            DisplayFile();
            HideNotice(null, EventArgs.Empty);
        }
    }
#endif
}
