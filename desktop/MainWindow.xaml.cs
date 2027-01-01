using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SharedChat;

public partial class MainWindow : Window
{
    private ChatService? account;
    private Person me = null!;
    private Room[] chats = [];
    private Room? current;
    private Person[] members = [];
    private Person? selected;
    private LocalFile? attachment;
    private Outgoing? retry;
    private readonly List<ChatMessage> messages = [];
    private readonly Dictionary<string, (string Text, Person? Selected, LocalFile? File, Outgoing? Retry)> drafts = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private CancellationTokenSource? activePoll;
    private bool working;
    private bool closed;
    private bool lost, connectionRevoked;
    private bool hasEarlier;
    private static Visibility Vis(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private Brush Color(string key) => (Brush)FindResource(key);
    private Style Look(string key) => (Style)FindResource(key);
    private static string Initial(string text) => string.IsNullOrWhiteSpace(text) ? "#" : StringInfo.GetNextTextElement(text.Trim()).ToUpperInvariant();
    private static string Short(string value, int length) =>
        value.Length <= length ? value : value[..length] + "…";
    private string Display(Person person) => members.Count(x => x.Name == person.Name) > 1
        ? person.Name + " · " + person.Id[^Math.Min(6, person.Id.Length)..] : person.Name;
    private string PersonName(string id) =>
        me.Id == id ? L.Pick("Вы", "You") : members.FirstOrDefault(x => x.Id == id) is Person p ? Display(p) : L.Pick("Участник", "Member");
    private static string Bytes(long n)
    {
        var culture = CultureInfo.GetCultureInfo(L.Pick("ru-RU", "en-US"));
        return n switch
        {
            < 1024 => n.ToString(culture) + L.Pick(" Б", " B"),
            < 1048576 => (n / 1024d).ToString("N1", culture) + L.Pick(" КиБ", " KiB"),
            < 1073741824L => (n / 1048576d).ToString("N1", culture) + L.Pick(" МиБ", " MiB"),
            _ => (n / 1073741824d).ToString("N2", culture) + L.Pick(" ГиБ", " GiB")
        };
    }

    public MainWindow()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        if (area.Width > 0 && area.Height > 0)
        {
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
        }
        ApplyLanguage();
        ApplyLabels();
        InitializeSettings();
        PreviewKeyDown += SearchKey;
        Closing += (_, args) =>
        {
            if (transfer == null) return;
            args.Cancel = true;
            closeAfterTransfer = true;
            CancelTransfer(this, new RoutedEventArgs());
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape && transfer != null)
            {
                args.Handled = true;
                CancelTransfer(this, args);
            }
        };
        timer.Tick += async (_, _) => await Poll();
        Activated += (_, _) => ConfirmTaskDelivery();
        noticeTimer.Tick += HideNotice;
        Scroller.ScrollChanged += (_, _) =>
        {
            if (NearEnd) ToBottom.Visibility = Visibility.Collapsed;
        };
    }

    private void OnLayoutSize(object sender, SizeChangedEventArgs e)
    {
        // Sizes are device-independent. Only shrink the entire layout if even compact
        // mode would not fit in the monitor's available work area.
        var viewport = e.NewSize;
        if (viewport.Width <= 0 || viewport.Height <= 0) return;
        double scale = Math.Min(1, Math.Min(viewport.Width / 680, viewport.Height / 388));
        LayoutRoot.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
        double width = viewport.Width / scale, height = viewport.Height / scale;
        bool narrow = width < 910, compact = height < 570, shortView = height < 495;
        SideWidth.Width = new GridLength(narrow ? 232 : 282);
        Sidebar.Margin = new Thickness(narrow ? 10 : 14, 0, narrow ? 10 : 14, 0);
        ShellBrand.FontSize = narrow ? 14 : 17;
        BrandIcon.Visibility = Vis(!narrow && !shortView);
        BrandRow.Margin = new Thickness(3, shortView ? 3 : compact ? 7 : 16, 0, shortView ? 4 : compact ? 7 : 15);
        NewChatButton.MinHeight = JoinChatButton.MinHeight = shortView ? 32 : 38;
        NewChatButton.FontSize = JoinChatButton.FontSize = narrow ? 13 : 14;
        NewChatButton.Padding = JoinChatButton.Padding = new Thickness(2, 4, 2, 4);
        AddRoomIcon.Visibility = Vis(!narrow);
        JoinRoomIcon.Visibility = Vis(!narrow && !L.English);
        FilterRow.Margin = new Thickness(0, compact ? 5 : 12, 0, compact ? 5 : 10);
        VaultButton.MinHeight = HelpButton.MinHeight = ShellUpdates.MinHeight = shortView ? 29 : compact ? 32 : 37;
        VaultButton.FontSize = HelpButton.FontSize = ShellUpdates.FontSize = narrow ? 13 : 14;
        AccountFoot.Padding = new Thickness(2, compact ? 4 : 11, 0, compact ? 4 : 11);
        Tools.Margin = compact ? new Thickness(0, 3, 0, 4) : new Thickness(0, 8, 0, 12);
        SettingsButton.MinHeight = TutorialButton.MinHeight = compact ? 31 : 36;
        LoginArt.Margin = narrow || compact ? new Thickness(20) : new Thickness(34, 32, 34, 36);
        LoginArea.Margin = narrow || compact ? new Thickness(16, 10, 16, 10) : new Thickness(32, 15, 32, 15);
        WelcomeTag.FontSize = narrow || compact ? 22 : 28;
        WelcomeDetails.FontSize = narrow || compact ? 14 : 16;
        ConfigureChatHeader(width, height);
        Composer.Margin = narrow || compact ? new Thickness(10, 3, 10, 6) : new Thickness(18, 5, 18, 11);
        ComposerHelp.Visibility = Vis(!compact);
        Draft.MaxHeight = shortView ? 52 : compact ? 76 : 116;
        Scroller.Padding = new Thickness(narrow ? 12 : 22, shortView ? 6 : 12, narrow ? 12 : 22, shortView ? 6 : 12);
        VaultExample.Visibility = Vis(!compact);
        VaultGuide.Padding = compact ? new Thickness(12, 6, 12, 3) : new Thickness(14, 12, 14, 12);
        VaultGuide.Margin = compact ? new Thickness(12, 6, 12, 0) : new Thickness(20, 14, 20, 0);
        BlankIcon.Visibility = Vis(!compact);
    }

    private double shellWidth, shellHeight;
    private bool duoNeedsStatus;
    private void ConfigureChatHeader(double width, double height)
    {
        shellWidth = width;
        shellHeight = height;
        var roomWidth = width - SideWidth.Width.Value;
        bool inline = roomWidth >= 630 && !duoNeedsStatus && DuoStrip.Visibility == Visibility.Visible;
        bool compact = height < 540;
        Grid.SetColumnSpan(ChatHeader, inline ? 1 : 2);
        Grid.SetRow(DuoStrip, inline ? 0 : 1);
        Grid.SetColumn(DuoStrip, inline ? 1 : 0);
        Grid.SetColumnSpan(DuoStrip, inline ? 1 : 2);
        DuoStatus.Visibility = Vis(!inline);
        DuoDetail.Visibility = Vis(!compact || duoNeedsStatus);
        DuoButton.Margin = inline ? new Thickness() : new Thickness(0, 0, 10, 0);
        DuoButton.MinHeight = compact ? 33 : 38;
        DuoStrip.Padding = inline ? new Thickness(4, 0, 16, 0) : new Thickness(12, 4, 12, 5);
        ChatHeader.Padding = new Thickness(roomWidth < 620 ? 10 : 18, compact ? 5 : 10, inline ? 4 : 12, compact ? 5 : 10);
        double free = roomWidth - (inline ? 158 : 0);
        ManageRoomLabel.Visibility = Vis(free >= 880);
        WallpaperLabel.Visibility = Vis(free >= (L.English ? 830 : 765));
        InviteLabel.Visibility = Vis(free >= 660);
        AgentTasksLabel.Visibility = Vis(free >= 535);
    }

    private void ApplyRoomFilter()
    {
        if (Rooms == null || ChatFilter == null) return;
        var query = ChatFilter.Text.Trim();
        ClearFilter.Visibility = Vis(ChatFilter.Text.Length > 0);
        RoomsLabel.Visibility = Vis(ChatFilter.Text.Length == 0);
        int matches = 0;
        foreach (var item in Rooms.Children.OfType<Button>())
        {
            bool match = query.Length == 0 || item.Tag is string name && name.Contains(query, StringComparison.OrdinalIgnoreCase);
            item.Visibility = Vis(match);
            if (match) matches++;
        }
        FilterEmpty.Text = query.Length == 0
            ? L.Pick("Создайте чат или войдите по коду.", "Create a chat or join with a code.")
            : L.Pick("Нет чатов с таким названием", "No matching chats");
        FilterEmpty.Visibility = Vis(matches == 0);
    }

    private void ChatFilterChanged(object sender, TextChangedEventArgs args)
    {
        ApplyRoomFilter();
        ChatList?.ScrollToTop();
    }

    private void ClearChatFilter(object sender, RoutedEventArgs args)
    {
        ChatFilter.Clear();
        ChatFilter.Focus();
    }

    private void ChatFilterKey(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (ChatFilter.Text.Length > 0) ChatFilter.Clear();
            else if (Draft.IsVisible && Draft.IsEnabled) Draft.Focus();
        }
        if (e.Key is not (Key.Down or Key.Enter)) return;
        var first = Rooms.Children.OfType<Button>().FirstOrDefault(c => c.Visibility == Visibility.Visible && c.IsEnabled);
        e.Handled = true;
        if (first == null || e.IsRepeat) return;
        if (e.Key == Key.Down) first.Focus();
        else first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private bool SearchKeyAvailable(Key key) =>
        !preferences.Shortcuts.Values.Contains(new KeyChord(key, ModifierKeys.Control));

    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || working || closed || transfer != null || classicJob != null || TutorialOpen ||
            Shade.IsVisible || !Shell.IsVisible || !Shell.IsEnabled || e.KeyboardDevice.Modifiers != ModifierKeys.Control ||
            e.Key is not (Key.F or Key.K) || !SearchKeyAvailable(e.Key)) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (e.Key == Key.F && FindInChat.IsVisible && FindInChat.IsEnabled) SearchMessages(FindInChat, e);
        else { ChatFilter.Focus(); ChatFilter.SelectAll(); }
    }

    private void OnShadeVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Shade.IsVisible) DialogBodyScroll.ScrollToTop();
    }

    private void RefreshShortcutLabels()
    {
        static void Hint(Button button, string name, string shortcut)
        {
            button.ToolTip = $"{name} ({shortcut})";
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAcceleratorKey(button, shortcut);
        }

        string search = L.Pick("Поиск в загруженных сообщениях", "Search loaded messages");
        string findKey = SearchKeyAvailable(Key.F) ? "Ctrl+F" : "";
        FindInChat.ToolTip = search + (findKey == "" ? "" : " (" + findKey + ")");
        AutomationProperties.SetName(FindInChat, search);
        AutomationProperties.SetAcceleratorKey(FindInChat, findKey);
        string filterKey = SearchKeyAvailable(Key.K) ? "Ctrl+K" : "";
        ChatFilter.ToolTip = RoomsLabel.Text + (filterKey == "" ? "" : " (" + filterKey + ")");
        AutomationProperties.SetAcceleratorKey(ChatFilter, filterKey);
        Hint(SettingsButton, SettingsLabel.Text, ShortcutText(ChatAction.Settings));
        Hint(SignInSettings, SettingsLabel.Text, ShortcutText(ChatAction.Settings));
        Hint(TutorialButton, TutorialLabel.Text, ShortcutText(ChatAction.Tutorial));
        Hint(SignInTutorial, SignInTutorialLabel.Text, ShortcutText(ChatAction.Tutorial));
        Hint(VoiceButton, L.Pick("Записать голосовое сообщение · до 5 мин", "Record a voice message · up to 5 min"), ShortcutText(ChatAction.Voice));
        Hint(PasteAnswerButton, L.Pick("Вставить скриншот или текст, например ответ из ChatGPT Classic",
            "Paste a screenshot or text, such as a reply from ChatGPT Classic"), ShortcutText(ChatAction.Paste));
        bool vault = current?.IsVault == true;
        string submit = vault ? L.Pick("Сохранить в личной папке", "Save to AI Files") : L.Pick("Отправить", "Send");
        string shortcut = ShortcutText(ChatAction.Send);
        Hint(SendButton, submit, shortcut);
        ComposerHelp.Text = shortcut + (vault ? L.Pick(" для сохранения", " to save") : L.Pick(" для отправки", " to send")) +
            "  ·  " + ShortcutText(ChatAction.NewLine) + L.Pick(" для новой строки  ·  Файл до 4 ГиБ",
                " for a new line  ·  Files up to 4 GiB");
    }

    private void ApplyLabels()
    {
        ApplyUpdateLabels();
        SignInLanguage.ToolTip = ShellLanguage.ToolTip = L.Pick("Switch to English", "Переключиться на русский");
        LoginBrand.Text = ShellBrand.Text = L.Pick("Общий чат GPT", "Shared GPT Chat");
#if SHARED_GPT_PREVIEW
        ShellBrand.ToolTip = LoginBrand.ToolTip = Title;
#endif
        WelcomeTag.Text = L.Pick("Общайтесь вместе", "Chat together");
        WelcomeDetails.Text = L.Pick(
            "Приглашайте друзей по коду чата. Делитесь файлами и ответами ИИ со всем чатом или лично.",
            "Invite friends with a chat code. Share files and AI responses with everyone or send them privately.");
        LoginTitle.Text = L.Pick("Вход в приложение", "Sign in");
        LoginIntro.Text = L.Pick("Войдите под своим аккаунтом ChatGPT в браузере и нажмите «Получить код».",
            "Sign in with your ChatGPT account in the browser and get a one-time code.");
        LoginButtonLabel.Text = L.Pick("Войти через ChatGPT", "Sign in with ChatGPT");
        AutomationProperties.SetName(LoginButton, LoginButtonLabel.Text);
        CodeLabel.Text = L.Pick("Одноразовый код входа в аккаунт", "One-time sign-in code");
        AutomationProperties.SetName(Code, CodeLabel.Text);
        CodeHint.Text = L.Pick("10 символов", "10 characters");
        LoginHint.Text = LoginCodeHelp;
        PasteCodeButton.Content = PasteInvitation.Content = L.Pick("Вставить", "Paste");
        Connect.Content = L.Pick("Продолжить", "Continue");
        Restore.Content = L.Pick("Повторить подключение", "Reconnect");

        NewChatLabel.Text = L.Pick("Новый чат", "New chat");
        JoinChatLabel.Text = L.Pick("Войти по коду", "Join with a code");
        VaultLabel.Text = L.Pick("Файлы для ИИ", "AI Files");
        AutomationProperties.SetName(NewChatButton, NewChatLabel.Text);
        AutomationProperties.SetName(JoinChatButton, JoinChatLabel.Text);
        AutomationProperties.SetName(VaultButton, VaultLabel.Text);
        VaultButton.ToolTip = L.Pick("Открыть личную папку для передачи файлов через ИИ", "Open your private folder for sharing files via AI");
        string refresh = L.Pick("Обновить список чатов", "Refresh chats");
        ReloadButton.ToolTip = refresh;
        AutomationProperties.SetName(ReloadButton, refresh);
        RoomsLabel.Text = L.Pick("Поиск чатов", "Search chats");
        AutomationProperties.SetName(ChatFilter, RoomsLabel.Text);
        ClearFilter.ToolTip = L.Pick("Очистить поиск", "Clear search");
        AutomationProperties.SetName(ClearFilter, (string)ClearFilter.ToolTip);
        LogoutButton.ToolTip = L.Pick("Выйти из аккаунта на этом устройстве", "Sign out on this device");
        AutomationProperties.SetName(LogoutButton, L.Pick("Выйти", "Sign out"));
        AccountLabel.Text = L.Pick("Мой аккаунт", "My account");
        HelpButton.Content = L.Pick("ChatGPT Classic и Codex", "ChatGPT Classic and Codex");
        HelpButton.ToolTip = L.Pick("Подключить или отключить помощника", "Connect or disconnect an assistant");
        SettingsLabel.Text = L.Pick("Настройки", "Settings");
        TutorialLabel.Text = L.Pick("Обучение", "Tutorial");
        SignInTutorialLabel.Text = L.Pick("Пройти обучение", "Start tutorial");
        WelcomeHeader.Text = L.Pick("Начните общение", "Start a conversation");
        WelcomeIntro.Text = L.Pick(
            "Создайте чат и поделитесь его кодом. Если вас уже пригласили, введите код от владельца чата.",
            "Create a chat and share the code. If you have an invitation, enter the code from the chat owner.");
        WelcomeCreate.Content = L.Pick("Создать чат", "Create chat");
        WelcomeJoin.Content = JoinChatLabel.Text;

        InviteLabel.Text = L.Pick("Пригласить", "Invite");
        ManageRoomLabel.Text = L.Pick("Управление", "Manage chat");
        AgentTasksLabel.Text = L.Pick("Задания ИИ", "AI tasks");
        UpdateDuoStrip();
        Invite.ToolTip = InviteLabel.Text;
        WallpaperLabel.Text = L.Pick("Фон", "Background");
        WallpaperButton.ToolTip = L.Pick("Фон для меня", "My background");
        AutomationProperties.SetName(WallpaperButton, WallpaperLabel.Text);
        ManageRoomButton.ToolTip = L.Pick("Управление беседой и правами участников", "Manage this chat and member permissions");
        AgentTasksButton.ToolTip = L.Pick("Задания ИИ в этой беседе", "AI tasks in this chat");
        EmojiButton.ToolTip = L.Pick("Добавить эмодзи", "Add emoji");
        AutomationProperties.SetName(ManageRoomButton, ManageRoomLabel.Text);
        AutomationProperties.SetName(AgentTasksButton, AgentTasksLabel.Text);
        AutomationProperties.SetName(EmojiButton, (string)EmojiButton.ToolTip);
        AutomationProperties.SetName(Invite, InviteLabel.Text);
        Members.Content = L.Pick("Участники", "Members");
        VaultSubtitle.Text = L.Pick("Личная папка для вас и подключённого ИИ", "Private to you and your connected AI");
        VaultHowTo.Text = L.Pick("Как отправить файл лично", "Send a file privately");
        VaultExample.Text = L.Pick(
            "Сохраните файл здесь. Откройте нужный чат, подключите Classic и напишите «Отправь Анне файл Отчёт.pdf».",
            "Save your file here. Open the chat, connect Classic and type “Send file Report.pdf to Anna”.");
        Earlier.Content = L.Pick("Загрузить предыдущие сообщения", "Load earlier messages");
        EmptyHeading.Text = L.Pick("Пока нет сообщений", "No messages yet");
        BlankHint.Text = L.Pick("Напишите первое сообщение.", "Send the first message.");
        ToBottom.Content = L.Pick("К новым сообщениям", "Jump to latest");
        RemoveFile.ToolTip = L.Pick("Убрать вложение", "Remove attachment");
        RemoveScreenshot.ToolTip = L.Pick("Убрать скриншот", "Remove screenshot");
        AutomationProperties.SetName(RemoveScreenshot, (string)RemoveScreenshot.ToolTip);
        AttachmentButton.ToolTip = L.Pick("Прикрепить файл до 4 ГиБ", "Attach a file up to 4 GiB");
        AutomationProperties.SetName(AttachmentButton, L.Pick("Прикрепить файл", "Attach file"));
        AutomationProperties.SetName(Draft, L.Pick("Сообщение", "Message"));
        DraftHint.Text = L.Pick("Напишите сообщение…", "Write a message…");
        ComposerHelp.ToolTip = L.Pick("Максимальный размер файла — 4 ГиБ (4 294 967 296 байт)", "Maximum file size is 4 GiB (4,294,967,296 bytes)");
        string close = L.Pick("Закрыть", "Close");
        CloseShade.ToolTip = close;
        AutomationProperties.SetName(CloseShade, close);
        AutomationProperties.SetName(Entry, L.Pick("Поле ввода", "Input"));
        StopTransfer.Content = L.Pick("Отменить", "Cancel");
        AutomationProperties.SetName(HideToast, L.Pick("Скрыть уведомление", "Dismiss notification"));
    }

    private static string LoginCodeHelp => L.Pick("Код действует 3 минуты. Никому его не сообщайте.",
        "This code expires in 3 minutes. Keep it private.");

    private void ShowNotice(string text)
    {
        noticeTimer.Stop();
        Notice.Text = text;
        Toast.Visibility = Visibility.Visible;
        noticeTimer.Start();
    }

    private void HideNotice(object? sender, EventArgs e)
    {
        noticeTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        ClearTaskReceipts();
        ClearChatImages();
        closed = true;
        ResetAgentTasks();
        StopUpdateChecks();
        DisconnectClassic();
        activePoll?.Cancel();
        timer.Stop();
        noticeTimer.Stop();
    }

    private void SetEnabled()
    {
        bool modal = Shade.Visibility == Visibility.Visible;
        Shell.IsEnabled = SignIn.IsEnabled = !working && !modal && !TutorialOpen;
        Shade.IsEnabled = !working && !TutorialOpen;
        Busy.Visibility = Vis(working);
    }

    // One foreground operation at a time. Cancel any in-flight refresh before switching rooms or accounts.
    private async Task Run(Func<Task> action, bool focusDraft = false, string failureCode = "app.error",
        [CallerMemberName] string caller = "")
    {
        if (working || closed || TutorialOpen) return;
        activePoll?.Cancel();
        HideNotice(null, EventArgs.Empty);
        working = true;
        SetEnabled();
        long start = Stopwatch.GetTimestamp();
        void Report(Exception ex) => LocalReports.Operation(LocalReports.OperationArea(caller, failureCode), ex,
            (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        try { await action(); }
        catch (ChatError ex)
        {
            Report(ex);
            if (ex.Transient) LocalReports.Event("app.request-failed");
            if (ex.Expired) ResetAccount();
            ShowNotice(ex.Message);
        }
        catch (Exception ex)
        {
            Report(ex);
            if (ex is HttpRequestException or TaskCanceledException or JsonException)
                LocalReports.Event("app.request-failed");
            else LocalReports.Failure(failureCode, ex);
            ShowNotice(ex switch
            {
                HttpRequestException or TaskCanceledException => L.Pick("Нет связи с сервером. Проверьте подключение и повторите попытку.",
                    "Cannot reach the server. Check your connection and try again."),
                JsonException => L.Pick("Не удалось прочитать ответ сервера.", "Could not read the server response."),
                IOException or UnauthorizedAccessException or CryptographicException => L.Pick("Нет доступа к файлу. Проверьте путь и права.",
                    "Cannot access the file. Check its location and permissions."),
                COMException => L.Pick("Буфер обмена недоступен. Попробуйте ещё раз.", "Clipboard unavailable. Try again."),
                _ when failureCode == "task.review-error" => L.Pick(
                    "Не удалось открыть задание. Обновите беседу. Если это повторится, сохраните отчёт в настройках.",
                    "Could not open this task. Refresh the chat. If this happens again, save a report in Settings."),
                _ when failureCode == "task.execute-error" => L.Pick(
                    "Сбой при обработке задания. Проверьте его статус и сохраните отчёт в настройках.",
                    "Task processing failed. Check its status and save a report in Settings."),
                _ when failureCode == "task.reply-error" => L.Pick(
                    "Проверьте статус ответа в беседе, затем сохраните отчёт в настройках.",
                    "Check the reply status in the chat and save a report in Settings."),
                _ => L.Pick("Не удалось выполнить действие. Повторите попытку.", "Could not complete the action. Try again.")
            });
        }
        finally
        {
            working = false;
            SetEnabled();
            if (Shade.IsVisible) FocusDialog();
            else if (focusDraft && Draft.IsVisible) Draft.Focus();
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartUpdateChecks();
        await Run(async () =>
        {
            string? token = SessionStorage.Read();
            if (token != null)
            {
                Restore.Visibility = Visibility.Visible;
                await StartSession(token);
            }
        });
        ShowInstalledNotes();
#if !SHARED_GPT_SMOKE
        if (Updates.UpdateFailed)
            ShowNotice(L.Pick("Обновление не завершено. Закройте другие копии программы и Codex, затем проверьте обновления.",
                "Update interrupted. Close other copies of the app and Codex, then check for updates."));
#endif
    }

    private void OpenLogin(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(ChatService.Origin + "/?desktop=1") { UseShellExecute = true }); }
        catch { ShowNotice(L.Pick($"Откройте {ChatService.Origin}/?desktop=1 в браузере.", $"Open {ChatService.Origin}/?desktop=1 in your browser.")); }
    }

    private string OneTimeCode => ChatService.Compact(Code.Text);
    private void OnCodeChange(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        CodeHint.Visibility = Vis(Code.Text.Length == 0);
        Connect.IsEnabled = OneTimeCode.Length == 10;
        bool invitation = OneTimeCode.Length == 16;
        LoginHint.Text = invitation
            ? L.Pick("Это код чата. Сначала войдите в аккаунт, затем выберите «Войти по коду».",
                "This is a chat code. Sign in first, then select “Join with a code”.")
            : LoginCodeHelp;
        LoginHint.Foreground = Color(invitation ? "Accent" : "Muted");
    }
    private void PasteCode(object sender, RoutedEventArgs e)
    {
        try
        {
            string clipboard = Clipboard.GetText().Trim();
            if (clipboard.Length is < 10 or > 32) { ShowNotice(L.Pick("Скопируйте код входа из 10 символов в браузере.",
                "Copy the 10-character sign-in code from your browser.")); return; }
            Code.Text = clipboard;
            Code.Focus();
            Code.SelectAll();
        }
        catch (COMException) { ShowNotice(L.Pick("Вставьте код с помощью Ctrl + V.", "Paste the code with Ctrl + V.")); }
    }
    private void CodeKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Connect.IsEnabled) { e.Handled = true; OnConnect(sender, e); }
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        await Run(async () =>
        {
            string token = await ChatService.Redeem(OneTimeCode);
            Code.Clear();
            SessionStorage.Save(token);
            Restore.Visibility = Visibility.Visible;
            await StartSession(token);
        }, true);
    }

    private async Task StartSession(string token)
    {
        var client = new ChatService(token);
        var home = await client.Home();
        account = client;
        me = home.Me;
        downloadedFiles = new DownloadedFileIndex(me.Id);
        chats = home.Rooms;
        MyInitial.Text = Initial(me.Name);
        MyName.Text = me.Name;
        MyName.ToolTip = me.Name;
        Restore.Visibility = SignIn.Visibility = Visibility.Collapsed;
        Shell.Visibility = Visibility.Visible;
        timer.Start();
        await SelectChat(chats.FirstOrDefault(r => !r.IsVault));
    }

    private void ResetAccount()
    {
        downloadedFiles = null;
        layoutHistory.Clear();
        ClearTaskReceipts();
        ClearChatImages();
        changesVersion = 0;
        ResetAgentTasks();
        if (TutorialOpen) CloseTutorial();
        timer.Stop();
        activePoll?.Cancel();
        DisconnectClassic();
        account = null;
        current = null;
        ApplyRoomSettings(null);
        me = null!;
        ConnectionLost(false);
        selected = null;
        attachment = null;
        retry = null;
        chats = [];
        members = [];
        messages.Clear();
        drafts.Clear();
        DisplayFile();
        Rooms.Children.Clear();
        ChatFilter.Clear();
        Feed.Children.Clear();
        Code.Clear();
        Draft.Clear();
        MyName.Text = MyInitial.Text = ChatInitial.Text = ChatTitle.Text = "";
        MyName.ToolTip = RemoveFile.Content = Recipient.Content = null;
        Shell.Visibility = Conversation.Visibility = Restore.Visibility = Visibility.Collapsed;
        Welcome.Visibility = SignIn.Visibility = Visibility.Visible;
        Dismiss();
        try { SessionStorage.Forget(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowNotice(L.Pick("Не удалось удалить файл сеанса.", "Could not delete the session file.")); }
    }

    private void OnLogout(object sender, RoutedEventArgs e)
    {
        Dialog(L.Pick("Выйти из аккаунта?", "Sign out?"), L.Pick("Программа и локальный модуль Codex завершат сеанс на этом компьютере. Черновики будут удалены. В браузере вы останетесь в системе.",
            "This will sign you out of this app and its local Codex plugin on this computer and delete your drafts. You’ll stay signed in to your browser."),
            L.Pick("Выйти", "Sign out"), async () =>
            {
                try { await account!.Logout(); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ChatError or JsonException)
                {
                    if (ex is not ChatError { Expired: true })
                        ShowNotice(L.Pick("Локальный сеанс удалён. Сервер не подтвердил отзыв доступа.",
                            "The local session was removed. The server did not confirm that access was revoked."));
                }
                ResetAccount();
            });
    }

    private async void RefreshRooms(object sender, RoutedEventArgs e) =>
        await Run(async () =>
        {
            var home = await account!.Home();
            chats = home.Rooms;
            if (current is { IsVault: false } && !chats.Any(r => r.Id == current.Id))
            {
                await HandleRoomRemoval();
                return;
            }
            if (current == null) await SelectChat(chats.FirstOrDefault(r => !r.IsVault));
            else { RenderRooms(); await Refresh(); }
        });

    private async void OnVault(object sender, RoutedEventArgs e) => await Run(OpenVault, true);

    private async Task OpenVault()
    {
        // Never create a vault as a side effect of logging in or refreshing the chat list.
        var room = await account!.Vault();
        if (!room.IsVault || room.OwnerId != me.Id) throw new ChatError(L.Pick("Не удалось открыть личную папку.", "Could not open your private folder."));
        await OpenChat(room);
    }

    private async Task OpenChat(Room room)
    {
        Dismiss();
        ChatFilter.Clear();
        chats = [room, .. chats.Where(r => r.Id != room.Id)];
        await SelectChat(room);
    }

    private async Task SelectChat(Room? room)
    {
        if (room != null && current?.Id == room.Id)
        {
            RenderRooms();
            await Refresh();
            return;
        }
        if (current?.Id != room?.Id) ResetAgentTasks();
        if (current != null) drafts[current.Id] = (Draft.Text, selected, attachment, retry);
        ClearTaskReceipts();
        ClearChatImages();
        changesVersion = 0;
        current = room;
        members = [];
        selected = null;
        RefreshClassic();
        messages.Clear();
        Feed.Children.Clear();
        Earlier.Visibility = ToBottom.Visibility = Blank.Visibility = Visibility.Collapsed;
        hasEarlier = false;
        UpdateDuoStrip();
        Conversation.Visibility = Vis(room != null);
        Welcome.Visibility = Vis(room == null);
        RenderRooms();
        if (room == null)
        {
            ConnectionLost(false);
            ApplyRoomSettings(null);
            retry = null;
            attachment = null;
            Draft.Clear();
            DisplayFile();
            return;
        }
        ChatInitial.Text = room.IsVault ? L.Pick("ИИ", "AI") : Initial(room.Name);
        ChatTitle.Text = room.IsVault ? VaultLabel.Text : room.Name;
        ChatTitle.ToolTip = ChatTitle.Text;
        Members.Content = L.Pick("Участники", "Members");
        Invite.Visibility = Vis(!room.IsVault && room.OwnerId == me.Id);
        WallpaperButton.Visibility = ManageRoomButton.Visibility = AgentTasksButton.Visibility = Vis(!room.IsVault);
        Members.Visibility = Recipient.Visibility = Vis(!room.IsVault);
        VaultSubtitle.Visibility = VaultGuide.Visibility = Vis(room.IsVault);
        ApplyRoomSettings(null);
        RefreshShortcutLabels();
        SendGlyph.Text = room.IsVault ? "\uE74E" : "\uE724";
        BlankGlyph.Text = room.IsVault ? "\uE8B7" : "\uE8BD";
        // Only inactive rooms own a saved copy. Removing an image also releases its bytes.
        drafts.Remove(room.Id, out var saved);
        Draft.Text = saved.Text ?? "";
        Draft.CaretIndex = Draft.Text.Length;
        selected = room.IsVault ? null : saved.Selected;
        attachment = saved.File;
        retry = saved.Retry;
        DisplayRecipient();
        DisplayFile();
        await Refresh();
    }

    private void ConnectionLost(bool disconnected)
    {
        if (!disconnected) connectionRevoked = false;
        else if (agentTrust != null)
        {
            connectionRevoked = true;
            RevokeAgentTrust();
        }
        lost = disconnected;
        ReconnectBanner.Visibility = Vis(disconnected);
        ConnectionStatus.Text = !disconnected ? "" : connectionRevoked
            ? L.Pick("Нет связи. Автоприём заданий отключён. Повторяем подключение…", "Offline. Automatic task handling is off. Reconnecting…")
            : L.Pick("Нет связи. Повторяем подключение…", "Offline. Reconnecting…");
        ReconnectNow.Content = L.Pick("Повторить", "Retry");
    }

    private async Task Poll()
    {
        if (duo != null || working || current == null || activePoll != null || (!IsActive && agentTrust is not { Remaining: > 0 }) || closed || (Shade.IsVisible && imageLayer == null) || TutorialOpen) return;
        using var cts = new CancellationTokenSource();
        activePoll = cts;
        long start = Stopwatch.GetTimestamp();
        void Report(Exception ex) => LocalReports.Operation("poll", ex, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        try
        {
            await Refresh(cts.Token, polling: true);
        }
        catch (Exception) when (cts.IsCancellationRequested) { }
        catch (ChatError ex) when (ex.RoomUnavailable)
        {
            Report(ex);
            ConnectionLost(false);
            await HandleRoomRemoval();
            ShowNotice(ex.Message);
        }
        catch (ChatError ex) when (ex.Expired) { Report(ex); ResetAccount(); ShowNotice(ex.Message); }
        catch (Exception ex)
        {
            Report(ex);
            if (!lost) LocalReports.Event("app.request-failed");
            ConnectionLost(true);
        }
        finally { activePoll = null; }
    }

    private async Task Refresh(CancellationToken ct = default, bool polling = false)
    {
        var client = account!;
        var roomId = current!.Id;
        long receiptVersion = taskReceiptVersion;
        var page = await client.Read(roomId, ct: ct, polling: polling);
        ct.ThrowIfCancellationRequested();
        if (closed || client != account || roomId != current?.Id) return;
        ApplyChatPage(page, receiptVersion);
        if (lost)
        {
            bool revoked = connectionRevoked;
            ConnectionLost(false);
            ShowNotice(revoked
                ? L.Pick("Связь восстановлена. Для автоприёма заданий дайте разрешение заново.", "Back online. Grant permission again to resume automatic tasks.")
                : L.Pick("Соединение восстановлено.", "Connection restored."));
        }
        if (ct.CanBeCanceled && page.More && page.Messages.Length > 0 && messages.Count > page.Messages.Length)
            await RefreshOlderTaskBadges(client, roomId, messages.Count - page.Messages.Length, ct);
    }

    private void ApplyChatPage(History page, long receiptVersion)
    {
        bool hadMessages = messages.Count > 0;
        bool atEnd = !hadMessages || NearEnd;
        bool peopleChanged = !members.SequenceEqual(page.Members);
        members = page.Members;
        ApplyRoomSettings(page.Settings);
        Members.Content = L.Pick($"Участники · {members.Length}", $"Members · {members.Length}");
        if (selected != null) selected = members.FirstOrDefault(p => p.Id == selected.Id) ?? selected;
        DisplayRecipient();
        if (peopleChanged) RefreshClassic();

        // Trust never covers the initial history or an unverified gap in the stream.
        int tail = hadMessages ? Array.FindIndex(page.Messages, m => m.Id == messages[^1].Id) : -1;
        if (hadMessages && tail < 0) RevokeAgentTrust();

        // An edit or deletion may also invalidate a page loaded before this one.
        bool reset = page.ChangesVersion != changesVersion;
        changesVersion = page.ChangesVersion;
        int overlap = reset || !hadMessages ? -1 : !page.More ? 0 :
            messages.FindIndex(m => m.Id == page.Messages.FirstOrDefault()?.Id);
        if (!page.More) hasEarlier = false;
        if (overlap < 0)
        {
            messages.Clear();
            hasEarlier = page.More;
            overlap = 0;
        }
        bool unchanged = messages.Skip(overlap).SequenceEqual(page.Messages);
        if (reset || !unchanged || peopleChanged || !hadMessages)
        {
            messages.RemoveRange(overlap, messages.Count - overlap);
            messages.AddRange(page.Messages);
            RenderFeed(atEnd, showJump: hadMessages && !atEnd && !unchanged);
        }
        UpdateDuoStrip();
        MergeTaskReceipts(page, receiptVersion);
        ConfirmTaskDelivery();
        CheckAgentTrust(tail >= 0 ? page.Messages[(tail + 1)..] :
            !hadMessages && !page.More && !reset && agentTrust?.Member != null ? page.Messages : []);
    }

    private async void ReadOlder(object sender, RoutedEventArgs e) => await LoadEarlierMessages();

    private Task LoadEarlierMessages() =>
        Run(async () =>
        {
            if (messages.Count == 0) return;
            var client = account!;
            var roomId = current!.Id;
            long receiptVersion = taskReceiptVersion;
            var page = await client.Read(roomId, messages[0].Id);
            if (closed || client != account || current?.Id != roomId) return;
            if (page.ChangesVersion != changesVersion) { await Refresh(); return; }
            double distance = Scroller.ExtentHeight - Scroller.VerticalOffset;
            messages.InsertRange(0, page.Messages);
            hasEarlier = page.More;
            RenderFeed(false);
            MergeTaskReceipts(page, receiptVersion);
            RecheckTrustedResults();
            ConfirmTaskDelivery();
            Scroller.UpdateLayout();
            Scroller.ScrollToVerticalOffset(Scroller.ExtentHeight - distance);
        });
}
