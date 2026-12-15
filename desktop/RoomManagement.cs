using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SharedChat;

public partial class MainWindow
{
    private RoomSettings? roomSettings;

    private void RequireRoomPermission(bool direct, bool hasFile, string text) =>
        roomSettings?.Permissions.RequireSend(direct, hasFile, text);

    private void ApplyRoomSettings(RoomSettings? settings)
    {
        string? previous = roomSettings?.Theme;
        roomSettings = current is { IsVault: false } ? settings : null;
        if (previous != roomSettings?.Theme) ApplyRoomTheme();
        AttachmentButton.IsEnabled = VoiceButton.IsEnabled = roomSettings?.Permissions.Files != false;
        if (current is not { IsVault: false } room) return;
        Invite.Visibility = Vis(room.OwnerId == me.Id || roomSettings?.Permissions.Invite == true);
        if (roomSettings == null || room.Name == roomSettings.Name) return;
        var renamed = room with { Name = roomSettings.Name };
        current = renamed;
        chats = chats.Select(c => c.Id == room.Id ? renamed : c).ToArray();
        ChatTitle.Text = renamed.Name;
        ChatTitle.ToolTip = renamed.Name;
        ChatInitial.Text = Initial(renamed.Name);
        RenderRooms();
        RefreshClassic();
    }

    private async Task HandleRoomRemoval()
    {
        if (current is not { IsVault: false } removed) return;
        chats = chats.Where(r => r.Id != removed.Id).ToArray();
        // SelectChat clears the composer, active tools and history and saves the previous draft.
        // Drop only that room's draft. Never switch an active composer to an unrelated chat.
        await SelectChat(null);
        drafts.Remove(removed.Id);
    }

    private Brush RoomTint(string theme)
    {
        string? hex = theme switch
        {
            "ocean" => DarkTheme ? "#132E40" : "#E0F2FC",
            "forest" => DarkTheme ? "#16352D" : "#E1F4E8",
            "sunset" => DarkTheme ? "#40282D" : "#FFEADF",
            "lavender" => DarkTheme ? "#302648" : "#EFE7FF",
            _ => null
        };
        return hex == null ? Color("Canvas") : (Brush)new BrushConverter().ConvertFromInvariantString(hex)!;
    }

    private void ApplyRoomTheme()
    {
        if (roomSettings == null || roomSettings.Theme == "default")
            ConversationSurface.SetResourceReference(Panel.BackgroundProperty, "Canvas");
        else ConversationSurface.Background = RoomTint(roomSettings.Theme);
    }

    private static (string Key, string Label)[] RoomThemes() =>
    [
        ("default", L.Pick("Обычный", "Default")), ("ocean", L.Pick("Океан", "Ocean")),
        ("forest", L.Pick("Лес", "Forest")), ("sunset", L.Pick("Закат", "Sunset")),
        ("lavender", L.Pick("Сирень", "Lavender"))
    ];

    private static (string Key, string Label)[] RoomActions() =>
    [
        ("post", L.Pick("Общие сообщения", "Group messages")),
        ("direct", L.Pick("Личные сообщения", "Private messages")),
        ("files", L.Pick("Отправка файлов", "Sharing files")),
        ("ai", L.Pick("ИИ и задания", "AI messages and tasks")),
        ("invite", L.Pick("Создание приглашений", "Creating invitations"))
    ];

    private TextBlock RoomLabel(string label) => new()
    {
        Text = label, Style = Look("Small"), Margin = new Thickness(0, 7, 0, 4)
    };

