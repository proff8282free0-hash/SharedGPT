#if SHARED_GPT_SMOKE
using System.IO;
using System.Windows;

namespace SharedChat;

public partial class MainWindow
{
    private static void CheckTransferResponses(LocalFile file)
    {
        static void Reject(Action check)
        {
            try { check(); }
            catch (ChatError error) when (!error.Transient) { return; }
            throw new Exception("Invalid transfer response accepted");
        }
        var outgoing = new Outgoing("room", "peer", "caption", file, Guid.NewGuid());
        var attachment = new Attachment(Guid.NewGuid().ToString(), file.Name, file.Size);
        var sent = new ChatMessage("id", "owner", "peer", outgoing.Text, 1, attachment, "chat");
        ChatService.RequireTransferReceipt(sent, outgoing, false, "owner");
        ChatService.RequireTransferReceipt(sent with { Source = "ai", File = null }, outgoing with { File = null }, true, null);
        foreach (var invalid in new ChatMessage?[]
        {
            null, sent with { Id = "" }, sent with { SenderId = "other" }, sent with { RecipientId = null },
            sent with { Source = "ai" }, sent with { Text = "" }, sent with { File = null },
            sent with { File = attachment with { Name = "wrong" } }, sent with { File = attachment with { Size = file.Size + 1 } },
            sent with { File = attachment with { Id = "" } }
        }) Reject(() => ChatService.RequireTransferReceipt(invalid, outgoing, false, "owner"));
        Reject(() => ChatService.RequireTransferReceipt(sent, outgoing, false, "owner", attachment.Id));
        Reject(() => ChatService.RequireTransferReceipt(sent, outgoing with { File = null }, false, "owner"));
        var downloaded = new FileData(file.Name, "sample"u8.ToArray());
        ChatService.RequireLegacyFile(attachment, downloaded);
        Reject(() => ChatService.RequireLegacyFile(attachment, downloaded with { Name = "other" }));
        Reject(() => ChatService.RequireLegacyFile(attachment, downloaded with { Data = [] }));
        Reject(() => ChatService.RequireLegacyFile(attachment, null));
        Console.WriteLine("OK upload receipts, Classic source, recipient, forwarded ID, download name and size");
    }

