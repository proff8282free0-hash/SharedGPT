using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SharedChat;

public partial class MainWindow
{
    private bool NearEnd => Scroller.ScrollableHeight - Scroller.VerticalOffset < 55;

    private void RenderRooms()
    {
        Rooms.Children.Clear();
        VaultButton.Style = Look(current?.IsVault == true ? "Soft" : "Bare");
        foreach (var chat in chats.Where(r => !r.IsVault))
        {
            var row = new DockPanel();
            bool active = chat.Id == current?.Id;
            row.Children.Add(new Border
            {
                Style = Look("Initial"),
                Background = active ? Color("Surface") : Color("Tint"),
                Child = new TextBlock { Text = Initial(chat.Name), HorizontalAlignment = HorizontalAlignment.Center }
            });
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = chat.Name,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Color("Ink")
            });
            labels.Children.Add(new TextBlock
            {
                Text = chat.OwnerId == me.Id ? L.Pick("Мой чат", "My chat") : L.Pick("Участник", "Member"),
                Style = Look("Small"),
                FontWeight = FontWeights.Normal
            });
            row.Children.Add(labels);
            var button = new Button
            {
                Style = Look(active ? "Soft" : "Bare"),
                Content = row,
                ToolTip = chat.Name,
                Padding = new Thickness(9, 9, 9, 9),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4)
            };
            button.Click += async (_, _) => await Run(() => SelectChat(chat), true);
            Rooms.Children.Add(button);
        }
    }

    private void RenderFeed(bool atEnd, bool showJump = false)
    {
        PrepareChatImages();
        PruneTaskReceipts();
        Feed.Children.Clear();
        Blank.Visibility = Vis(messages.Count == 0);
        EmptyHeading.Text = current?.IsVault == true ? L.Pick("Здесь пока нет файлов", "No files yet") : L.Pick("Пока нет сообщений", "No messages yet");
        BlankHint.Text = current?.IsVault == true ? L.Pick("Нажмите на скрепку и выберите файл до 4 ГиБ.", "Use the paperclip to choose a file up to 4 GiB.")
            : current?.OwnerId == me.Id && members.Length == 1
            ? L.Pick("Нажмите «Пригласить», чтобы создать код чата.", "Select “Invite” to create a chat code.") : L.Pick("Напишите первое сообщение.", "Send the first message.");
        Earlier.Visibility = Vis(hasEarlier);
        DateTime? day = null;
        foreach (var message in messages)
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(message.CreatedAt).LocalDateTime;
            if (day != time.Date)
            {
                day = time.Date;
                var date = new TextBlock
                {
                    Text = day == DateTime.Today ? L.Pick("Сегодня", "Today") : day == DateTime.Today.AddDays(-1) ? L.Pick("Вчера", "Yesterday") :
                           time.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo(L.Pick("ru-RU", "en-US"))),
                    Style = Look("Small"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(10, 3, 10, 3)
                };
                Feed.Children.Add(new Border
                {
                    Background = Color("Surface"), CornerRadius = new CornerRadius(14),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 10), Child = date
                });
            }
            AppendBubble(message, time);
        }
        if (atEnd) ScrollEnd();
        else if (showJump) ToBottom.Visibility = Visibility.Visible;
    }

    private static string ShortTaskId(string id) => "#" + id[..Math.Min(8, id.Length)];

    private void AppendBubble(ChatMessage message, DateTime time)
    {
        bool mine = message.SenderId == me.Id;
        var body = new StackPanel();
        var label = PersonName(message.SenderId);
        if (message.Source == "ai") label += L.Pick(" · через ИИ", " · via AI");
        if (message.RecipientId is string to) label += mine ? L.Pick(" · лично · ", " · privately to ") + PersonName(to) : L.Pick(" · лично вам", " · private to you");
        var header = new DockPanel();
        AddMessageActions(header, message);
        var stamp = new TextBlock { Text = time.ToString("HH:mm"), Style = Look("Small"), FontSize = 12, Margin = new Thickness(14, 0, 0, 0) };
        DockPanel.SetDock(stamp, Dock.Right);
        header.Children.Add(stamp);
        header.Children.Add(new TextBlock
        {
            Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Color("Accent")
        });
        body.Children.Add(header);
        if (message.TaskReplyTo is string taskId && message.RecipientId != null && message.Source == "ai")
        {
            var original = messages.FirstOrDefault(m => m.Id == taskId && m.SenderId == message.RecipientId &&
                m.RecipientId == message.SenderId && TaskReceipt.IsTask(m, me.Id));
            var summary = original != null && AgentExecution.TryParse(original.Text, out _, out var question)
                ? " · " + Short(question.Replace('\r', ' ').Replace('\n', ' '), 68) : "";
            body.Children.Add(new TextBlock
            {
                Text = L.Pick("↩ К заданию ", "↩ In reply to task ") + ShortTaskId(taskId) + summary,
                Style = Look("Small"), Foreground = Color("Accent"), ToolTip = taskId
            });
        }
        else if (TaskReceipt.IsTask(message, me.Id))
            body.Children.Add(new TextBlock { Text = L.Pick("Задание ", "Task ") + ShortTaskId(message.Id),
                Style = Look("Small"), ToolTip = message.Id });
        if (!string.IsNullOrEmpty(message.Text))
        {
            var text = new TextBox
            {
                IsReadOnly = true, Text = message.Text, TextWrapping = TextWrapping.Wrap, IsTabStop = false,
                Margin = new Thickness(-2, 4, -2, 0), IsUndoEnabled = false
            };
            AttachClassicMenu(text);
            body.Children.Add(text);
        }
        AddTaskBadge(body, message);
        AddAgentTaskButton(body, message);
        if (message.File is Attachment file)
        {
            AddChatImage(body, message);
            AddVoicePlayback(body, file);
            var download = new Button
            {
                Content = new TextBlock { Text = L.Pick($"Скачать  ·  {file.Name}  ·  {Bytes(file.Size)}", $"Download  ·  {file.Name}  ·  {Bytes(file.Size)}") },
                Style = Look("Soft"), Background = mine ? Color("Surface") : Color("Tint"),
                Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(10, 6, 10, 6)
            };
            download.Click += async (_, _) => await Run(() => SaveFile(file));
            body.Children.Add(download);
        }
        Feed.Children.Add(new Border
        {
            Child = body, Background = mine ? Color("Tint") : Color("Surface"),
            BorderBrush = mine ? Color("Tint") : Color("Outline"), BorderThickness = new Thickness(1),
            CornerRadius = mine ? new CornerRadius(15, 15, 4, 15) : new CornerRadius(15, 15, 15, 4),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Padding = new Thickness(14, 9, 14, 10), MaxWidth = 620,
            Margin = new Thickness(mine ? 52 : 0, 0, mine ? 0 : 52, 10)
        });
    }

    private void JumpToEnd(object sender, RoutedEventArgs e) => ScrollEnd();
    private void ScrollEnd()
    {
        ToBottom.Visibility = Visibility.Collapsed;
        Scroller.ScrollToEnd();
    }

    private void OnDraftChange(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) DraftHint.Visibility = Vis(Draft.Text.Length == 0);
    }
    private void DraftKey(object sender, KeyEventArgs e)
    {
        if (MatchesShortcut(ChatAction.NewLine, e))
        {
            e.Handled = true;
            if (!e.IsRepeat) InsertLine(Draft);
        }
        else if (MatchesShortcut(ChatAction.Paste, e))
        {
            e.Handled = true;
            if (!e.IsRepeat) PasteAnswer(sender, e);
        }
        else if (MatchesShortcut(ChatAction.Send, e))
        {
            e.Handled = true;
            if (!e.IsRepeat) OnSend(sender, e);
        }
        // WPF AcceptsReturn must not keep an old Enter binding active after the user reassigns it.
        else if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) e.Handled = true;
    }

    private static void InsertLine(TextBox box)
    {
        int start = box.SelectionStart;
        if (box.IsReadOnly || box.MaxLength > 0 && box.Text.Length - box.SelectionLength + Environment.NewLine.Length > box.MaxLength)
            return;
        box.SelectedText = Environment.NewLine;
        box.Select(start + Environment.NewLine.Length, 0);
        int line = box.GetLineIndexFromCharacterIndex(box.CaretIndex);
        if (line >= 0) box.ScrollToLine(line);
    }
    private async void OnSend(object sender, RoutedEventArgs e) => await SendDraft();

    private async Task SendDraft()
    {
        if (transfer != null || Shade.Visibility == Visibility.Visible) return;
        await Run(async () =>
        {
            if (current == null) return;
            var text = Draft.Text.Trim();
            if (current.IsVault && selected != null) throw new ChatError(L.Pick("В личной папке нельзя выбрать получателя.", "You can’t select a recipient in AI Files."));
            if (text.Length == 0 && attachment == null) throw new ChatError(L.Pick("Напишите сообщение или прикрепите файл.", "Write a message or attach a file."));
            if (selected != null && !members.Any(m => m.Id == selected.Id)) throw new ChatError(L.Pick("Проверьте получателя и обновите чат.", "Check the recipient and refresh the chat."));
            ValidateAgentDraft(text);
            RequireRoomPermission(selected != null, attachment != null, text);
            var request = new Outgoing(current.Id, selected?.Id, text, attachment, retry?.RequestId ?? Guid.NewGuid());
            if (retry != null && request != retry) request = request with { RequestId = Guid.NewGuid() };
            retry = request;
            var sent = attachment == null
                ? await account!.Send(new SendRequest(request.RoomId, request.RecipientId, text, null, request.RequestId))
                : await Transfer(L.Pick("Отправка файла", "Uploading file"), attachment.Name, attachment.Size, (update, ct) => account!.Upload(request, update, ct));
            drafts.Remove(current.Id);
            retry = null;
            attachment = null;
            DisplayFile();
            Draft.Clear();
            if (!messages.Any(m => m.Id == sent.Id)) messages.Add(sent);
            RenderFeed(true);
        }, true);
    }

    private void Detach(object sender, RoutedEventArgs e)
    {
        if (working || transfer != null) return;
        attachment = null;
        retry = null;
        DisplayFile();
        Draft.Focus();
    }

    private void DisplayFile()
    {
        bool image = attachment?.Preview != null;
        ScreenshotStrip.Visibility = Vis(image);
        ScreenshotPreview.Source = attachment?.Preview;
        ScreenshotTitle.Text = image ? attachment!.Name : "";
        ScreenshotDetails.Text = image
            ? $"PNG  ·  {attachment!.PixelWidth} × {attachment.PixelHeight}  ·  {Bytes(attachment.Size)}" : "";
        DraftHint.Text = image ? L.Pick("Подпись к скриншоту…", "Add a caption…")
            : current?.IsVault == true ? L.Pick("Подпись к файлу или заметка…", "File caption or note…")
            : L.Pick("Напишите сообщение…", "Write a message…");
        RemoveFile.Visibility = Vis(attachment != null && !image);
        RemoveFile.Content = attachment == null || image ? "" : $"{Short(attachment.Name, 28)}  ·  {Bytes(attachment.Size)}  ×";
        RemoveFile.ToolTip = L.Pick("Убрать вложение ", "Remove attachment ") + attachment?.Name;
    }

    private async void Attach(object sender, RoutedEventArgs e)
    {
        if (attachment != null) { ShowNotice(ExistingAttachment().Message); return; }
        var open = new OpenFileDialog { Title = L.Pick("Прикрепить файл до 4 ГиБ", "Attach a file up to 4 GiB"), CheckFileExists = true, Multiselect = false };
        if (open.ShowDialog(this) != true) return;
        var path = open.FileName;
        await Run(async () =>
        {
            attachment = await Task.Run(() => new LocalFile(path));
            if (attachment.Name != Path.GetFileName(path)) ShowNotice(L.Pick("Длинное имя вложения будет сокращено. Расширение сохранится.",
                "The file name will be shortened. The extension will stay the same."));
            DisplayFile();
        }, true);
    }

    private async Task SaveFile(Attachment file)
    {
        var name = new string(file.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c) &&
            CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim(' ', '.');
        if (name.Length == 0) name = L.Pick("Вложение", "Attachment");
        var save = new SaveFileDialog { Title = L.Pick("Сохранить вложение", "Save attachment"), FileName = name, OverwritePrompt = true, AddExtension = false };
        if (save.ShowDialog(this) != true) return;
        await Transfer(L.Pick("Скачивание файла", "Downloading file"), name, file.Size, async (update, ct) =>
        {
            await account!.SaveAttachment(file, save.FileName, update, ct);
            return true;
        }, downloading: true);
        ShowNotice(L.Pick("Файл сохранён.", "File saved."));
    }

    private CancellationTokenSource? transfer;
    private bool closeAfterTransfer;

    private void CancelTransfer(object sender, RoutedEventArgs e)
    {
        if (transfer == null || transfer.IsCancellationRequested) return;
        StopTransfer.IsEnabled = false;
        TransferHint.Text = L.Pick("Отменяем передачу…", "Canceling transfer…");
        transfer.Cancel();
    }

    private async Task<T> Transfer<T>(string title, string name, long size, Func<Action<TransferStep>, CancellationToken, Task<T>> operation, bool downloading = false)
    {
        ChatService.CheckSize(size);
        using var cts = new CancellationTokenSource();
        transfer = cts;
        TransferTitle.Text = title;
        TransferName.Text = name;
        TransferName.ToolTip = name;
        StopTransfer.IsEnabled = true;
        Busy.Visibility = Visibility.Collapsed;
        TransferPane.Visibility = Visibility.Visible;
        StopTransfer.Focus();
        void Update(TransferStep step)
        {
            if (cts.IsCancellationRequested) return;
            double percent = 100d * step.Done / size;
            TransferBar.Value = percent;
            TransferPercent.Text = $"{(int)percent}%";
            TransferBytes.Text = L.Pick($"{Bytes(step.Done)} из {Bytes(size)}", $"{Bytes(step.Done)} of {Bytes(size)}");
            TransferHint.Text = step.Attempt > 0 ? L.Pick($"Сбой связи. Повтор {step.Attempt} из 3…", $"Connection lost. Retry {step.Attempt} of 3…")
                : step.Committing ? L.Pick("Подтверждаем отправку…", "Confirming delivery…")
                : L.Pick("Оставьте программу открытой.", "Keep the app open.");
        }
        try
        {
            Update(new(0));
            return await operation(Update, cts.Token);
        }
        catch (Exception ex) when (cts.IsCancellationRequested && ex is OperationCanceledException or HttpRequestException)
        {
            throw new ChatError(downloading
                ? L.Pick("Скачивание отменено.", "Download canceled.") : L.Pick("Передача остановлена. Проверьте чат перед повторной отправкой.",
                    "Transfer stopped. Check the chat before sending again."));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or ChatError { Transient: true })
        {
            throw new ChatError(downloading
                ? L.Pick("Связь прервалась. Файл назначения не изменён. Нажмите «Скачать» ещё раз.",
                    "Connection lost. The destination file was left unchanged. Select “Download” to try again.")
                : L.Pick("Связь прервалась. Черновик сохранён. Проверьте чат и при необходимости повторите отправку.",
                    "Connection lost. Your draft was saved. Check the chat before sending again."));
        }
        finally
        {
            transfer = null;
            TransferPane.Visibility = Visibility.Collapsed;
            TransferName.Text = "";
            TransferName.ToolTip = null;
            if (closeAfterTransfer) _ = Dispatcher.InvokeAsync(Close);
        }
    }
}