    private void OnEmoji(object sender, RoutedEventArgs e)
    {
        if (current == null || working || Shade.IsVisible) return;
        string id = current.Id, draft = Draft.Text;
        int start = Draft.SelectionStart, length = Draft.SelectionLength;
        Dialog(L.Pick("Добавить эмодзи", "Add emoji"),
            L.Pick("Выберите эмодзи для вставки в сообщение.", "Choose an emoji to insert in your message."));
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();

        void Palette(IEnumerable<string> emojis)
        {
            var panel = new WrapPanel();
            foreach (string emoji in emojis)
            {
                var button = new Button
                {
                    Style = Look("Bare"), Width = 45, Height = 42, FontSize = 23,
                    Padding = new Thickness(1), FontFamily = new FontFamily("Segoe UI Emoji"),
                    Foreground = Color("Ink"), Content = emoji
                };
                AutomationProperties.SetName(button, emoji);
                button.Click += (_, _) =>
                {
                    if (current?.Id != id || Draft.Text != draft) { Dismiss(); return; }
                    if (Draft.MaxLength > 0 && draft.Length - length + emoji.Length > Draft.MaxLength)
                    {
                        ShowNotice(L.Pick("Сократите сообщение, чтобы добавить эмодзи.", "Shorten your message to add an emoji."));
                        return;
                    }
                    Dismiss();
                    Draft.Select(start, length);
                    Draft.SelectedText = emoji;
                    Draft.CaretIndex = start + emoji.Length;
                };
                panel.Children.Add(button);
            }
            People.Children.Add(panel);
        }

        string[] custom = roomSettings?.Emojis ?? [];
        if (custom.Length > 0)
        {
            People.Children.Add(RoomLabel(L.Pick("В этом чате", "In this chat")));
            Palette(custom);
            People.Children.Add(RoomLabel(L.Pick("Основные", "Standard")));
        }
        Palette("😀 😅 😂 🥰 😎 🤔 😉 🙃 😮 😢 😡 😴 👍 👏 🙏 🤝 👋 💪 ❤️ 🔥 🎉 ✨ 💡 🚀 ✅ ❌ 👀 📌 💯 ☕ 🐱 🌍".Split(' ').Except(custom));
    }

    private async void OnManageRoom(object sender, RoutedEventArgs e)
    {
        if (current?.IsVault != false || account == null || Shade.IsVisible) return;
        string id = current.Id;
        await Run(async () =>
        {
            // Read the permissions and the people they apply to from the same history snapshot.
            try { await Refresh(); }
            catch (ChatError ex) when (ex.RoomUnavailable && current?.Id == id)
            {
                await HandleRoomRemoval();
                throw;
            }
            if (closed || current?.Id != id) return;
            if (roomSettings == null)
                throw new ChatError(L.Pick("Настройки чата пока недоступны на этом сервере.",
                    "Chat settings are unavailable on this server."));
            if (current.OwnerId == me.Id && roomSettings.Defaults != null && roomSettings.Overrides != null)
                EditRoom(current, roomSettings);
            else ShowMyRoomAccess(roomSettings);
        });
    }

    private void ShowMyRoomAccess(RoomSettings settings)
    {
        string theme = RoomThemes().FirstOrDefault(t => t.Key == settings.Theme).Label;
        Dialog(L.Pick("Мои права в чате", "My chat permissions"),
            L.Pick($"Фон беседы «{theme}». Права меняет владелец чата.", $"The chat theme is {theme}. The owner manages permissions."));
        var allowed = settings.Permissions.Values();
        foreach (var (key, label) in RoomActions())
        {
            var line = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            var status = new TextBlock
            {
                Text = allowed[key] ? L.Pick("Разрешено", "Allowed") : L.Pick("Запрещено", "Blocked"),
                Foreground = Color(allowed[key] ? "Accent" : "Muted"), FontWeight = FontWeights.SemiBold
            };
            DockPanel.SetDock(status, Dock.Right);
            line.Children.Add(status);
            line.Children.Add(new TextBlock { Text = label });
            People.Children.Add(line);
        }
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
    }

