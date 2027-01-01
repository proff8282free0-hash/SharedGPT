using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace SharedChat;

public partial class MainWindow
{
    private void OnSettings(object sender, RoutedEventArgs e)
    {
        if (closed || working || transfer != null || classicJob != null || TutorialOpen || Shade.IsVisible) return;
        var dialog = CreateSettingsDialog();
        if (dialog.ShowDialog() == true && dialog.OpenUpdates) OnUpdates(this, e);
    }

    private SettingsWindow CreateSettingsDialog()
    {
        var saved = preferences;
        // Room tints also depend on DarkTheme. Preview only the theme, never pending key or voice edits.
        var preview = saved.Copy();
        var dialog = new SettingsWindow(this, saved, theme =>
        {
            preview.Theme = theme;
            preferences = theme == saved.Theme ? saved : preview;
            ((ThemePalette)FindResource("ThemeColors")).Apply(theme);
            ApplyRoomTheme();
        });
        dialog.Closed += (_, _) =>
        {
            preferences = dialog.Committed;
            ApplySettings();
        };
        return dialog;
    }

#if SHARED_GPT_SMOKE
    // Exercise WPF controls and the real brush bindings without displaying a modal window.
    private void CheckThemePreview()
    {
        string path = ClientSettings.FilePath;
        if (!Path.GetFullPath(path).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Theme preview needs an isolated smoke profile");
        byte[] previousFile = File.ReadAllBytes(path);
        var previousSettings = preferences;
        string draft = Draft.Text;
        try
        {
            var original = preferences.Copy();
            original.SwapComposerKeys(ChatAction.NewLine, ChatAction.Send);
            original.TranscribeVoice = !original.TranscribeVoice;
            original.Save();
            byte[] baseline = File.ReadAllBytes(path);
            preferences = original;
            ApplySettings();
            Draft.Text = "Unsaved draft";
            var surface = (SolidColorBrush)Color("Surface");
            var before = surface.Color;
            var dark = new ThemePalette();
            dark.Apply(AppTheme.Dark);
            var cancel = CreateSettingsDialog();
            cancel.ClickTheme(AppTheme.Lagoon);
            cancel.ClickTheme(AppTheme.Dark);
            if (!DarkTheme || surface.Color != dark.Surface ||
                ((SolidColorBrush)cancel.Background).Color != dark.Surface ||
                ((SolidColorBrush)cancel.Foreground).Color != dark.Ink ||
                ((SolidColorBrush)Background).Color != dark.Surface || !baseline.SequenceEqual(File.ReadAllBytes(path)))
                throw new Exception("Theme did not preview across windows or saved prematurely");
            cancel.Close();
            if (preferences != original || surface.Color != before || !baseline.SequenceEqual(File.ReadAllBytes(path)))
                throw new Exception("Closing settings did not restore the previous palette");

            var save = CreateSettingsDialog();
            save.ClickTheme(AppTheme.Lagoon);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (save.TrySavePreview() || surface.Color != before)
                    throw new Exception("A failed write retained the preview");
            if (!baseline.SequenceEqual(File.ReadAllBytes(path))) throw new Exception("Failed save changed preferences");
            save.ClickTheme(AppTheme.Lagoon);
            if (!save.TrySavePreview()) throw new Exception("Could not save preview");
            save.Close();
            var stored = ClientSettings.Load();
            if (preferences.Theme != AppTheme.Lagoon || stored.Theme != AppTheme.Lagoon ||
                stored.TranscribeVoice != original.TranscribeVoice ||
                original.Shortcuts.Any(pair => stored.Shortcuts[pair.Key] != pair.Value) || Draft.Text != "Unsaved draft")
                throw new Exception("Theme save lost draft, shortcuts or voice preference");
            Console.WriteLine("OK live WPF theme preview, cancellation, locked preferences, save and draft preservation");
        }
        finally
        {
            Draft.Text = draft;
            preferences = previousSettings;
            ApplySettings();
            File.WriteAllBytes(path, previousFile);
        }
    }
#endif
}

internal sealed class SettingsWindow : Window
{
    internal ClientSettings Committed { get; private set; }
    private ClientSettings Edited { get; set; }
    internal bool OpenUpdates { get; private set; }

    private readonly Dictionary<AppTheme, (Button Button, TextBlock Caption)> themes = [];
    private readonly Dictionary<ChatAction, Button> keys = [];
    private readonly TextBlock feedback = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private enum SettingsPage { General, Shortcuts, Codex, Reports, Updates }
    private readonly Dictionary<SettingsPage, (Button Navigation, StackPanel Content)> pages = [];
    private readonly ScrollViewer pageScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock reportInfo = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox transcribe = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Action<AppTheme> previewTheme;
    private ChatAction? capturing;

    private Brush Paint(string name) => (Brush)FindResource(name);

