using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SharedChat;

public partial class MainWindow
{
    private bool NearEnd => Scroller.ScrollableHeight - Scroller.VerticalOffset < 55;

    private void RenderRooms()
    {
        Rooms.Children.Clear();
        VaultButton.Style = Look(current?.IsVault == true ? "Soft" : "Bare");
        var client = account;
        var viewer = me?.Id;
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
                Foreground = Color("Ink"), FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
            });
            labels.Children.Add(new TextBlock
            {
                Text = viewer != null && chat.OwnerId == viewer ? L.Pick("Мой чат", "My chat") : L.Pick("Участник", "Member"),
                Style = Look("Small"),
                FontWeight = FontWeights.Normal
            });
            row.Children.Add(labels);
            var button = new Button
            {
                Style = Look(active ? "Soft" : "Bare"),
                Content = row,
                Tag = chat.Name,
                ToolTip = chat.Name,
                Padding = new Thickness(8, 6, 8, 6),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4)
            };
            AutomationProperties.SetName(button, chat.Name);
            button.Click += async (_, _) =>
            {
                if (closed || working || transfer != null || TutorialOpen || Shade.Visibility == Visibility.Visible ||
                    Shell.Visibility != Visibility.Visible || client == null || account != client || viewer == null || me?.Id != viewer ||
                    !Rooms.Children.Contains(button) || !chats.Contains(chat) || !button.IsEnabled || button.Visibility != Visibility.Visible)
                    return;
                string query = ChatFilter.Text.Trim();
                if (query.Length > 0 && !chat.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return;
                await Run(() => SelectChat(chat), true);
            };
            Rooms.Children.Add(button);
        }
        ApplyRoomFilter();
    }

    private void RenderFeed(bool atEnd, bool showJump = false)
    {
        PrepareChatImages();
        PruneTaskReceipts();
        Feed.Children.Clear();
        Blank.Visibility = Vis(!messages.Any(VisibleMessage));
        EmptyHeading.Text = current?.IsVault == true ? L.Pick("Здесь пока нет файлов", "No files yet") : L.Pick("Пока нет сообщений", "No messages yet");
        BlankHint.Text = current?.IsVault == true ? L.Pick("Нажмите на скрепку и выберите файл до 4 ГиБ.", "Use the paperclip to choose a file up to 4 GiB.")
            : current?.OwnerId == me.Id && members.Length == 1
            ? L.Pick("Нажмите «Пригласить», чтобы создать код чата.", "Select “Invite” to create a chat code.") : L.Pick("Напишите первое сообщение.", "Send the first message.");
        Earlier.Visibility = Vis(hasEarlier);
        DateTime? day = null;
        foreach (var message in messages)
        {
            if (!VisibleMessage(message)) continue;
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
                    FontSize = 12, Margin = new Thickness(6, 1, 6, 1)
                };
                Feed.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 7), Child = date
                });
            }
            AppendBubble(message, time);
        }
        UpdateTaskCount();
        if (atEnd) ScrollEnd();
        else if (showJump) ToBottom.Visibility = Visibility.Visible;
    }

    private static string ShortTaskId(string id) => "#" + id[..Math.Min(8, id.Length)];

    private string MessageAudience(ChatMessage message) => message.RecipientId is not string to ? ""
        : message.SenderId == me.Id ? L.Pick("Лично: ", "Private to ") + PersonName(to)
        : L.Pick("Лично вам", "Private to you");

    private string MessageMetadata(ChatMessage message) => string.Join(" · ", new[] { MessageAudience(message),
        message.Source == "ai" ? L.Pick("Через ИИ", "Via AI") : "" }.Where(s => s.Length > 0));

    private bool TryDisplayTask(ChatMessage message, out string engine, out string task)
    {
        engine = task = "";
        return current?.IsVault == false && TaskReceipt.IsTask(message, me.Id) &&
            AgentExecution.TryParse(message.Text, out engine, out task);
    }

    private static string TaskMessageTitle(ChatMessage message, string engine) =>
        L.Pick($"Задание для {engine}", $"Task for {engine}") + " · " + ShortTaskId(message.Id);

    private string TaskReplyTitle(ChatMessage message)
    {
        if (message.TaskReplyTo is not string taskId || message.RecipientId == null || message.Source != "ai") return "";
        var original = messages.FirstOrDefault(m => m.Id == taskId && m.SenderId == message.RecipientId &&
            m.RecipientId == message.SenderId && TaskReceipt.IsTask(m, me.Id));
        var summary = original != null && AgentExecution.TryParse(original.Text, out _, out var question)
            ? " · " + Short(question.Replace('\r', ' ').Replace('\n', ' '), 68) : "";
        return L.Pick("↩ К заданию ", "↩ In reply to task ") + ShortTaskId(taskId) + summary;
    }

    private static string MessageTime(ChatMessage message, DateTime localTime) =>
        localTime.ToString("HH:mm", CultureInfo.InvariantCulture) +
        (message.EditedAt is > 0 ? L.Pick(" · изм.", " · edited") : "");

    private void AppendBubble(ChatMessage message, DateTime time)
    {
        bool mine = message.SenderId == me.Id;
        var body = new StackPanel();
        string author = PersonName(message.SenderId);
        string metadata = MessageMetadata(message);
        var header = new DockPanel();
        AddMessageActions(header, message);
        var stamp = new TextBlock
        {
            Text = MessageTime(message, time), Style = Look("Small"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
            TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Top,
            ToolTip = time.ToString("g", CultureInfo.GetCultureInfo(L.Pick("ru-RU", "en-US"))) +
                (message.EditedAt is > 0 ? L.Pick(" · изменено", " · edited") : "")
        };
        AutomationProperties.SetName(stamp, (string)stamp.ToolTip);
        DockPanel.SetDock(stamp, Dock.Right);
        header.Children.Add(stamp);
        var participant = new TextBlock
        {
            FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = author + (metadata.Length > 0 ? " · " + metadata : "")
        };
        participant.Inlines.Add(new System.Windows.Documents.Run(author) { FontWeight = FontWeights.SemiBold, Foreground = Color("Ink") });
        if (metadata.Length != 0)
            participant.Inlines.Add(new System.Windows.Documents.Run(" · " + metadata) { FontSize = 12, Foreground = Color("Accent") });
        AutomationProperties.SetName(participant, (string)participant.ToolTip);
        header.Children.Add(participant);
        body.Children.Add(header);
        bool duoMessage = DuoProtocol.TryRead(message, out var duoFrame);
        bool privateTask = TryDisplayTask(message, out var taskEngine, out var taskBody);
        if (duoMessage)
            AddDuoCard(body, message, duoFrame);
        else if (privateTask)
        {
            var title = new TextBlock
            {
                Text = TaskMessageTitle(message, taskEngine), Style = Look("Small"), FontWeight = FontWeights.SemiBold,
                Foreground = Color("Accent"), ToolTip = message.Id
            };
            AutomationProperties.SetAutomationId(title, "TaskMessageTitle");
            body.Children.Add(title);
        }
        else if (TaskReplyTitle(message) is { Length: > 0 } reply)
            body.Children.Add(new TextBlock { Text = reply, Style = Look("Small"), Foreground = Color("Accent"),
                ToolTip = message.TaskReplyTo });
        string visibleText = privateTask ? taskBody : message.Text;
        if (!duoMessage && visibleText.Length != 0)
        {
            var text = new TextBox
            {
                IsReadOnly = true, Text = visibleText, TextWrapping = TextWrapping.Wrap, IsTabStop = true,
                Margin = new Thickness(-2, 3, -2, 0), IsUndoEnabled = false, IsReadOnlyCaretVisible = true,
                VerticalContentAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(text, L.Pick("Текст сообщения · ", "Message text · ") + author);
            AttachClassicMenu(text);
            if (privateTask)
            {
                AutomationProperties.SetAutomationId(text, "TaskMessageBody");
                var copyRaw = new MenuItem { Header = L.Pick("Копировать исходное сообщение", "Copy original message") };
                var client = account;
                var room = current?.Id;
                copyRaw.Click += (_, _) =>
                {
                    if (client == null || account != client || current?.Id != room || !messages.Contains(message) || !VisibleMessage(message)) return;
                    try { Clipboard.SetText(message.Text); }
                    catch (System.Runtime.InteropServices.ExternalException)
                    { ShowNotice(L.Pick("Буфер обмена занят. Повторите попытку.", "Clipboard busy. Try again.")); }
                };
                text.ContextMenu.Items.Insert(1, copyRaw);
            }
            body.Children.Add(text);
        }
        AddTaskBadge(body, message);
        AddAgentTaskButton(body, message);
        if (message.File is Attachment file)
        {
            AddChatImage(body, message);
            AddVoicePlayback(body, file);
            var fileDetails = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            fileDetails.Children.Add(new TextBlock
            {
                Text = file.Name, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = FontWeights.SemiBold, Foreground = Color("Ink"), FontSize = 13
            });
            fileDetails.Children.Add(new TextBlock { Text = Bytes(file.Size), Style = Look("Small"), FontSize = 12 });
            var action = new TextBlock { Text = L.Pick("Скачать", "Download"), Foreground = Color("Accent"), FontSize = 13,
                TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(8, 0, 0, 0) };
            var fileRow = new DockPanel();
            DockPanel.SetDock(action, Dock.Right);
            fileRow.Children.Add(action);
            fileRow.Children.Add(fileDetails);
            var download = new Button
            {
                Tag = file.Id,
                Content = fileRow, ToolTip = file.Name + " · " + Bytes(file.Size),
                Style = Look("Soft"), Background = mine ? Color("Surface") : Color("Tint"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 38,
                Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(9, 5, 9, 5)
            };
            AutomationProperties.SetName(download, L.Pick("Скачать ", "Download ") + file.Name + " · " + Bytes(file.Size));
            AddDownloadActions(body, message, download, action);
        }
        var bubble = new Border
        {
            Tag = message.Id, Focusable = true,
            Child = body, Background = mine ? Color("Tint") : Color("Surface"),
            BorderBrush = mine ? Color("Tint") : Color("Outline"), BorderThickness = new Thickness(1),
            CornerRadius = mine ? new CornerRadius(12, 12, 4, 12) : new CornerRadius(12, 12, 12, 4),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Padding = new Thickness(11, 6, 11, 7), MaxWidth = 620,
            Margin = new Thickness(mine ? 24 : 0, 0, mine ? 0 : 24, 6)
        };
        KeyboardNavigation.SetIsTabStop(bubble, false);
        AutomationProperties.SetName(bubble, author + (metadata.Length > 0 ? " · " + metadata : "") + " · " + MessageTime(message, time));
        bubble.IsKeyboardFocusWithinChanged += (_, _) => bubble.BorderBrush = Color(bubble.IsKeyboardFocusWithin ? "Accent" : mine ? "Tint" : "Outline");
        Feed.Children.Add(bubble);
    }

    private bool VisibleMessage(ChatMessage message) => message.RecipientId == null ||
        message.SenderId == me.Id || message.RecipientId == me.Id;

    private (string Title, string Body) SearchMessageContent(ChatMessage message)
    {
        // Use the visible card title and body. A Duo acceptance frame's body is a nonce.
        if (DuoProtocol.TryRead(message, out var frame))
            return (DuoCardTitle(message, frame), frame.Op is DuoOp.Invite or DuoOp.Turn or DuoOp.Note ? frame.Body : "");
        if (TryDisplayTask(message, out var engine, out var task)) return (TaskMessageTitle(message, engine), task);
        return (TaskReplyTitle(message), message.Text);
    }

    private static bool SearchContains(string text, string query) => text.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string SearchExcerpt(string text, string query)
    {
        const int length = 140;
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        if (text.Length <= length) return text;
        int match = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        int start = Math.Clamp(match - 32, 0, text.Length - length);
        if (start > 0 && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1])) start--;
        int end = Math.Min(start + length, text.Length);
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
        return (start > 0 ? "…" : "") + text[start..end].Trim() + (end < text.Length ? "…" : "");
    }

    private void RevealSearchMatch(Border bubble, ChatMessage message, string query)
    {
        double viewportHeight = Scroller.ViewportHeight;
        if (bubble.ActualHeight <= viewportHeight)
        {
            // If it fits, show the complete card, including the attachment and controls.
            bubble.BringIntoView(new Rect(0, 0, bubble.ActualWidth, bubble.ActualHeight));
            return;
        }
        if (bubble.Child is StackPanel body)
        {
            if (message.File is Attachment file && SearchContains(file.Name, query) &&
                body.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == file.Id) is Button attachment)
            {
                // A long caption or an embedded preview can place the filename far below the header.
                attachment.BringIntoView(new Rect(0, 0, attachment.ActualWidth, attachment.ActualHeight));
                return;
            }
            foreach (var text in body.Children.OfType<TextBox>())
            {
                int match = text.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (match < 0) continue;
                text.UpdateLayout();
                var first = text.GetRectFromCharacterIndex(match);
                var last = text.GetRectFromCharacterIndex(match + query.Length - 1, true);
                if (!first.IsEmpty)
                {
                    // The matching word can be many wrapped lines down in the read-only text box.
                    if (!last.IsEmpty) first.Union(last);
                    double height = viewportHeight > 0 ? Math.Min(first.Height, viewportHeight) : first.Height;
                    text.BringIntoView(new Rect(0, first.Top, text.ActualWidth, height));
                }
                else text.BringIntoView();
                return;
            }
            if (body.Children.OfType<TextBlock>().FirstOrDefault(t => SearchContains(t.Text, query)) is TextBlock heading)
            {
                heading.BringIntoView();
                return;
            }
        }
        // A participant or audience query matches the header.
        bubble.BringIntoView(new Rect(0, 0, bubble.ActualWidth, Math.Min(40, bubble.ActualHeight)));
    }

    private long searchNavigationVersion;

    private void SearchMessages(object sender, RoutedEventArgs e)
    {
        if (closed || working || transfer != null || TutorialOpen || Shade.Visibility == Visibility.Visible || account == null || current == null) return;
        var client = account;
        var room = current.Id;
        var user = me.Id;
        long navigation = ++searchNavigationVersion;
        bool searchOpen = true;
        bool Here() => searchOpen && !closed && Shade.Visibility == Visibility.Visible && account == client && current?.Id == room && me.Id == user;
        const int pageSize = 40;
        Dialog(L.Pick("Поиск в переписке", "Find in chat"),
            L.Pick("Текст сообщений, имена участников и имена файлов. Поиск по загруженной переписке.",
                "Message text, participant names and filenames. Searches loaded messages.") +
            (hasEarlier ? L.Pick(" Для более ранних сообщений загрузите историю в чате.", " To find older messages, load more history in the chat.") : ""),
            maxLength: 200);
        PeopleScroll.Visibility = Visibility.Visible;

        void Find()
        {
            if (!Here()) return;
            People.Children.Clear();
            string query = Entry.Text.Trim();
            ChatMessage[] matches = query.Length == 0 ? [] : messages.AsEnumerable().Reverse().Where(VisibleMessage).Where(message =>
            {
                var (title, body) = SearchMessageContent(message);
                return SearchContains(title, query) || SearchContains(body, query) || SearchContains(PersonName(message.SenderId), query) ||
                    SearchContains(MessageMetadata(message), query) ||
                    (message.RecipientId is string to && SearchContains(PersonName(to), query)) ||
                    (message.File is Attachment file && SearchContains(file.Name, query));
            }).ToArray();
            var count = new TextBlock
            {
                Style = Look("Small"), Margin = new Thickness(0, 0, 0, 8),
                Text = query.Length == 0 ? L.Pick("Введите запрос.", "Enter a search term.") : matches.Length == 0
                    ? L.Pick("Совпадений нет.", "No matches found.")
                    : matches.Length > pageSize
                        ? L.Pick($"Найдено: {matches.Length}. Последние {pageSize}; уточните запрос.", $"Found: {matches.Length}. Latest {pageSize}; refine your search.")
                        : L.Pick($"Найдено: {matches.Length}", $"Found: {matches.Length}")
            };
            AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
            People.Children.Add(count);
            foreach (var message in matches.Take(pageSize))
            {
                DateTime time = DateTimeOffset.FromUnixTimeMilliseconds(message.CreatedAt).LocalDateTime;
                string metadata = MessageMetadata(message);
                string heading = PersonName(message.SenderId) + (metadata.Length > 0 ? " · " + metadata : "") + " · " +
                    time.ToString("g", CultureInfo.GetCultureInfo(L.Pick("ru-RU", "en-US")));
                var (title, body) = SearchMessageContent(message);
                string excerpt = SearchExcerpt(body, query);
                var result = new StackPanel();
                result.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, FontSize = 12 });
                if (title.Length > 0) result.Children.Add(new TextBlock
                    { Text = title, Style = Look("Small"), Foreground = Color("Accent"), Margin = new Thickness(0, 3, 0, 0) });
                if (excerpt.Length > 0) result.Children.Add(new TextBlock
                    { Text = excerpt, Foreground = Color("Ink"), FontWeight = FontWeights.Normal, Margin = new Thickness(0, 3, 0, 0) });
                if (message.File is Attachment file) result.Children.Add(new TextBlock
                    { Text = file.Name, Style = Look("Small"), FontWeight = FontWeights.Normal, Margin = new Thickness(0, 3, 0, 0) });
                var open = new Button
                {
                    Content = result, Style = Look("Bare"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 3),
                    ToolTip = L.Pick("Перейти к сообщению", "Go to message")
                };
                AutomationProperties.SetName(open, L.Pick("Перейти к сообщению · ", "Go to message · ") + heading +
                    (title.Length > 0 ? " · " + title : "") + (excerpt.Length > 0 ? " · " + excerpt : "") +
                    (message.File != null ? " · " + message.File.Name : ""));
                open.Click += (_, _) =>
                {
                    if (!searchOpen || !People.Children.Contains(open)) return;
                    if (!Here() || !messages.Contains(message) || !VisibleMessage(message) ||
                        Feed.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == message.Id) is not Border bubble)
                    {
                        Dismiss();
                        ShowNotice(MessageActions.Changed().Message);
                        return;
                    }
                    Dismiss();
                    bubble.Focus();
                    // Wait until closing the modal and setting focus have completed their own layout/scroll work.
                    Dispatcher.InvokeAsync(() =>
                    {
                        bool CurrentSelection() => !closed && !working && !TutorialOpen && Shade.Visibility != Visibility.Visible &&
                            searchNavigationVersion == navigation && account == client && current?.Id == room && me?.Id == user &&
                            messages.Contains(message) && VisibleMessage(message) && Feed.Children.Contains(bubble);
                        if (!CurrentSelection()) return;
                        Scroller.UpdateLayout();
                        if (!CurrentSelection()) return;
                        RevealSearchMatch(bubble, message, query);
                    }, DispatcherPriority.Loaded);
                };
                People.Children.Add(open);
            }
            PeopleScroll.ScrollToTop();
        }

        TextChangedEventHandler changed = (_, _) => Find();
        Entry.TextChanged += changed;
        resetTaskPanel += () => { searchOpen = false; Entry.TextChanged -= changed; };
        Find();
        Entry.Focus();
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
            ChatService.RequireTransferReceipt(sent, request, false, me.Id);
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
        if (retry?.File != null) retry = null;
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
        await Run(async () =>
        {
            RequireAttachmentDraft(Draft.Text);
            var room = current;
            var client = account;
            var recipient = selected?.Id;
            var open = new OpenFileDialog { Title = L.Pick("Прикрепить файл до 4 ГиБ", "Attach a file up to 4 GiB"), CheckFileExists = true, Multiselect = false };
            if (open.ShowDialog(this) != true) return;
            var path = open.FileName;
            var file = await Task.Run(() => new LocalFile(path));
            if (closed || room != current || client != account || recipient != selected?.Id) return;
            RequireAttachmentDraft(Draft.Text, file);
            attachment = file;
            if (attachment.Name != Path.GetFileName(path)) ShowNotice(L.Pick("Длинное имя вложения будет сокращено. Расширение сохранится.",
                "The file name will be shortened. The extension will stay the same."));
            DisplayFile();
        }, true);
    }

    private async Task SaveFile(ChatService client, string room, ChatMessage message)
    {
        var file = message.File!;
        var name = new string(file.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c) &&
            CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim(' ', '.');
        if (name.Length == 0) name = L.Pick("Вложение", "Attachment");
        var save = new SaveFileDialog { Title = L.Pick("Сохранить вложение", "Save attachment"), FileName = name, OverwritePrompt = true, AddExtension = false };
        if (save.ShowDialog(this) != true) return;
        await SaveCopy(client, room, message, save.FileName);
    }

    private async Task SaveCopy(ChatService client, string room, ChatMessage message, string destination)
    {
        var file = message.File!;
        var index = downloadedFiles;
        bool Active() => !closed && account == client && current?.Id == room && downloadedFiles == index &&
            messages.Contains(message) && VisibleMessage(message);
        if (!Active()) throw MessageActions.Changed();
        var digest = await Transfer(L.Pick("Скачивание файла", "Downloading file"), file.Name, file.Size,
            (update, ct) => client.SaveAttachment(file, destination, update, ct), downloading: true);
        if (!Active() || closeAfterTransfer) return;
        index?.Put(room, message.Id, file.Id, new(destination, digest, file.Size));
        RenderFeed(NearEnd);
        ShowNotice(L.Pick("Файл сохранён.", "File saved."));
    }

    private CancellationTokenSource? transfer;
    private bool closeAfterTransfer;
    private string transferVolume = "";

    private void CancelTransfer(object sender, RoutedEventArgs e)
    {
        if (transfer == null || transfer.IsCancellationRequested) return;
        StopTransfer.IsEnabled = false;
        TransferBytes.Text = transferVolume;
        TransferHint.Text = L.Pick("Отменяем передачу…", "Canceling transfer…");
        transfer.Cancel();
    }

    private static string TransferRate(double bytesPerSecond)
    {
        bool mib = bytesPerSecond >= 1048576;
        double value = bytesPerSecond / (mib ? 1048576 : 1024);
        var culture = CultureInfo.GetCultureInfo(L.Pick("ru-RU", "en-US"));
        string number = (value < 0.1 ? "< " : "") + Math.Max(0.1, value).ToString("0.0", culture);
        return number + (mib ? L.Pick(" МиБ/с", " MiB/s") : L.Pick(" КиБ/с", " KiB/s"));
    }

    private static string TransferTime(int seconds)
    {
        int minutes = (seconds + 59) / 60;
        string time = seconds < 60 ? L.Pick($"{seconds} с", $"{seconds} s")
            : seconds < 3600 ? L.Pick($"{seconds / 60} мин {seconds % 60} с", $"{seconds / 60} min {seconds % 60} s")
            : L.Pick($"{minutes / 60} ч {minutes % 60} мин", $"{minutes / 60} h {minutes % 60} min");
        return L.Pick($"Осталось ≈ {time}", $"About {time} left");
    }

    private async Task<T> Transfer<T>(string title, string name, long size,
        Func<Action<TransferStep>, CancellationToken, Task<T>> operation, bool downloading = false,
        Func<long>? elapsedMilliseconds = null)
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
        long start = Environment.TickCount64;
        long Elapsed() => elapsedMilliseconds?.Invoke() ?? Environment.TickCount64 - start;
        var refresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };

        // Measure useful progress over a rolling four-second window. A retry or a stall
        // resets the estimate so retransmissions and long pauses never inflate it.
        const long stall = 3000;
        var samples = new Queue<(long Time, long Position)>();
        long position = 0, lastAdvance = 0, lastPaint = -250, lastSample = -250;
        int advances = 0;
        TransferStep latest = default;
        refresh.Tick += (_, _) => Draw(Elapsed());
        void Draw(long now)
        {
            if (transfer != cts || cts.IsCancellationRequested) return;
            lastPaint = now;
            while (samples.Count > 0 && now - samples.Peek().Time > 4000) samples.Dequeue();
            if (samples.Count == 0 || now - lastSample >= 200)
            {
                samples.Enqueue((now, position));
                lastSample = now;
            }
            var first = samples.Peek();
            long interval = now - first.Time;
            bool waiting = now - lastAdvance >= stall;
            bool moving = !waiting && latest.Attempt == 0 && !latest.Committing && position < size;
            double rate = moving && interval >= 750 ? (position - first.Position) * 1000d / interval : 0;
            double remaining = rate > 0 ? Math.Ceiling((size - position) / rate) : 0;

            // Bytes in flight and even the last confirmed part do not imply a successful commit.
            double percent = Math.Min(99, 100d * position / size);
            TransferBar.Value = percent;
            TransferPercent.Text = $"{(int)percent}%";
            transferVolume = L.Pick($"{Bytes(position)} из {Bytes(size)}", $"{Bytes(position)} of {Bytes(size)}");
            TransferBytes.Text = rate > 0 ? transferVolume + "  ·  " + TransferRate(rate) : transferVolume;
            if (latest.Attempt > 0)
                TransferHint.Text = L.Pick($"Повтор {latest.Attempt} из 3…", $"Retry {latest.Attempt} of 3…");
            else if (latest.Checking)
                TransferHint.Text = L.Pick("Сверяем содержимое файла для быстрой отправки…", "Checking the file for a faster send…");
            else if (downloading && position == size)
                TransferHint.Text = L.Pick("Завершаем скачивание…", "Finishing download…");
            else if (latest.Committing)
                TransferHint.Text = L.Pick("Подтверждаем отправку…", "Confirming delivery…");
            else if (waiting || position == size)
                TransferHint.Text = L.Pick("Ждём ответа сервера…", "Waiting for server…");
            else if (position == 0)
                TransferHint.Text = L.Pick("Подготовка…", "Preparing…");
            else if (interval >= 2000 && advances >= 2 && remaining is > 0 and <= 86400)
                TransferHint.Text = TransferTime((int)remaining);
            else
                TransferHint.Text = downloading ? L.Pick("Скачиваем…", "Downloading…") : L.Pick("Отправляем…", "Uploading…");
        }

        void Update(TransferStep step)
        {
            if (transfer != cts || cts.IsCancellationRequested) return;
            long now = Elapsed();
            long next = Math.Clamp(Math.Max(step.Done, step.Transferred), position, size);
            bool changed = step.Attempt != latest.Attempt || step.Committing != latest.Committing || step.Checking != latest.Checking ||
                step.Done != latest.Done || next > position && (position == 0 || next == size);
            if (step.Attempt != latest.Attempt || next > position && now - lastAdvance >= stall)
            {
                samples.Clear();
                advances = 0;
                lastAdvance = now;
            }
            if (next > position) { lastAdvance = now; advances++; }
            position = next;
            latest = step;
            if (changed || now - lastPaint >= 125) Draw(now);
        }
        try
        {
            Update(new(0));
            refresh.Start();
            var result = await operation(Update, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                TransferBar.Value = 100;
                TransferPercent.Text = "100%";
            }
            return result;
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
            refresh.Stop();
            transfer = null;
            transferVolume = "";
            TransferPane.Visibility = Visibility.Collapsed;
            TransferName.Text = "";
            TransferName.ToolTip = null;
            if (closeAfterTransfer) _ = Dispatcher.InvokeAsync(Close);
        }
    }

