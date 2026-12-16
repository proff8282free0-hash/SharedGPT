using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace SharedChat;

public partial class MainWindow
{
    // One drag crosses many child elements. Its original account, room and recipient
    // must survive these transitions, but never follow a selection change.
    private sealed record FileDrag(ChatService? Client, string? RoomId, string? RecipientId, string Path);
    private FileDrag? fileDrag;
    private string? fileDragError;
    private long fileDragStep;

    private static string DropChanged => L.Pick("Беседа или адресат изменились. Перетащите файл заново.",
        "The chat or recipient changed. Drag the file again.");
    private static string DropUnavailable => L.Pick("Завершите текущее действие и перетащите файл заново.",
        "Finish the current action and drag the file again.");
    private static string DropUnreadable => L.Pick("Перетащите один доступный файл из Проводника.",
        "Drag one available file from File Explorer.");

    private static bool IsFileDrag(IDataObject data)
    {
        try { return data.GetDataPresent(DataFormats.FileDrop, false); }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    private static string DropPath(IDataObject data)
    {
        try
        {
            if (!data.TryGetData<string[]>(DataFormats.FileDrop, false, out var paths) || paths is not { Length: > 0 })
                throw new ChatError(DropUnreadable);
            if (paths.Length != 1)
                throw new ChatError(L.Pick("В одном сообщении можно прикрепить один файл. Перетащите их по очереди.",
                    "Each message can have one attachment. Drag the files one at a time."));
            if (string.IsNullOrWhiteSpace(paths[0]) || !Path.IsPathFullyQualified(paths[0]))
                throw new ChatError(DropUnreadable);
            return paths[0];
        }
        catch (ChatError) { throw; }
        catch (Exception) { throw new ChatError(DropUnreadable); }
    }

    private void CheckDropTarget(FileDrag drag, bool checkingFile = false)
    {
        if (closed || transfer != null || TutorialOpen || Shade.Visibility == Visibility.Visible ||
            TransferPane.Visibility == Visibility.Visible || Shell.Visibility != Visibility.Visible ||
            Conversation.Visibility != Visibility.Visible || !IsEnabled ||
            !checkingFile && (working || !Conversation.IsEnabled))
            throw new ChatError(DropUnavailable);
        if (current == null || account == null || drag.Client != account || drag.RoomId != current.Id ||
            drag.RecipientId != selected?.Id ||
            selected != null && (current.IsVault || selected.Id == me.Id || !members.Any(m => m.Id == selected.Id)))
            throw new ChatError(DropChanged);
        if (attachment != null) throw ExistingAttachment();
        if (retry != null)
            throw new ChatError(L.Pick("Предыдущая отправка не подтверждена. Сначала проверьте историю беседы.",
                "The last send was not confirmed. Check the chat history first."));
        if (ComputerHelp.HasMarker(Draft.Text)) throw ComputerHelp.TextOnly();
        RequireRoomPermission(selected != null, true, Draft.Text);
    }

    private void PreviewChatFile(object sender, DragEventArgs e)
    {
        // Tunnel before a TextBox can insert a local path. Leave ordinary text drags alone.
        if (!IsFileDrag(e.Data)) return;
        e.Handled = true;
        e.Effects = PreviewFileDrop(e.Data, e.AllowedEffects);
    }

    private DragDropEffects PreviewFileDrop(IDataObject data, DragDropEffects allowed)
    {
        fileDragStep++;
        try
        {
            if (fileDragError == null)
            {
                fileDrag ??= new FileDrag(account, current?.Id, selected?.Id, DropPath(data));
                CheckDropTarget(fileDrag);
            }
        }
        catch (ChatError error) { fileDragError = error.Message; }

        string? reason = fileDragError;
        if (!allowed.HasFlag(DragDropEffects.Copy)) reason ??= DropUnreadable;
        string to = current?.IsVault == true ? L.Pick("Файлы для ИИ", "AI Files")
            : selected == null ? L.Pick("Всем в чате", "Everyone in this chat")
            : L.Pick("Лично · ", "Private · ") + Short(Display(selected), 36);
        DropGlyph.Text = reason == null ? "\uE898" : "\uE711";
        DropTitle.Text = reason == null ? L.Pick("Отпустите файл, чтобы прикрепить", "Drop a file to attach it")
            : L.Pick("Не удаётся прикрепить файл", "Can’t attach the file");
        DropDetails.Text = reason ?? to + L.Pick("\nОдин файл до 4 ГиБ. Он останется в черновике.",
            "\nOne file up to 4 GiB. It stays in your draft.");
        AutomationProperties.SetName(DropHint, DropTitle.Text + ". " + DropDetails.Text);
        DropHint.Visibility = Vis(Conversation.IsEnabled && !TutorialOpen && Shade.Visibility != Visibility.Visible);
        return reason == null ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void FileDropAvailability(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && (fileDrag != null || fileDragError != null))
        {
            fileDragError = DropUnavailable;
            DropHint.Visibility = Visibility.Collapsed;
        }
    }

    private void LeaveChatFile(object sender, DragEventArgs e)
    {
        if (fileDrag == null && fileDragError == null) return;
        // A leave immediately followed by an enter on another child is the same gesture.
        long step = ++fileDragStep;
        Dispatcher.InvokeAsync(() => { if (step == fileDragStep) ClearFileDrag(); }, DispatcherPriority.Input);
    }

    private void ClearFileDrag()
    {
        fileDragStep++;
        fileDrag = null;
        fileDragError = null;
        DropHint.Visibility = Visibility.Collapsed;
    }

    private async void DropChatFile(object sender, DragEventArgs e)
    {
        if (!IsFileDrag(e.Data)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var drag = TakeFileDrop(e.Data, e.AllowedEffects);
        if (drag == null) return;
        e.Effects = DragDropEffects.Copy;
        await AttachDroppedFile(drag);
    }

    private FileDrag? TakeFileDrop(IDataObject data, DragDropEffects allowed)
    {
        try
        {
            if (fileDragError != null) throw new ChatError(fileDragError);
            if (fileDrag == null || !allowed.HasFlag(DragDropEffects.Copy) || fileDrag.Path != DropPath(data))
                throw new ChatError(DropUnreadable);
            CheckDropTarget(fileDrag);
            return fileDrag;
        }
        catch (ChatError error) { ShowNotice(error.Message); return null; }
        finally { ClearFileDrag(); }
    }

    private Task AttachDroppedFile(FileDrag drag) => Run(async () =>
    {
        var file = await Task.Run(() =>
        {
            try
            {
                if ((File.GetAttributes(drag.Path) & FileAttributes.Directory) != 0)
                    throw new ChatError(L.Pick("Папку прикрепить нельзя. Выберите один файл или архив.",
                        "Folders can’t be attached. Choose one file or an archive."));
                return new LocalFile(drag.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new ChatError(L.Pick("Не удалось открыть файл. Проверьте его расположение и права доступа.",
                    "Could not open the file. Check its location and permissions."));
            }
        });
        CheckDropTarget(drag, checkingFile: true);
        var text = Draft.Text.AsSpan().TrimStart();
        if (text.StartsWith(AgentExecution.Prefix("Codex"), StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith(AgentExecution.Prefix("Classic"), StringComparison.OrdinalIgnoreCase))
            AgentExecution.CheckFile(file.Name, file.Size);
        attachment = file;
        if (file.Name != Path.GetFileName(drag.Path))
            ShowNotice(L.Pick("Длинное имя вложения будет сокращено. Расширение сохранится.",
                "The file name will be shortened. The extension will stay the same."));
        DisplayFile();
    }, true);
}