    internal SettingsWindow(Window owner, ClientSettings current, Action<AppTheme> previewTheme)
    {
        Committed = current;
        this.previewTheme = previewTheme;
        Edited = current.Copy();
        if (owner.IsLoaded) Owner = owner;
        Language = owner.Language;
        Icon = owner.Icon;
        FontFamily = owner.FontFamily;
        FontSize = 15;
        Title = L.Pick("Настройки", "Settings");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = Math.Min(370, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(340, SystemParameters.WorkArea.Height);
        Width = Math.Min(660, SystemParameters.WorkArea.Width);
        Height = Math.Min(590, SystemParameters.WorkArea.Height);
        Background = Paint("Surface");
        Foreground = Paint("Ink");
        UseLayoutRounding = true;
        PreviewKeyDown += CaptureKey;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var navigation = new WrapPanel { Margin = new Thickness(14, 12, 14, 4) };
        AutomationProperties.SetName(navigation, L.Pick("Разделы настроек", "Settings categories"));
        layout.Children.Add(navigation);
        Grid.SetRow(pageScroll, 1);
        layout.Children.Add(pageScroll);
        var footer = new StackPanel { Margin = new Thickness(14, 6, 14, 12) };
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        Content = layout;

        feedback.Foreground = Paint("Accent");
        var feedbackStyle = new Style(typeof(TextBlock));
        var empty = new Trigger { Property = TextBlock.TextProperty, Value = "" };
        empty.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        feedbackStyle.Triggers.Add(empty);
        feedback.Style = feedbackStyle;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        footer.Children.Add(feedback);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(buttons);
        var save = new Button { Content = L.Pick("Сохранить", "Save"), MinWidth = 98 };
        var cancel = new Button { Content = L.Pick("Отмена", "Cancel"), IsCancel = true,
            Style = (Style)FindResource("Soft") };
        var reset = new Button { Content = L.Pick("Сбросить всё", "Reset all"),
            Style = (Style)FindResource("Soft"), ToolTip = L.Pick(
                "Вернуть исходные значения всех настроек. Сброс вступит в силу после сохранения.",
                "Restore all default settings. The reset will take effect after Save.") };
        AutomationProperties.SetAutomationId(save, "Settings.Save");
        AutomationProperties.SetAutomationId(cancel, "Settings.Cancel");
        AutomationProperties.SetAutomationId(reset, "Settings.Reset");
        save.Click += Save;
        reset.Click += (_, _) =>
        {
            Edited = new();
            Refresh();
            feedback.Text = L.Pick("Чтобы применить исходные настройки, нажмите «Сохранить».",
                "Select Save to apply the default settings.");
        };
        foreach (var button in new[] { reset, cancel, save })
        {
            button.Margin = new Thickness(4, 4, 0, 0);
            button.Padding = new Thickness(10, 6, 10, 6);
            buttons.Children.Add(button);
        }

        var body = AddPage(navigation, SettingsPage.General, L.Pick("Общие", "General"));
        body.Children.Add(Heading(L.Pick("Тема приложения", "App theme")));
        var picker = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 0) };
        body.Children.Add(picker);
        foreach (var theme in Enum.GetValues<AppTheme>())
            picker.Children.Add(ThemeButton(theme));
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Нажмите на тему для предпросмотра. Сохраните изменения, чтобы оставить её.",
                "Select a theme to preview it. Save changes to keep it."),
            Style = (Style)FindResource("Small"), Margin = new Thickness(0, 6, 0, 0)
        });
        body.Children.Add(Heading(L.Pick("Голосовые сообщения", "Voice messages")));
        string caption = L.Pick("Расшифровывать голосовые сообщения на этом компьютере",
            "Transcribe voice messages on this computer");
        transcribe.Content = new TextBlock { Text = caption, Foreground = Paint("Ink"), Margin = new Thickness(5, 0, 0, 0),
            TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(transcribe, caption);
        body.Children.Add(transcribe);

        AddShortcuts(AddPage(navigation, SettingsPage.Shortcuts, L.Pick("Клавиши", "Shortcuts")));
        var codex = AddPage(navigation, SettingsPage.Codex, "Codex");
        AddCodexDiagnostics(codex);
        AddDiagnostics(AddPage(navigation, SettingsPage.Reports, L.Pick("Отчёты", "Reports")));
        var updatePage = AddPage(navigation, SettingsPage.Updates, L.Pick("Обновления", "Updates"));
        updatePage.Children.Add(Heading(L.Pick("Обновления приложения", "Application updates")));
        updatePage.Children.Add(new TextBlock
        {
            Text = L.Pick("Откройте раздел обновлений для проверки версии и просмотра списка изменений.",
                "Open Updates to check the app version and view release notes."),
            Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap
        });
        var updates = new Button
        {
            Style = (Style)FindResource("Soft"), Content = L.Pick("Открыть обновления", "Open Updates"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        updatePage.Children.Add(updates);
        updates.Click += (_, _) =>
        {
            if (CodexChoiceChanged || needsCliChoice)
            {
                feedback.Text = L.Pick("Сначала сохраните выбор Codex кнопкой «Сохранить» или верните прежний выбор.",
                    "Select Save to keep your Codex choice, or revert to the previous choice before opening Updates.");
                ShowPage(SettingsPage.Codex);
                return;
            }
            Edited.TranscribeVoice = transcribe.IsChecked == true;
            bool changed = Edited.Theme != current.Theme || Edited.TranscribeVoice != current.TranscribeVoice ||
                Edited.Shortcuts.Any(pair => current.Shortcuts[pair.Key] != pair.Value);
            if (changed && (MessageBox.Show(this, L.Pick("Сохранить изменения и перейти к обновлениям?",
                    "Save changes and open updates?"), Title, MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) != MessageBoxResult.OK || !SaveChanges())) return;
            OpenUpdates = true;
            DialogResult = true;
        };
        Refresh();
        ShowPage(SettingsPage.General);
    }

    private StackPanel AddPage(Panel navigation, SettingsPage page, string label)
    {
        var body = new StackPanel { Margin = new Thickness(18, 8, 18, 6) };
        AutomationProperties.SetName(body, label);
        var button = new Button
        {
            Content = label, Style = (Style)FindResource("Soft"), Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 5, 5), MinHeight = 34, BorderThickness = new Thickness(2)
        };
        AutomationProperties.SetAutomationId(button, $"Settings.{page}");
        button.Click += (_, _) =>
        {
            feedback.Text = "";
            ShowPage(page);
        };
        navigation.Children.Add(button);
        pages.Add(page, (button, body));
        return body;
    }

    private void ShowPage(SettingsPage page)
    {
        if (capturing != null) EndCapture();
        pageScroll.Content = pages[page].Content;
        pageScroll.ScrollToTop();
        foreach (var (kind, entry) in pages)
        {
            bool selected = kind == page;
            entry.Navigation.Background = Paint(selected ? "Tint" : "Surface");
            entry.Navigation.Foreground = Paint(selected ? "Accent" : "Ink");
            entry.Navigation.BorderBrush = Paint(selected ? "Accent" : "Outline");
            AutomationProperties.SetItemStatus(entry.Navigation, selected ? L.Pick("Выбран", "Selected") : "");
        }
    }

    private void AddShortcuts(StackPanel body)
    {
        body.Children.Add(Heading(L.Pick("Сочетания клавиш", "Keyboard shortcuts")));
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Нажмите на сочетание и введите новое. F5 обновляет чат.",
                "Select a shortcut and press new keys. F5 refreshes the chat."),
            Style = (Style)FindResource("Small"), Margin = new Thickness(0, 0, 0, 7)
        });
        foreach (var action in Enum.GetValues<ChatAction>().OrderBy(a => a == ChatAction.Send ? 0 : a == ChatAction.NewLine ? 1 : 2))
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var key = new Button { Style = (Style)FindResource("Soft"), Width = 142, Padding = new Thickness(4),
                MinHeight = 34 };
            keys.Add(action, key);
            DockPanel.SetDock(key, Dock.Right);
            row.Children.Add(key);
            row.Children.Add(new TextBlock { Text = ActionName(action), Margin = new Thickness(0, 0, 12, 0),
                TextWrapping = TextWrapping.Wrap });
            body.Children.Add(row);
            key.Click += (_, _) =>
            {
                key.Focus();
                capturing = action;
                key.Content = L.Pick("Нажмите клавиши", "Press keys");
                feedback.Text = action is ChatAction.Send or ChatAction.NewLine
                    ? L.Pick("Enter с Ctrl или Shift либо без них. Также доступны Ctrl с буквой или цифрой и функциональные клавиши. Esc отменяет ввод.",
                        "Use Enter with Ctrl or Shift or without modifiers. Ctrl with a letter or digit and function keys are also available. Esc cancels.")
                    : L.Pick("Ctrl или Ctrl+Shift с буквой, цифрой или запятой; F1–F12 кроме F5. Esc отменяет ввод.",
                        "Use Ctrl or Ctrl+Shift with a letter, digit or comma; F1–F12 except F5. Esc cancels.");
            };
            key.LostKeyboardFocus += (_, _) => { if (capturing == action) EndCapture(); };
        }
    }

    private void AddDiagnostics(StackPanel body)
    {
        body.Children.Add(Heading(L.Pick("Отчёты и сбои", "Reports and crashes")));
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Выберите данные для отчёта TXT. Отчёт сохраняется локально и не отправляется автоматически.",
                "Choose what to include in the TXT report. The report stays local and is never sent automatically.")
        });
        reportInfo.Style = (Style)FindResource("Small");
        reportInfo.Text = L.Pick(
            "На этом ПК сохраняются версии, время и длительность операций. При сбое указываются область (например, загрузка или обновление), категория, код ошибки и HTTP-код, если он есть. " +
            "Для заданий ИИ сохраняются этапы и длительность выполнения, режим ответа и контрольная сумма идентификатора задания (12 знаков). " +
            "В отчёт не попадают имена пользователей, пути к личным файлам, текст переписки и вложения. " +
            "Для выгрузки этапов задания выберите «События приложения», затем «Сохранить отчёт…».",
            "Versions, timestamps and duration stay on this PC. Failures include the affected operation (such as a download or update), category, error code and HTTP status if available. " +
            "For AI tasks, the app records execution stages, duration, reply mode and a 12-character checksum of the task ID. " +
            "Reports exclude names, personal file paths, chat text and attachments. " +
            "To export task events, select “App events”, then “Save report…”.");
        var choices = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var events = Choice(L.Pick("События приложения", "App events"));
        var crashes = Choice(L.Pick("Сбои приложения", "App crashes"));
        body.Children.Add(choices);
        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        body.Children.Add(actions);
        var reports = AddButton(L.Pick("Папка отчётов", "Reports folder"), "Soft");
        reports.ToolTip = L.Pick("Открыть папку отчётов", "Open reports folder");
        reports.Click += (_, _) => OpenFolder(false);
        var failures = AddButton(L.Pick("Папка сбоев", "Crash folder"), "Soft");
        failures.ToolTip = L.Pick("Открыть папку сбоев", "Open crash folder");
        failures.Click += (_, _) => OpenFolder(true);
        var save = AddButton(L.Pick("Сохранить отчёт…", "Save report…"), null);
        events.Click += (_, _) => save.IsEnabled = events.IsChecked == true || crashes.IsChecked == true;
        crashes.Click += (_, _) => save.IsEnabled = events.IsChecked == true || crashes.IsChecked == true;
        save.Click += (_, _) =>
        {
            feedback.Text = "";
            try
            {
                var dialog = new SaveFileDialog
                {
                    Title = L.Pick("Сохранить отчёт", "Save report"),
                    Filter = L.Pick("Текстовый файл (*.txt)|*.txt", "Text file (*.txt)|*.txt"),
                    FileName = $"SharedGPT-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                    DefaultExt = ".txt", OverwritePrompt = true
                };
                if (dialog.ShowDialog(this) != true) return;
                LocalReports.Save(dialog.FileName, events.IsChecked == true, crashes.IsChecked == true);
                feedback.Text = L.Pick("Отчёт сохранён. Перед отправкой проверьте его содержимое.",
                    "Report saved. Review the file before sharing it.");
            }
            catch (Exception)
            {
                feedback.Text = L.Pick("Не удалось сохранить TXT. Проверьте папку и место на диске.",
                    "Could not save the TXT file. Check the folder and free disk space.");
            }
        };
        body.Children.Add(new Expander
        {
            Header = L.Pick("Что входит в отчёт?", "What's in the report?"),
            Foreground = Paint("Ink"), Content = reportInfo, Margin = new Thickness(0, 12, 0, 0)
        });

        CheckBox Choice(string label)
        {
            var box = new CheckBox
            {
                Content = label, Foreground = Paint("Ink"), Margin = new Thickness(0, 0, 16, 5),
                IsChecked = true, VerticalContentAlignment = VerticalAlignment.Center
            };
            choices.Children.Add(box);
            return box;
        }

        Button AddButton(string label, string? style)
        {
            var button = new Button
            {
                Content = label, Margin = new Thickness(0, 5, 6, 0), Padding = new Thickness(10, 5, 10, 5)
            };
            if (style != null) button.Style = (Style)FindResource(style);
            actions.Children.Add(button);
            return button;
        }

        void OpenFolder(bool crash)
        {
            feedback.Text = "";
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    LocalReports.Folder(crash)) { UseShellExecute = true });
            }
            catch (Exception)
            {
                feedback.Text = L.Pick("Не удалось открыть папку. Проверьте права доступа.",
                    "Could not open the folder. Check your permissions.");
            }
        }
    }

    private readonly TextBlock codexPackage = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock codexStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly RadioButton storeOption = new();
    private readonly RadioButton cliOption = new();
    private readonly StackPanel cliDetails = new();
    private readonly TextBlock cliPath = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel cliChoices = new();
    private readonly StackPanel cliResults = new();
    private readonly Button scanCli = new() { Content = L.Pick("Найти и проверить CLI", "Find and check CLI") };
    private bool needsCliChoice;
    private readonly Button resetPath = new();
    private readonly Button checkCodex = new() { Content = L.Pick("Проверить Codex", "Check Codex") };
    private readonly Button cancelCheck = new() { Content = L.Pick("Отменить проверку", "Cancel check"),
        Visibility = Visibility.Collapsed };
    private CancellationTokenSource? activeCheck;
    private bool settingsClosed;
    private int sourceRevision;

    private bool SameCodexLocation => Edited.UseStandaloneCodex == Committed.UseStandaloneCodex &&
        Edited.CodexCliPath == Committed.CodexCliPath;
    private bool CodexChoiceChanged => !SameCodexLocation || Edited.CodexCliSha256 != Committed.CodexCliSha256;
    private static string CodexAppHint => L.Pick(
        "ChatGPT.exe открывает окно приложения. Для версии из магазина выберите «Приложение Microsoft Store». Для отдельного CLI нужен codex.exe.",
        "ChatGPT.exe opens the desktop app. For the Store version, select Microsoft Store app. The standalone CLI requires codex.exe.");

    private void AddCodexDiagnostics(StackPanel body)
    {
        body.Children.Add(Heading(L.Pick("Совместимость Codex", "Codex compatibility")));
        var card = new StackPanel();
        body.Children.Add(new Border { Style = (Style)FindResource("Round"), Child = card,
            Margin = new Thickness(0, 0, 0, 12) });
        codexPackage.Style = (Style)FindResource("Small");
        card.Children.Add(codexPackage);
        AddCodexSource(card);
        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        card.Children.Add(row);
        checkCodex.Style = (Style)FindResource("Soft");
        checkCodex.Margin = new Thickness(0, 0, 5, 5);
        checkCodex.Padding = new Thickness(10, 5, 10, 5);
        checkCodex.VerticalAlignment = VerticalAlignment.Center;
        checkCodex.Click += async (_, _) => await CheckCodexAsync();
        row.Children.Add(checkCodex);
        scanCli.Margin = checkCodex.Margin;
        scanCli.Padding = new Thickness(10, 5, 10, 5);
        scanCli.HorizontalAlignment = HorizontalAlignment.Left;
        scanCli.Click += async (_, _) => await CheckCodexAsync(scan: true);
        row.Children.Add(scanCli);
        card.Children.Add(new TextBlock { Style = (Style)FindResource("Small"), Margin = new Thickness(0, 5, 0, 0),
            Text = L.Pick("Если Windows выдаёт код 5, нажмите «Найти и проверить CLI». Программа проверит отдельные версии Codex в вашем профиле. Для запуска каждого CLI нужна подпись OpenAI. Задания и запросы к модели не отправляются.",
                "For Windows error 5, select Find and check CLI. SharedGPT checks standalone Codex versions in your profile and verifies the OpenAI signature before running each CLI. No tasks or model requests are sent.") });
        cancelCheck.Style = (Style)FindResource("Soft");
        cancelCheck.Margin = checkCodex.Margin;
        cancelCheck.Padding = checkCodex.Padding;
        cancelCheck.Click += (_, _) =>
        {
            if (activeCheck == null || activeCheck.IsCancellationRequested) return;
            cancelCheck.IsEnabled = false;
            codexStatus.Text = L.Pick("Отменяем проверку…", "Cancelling check…");
            activeCheck.Cancel();
        };
        row.Children.Add(cancelCheck);
        codexStatus.Visibility = Visibility.Collapsed;
        codexStatus.FontSize = 14;
        AutomationProperties.SetLiveSetting(codexStatus, AutomationLiveSetting.Polite);
        card.Children.Add(codexStatus);
        card.Children.Add(cliResults);
        Closed += (_, _) => { settingsClosed = true; activeCheck?.Cancel(); };
    }

    private void AddCodexSource(StackPanel card)
    {
        var choices = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        card.Children.Add(choices);
        AddChoice(storeOption, L.Pick("Приложение Microsoft Store", "Microsoft Store app"), false);
        AddChoice(cliOption, L.Pick("Отдельный Codex CLI", "Standalone Codex CLI"), true);
        card.Children.Add(cliDetails);
        cliPath.Style = (Style)FindResource("Small");
        cliPath.Margin = new Thickness(0, 2, 0, 4);
        cliDetails.Children.Add(cliPath);
        cliDetails.Children.Add(cliChoices);
        var actions = new WrapPanel();
        cliDetails.Children.Add(actions);
        var browse = new Button();
        AddAction(browse, L.Pick("Выбрать codex.exe…", "Choose codex.exe…"), "Soft");
        browse.Click += (_, _) => BrowseCodex();
        AddAction(resetPath, L.Pick("Найти автоматически", "Find automatically"), "Soft");
        resetPath.Click += (_, _) => FindCodex();
        var help = new Button();
        AddAction(help, L.Pick("Как установить CLI", "How to install the CLI"), "Bare");
        help.Foreground = Paint("Accent");
        help.ToolTip = L.Pick("Открыть инструкцию OpenAI на GitHub в браузере",
            "Open OpenAI’s instructions on GitHub in your browser");
        AutomationProperties.SetHelpText(help, (string)help.ToolTip);
        help.Click += (_, _) => OpenCliHelp();
        cliDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Small"), Text = CodexAppHint });
        cliDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Small"),
            Text = L.Pick("Если выбрали файл вручную, нажмите «Проверить Codex», затем «Сохранить».",
                "If you chose a file manually, select Check Codex, then Save.") });

        void AddChoice(RadioButton radio, string label, bool standalone)
        {
            radio.Content = label;
            radio.FontSize = 14;
            radio.Margin = new Thickness(0, 0, 14, 4);
            radio.VerticalContentAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(radio, label);
            radio.Checked += (_, _) =>
            {
                if (Edited.UseStandaloneCodex == standalone) return;
                if (standalone && !Committed.UseStandaloneCodex) FindCodex();
                else ChooseCodex(standalone, standalone ? Committed.CodexCliPath : "");
            };
            choices.Children.Add(radio);
        }

        void AddAction(Button button, string label, string style)
        {
            button.Style = (Style)FindResource(style);
            button.Content = label;
            button.Padding = new Thickness(7, 4, 7, 4);
            button.FontSize = 13;
            button.MinHeight = 30;
            button.Margin = new Thickness(0, 0, 4, 4);
            actions.Children.Add(button);
        }
    }

    private void OpenCliHelp()
    {
#if !SHARED_GPT_SMOKE
        try
        {
            const string page = "https://github.com/openai/codex#installing-and-running-codex-cli";
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page)
                { UseShellExecute = true });
        }
        catch (Exception)
        {
            feedback.Text = L.Pick("Не удалось открыть инструкцию. Проверьте браузер по умолчанию.",
                "Could not open the guide. Check your default browser.");
        }