    private async Task CheckFileDrop(string recipientId, Action<string> snapshot)
    {
        const DragDropEffects copy = DragDropEffects.Copy;
        var room = current ?? throw new Exception("drop test requires a room");
        var settings = roomSettings ?? throw new Exception("drop test requires room permissions");
        var recipient = members.Single(m => m.Id == recipientId);
        var originalRecipient = selected;
        string originalText = Draft.Text;
        int originalCount = messages.Count;
        if (attachment != null || retry != null) throw new Exception("drop test needs a fresh draft");
        string folder = Path.Combine(AppContext.BaseDirectory, $"file-drop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "Отчёт.txt");
        string empty = Path.Combine(folder, "empty.txt");
        string caption = L.Pick("Мой отчёт", "My report");
        static DataObject Files(params string[] paths) => new(DataFormats.FileDrop, paths, false);
        var data = Files(file);
        data.SetData(DataFormats.UnicodeText, "do not insert this text", false);
        void ExpectBlocked(DataObject source, string reason, DragDropEffects effects = copy)
        {
            if (PreviewFileDrop(source, effects) != DragDropEffects.None ||
                string.IsNullOrEmpty(DropDetails.Text) || TakeFileDrop(source, effects) != null)
                throw new Exception("drop accepted " + reason);
            HideNotice(null, EventArgs.Empty);
        }
        void StartDrag()
        {
            if (PreviewFileDrop(data, copy) != copy || DropHint.Visibility != Visibility.Visible)
                throw new Exception("drag unavailable " + DropDetails.Text);
        }
        FileDrag Release(DataObject source)
        {
            if (PreviewFileDrop(source, copy) != copy) throw new Exception("drag " + DropDetails.Text);
            return TakeFileDrop(source, copy) ?? throw new Exception("drop unexpectedly rejected");
        }
        try
        {
            File.WriteAllText(file, "sample");
            File.WriteAllBytes(empty, []);
            selected = recipient;
            DisplayRecipient();
            Draft.Text = caption;
            if (!Conversation.AllowDrop || !Draft.AllowDrop || !Feed.AllowDrop || !AttachmentButton.AllowDrop ||
                DropHint.IsHitTestVisible || !IsFileDrag(data) ||
                IsFileDrag(new DataObject(DataFormats.UnicodeText, "text", false)))
                throw new Exception("file drop routing");
            StartDrag();
            if (!DropDetails.Text.Contains(L.Pick("черновик", "draft")) ||
                !DropDetails.Text.Contains(Short(Display(recipient), 36)))
                throw new Exception("drop recipient/preview");
            snapshot(L.English ? "file-drop-en" : "file-drop");
            await AttachDroppedFile(Release(data));
            if (attachment?.FullPath != file || retry != null || selected != recipient || Draft.Text != caption ||
                RemoveFile.Visibility != Visibility.Visible || DropHint.Visibility != Visibility.Collapsed)
                throw new Exception("drop must preserve the draft and recipient");
            snapshot(L.English ? "file-drop-draft-en" : "file-drop-draft");
            CheckTransferResponses(attachment!);
            ExpectBlocked(Files(empty), "replacement");
            if (attachment?.FullPath != file) throw new Exception("drop replaced attachment");
            Detach(this, new RoutedEventArgs());
            retry = new Outgoing(room.Id, recipient.Id, caption, null, Guid.NewGuid());
            ExpectBlocked(data, "unconfirmed send");
            var pending = retry;
            Draft.Text = " " + caption + " ";
            ExpectBlocked(data, "unchanged send with surrounding whitespace");
            Draft.Text = caption + " 2";
            await AttachDroppedFile(Release(data));
            if (attachment?.FullPath != file || pending == null || retry != pending || Draft.Text != caption + " 2")
                throw new Exception("edited draft blocked or pending request lost");
            Detach(this, new RoutedEventArgs());
            retry = pending;
            Draft.Text = caption;
            selected = null;
            RequireAttachmentDraft(Draft.Text);
            selected = recipient;
            if (retry != pending) throw new Exception("recipient change lost pending request");
            retry = null;
            Draft.Text = ComputerHelp.Marker + Environment.NewLine + "Test";
            ExpectBlocked(data, "help request with file");
            Draft.Text = caption;

            ExpectBlocked(Files(file, empty), "multiple files");
            ExpectBlocked(Files("relative.txt"), "relative path");
            ExpectBlocked(data, "move only", DragDropEffects.Move);
            foreach (var invalid in new[] { folder, empty })
            {
                await AttachDroppedFile(Release(Files(invalid)));
                if (attachment != null) throw new Exception("drop accepted empty file or folder");
                HideNotice(null, EventArgs.Empty);
            }
            ChatService.CheckSize(ChatService.MaxFileSize);
            try { ChatService.CheckSize(ChatService.MaxFileSize + 1); throw new Exception("drop size limit"); }
            catch (ChatError) { }

            StartDrag();
            roomSettings = settings with { Permissions = settings.Permissions with { Files = false } };
            ExpectBlocked(data, "disabled files");
            roomSettings = settings;
            Dialog("test", "test");
            ExpectBlocked(data, "dialog");
            Dismiss();
            ShowTutorial();
            ExpectBlocked(data, "tutorial");
            CloseTutorial();
            StartDrag();
            selected = null;
            if (TakeFileDrop(data, copy) != null) throw new Exception("drop followed changed recipient");
            selected = recipient;
            StartDrag();
            current = room with { Id = Guid.NewGuid().ToString("N") };
            if (TakeFileDrop(data, copy) != null) throw new Exception("drop followed changed room");
            current = room;
            StartDrag();
            if (TakeFileDrop(Files(empty), copy) != null) throw new Exception("drop accepted changed path");
            var released = Release(data);
            selected = null;
            await AttachDroppedFile(released);
            if (messages.Count != originalCount || attachment != null || retry != null || Draft.Text != caption)
                throw new Exception("drop sent a message or modified a changed draft");
            Console.WriteLine("OK file drop draft, text, recipient, effects, size, folders, permissions, overlays, retry and room change");
        }
        finally
        {
            ClearFileDrag();
            if (TutorialOpen) CloseTutorial();
            if (Shade.Visibility == Visibility.Visible) Dismiss();
            current = room;
            roomSettings = settings;
            selected = originalRecipient;
            Draft.Text = originalText;
            attachment = null;
            retry = null;
            DisplayFile();
            DisplayRecipient();
            HideNotice(null, EventArgs.Empty);
            File.Delete(file);
            File.Delete(empty);
            Directory.Delete(folder);
        }
    }
}
#endif