    private void EditRoom(Room room, RoomSettings snapshot)
    {
        var edit = new RoomEdit(snapshot);
        string theme = snapshot.Theme;
        var form = new StackPanel();
        var tabs = new UniformGrid { Columns = 3 };
        form.Children.Add(tabs);
        var appearance = new StackPanel();
        var permissions = PermissionEditor(room, edit);
        form.Children.Add(appearance);
        form.Children.Add(permissions);
        var styleTab = new Button { Content = L.Pick("Оформление", "Appearance") };
        var accessTab = new Button { Content = L.Pick("Права", "Permissions") };
        var delete = new Button
        {
            Content = L.Pick("Удалить…", "Delete…"), Style = Look("Bare"),
            Foreground = DarkTheme ? Brushes.LightSalmon : Brushes.Firebrick
        };
        tabs.Children.Add(styleTab);
        tabs.Children.Add(accessTab);
        tabs.Children.Add(delete);
        void ChangeTab(bool showAccess)
        {
            styleTab.Style = Look(showAccess ? "Bare" : "Soft");
            accessTab.Style = Look(showAccess ? "Soft" : "Bare");
            appearance.Visibility = Vis(!showAccess);
            permissions.Visibility = Vis(showAccess);
            PeopleScroll.ScrollToTop();
        }
        styleTab.Click += (_, _) => ChangeTab(false);
        accessTab.Click += (_, _) => ChangeTab(true);
        ChangeTab(false);

        TextBox Input(string title, string value, int limit)
        {
            var field = new TextBox { MaxLength = limit, Text = value, MinHeight = 24 };
            AutomationProperties.SetName(field, title);
            appearance.Children.Add(RoomLabel(title));
            appearance.Children.Add(new Border { Style = Look("Round"), Padding = new Thickness(9, 5, 9, 5), Child = field });
            return field;
        }
        var name = Input(L.Pick("Название", "Name"), snapshot.Name, 64);
        appearance.Children.Add(RoomLabel(L.Pick("Фон беседы для всех", "Chat background for everyone")));
        var options = new UniformGrid { Columns = 5 };
        appearance.Children.Add(options);
        void MarkTheme()
        {
            foreach (Button button in options.Children)
            {
                bool chosen = (string)button.Tag == theme;
                button.BorderBrush = Color(chosen ? "Accent" : "Outline");
                AutomationProperties.SetItemStatus(button, chosen ? L.Pick("Выбрано", "Selected") : "");
            }
        }
        foreach (var (key, label) in RoomThemes())
        {
            var swatch = new Button
            {
                Style = Look("Bare"), Background = RoomTint(key), Foreground = Color("Ink"),
                BorderThickness = new Thickness(2), Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(1, 0, 1, 0),
                FontSize = 12, Content = label, Tag = key
            };
            swatch.Click += (_, _) => { theme = key; MarkTheme(); };
            options.Children.Add(swatch);
        }
        MarkTheme();
        var emojis = Input(L.Pick("Эмодзи чата · до 24 · вставка через Win + .",
            "Chat emoji · up to 24 · insert with Win + ."), string.Join(" ", snapshot.Emojis), 2048);
        emojis.FontFamily = new FontFamily("Segoe UI Emoji");
        emojis.FontSize = 18;
        emojis.TextWrapping = TextWrapping.Wrap;

        void Open()
        {
            Dialog(L.Pick("Управление чатом", "Manage chat"),
                L.Pick("Изменения увидят все участники.", "Changes apply to all members."),
                L.Pick("Сохранить", "Save"), async () =>
                {
                    if (current?.Id != room.Id || account == null) { Dismiss(); return; }
                    var changes = edit.Changes(room.Id, name.Text, theme, emojis.Text);
                    if (changes == null) { Dismiss(); return; }
                    var updated = await account.UpdateRoom(changes);
                    if (closed || current?.Id != room.Id) return;
                    ApplyRoomSettings(updated);
                    Dismiss();
                    ShowNotice(L.Pick("Настройки чата сохранены.", "Chat settings saved."));
                });
            People.Children.Add(form);
            PeopleScroll.Visibility = Visibility.Visible;
            PeopleScroll.ScrollToTop();
        }
        delete.Click += (_, _) => ConfirmRoomDeletion(room, snapshot, Open);
        Open();
    }