#if SHARED_GPT_SMOKE
    // Exercise the same progress callbacks as the file, update and voice paths with a synthetic clock.
    private async Task CheckTransferDisplay(Action<string> snapshot)
    {
        const long mib = 1024 * 1024, size = 128 * mib;
        static TransferStep Step(long confirmed, long inFlight) => new(confirmed) { Transferred = inFlight };
        bool original = L.English;
        try
        {
            foreach (bool english in new[] { false, true })
            {
                L.English = english;
                ApplyLanguage();
                ApplyLabels();
                long now = 0;
                string suffix = english ? "-en" : "";
                string upload = L.Pick("Отправка файла", "Uploading file");
                string name = L.Pick("Отчёт за неделю.zip", "Weekly report.zip");
                Action<TransferStep>? old = null;
                await Transfer(upload, name, size, (show, _) =>
                {
                    old = show;
                    if (TransferPercent.Text != "0%" || TransferHint.Text != L.Pick("Подготовка…", "Preparing…"))
                        throw new Exception("Transfer did not reset");
                    now = 1000;
                    show(Step(16 * mib, 32 * mib));
                    if (TransferPercent.Text != "25%" || !TransferBytes.Text.Contains(L.Pick("32,0 МиБ/с", "32.0 MiB/s")))
                        throw new Exception("In-flight bytes or transfer speed missing");
                    now = 2000;
                    show(Step(32 * mib, 64 * mib));
                    if (TransferPercent.Text != "50%" || TransferHint.Text != L.Pick("Осталось ≈ 2 с", "About 2 s left"))
                        throw new Exception("Transfer estimate");
                    if (transferVolume != L.Pick("64,0 МиБ из 128,0 МиБ", "64.0 MiB of 128.0 MiB"))
                        throw new Exception("Transfer volume culture mismatch");
                    snapshot("transfer-speed" + suffix);
                    if (TransferBytes.ActualHeight > 30 || TransferHint.ActualHeight > 44)
                        throw new Exception("Transfer details do not fit the dialog");
                    now = 5000;
                    show(new(64 * mib));
                    if (TransferHint.Text != L.Pick("Ждём ответа сервера…", "Waiting for server…") ||
                        TransferBytes.Text != transferVolume)
                        throw new Exception("Stalled transfer showed a stale speed");
                    show(new(64 * mib, Attempt: 1));
                    if (TransferHint.Text != L.Pick("Повтор 1 из 3…", "Retry 1 of 3…"))
                        throw new Exception("Transfer retry not shown");
                    now = 5600;
                    show(new(64 * mib));
                    now = 6600;
                    show(Step(64 * mib, 64 * mib + mib / 2));
                    if (!TransferBytes.Text.Contains(L.Pick("512,0 КиБ/с", "512.0 KiB/s")))
                        throw new Exception("Retry inflated rate");
                    show(Step(64 * mib, size));
                    if (TransferBar.Value >= 100 || TransferPercent.Text != "99%" || TransferBytes.Text != transferVolume)
                        throw new Exception("In-flight upload shown as complete");
                    show(new(size, Committing: true));
                    if (TransferBar.Value >= 100 || TransferHint.Text != L.Pick("Подтверждаем отправку…", "Confirming delivery…"))
                        throw new Exception("Commit shown as complete");
                    snapshot("transfer-confirm" + suffix);
                    return Task.FromResult(true);
                }, elapsedMilliseconds: () => now);
                if (TransferPercent.Text != "100%" || TransferPane.Visibility != Visibility.Collapsed || transfer != null)
                    throw new Exception("Transfer completion did not clear the pane");

                now = 0;
                try
                {
                    await Transfer(L.Pick("Скачивание файла", "Downloading file"), name, ChatService.MaxFileSize, (show, ct) =>
                    {
                        old!(new(size, Committing: true));
                        if (TransferPercent.Text != "0%") throw new Exception("Late progress leaked into another transfer");
                        show(new(ChatService.MaxFileSize));
                        if (TransferPercent.Text != "99%" || TransferHint.Text != L.Pick("Завершаем скачивание…", "Finishing download…"))
                            throw new Exception("Download finalization");
                        CancelTransfer(this, new RoutedEventArgs());
                        show(new(ChatService.MaxFileSize, Attempt: 2));
                        if (StopTransfer.IsEnabled || TransferHint.Text != L.Pick("Отменяем передачу…", "Canceling transfer…"))
                            throw new Exception("Transfer progress overwrote cancellation");
                        return Task.FromCanceled<bool>(ct);
                    }, downloading: true, elapsedMilliseconds: () => now);
                    throw new Exception("Cancelled transfer returned success");
                }
                catch (ChatError ex) when (ex.Message == L.Pick("Скачивание отменено.", "Download canceled.")) { }
                if (transfer != null || TransferPane.Visibility != Visibility.Collapsed || TransferPercent.Text == "100%")
                    throw new Exception("Cancelled transfer was completed or left open");
            }
            Console.WriteLine("OK WPF transfer RU/EN speed, estimates, pause, retry, confirmation, 4 GiB, cancellation and late events");
        }
        finally { L.English = original; ApplyLanguage(); ApplyLabels(); }
    }
#endif
}