#endif
    }

    private void BrowseCodex()
    {
#if !SHARED_GPT_SMOKE
        try
        {
            var picker = new OpenFileDialog
            {
                Title = L.Pick("Выберите официальный codex.exe", "Choose the official codex.exe"),
                Filter = "Codex CLI (codex.exe)|codex.exe",
                CheckFileExists = true, CheckPathExists = true, Multiselect = false,
                DereferenceLinks = false, RestoreDirectory = true
            };
            if (picker.ShowDialog(this) == true) ChooseCodex(true, picker.FileName);
        }
        catch (Exception)
        {
            feedback.Text = L.Pick("Не удалось выбрать codex.exe. Проверьте доступ к файлу.",
                "Could not select codex.exe. Check your access to the file.");
        }
#endif
    }

    private string[] CliLocations() =>
#if SHARED_GPT_SMOKE
        simulatedLocations;
#else
        CodexExecutable.Discover();
#endif

    private void FindCodex()
    {
        if (settingsClosed) return;
        var paths = CliLocations();
        ChooseCodex(true, paths.Length == 1 ? paths[0] : "", refresh: true);
        if (paths.Length == 1)
        {
            cliPath.Text = L.Pick("Найден файл", "File found") + Environment.NewLine + paths[0];
        }
        else
        {
            needsCliChoice = true;
            Edited.CodexCliSha256 = "";
            checkCodex.IsEnabled = false;
            cliPath.Text = paths.Length == 0
                ? L.Pick("В этом профиле Windows CLI не найден в стандартных папках OpenAI и npm. Установите CLI или выберите codex.exe вручную.",
                    "No CLI found in the default OpenAI or npm locations for this Windows user. Install the CLI or choose codex.exe manually.")
                : L.Pick("Найдено несколько файлов. Выберите свою установку Codex CLI.",
                    "Several files found. Choose your Codex CLI installation.");
            foreach (string path in paths)
            {
                var button = new Button
                {
                    Style = (Style)FindResource("Soft"), HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = new TextBlock { Text = path, FontSize = 13, TextWrapping = TextWrapping.Wrap },
                    Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(8, 5, 8, 5)
                };
                AutomationProperties.SetName(button, path);
                button.Click += (_, _) => ChooseCodex(true, path);
                cliChoices.Children.Add(button);
            }
        }
        AutomationProperties.SetName(cliPath, cliPath.Text);
    }

    private void ChooseCodex(bool standalone, string path, bool refresh = false)
    {
        if (settingsClosed) return;
        if (Path.GetFileName(path).Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase))
        {
            feedback.Text = CodexAppHint;
            return;
        }
        if (path.Length > 0 && (!Path.IsPathFullyQualified(path) || path[1] != ':' ||
            !Path.GetFileName(path).Equals("codex.exe", StringComparison.OrdinalIgnoreCase)))
        {
            feedback.Text = L.Pick("Выберите файл codex.exe на локальном диске.",
                "Choose codex.exe on a local drive.");
            return;
        }
        if (!refresh && Edited.UseStandaloneCodex == standalone && Edited.CodexCliPath == path) return;
        Edited.UseStandaloneCodex = standalone;
        Edited.CodexCliPath = path;
        feedback.Text = "";
        RefreshCodexSource();
    }

    private void RefreshCodexSource()
    {
        sourceRevision++;
        activeCheck?.Cancel();
        cliChoices.Children.Clear();
        cliResults.Children.Clear();
        needsCliChoice = false;
        checkCodex.IsEnabled = activeCheck == null;
        Edited.CodexCliSha256 = SameCodexLocation ? Committed.CodexCliSha256 : "";
        storeOption.IsChecked = !Edited.UseStandaloneCodex;
        cliOption.IsChecked = Edited.UseStandaloneCodex;
        cliDetails.Visibility = Edited.UseStandaloneCodex ? Visibility.Visible : Visibility.Collapsed;
        cliPath.Text = Edited.CodexCliPath.Length > 0 ? Edited.CodexCliPath : L.Pick("Стандартный путь", "Default location");
        AutomationProperties.SetName(cliPath, L.Pick("Путь к Codex CLI. ", "Codex CLI location. ") + cliPath.Text);
        codexStatus.Visibility = cancelCheck.Visibility = Visibility.Collapsed;
        ShowCodexPackage();
    }

    private void ShowCodexPackage()
    {
#if SHARED_GPT_SMOKE
        codexPackage.Text = Edited.UseStandaloneCodex ? "Codex CLI" : L.Pick("Приложение Codex 1.2.3", "Codex app 1.2.3");
#else
        try { codexPackage.Text = CodexCompatibility.PackageLabel(Edited); }
        catch (Exception)
        {
            codexPackage.Text = L.Pick("Не удалось определить версию. Нажмите «Проверить Codex».",
                "Version unavailable. Select Check Codex.");
        }
#endif
    }

    private async Task<string> ProbeAsync(ClientSettings probe, CancellationToken token)
    {
#if SHARED_GPT_SMOKE
        string status = await simulateCheck(probe, token);
#else
        string status = await CodexCompatibility.CheckAsync(probe, token);
#endif
        token.ThrowIfCancellationRequested();
        if (probe.UseStandaloneCodex && (probe.CodexCliSha256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit)))
            throw new ChatError(L.Pick("Не удалось подтвердить файл CLI. Проверьте установку и повторите проверку.",
                "Could not verify the CLI file. Check the installation and try again."));
        return status;
    }

    // A folder ID is opaque. Show the versions reported by trusted executables and
    // let the owner choose one explicitly, even when only one candidate passes.
    private async Task<string> ScanCliAsync(CancellationToken token)
    {
        var paths = CliLocations();
        if (paths.Length == 0)
            return L.Pick("Отдельный Codex не найден. Выберите «Отдельный Codex CLI», чтобы указать файл вручную или открыть инструкцию по установке.",
                "No standalone Codex found. Select Standalone Codex CLI to locate a file manually or open the installation guide.");
        var verified = new List<Button>();
        var failures = new List<TextBlock>();
        for (int i = 0; i < paths.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            string path = paths[i];
            codexStatus.Text = L.Pick($"Проверяем CLI {i + 1} из {paths.Length}…", $"Checking CLI {i + 1} of {paths.Length}…");
            var candidate = new ClientSettings { UseStandaloneCodex = true, CodexCliPath = path };
            string status;
            try { status = await ProbeAsync(candidate, token); }
            catch (ChatError ex)
            {
                failures.Add(new TextBlock { Text = path + Environment.NewLine + ex.Message,
                    Style = (Style)FindResource("Small"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
                continue;
            }
            string label = L.Pick("Выбрать", "Choose") + " · " + status + Environment.NewLine + path;
            var button = new Button
            {
                Style = (Style)FindResource("Soft"), HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock { Text = label, FontSize = 13, TextWrapping = TextWrapping.Wrap },
                Margin = new Thickness(0, 5, 0, 0), Padding = new Thickness(8, 5, 8, 5)
            };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) =>
            {
                if (settingsClosed || activeCheck != null || !cliResults.Children.Contains(button)) return;
                ChooseCodex(true, path, refresh: true);
                Edited.CodexCliSha256 = candidate.CodexCliSha256;
                codexStatus.Text = status;
                codexStatus.Visibility = Visibility.Visible;
                feedback.Text = L.Pick("Нажмите «Сохранить», чтобы применить выбор.", "Select Save to apply this choice.");
            };
            verified.Add(button);
        }
        token.ThrowIfCancellationRequested();
        foreach (var button in verified) cliResults.Children.Add(button);
        foreach (var failure in failures) cliResults.Children.Add(failure);
        return verified.Count == 0
            ? L.Pick("Совместимый CLI не найден. Проверьте причины ниже.", "No compatible CLI found. See the reasons below.")
            : L.Pick("Нажмите на подходящую версию ниже и затем «Сохранить».", "Choose a version below, then select Save.");
    }

    private async Task CheckCodexAsync(bool scan = false)
    {
        if (settingsClosed || activeCheck != null || (!scan && needsCliChoice)) return;
        // A probe works on a private copy. Only a successful check of the current selection
        // may stage its file hash, and only the Settings save action can commit a change.
        int revision = sourceRevision;
        if (!scan) Edited.CodexCliSha256 = SameCodexLocation ? Committed.CodexCliSha256 : "";
        var probe = Edited.Copy();
        probe.CodexCliSha256 = "";
        using var check = new CancellationTokenSource();
        activeCheck = check;
        feedback.Text = "";
        cliResults.Children.Clear();
        scanCli.IsEnabled = checkCodex.IsEnabled = false;
        cancelCheck.IsEnabled = true;
        cancelCheck.Visibility = codexStatus.Visibility = Visibility.Visible;
        ShowCodexPackage();
        codexStatus.Text = L.Pick("Проверяем совместимость…", "Checking compatibility…");
        string status;
        bool passed = false;
        try
        {
            status = scan ? await ScanCliAsync(check.Token) : await ProbeAsync(probe, check.Token);
            passed = !scan;
        }
        catch (ChatError ex) { status = ex.Message; }
        catch (OperationCanceledException)
        {
            status = L.Pick("Проверка прервалась. Попробуйте ещё раз.", "Check interrupted. Try again.");
        }
        catch (Exception)
        {
            // Only ChatError messages are safe for display. Other exceptions can include paths or tool output.
            status = L.Pick("Не удалось проверить Codex. Перезапустите Codex и повторите проверку.",
                "Could not check Codex. Restart Codex and try again.");
        }
        finally { activeCheck = null; }
        if (settingsClosed) return;
        cancelCheck.Visibility = Visibility.Collapsed;
        scanCli.IsEnabled = true;
        checkCodex.IsEnabled = !needsCliChoice;
        if (revision != sourceRevision) return;
        if (passed && !check.IsCancellationRequested && Edited.UseStandaloneCodex)
        {
            Edited.CodexCliSha256 = probe.CodexCliSha256;
            if (CodexChoiceChanged)
                status += L.Pick(" Нажмите «Сохранить», чтобы применить выбор.", " Select Save to apply this choice.");
        }
        codexStatus.Text = check.IsCancellationRequested ? L.Pick("Проверка отменена.", "Check cancelled.") : status;
        if (scan) codexStatus.BringIntoView();
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 10)
    };

    private Button ThemeButton(AppTheme theme)
    {
        string label = theme switch
        {
            AppTheme.Light => L.Pick("Светлая", "Light"),
            AppTheme.Dark => L.Pick("Тёмная", "Dark"),
            _ => L.Pick("Лагуна", "Lagoon")
        };
        var palette = new ThemePalette();
        palette.Apply(theme);
        var preview = new StackPanel { Background = new SolidColorBrush(palette.Canvas) };
        foreach (var (barMargin, color) in new[]
        {
            (new Thickness(6, 3, 24, 3), palette.Surface),
            (new Thickness(24, 3, 6, 3), palette.Primary)
        })
        {
            preview.Children.Add(new Border
            {
                Background = new SolidColorBrush(color), Margin = barMargin,
                Height = 10, CornerRadius = new CornerRadius(5)
            });
        }
        var card = new StackPanel();
        card.Children.Add(new Border { BorderBrush = new SolidColorBrush(palette.Outline), BorderThickness = new Thickness(1),
            Child = preview });
        var title = new TextBlock { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
        card.Children.Add(title);
        var choice = new Button
        {
            Content = card, Tag = label, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(4, 8, 4, 6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new Thickness(2)
        };
        choice.Click += (_, _) => { Edited.Theme = theme; RefreshTheme(); };
        themes.Add(theme, (choice, title));
        return choice;
    }

    private void RefreshTheme()
    {
        previewTheme(Edited.Theme);
        foreach (var (theme, card) in themes)
        {
            var (button, caption) = card;
            bool selected = theme == Edited.Theme;
            button.BorderBrush = Paint(selected ? "Accent" : "Outline");
            button.Background = Paint(selected ? "Tint" : "Surface");
            button.Foreground = Paint(selected ? "Accent" : "Ink");
            string label = (string)button.Tag;
            caption.Text = selected ? "✓ " + label : label;
            AutomationProperties.SetName(button, selected ? L.Pick($"{label}, выбрана", $"{label}, selected") : label);
        }
    }

    private static string ActionName(ChatAction action) => action switch
    {
        ChatAction.Send => L.Pick("Отправить сообщение", "Send message"),
        ChatAction.NewLine => L.Pick("Новая строка", "New line"),
        ChatAction.Paste => L.Pick("Вставить в сообщение", "Paste into message"),
        ChatAction.Tutorial => L.Pick("Открыть обучение", "Open tutorial"),
        ChatAction.Settings => L.Pick("Открыть настройки", "Open settings"),
        ChatAction.Voice => L.Pick("Записать голосовое сообщение", "Record voice message"),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private void Refresh()
    {
        RefreshTheme();
        transcribe.IsChecked = Edited.TranscribeVoice;
        RefreshCodexSource();
        EndCapture();
    }

    private void EndCapture()
    {
        capturing = null;
        feedback.Text = "";
        foreach (var (action, button) in keys)
        {
            button.Content = Edited.Shortcuts[action].ToString();
            AutomationProperties.SetName(button, $"{ActionName(action)} · {button.Content}");
        }
    }

    private void CaptureKey(object sender, KeyEventArgs e)
    {
        if (capturing is not ChatAction action) return;
        var chord = KeyChord.Read(e);
        if (chord.Code == Key.Tab || chord is { Code: Key.F4, Modifiers: ModifierKeys.Alt }) return;
        e.Handled = true;
        if (e.IsRepeat || chord.Code is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift) return;
        if (chord.Code == Key.Escape) { EndCapture(); return; }
        ApplyCapturedChord(action, chord);
    }

    private void ApplyCapturedChord(ChatAction action, KeyChord chord)
    {
        if (!chord.Allowed(action))
        {
            feedback.Text = action is ChatAction.Send or ChatAction.NewLine
                ? L.Pick("Попробуйте Enter, Shift+Enter, Ctrl+Enter или Ctrl с буквой.", "Try Enter, Shift+Enter, Ctrl+Enter or Ctrl with a letter.")
                : L.Pick("Это сочетание недоступно. Попробуйте Ctrl с буквой.", "Unavailable shortcut. Try Ctrl with a letter.");
            return;
        }
        foreach (var (other, used) in Edited.Shortcuts)
        {
            if (other == action || used != chord) continue;
            if (Edited.SwapComposerKeys(action, other))
            {
                EndCapture();
                string send = Edited.Shortcuts[ChatAction.Send].ToString();
                string line = Edited.Shortcuts[ChatAction.NewLine].ToString();
                feedback.Text = L.Pick($"Клавиши поменялись местами. Отправка — {send}, новая строка — {line}.",
                    $"Shortcuts swapped. Send with {send}, add a new line with {line}.");
                return;
            }
            string name = ActionName(other);
            feedback.Text = L.Pick($"{chord} уже используется для действия «{name}». Выберите другое сочетание.",
                $"{chord} is already assigned to “{name}”. Choose a different shortcut.");
            return;
        }
        Edited.Shortcuts[action] = chord;
        EndCapture();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        Edited.TranscribeVoice = transcribe.IsChecked == true;
        if (SaveChanges()) DialogResult = true;
    }

#if SHARED_GPT_SMOKE
    internal void ClickTheme(AppTheme theme) => themes[theme].Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    internal bool TrySavePreview() => SaveChanges();

    // Neither opening the test settings nor running the check inspects the installed Codex.
    private string[] simulatedLocations = [];
    private Func<ClientSettings, CancellationToken, Task<string>> simulateCheck = (_, _) => throw new Exception("Unexpected Codex probe");

    internal static async Task CheckCodexDiagnostics(Window owner, ClientSettings current)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var old = new ClientSettings { Theme = AppTheme.Dark, TranscribeVoice = false,
            UseStandaloneCodex = true, CodexCliPath = @"C:\Test\codex.exe", CodexCliSha256 = new('A', 64) };
        old.Shortcuts[ChatAction.Send] = new(Key.Enter, ModifierKeys.Shift);
        old.Shortcuts.Remove(ChatAction.NewLine);
        var oldKeys = new Dictionary<ChatAction, KeyChord>(old.Shortcuts);
        old.MigrateLegacyShortcuts();
        if (!old.Valid() || old.Shortcuts[ChatAction.NewLine] != new KeyChord(Key.Enter, ModifierKeys.None) ||
            oldKeys.Any(pair => old.Shortcuts[pair.Key] != pair.Value) || old.Theme != AppTheme.Dark ||
            old.TranscribeVoice || !old.UseStandaloneCodex || old.CodexCliSha256.Length != 64)
            throw new Exception("Legacy shortcut conflict erased existing settings");
        bool original = L.English;
        try
        {
            foreach (bool english in new[] { false, true })
            {
                L.English = english;
                var dialog = new SettingsWindow(owner, current, _ => { });
                try
                {
                    if ((string)dialog.pages[SettingsPage.Reports].Navigation.Content != L.Pick("Отчёты", "Reports") ||
                        !dialog.reportInfo.Text.Contains(L.Pick("HTTP-код, если он есть", "HTTP status if available")) ||
                        !dialog.reportInfo.Text.Contains(L.Pick("этапы и длительность выполнения", "execution stages, duration")) ||
                        !dialog.reportInfo.Text.Contains(L.Pick("режим ответа", "reply mode")) ||
                        !dialog.reportInfo.Text.Contains(L.Pick("идентификатора задания (12 знаков)", "12-character checksum of the task ID")) ||
                        !dialog.reportInfo.Text.Contains(L.Pick("пути к личным файлам", "personal file paths")) ||
                        !dialog.reportInfo.Text.Contains(L.Pick("События приложения", "App events")) ||
                        !dialog.reportInfo.Text.Contains(L.Pick("Сохранить отчёт…", "Save report…")))
                        throw new Exception("Missing task diagnostics, privacy or export guidance");
                    var panel = (Grid)dialog.Content;
                    var compact = new Size(350, 340);
                    void Layout()
                    {
                        panel.Measure(compact);
                        panel.Arrange(new Rect(compact));
                        panel.UpdateLayout();
                    }
                    Layout();
                    foreach (var entry in dialog.pages.Values)
                    {
                        Click(entry.Navigation);
                        Layout();
                        if (!ReferenceEquals(dialog.pageScroll.Content, entry.Content) ||
                            entry.Navigation.ActualWidth <= 0 || dialog.pageScroll.ActualHeight <= 0 ||
                            AutomationProperties.GetItemStatus(entry.Navigation) != L.Pick("Выбран", "Selected"))
                            throw new Exception("Settings category cannot be reached in compact settings");
                    }
                    var reportsPage = dialog.pages[SettingsPage.Reports];
                    Click(dialog.pages[SettingsPage.Shortcuts].Navigation);
                    var shortcutsBefore = new Dictionary<ChatAction, KeyChord>(dialog.Edited.Shortcuts);
                    dialog.ApplyCapturedChord(ChatAction.Tutorial, shortcutsBefore[ChatAction.Voice]);
                    dialog.ApplyCapturedChord(ChatAction.Tutorial, new(Key.F5, ModifierKeys.None));
                    if (shortcutsBefore.Any(pair => dialog.Edited.Shortcuts[pair.Key] != pair.Value) ||
                        dialog.feedback.Text.Length == 0)
                        throw new Exception("Reserved or conflicting shortcut was accepted");
                    dialog.ApplyCapturedChord(ChatAction.Send, shortcutsBefore[ChatAction.NewLine]);
                    if (dialog.Edited.Shortcuts[ChatAction.Send] != shortcutsBefore[ChatAction.NewLine] ||
                        dialog.Edited.Shortcuts[ChatAction.NewLine] != shortcutsBefore[ChatAction.Send])
                        throw new Exception("Composer shortcut swap failed");
                    dialog.ApplyCapturedChord(ChatAction.Send, shortcutsBefore[ChatAction.Send]);
                    if (!dialog.Edited.Valid() || shortcutsBefore.Any(pair => dialog.Edited.Shortcuts[pair.Key] != pair.Value))
                        throw new Exception("Composer shortcut swap did not restore original settings");
                    Click(reportsPage.Navigation);
                    reportsPage.Content.Children.OfType<Expander>().Single().IsExpanded = true;
                    Layout();
                    if (dialog.reportInfo.ActualHeight <= 0)
                        throw new Exception("Report guidance unavailable in compact settings");
                    Click(dialog.pages[SettingsPage.Codex].Navigation);
                    Layout();
                    if (!dialog.codexPackage.Text.Contains("1.2.3") || dialog.codexStatus.Visibility != Visibility.Collapsed ||
                        (string)dialog.checkCodex.Content != L.Pick("Проверить Codex", "Check Codex"))
                        throw new Exception("Missing Codex package or incorrect diagnostics language");

                    int runs = 0;
                    CancellationToken token = default;
                    var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    dialog.simulateCheck = (_, ct) => { runs++; token = ct; return pending.Task; };
                    var first = dialog.CheckCodexAsync();
                    Click(dialog.checkCodex);
                    if (runs != 1 || dialog.checkCodex.IsEnabled || dialog.cancelCheck.Visibility != Visibility.Visible)
                        throw new Exception("Concurrent Codex check");
                    Click(dialog.cancelCheck);
                    if (!token.IsCancellationRequested || dialog.cancelCheck.IsEnabled)
                        throw new Exception("Codex cancellation missing");
                    pending.SetResult("late success");
                    await first;
                    if (dialog.codexStatus.Text != L.Pick("Проверка отменена.", "Check cancelled.") ||
                        !dialog.checkCodex.IsEnabled || dialog.cancelCheck.Visibility != Visibility.Collapsed)
                        throw new Exception("Cancelled probe overwrote its status");

                    string error = L.Pick("Обновите Codex.", "Update Codex.");
                    dialog.simulateCheck = (_, _) => throw new ChatError(error);
                    Click(dialog.checkCodex);
                    if (dialog.codexStatus.Text != error) throw new Exception("Codex check lost safe guidance");
                    dialog.simulateCheck = (_, _) => throw new IOException("RAW_TOOL_OUTPUT");
                    await dialog.CheckCodexAsync();
                    if (dialog.codexStatus.Text.Contains("RAW_TOOL_OUTPUT") ||
                        !dialog.codexStatus.Text.Contains(L.Pick("Перезапустите", "Restart")))
                        throw new Exception("Unsafe Codex failure message");
                    dialog.simulateCheck = (_, _) => Task.FromResult("Codex 1.2.3 · CLI 4.5.6");
                    Click(dialog.checkCodex);
                    if (dialog.codexStatus.Text != "Codex 1.2.3 · CLI 4.5.6" || dialog.Committed != current)
                        throw new Exception("Codex retry changed settings or lost version information");

                    var last = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    dialog.simulateCheck = (_, ct) => { token = ct; return last.Task; };
                    var closing = dialog.CheckCodexAsync();
                    string before = dialog.codexStatus.Text;
                    dialog.Close();
                    if (!token.IsCancellationRequested) throw new Exception("Closing settings left Codex running");
                    last.SetCanceled(token);
                    await closing;
                    if (dialog.codexStatus.Text != before || dialog.activeCheck != null)
                        throw new Exception("Codex check updated a closed window");
                }
                finally { if (!dialog.settingsClosed) dialog.Close(); }
                await CheckCodexSelection(owner);
            }
            Console.WriteLine("OK Codex settings RU/EN, simulated checks, duplicate click, cancellation, safe errors, retry and close");
            Console.WriteLine("OK Store/CLI selection, changed path, verified hash, explicit save, reset and replacement");
            Console.WriteLine("OK Store error 5, local CLI scan, mixed results, cancellation, stale selection and explicit save");
        }
        finally { L.English = original; }
    }

    private static async Task CheckCodexSelection(Window owner)
    {
        string settings = ClientSettings.FilePath;
        if (!Path.GetFullPath(settings).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Codex settings test requires the isolated smoke directory");
        byte[] before = File.ReadAllBytes(settings);
        string local = Path.Combine(AppContext.BaseDirectory, "Тест CLI", "codex.exe");
        string detected = Path.Combine(AppContext.BaseDirectory, "Тест профиля",
            @"AppData\Local\OpenAI\Codex\bin\0123456789abcdef\codex.exe");
        string hash = new('A', 64);
        var saved = new ClientSettings();
        var dialog = new SettingsWindow(owner, saved, _ => { });
        try
        {
            if (dialog.storeOption.IsChecked != true || dialog.cliDetails.Visibility != Visibility.Collapsed)
                throw new Exception("Store should be the default");
            dialog.cliOption.IsChecked = true;
            if (dialog.cliDetails.Visibility != Visibility.Visible || !dialog.resetPath.IsEnabled ||
                dialog.checkCodex.IsEnabled || !dialog.needsCliChoice || dialog.SaveChanges())
                throw new Exception("An empty discovery should require a manual choice");
            await dialog.CheckCodexAsync();
            dialog.simulatedLocations = [detected, local];
            dialog.resetPath.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.cliChoices.Children.Count != 2 || dialog.checkCodex.IsEnabled ||
                dialog.Edited.CodexCliPath != "" || dialog.SaveChanges())
                throw new Exception("Ambiguous CLI selection was not blocked");
            ((Button)dialog.cliChoices.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!dialog.checkCodex.IsEnabled || dialog.Edited.CodexCliPath != local ||
                dialog.cliChoices.Children.Count != 0 || dialog.SaveChanges())
                throw new Exception("Selected CLI should require a successful check");
            dialog.simulatedLocations = [];
            dialog.resetPath.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.ChooseCodex(true, @"\\invalid\share\codex.exe");
            dialog.ChooseCodex(true, Path.Combine(AppContext.BaseDirectory, "other.exe"));
            if (dialog.Edited.CodexCliPath != "") throw new Exception("Accepted a remote or unrelated file");
            dialog.ChooseCodex(true, local);
            if (dialog.cliPath.Text != local || !dialog.resetPath.IsEnabled || saved.UseStandaloneCodex)
                throw new Exception("CLI path escaped settings preview");
            dialog.ChooseCodex(true, Path.Combine(AppContext.BaseDirectory, "app", "ChatGPT.exe"));
            if (dialog.Edited.CodexCliPath != local || dialog.feedback.Text != CodexAppHint ||
                dialog.feedback.Text.Contains(AppContext.BaseDirectory))
                throw new Exception("Desktop GUI selection should explain the CLI choice without changing it");

            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken token = default;
            dialog.simulateCheck = (probe, ct) =>
            {
                token = ct;
                probe.CodexCliSha256 = hash;
                return pending.Task;
            };
            var task = dialog.CheckCodexAsync();
            if (dialog.SaveChanges() || dialog.Edited.CodexCliSha256 != "")
                throw new Exception("Pending check exposed a candidate hash");
            dialog.resetPath.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.Edited.CodexCliPath != "" || !token.IsCancellationRequested)
                throw new Exception("Reset did not cancel the old selection");
            dialog.ChooseCodex(true, local);
            pending.SetResult("obsolete");
            await task;
            if (dialog.SaveChanges() || dialog.codexStatus.Visibility != Visibility.Collapsed)
                throw new Exception("Old result survived reselecting a path");
            dialog.simulateCheck = (probe, _) => { probe.CodexCliSha256 = hash; throw new ChatError("rejected"); };
            await dialog.CheckCodexAsync();
            if (dialog.SaveChanges()) throw new Exception("Accepted a failed check");
            dialog.simulateCheck = (_, _) => Task.FromResult("no verified hash");
            await dialog.CheckCodexAsync();
            if (dialog.SaveChanges()) throw new Exception("Accepted a missing hash");
            dialog.simulateCheck = (probe, _) =>
            {
                if (!probe.UseStandaloneCodex || probe.CodexCliPath != local || probe.CodexCliSha256 != "")
                    throw new Exception("Wrong probe settings");
                probe.CodexCliSha256 = hash;
                return Task.FromResult("ok");
            };
            await dialog.CheckCodexAsync();
            if (dialog.Edited.CodexCliSha256 != hash || dialog.Committed.UseStandaloneCodex ||
                !before.SequenceEqual(File.ReadAllBytes(settings)))
                throw new Exception("Successful check did not wait for explicit Save");
            if (!dialog.SaveChanges() || ClientSettings.Load() is not { UseStandaloneCodex: true } first ||
                first.CodexCliPath != local || first.CodexCliSha256 != hash)
                throw new Exception("Verified CLI settings not saved");
            dialog.Edited.TranscribeVoice = !saved.TranscribeVoice;
            if (!dialog.SaveChanges() || ClientSettings.Load().TranscribeVoice == saved.TranscribeVoice)
                throw new Exception("An unchanged CLI selection blocked unrelated changes");
            hash = new string('B', 64);
            await dialog.CheckCodexAsync();
            if (ClientSettings.Load().CodexCliSha256 == hash || !dialog.SaveChanges() ||
                ClientSettings.Load().CodexCliSha256 != hash)
                throw new Exception("CLI replacement needs a new check and explicit Save");
            dialog.storeOption.IsChecked = true;
            if (!dialog.SaveChanges() || ClientSettings.Load() is not
                { UseStandaloneCodex: false, CodexCliPath: "", CodexCliSha256: "" })
                throw new Exception("Returning to Store kept a CLI selection");

            dialog.simulatedLocations = [detected];
            dialog.cliOption.IsChecked = true;
            if (dialog.Edited.CodexCliPath != detected || !dialog.cliPath.Text.Contains(detected) ||
                !dialog.checkCodex.IsEnabled || dialog.SaveChanges() || ClientSettings.Load().UseStandaloneCodex)
                throw new Exception("Discovery should only suggest a path until check and save");
            dialog.simulateCheck = (probe, _) =>
            {
                probe.CodexCliSha256 = hash;
                dialog.cancelCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return Task.FromResult("late success");
            };
            await dialog.CheckCodexAsync();
            if (dialog.SaveChanges() || dialog.Edited.CodexCliSha256 != "")
                throw new Exception("Cancelled CLI check staged a hash");
            dialog.simulateCheck = (probe, _) => { probe.CodexCliSha256 = hash; return Task.FromResult("ok"); };
            await dialog.CheckCodexAsync();
            if (!dialog.SaveChanges() || ClientSettings.Load() is not
                { UseStandaloneCodex: true } standard || standard.CodexCliPath != detected || standard.CodexCliSha256 != hash)
                throw new Exception("Could not save the checked CLI path and pin");
            dialog.simulatedLocations = [local];
            dialog.storeOption.IsChecked = true;
            dialog.cliOption.IsChecked = true;
            if (dialog.Edited.CodexCliPath != detected || dialog.Edited.CodexCliSha256 != hash)
                throw new Exception("A new installation silently replaced the verified user choice");

            var stale = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.simulateCheck = (probe, ct) => { token = ct; probe.CodexCliSha256 = hash; return stale.Task; };
            var scan = dialog.CheckCodexAsync(scan: true);
            if (dialog.scanCli.IsEnabled || dialog.checkCodex.IsEnabled || dialog.Edited.CodexCliPath != detected)
                throw new Exception("Scan changed the selected CLI or allowed concurrent checks");
            dialog.storeOption.IsChecked = true;
            stale.SetResult("obsolete");
            await scan;
            if (!token.IsCancellationRequested || dialog.cliResults.Children.Count != 0 || !dialog.scanCli.IsEnabled)
                throw new Exception("A stale scan survived a source change");

            dialog.simulateCheck = (_, _) => throw CodexCompatibility.Error("version", "win32", code: 5);
            await dialog.CheckCodexAsync();
            if (!dialog.codexStatus.Text.Contains((string)dialog.scanCli.Content))
                throw new Exception("Store denial should name the CLI scan action");
            dialog.simulatedLocations = [];
            await dialog.CheckCodexAsync(scan: true);
            if (dialog.Edited.UseStandaloneCodex || dialog.cliResults.Children.Count != 0)
                throw new Exception("Missing CLI changed the active choice");
            dialog.simulatedLocations = [detected, local];
            dialog.simulateCheck = (_, _) => Task.FromResult("no hash");
            await dialog.CheckCodexAsync(scan: true);
            if (dialog.cliResults.Children.OfType<Button>().Any() || dialog.cliResults.Children.Count != 2)
                throw new Exception("Scan accepted unverified files");
            dialog.simulateCheck = (probe, _) =>
            {
                if (!probe.UseStandaloneCodex || probe.CodexCliSha256 != "")
                    throw new Exception("Scan probed the wrong source");
                if (probe.CodexCliPath == detected) throw new ChatError("rejected");
                probe.CodexCliSha256 = hash;
                return Task.FromResult("0.169.0");
            };
            dialog.scanCli.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var oldResult = dialog.cliResults.Children.OfType<Button>().Single();
            if (dialog.cliResults.Children.Count != 2 || dialog.Edited.UseStandaloneCodex ||
                dialog.Committed.CodexCliPath != detected || !((TextBlock)oldResult.Content).Text.Contains("0.169.0"))
                throw new Exception("Scan should show a verified alternative without selecting it");
            dialog.simulateCheck = (probe, _) =>
            {
                probe.CodexCliSha256 = probe.CodexCliPath == local ? hash : new string('C', 64);
                return Task.FromResult("ok");
            };
            await dialog.CheckCodexAsync(scan: true);
            oldResult.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.cliResults.Children.OfType<Button>().Count() != 2 || dialog.Edited.UseStandaloneCodex)
                throw new Exception("Stale result accepted or multiple candidates silently selected");
            ((Button)dialog.cliResults.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!dialog.Edited.UseStandaloneCodex || dialog.Edited.CodexCliPath != local ||
                dialog.Edited.CodexCliSha256 != hash || ClientSettings.Load().CodexCliPath != detected ||
                !dialog.SaveChanges() || ClientSettings.Load().CodexCliPath != local || ClientSettings.Load().CodexCliSha256 != hash)
                throw new Exception("Verified result must stage the right pin and wait for Save");
        }
        finally
        {
            dialog.Close();
            File.WriteAllBytes(settings, before);
        }
    }
#endif

    private bool SaveChanges()
    {
        if (needsCliChoice)
        {
            ShowPage(SettingsPage.Codex);
            feedback.Text = L.Pick("Сначала выберите файл codex.exe.", "Choose codex.exe first.");
            pageScroll.UpdateLayout();
            cliPath.BringIntoView();
            return false;
        }
        if (Edited.UseStandaloneCodex && CodexChoiceChanged && (activeCheck != null || Edited.CodexCliSha256.Length == 0))
        {
            ShowPage(SettingsPage.Codex);
            feedback.Text = activeCheck != null
                ? L.Pick("Дождитесь окончания проверки Codex.", "Wait for the Codex check to finish.")
                : L.Pick("Сначала нажмите «Проверить Codex». После успешной проверки нажмите «Сохранить».",
                    "Select Check Codex first. When the check succeeds, select Save.");
            pageScroll.UpdateLayout();
            checkCodex.BringIntoView();
            return false;
        }
        try
        {
            Edited.Save();
            Committed = Edited.Copy();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LocalReports.Event("settings.save-failed");
            Edited.Theme = Committed.Theme;
            RefreshTheme();
            feedback.Text = L.Pick("Не удалось сохранить настройки. Возвращена прежняя тема.",
                "Could not save your settings. The previous theme was restored.");
            return false;
        }
    }
}