    private StackPanel PermissionEditor(Room room, RoomEdit edit)
    {
        var panel = new StackPanel();
        var users = members.Where(person => person.Id != room.OwnerId).ToArray();
        string all = L.Pick("Общие правила для участников", "Default member permissions");
        string MemberLabel(Person user) => L.Pick("Участник · ", "Member · ") + Display(user);
        var target = new ComboBox
        {
            ItemsSource = new[] { all }.Concat(users.Select(MemberLabel)).ToArray(), SelectedIndex = 0,
            Margin = new Thickness(0, 9, 0, 5), MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(target, L.Pick("Для кого действуют права", "Set permissions for"));
        panel.Children.Add(target);
        var options = new StackPanel();
        panel.Children.Add(options);
        panel.Children.Add(RoomLabel(L.Pick("При запрете приглашений прежний код отменяется.",
            "Revoking invite permissions cancels the existing code.")));
        void ShowRules()
        {
            string? user = target.SelectedIndex > 0 ? users[target.SelectedIndex - 1].Id : null;
            options.Children.Clear();
            foreach (var (key, label) in RoomActions())
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var selector = new ComboBox { Width = 178, MinHeight = 29, VerticalContentAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(selector, label);
                selector.Items.Add(L.Pick("Разрешить", "Allow"));
                selector.Items.Add(L.Pick("Запретить", "Deny"));
                if (user != null)
                    selector.Items.Add(edit.Defaults[key] ? L.Pick("Как у всех · да", "Inherit · allow") : L.Pick("Как у всех · нет", "Inherit · deny"));
                bool? value = user == null ? edit.Defaults[key] : edit.Get(user, key);
                selector.SelectedIndex = value switch { true => 0, false => 1, null => 2 };
                selector.SelectionChanged += (_, _) =>
                {
                    if (selector.SelectedIndex < 0) return;
                    if (user == null) edit.Defaults[key] = selector.SelectedIndex == 0;
                    else edit.Set(user, key, selector.SelectedIndex == 2 ? null : selector.SelectedIndex == 0);
                };
                DockPanel.SetDock(selector, Dock.Right);
                row.Children.Add(selector);
                row.Children.Add(new TextBlock { Text = label, FontSize = 14 });
                options.Children.Add(row);
            }
        }
        target.SelectionChanged += (_, _) => ShowRules();
        ShowRules();
        return panel;
    }

    private void ConfirmRoomDeletion(Room room, RoomSettings snapshot, Action back)
    {
        Dialog(L.Pick("Удалить чат для всех?", "Delete chat for everyone?"),
            L.Pick($"Участники потеряют доступ к переписке и файлам. Это действие нельзя отменить. Для подтверждения введите название чата.\n\n{snapshot.Name}",
                $"Members will lose access to the messages and files. This cannot be undone. Type the chat name to confirm.\n\n{snapshot.Name}"),
            L.Pick("Удалить чат", "Delete chat"), async () =>
            {
                if (current?.Id != room.Id || current.OwnerId != me.Id || account == null) { Dismiss(); return; }
                if (!String.Equals(Entry.Text, snapshot.Name, StringComparison.Ordinal))
                    throw new ChatError(L.Pick("Введите название чата в точности как показано.", "Type the chat name exactly as shown."));
                await account.DeleteRoom(room.Id, snapshot.Version, Entry.Text);
                if (closed || current?.Id != room.Id) return;
                Dismiss();
                await HandleRoomRemoval();
                ShowNotice(L.Pick("Чат удалён.", "Chat deleted."));
            }, maxLength: 64, alternate: L.Pick("Назад", "Back"), secondary: () => { back(); return Task.CompletedTask; });
        AutomationProperties.SetName(Entry, L.Pick("Название удаляемого чата", "Chat name to confirm deletion"));
    }
}
