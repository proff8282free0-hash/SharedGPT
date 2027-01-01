using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SharedChat;

public partial class MainWindow
{
    private Func<Task>? confirmAction;
    private string confirmError = "app.error";
    private Func<Task>? alternateAction;

    private void Dialog(string title, string info, string? action = null, Func<Task>? submit = null, int maxLength = 0,
                        string? alternate = null, Func<Task>? secondary = null)
    {
        ClearTaskGuide();
        EndTaskPanel();
        EndWallpaperPreview();
        CloseChatImage();
        activePoll?.Cancel();
        DialogTitle.Text = title;
        DialogInfo.Text = info;
        InfoScroll.ScrollToTop();
        Field.Visibility = Vis(maxLength > 0);
        Field.ClearValue(Border.BackgroundProperty);
        Entry.ClearValue(TextBox.FontFamilyProperty);
        Entry.ClearValue(TextBox.FontSizeProperty);
        Entry.ClearValue(TextBox.ForegroundProperty);
        Entry.TextAlignment = TextAlignment.Left;
        AutomationProperties.SetName(Entry, title);
        TicketHint.Visibility = PasteInvitation.Visibility = Visibility.Collapsed;
        Entry.MaxLength = maxLength;
        Entry.Text = "";
        Entry.IsReadOnly = false;
        People.Children.Clear();
        PeopleScroll.Visibility = Visibility.Collapsed;
        Confirm.Visibility = Vis(action != null);
        Confirm.Content = action;
        Alternate.Content = alternate ?? L.Pick("Отмена", "Cancel");
        Alternate.Visibility = Vis(action != null);
        confirmAction = submit;
        confirmError = "app.error";
        alternateAction = secondary;
        Shade.Visibility = Visibility.Visible;
        SetEnabled();
        FocusDialog();
    }

    private void FocusDialog()
    {
        if (Field.IsVisible && !Entry.IsReadOnly) { Entry.Focus(); Entry.SelectAll(); }
        else if (Confirm.IsVisible) Confirm.Focus();
        else Shade.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void Dismiss()
    {
        ClearTaskGuide();
        EndTaskPanel();
        EndWallpaperPreview();
        CloseChatImage();
        Shade.Visibility = Visibility.Collapsed;
        Entry.Clear();
        People.Children.Clear();
        DialogInfo.Text = "";
        confirmAction = alternateAction = null;
        SetEnabled();
        if (Draft.IsVisible) Draft.Focus();
    }

    private void CloseDialog(object sender, RoutedEventArgs e) => Dismiss();
    private async void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (confirmAction != null) await Run(confirmAction, true, confirmError);
    }
    private async void OnAlternate(object sender, RoutedEventArgs e)
    {
        if (alternateAction == null) Dismiss();
        else await Run(alternateAction, true);
    }

    private void EntryKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Confirm.IsVisible) { e.Handled = true; OnConfirm(sender, e); }
    }

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (AgentWait.IsVisible && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelAgentTask(sender, e);
            return;
        }
        if (working || TutorialOpen || TryStartTaskGuide(e)) return;
        if (e.Key == Key.Escape && Shade.IsVisible) { e.Handled = true; Dismiss(); }
        else if (e.Key == Key.F5 && Shell.IsEnabled && Shell.IsVisible) { e.Handled = true; RefreshRooms(sender, e); }
    }

    private void OnHelp(object sender, RoutedEventArgs e)
    {
        Dialog(L.Pick("ChatGPT Classic и Codex", "ChatGPT Classic and Codex"),
            L.Pick(
                "Пока панель подключена к этому чату, она видит ваш ввод в активном окне Classic. Она распознаёт новые команды вроде «Отправь Ивану этот файл» и автоматически отправляет сообщения и файлы указанным участникам без отдельной кнопки. Чтобы отключиться, нажмите × на панели.",
                "While connected to this chat, the panel sees what you type in the active Classic window. It recognizes new commands like “Send this file to John” and automatically sends messages and files to the named member. No extra click is needed. Select × on the panel to disconnect.") +
            L.Pick("\n\nПо вашему запросу Codex может читать чаты и отправлять сообщения и файлы от вашего имени.",
                "\n\nWhen you ask, Codex can read your chats and send messages and files on your behalf."),
            L.Pick("Подключить Codex", "Connect Codex"), ConfirmCodex, alternate: classicPanel == null ? L.Pick("Подключить Classic", "Connect Classic") : L.Pick("Отключить Classic", "Disconnect Classic"),
            secondary: ToggleClassic);
    }

    private void CreateChat(object sender, RoutedEventArgs e) =>
        Dialog(L.Pick("Новый чат", "New chat"), L.Pick("Введите название чата. Пригласить людей можно после создания.",
            "Enter a chat name. You can invite people after creating the chat."), L.Pick("Создать чат", "Create chat"), async () =>
        {
            string name = Entry.Text.Trim();
            if (name.Length == 0) throw new ChatError(L.Pick("Введите название чата.", "Enter a chat name."));
            await OpenChat(await account!.Create(name));
        }, maxLength: 64);

    private void OnEntryChange(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) TicketHint.Visibility = Vis(PasteInvitation.Visibility == Visibility.Visible && Entry.Text.Length == 0);
    }

    private void PasteTicket(object sender, RoutedEventArgs e)
    {
        try
        {
            string value = Clipboard.GetText().Trim();
            if (value.Length > Entry.MaxLength) throw new ChatError(L.Pick("Вставьте код чата или старую ссылку.", "Paste a chat code or a previous invitation link."));
            var ticket = ChatService.Ticket(value);
            Entry.Text = ticket.Length == 64 ? value : ticket;
            Entry.Focus();
            Entry.SelectAll();
        }
        catch (ChatError ex) { ShowNotice(ex.Message); }
        catch (COMException) { ShowNotice(L.Pick("Вставьте код чата с помощью Ctrl + V.", "Paste the chat code with Ctrl + V.")); }
    }

    private void JoinChat(object sender, RoutedEventArgs e)
    {
        Dialog(L.Pick("Войти по коду", "Join with a code"), L.Pick("Введите 16 символов из приглашения в чат. Дефисы можно пропустить. Подойдёт и прежняя ссылка.",
            "Enter the 16-character invitation code. Hyphens are optional. Older invitation links also work."), L.Pick("Проверить код", "Check code"), async () =>
        {
            string ticket = ChatService.Ticket(Entry.Text);
            var room = await account!.Preview(ticket);
            Dialog(L.Pick("Войти в чат?", "Join this chat?"), L.Pick($"«{room.Name}»\n\nУчастники увидят ваше имя в ChatGPT — {Short(me.Name, 50)}.",
                $"“{room.Name}”\n\nMembers will see your ChatGPT name, {Short(me.Name, 50)}."), L.Pick("Войти в чат", "Join chat"),
                async () => await OpenChat(await account.Join(ticket)));
        }, maxLength: 1000);
        TicketHint.Visibility = PasteInvitation.Visibility = Visibility.Visible;
        Entry.FontFamily = new FontFamily("Consolas");
        Entry.FontSize = 20;
        AutomationProperties.SetName(Entry, L.Pick("Код чата или ссылка", "Chat code or link"));
    }

    private void OnInvite(object sender, RoutedEventArgs e)
    {
        if (current?.IsVault != false) return;
        bool owner = current.OwnerId == me.Id;
        if (!owner && roomSettings?.Permissions.Invite != true) return;
        string id = current.Id;
        Dialog(L.Pick("Пригласить участников", "Invite members"), L.Pick("Код чата действует 7 дней. Любой, кто его получит, сможет войти в чат. Новый код отменит предыдущее приглашение.",
            "Anyone with the code can join for 7 days. Creating a new code replaces the previous invitation."),
            L.Pick("Создать код чата", "Create code"), async () =>
            {
                var invite = await account!.InviteCode(id);
                var expiry = DateTimeOffset.FromUnixTimeMilliseconds(invite.ExpiresAt).LocalDateTime;
                Dialog(L.Pick("Код чата", "Chat code"), L.Pick($"Отправьте этот код друзьям. После входа в аккаунт им нужно нажать «Войти по коду» и проверить название чата.\n\nКод действует до {expiry:dd.MM.yyyy в HH:mm} по вашему времени.",
                    $"Send this code to your friends. Once signed in, they can select “Join with a code” and check the chat name.\n\nExpires on {expiry:yyyy-MM-dd} at {expiry:HH:mm} local time."),
                    L.Pick("Скопировать код", "Copy code"), () =>
                    {
                        Clipboard.SetText(invite.Code);
                        Dismiss();
                        ShowNotice(L.Pick("Код чата скопирован. Отправьте его приглашённым участникам.",
                            "Chat code copied. Send it to the people you want to invite."));
                        return Task.CompletedTask;
                    }, maxLength: 19);
                Field.Background = Color("Tint");
                Entry.Foreground = Color("Accent");
                Entry.FontFamily = new FontFamily("Consolas");
                Entry.TextAlignment = TextAlignment.Center;
                Entry.FontSize = 26;
                Entry.Text = invite.Code;
                Entry.IsReadOnly = true;
                Alternate.Content = L.Pick("Закрыть", "Close");
            }, alternate: owner ? L.Pick("Отозвать приглашение", "Revoke invitation") : null, secondary: !owner ? null : () =>
            {
                Dialog(L.Pick("Отозвать приглашение?", "Revoke invitation?"), L.Pick("По этому коду или прежней ссылке больше нельзя будет войти. Текущие участники сохранят доступ.",
                    "The code and any previous invitation link will stop working. Current members will keep their access."), L.Pick("Отозвать", "Revoke"), async () =>
                {
                    await account!.Revoke(id);
                    Dismiss();
                    ShowNotice(L.Pick("Приглашение отозвано.", "Invitation revoked."));
                });
                return Task.CompletedTask;
            });
    }

    private void ShowMembers(object sender, RoutedEventArgs e) => PeopleDialog(false);
    private void ChooseRecipient(object sender, RoutedEventArgs e) => PeopleDialog(true);
    private void PeopleDialog(bool recipient)
    {
        if (current?.IsVault != false) return;
        Dialog(recipient ? L.Pick("Кому отправить?", "Choose a recipient") : L.Pick("Участники чата", "Chat members"),
            recipient ? L.Pick("Личное сообщение и файл увидите только вы и выбранный участник.",
                "Only you and the selected member can see the private message and its attachment.") : L.Pick("Нажмите на имя другого участника, чтобы написать лично.",
                "Select another member to send them a private message."));
        PeopleScroll.Visibility = Visibility.Visible;
        void Add(Person? person, string label)
        {
            var button = new Button
            {
                Style = Look(recipient && person?.Id == selected?.Id ? "Soft" : "Bare"),
                Content = new TextBlock { Text = label },
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 9, 12, 9),
                IsEnabled = person?.Id != me.Id
            };
            button.Click += (_, _) => { selected = person; DisplayRecipient(); Dismiss(); };
            People.Children.Add(button);
        }
        if (recipient) Add(null, L.Pick("Всем в чате", "Everyone in this chat"));
        foreach (var member in members)
        {
            if (recipient && member.Id == me.Id) continue;
            Add(member, Display(member) + (member.Id == me.Id ? L.Pick(" · Вы", " · You") : "") + (member.Id == current!.OwnerId ? L.Pick(" · Владелец", " · Owner") : ""));
        }
        PeopleScroll.ScrollToTop();
    }

    private void DisplayRecipient()
    {
        var label = selected == null ? L.Pick("Всем в чате", "Everyone in this chat") : L.Pick("Лично · ", "Private · ") + Display(selected);
        Recipient.Content = Short(label, 38) + "   ⌄";
        Recipient.ToolTip = label + L.Pick(" · Изменить получателя", " · Change recipient");
        Recipient.Background = selected == null ? Color("Tint") : Color("Primary");
        Recipient.Foreground = selected == null ? Color("Accent") : System.Windows.Media.Brushes.White;
    }
}
