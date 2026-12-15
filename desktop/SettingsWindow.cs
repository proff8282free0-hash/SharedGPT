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
    private readonly TextBlock feedback = new() { FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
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
        MinWidth = 490;
        MinHeight = 370;
        Width = Math.Min(610, SystemParameters.WorkArea.Width);
        Height = Math.Min(740, SystemParameters.WorkArea.Height);
        Background = Paint("Surface");
        Foreground = Paint("Ink");
        UseLayoutRounding = true;
        PreviewKeyDown += CaptureKey;

        var layout = new DockPanel();
        var footer = new StackPanel { Margin = new Thickness(24, 10, 24, 18) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        feedback.Foreground = Paint("Accent");
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        footer.Children.Add(feedback);
        var buttons = new DockPanel();
        footer.Children.Add(buttons);
        var save = new Button { Content = L.Pick("Сохранить", "Save"), MinWidth = 98 };
        var cancel = new Button { Content = L.Pick("Отмена", "Cancel"), IsCancel = true,
            Style = (Style)FindResource("Soft"), Margin = new Thickness(0, 0, 10, 0) };
        var reset = new Button { Content = L.Pick("По умолчанию", "Reset defaults"),
            Style = (Style)FindResource("Bare"), HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += Save;
        reset.Click += (_, _) =>
        {
            Edited = new();
            Refresh();
            feedback.Text = L.Pick("Чтобы применить исходные настройки, нажмите «Сохранить».",
                "Select Save to apply the default settings.");
        };
        DockPanel.SetDock(save, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        buttons.Children.Add(reset);

        var body = new StackPanel { Margin = new Thickness(24, 0, 24, 4) };
        layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
        Content = layout;
        var heading = new DockPanel();
        var updates = new Button
        {
            Style = (Style)FindResource("Soft"), Content = L.Pick("Обновления", "Updates"),
            Margin = new Thickness(8, 11, 0, 5), MinHeight = 30, Padding = new Thickness(12, 4, 12, 4)
        };
        updates.Click += (_, _) =>
        {
            Edited.TranscribeVoice = transcribe.IsChecked == true;
            bool changed = Edited.Theme != current.Theme || Edited.TranscribeVoice != current.TranscribeVoice ||
                Edited.Shortcuts.Any(pair => current.Shortcuts[pair.Key] != pair.Value);
            if (changed && (MessageBox.Show(this, L.Pick("Сохранить изменения и перейти к обновлениям?",
                    "Save changes and open updates?"), Title, MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) != MessageBoxResult.OK || !SaveChanges())) return;
            OpenUpdates = true;
            DialogResult = true;
        };
        DockPanel.SetDock(updates, Dock.Right);
        heading.Children.Add(updates);
        heading.Children.Add(Heading(L.Pick("Тема приложения", "App theme")));
        body.Children.Add(heading);
        var picker = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 0) };
        body.Children.Add(picker);
        foreach (var theme in Enum.GetValues<AppTheme>())
        {
            picker.Children.Add(ThemeButton(theme));
        }
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Предпросмотр действует до закрытия настроек. Нажмите «Сохранить», чтобы оставить тему.",
                "Preview the theme across the app. Select Save to keep it."),
            Style = (Style)FindResource("Small"), Margin = new Thickness(0, 6, 0, 0)
        });

        body.Children.Add(Heading(L.Pick("Голосовые сообщения", "Voice messages")));
        string caption = L.Pick("Расшифровывать голосовые сообщения на этом компьютере",
            "Transcribe voice messages on this computer");
        transcribe.Content = new TextBlock { Text = caption, Foreground = Paint("Ink"), Margin = new Thickness(5, 0, 0, 0) };
        AutomationProperties.SetName(transcribe, caption);
        body.Children.Add(transcribe);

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
            var key = new Button { Style = (Style)FindResource("Soft"), Width = 160, Padding = new Thickness(4) };
            keys.Add(action, key);
            DockPanel.SetDock(key, Dock.Right);
            row.Children.Add(key);
            row.Children.Add(new TextBlock { Text = ActionName(action), Margin = new Thickness(0, 0, 12, 0) });
            body.Children.Add(row);
            key.Click += (_, _) =>
            {
                key.Focus();
                capturing = action;
                key.Content = L.Pick("Нажмите клавиши", "Press keys");
                feedback.Text = action is ChatAction.Send or ChatAction.NewLine
                    ? L.Pick("Enter, Shift+Enter, Ctrl+Enter или Ctrl с буквой. Esc отменяет ввод.",
                        "Use Enter, Shift+Enter, Ctrl+Enter or Ctrl with a letter. Esc cancels.")
                    : L.Pick("Ctrl или Ctrl+Shift с буквой или цифрой, F1–F12 кроме F5. Esc отменяет ввод.",
                        "Use Ctrl or Ctrl+Shift with a letter or digit, or F1–F12 except F5. Esc cancels.");
            };
            key.LostKeyboardFocus += (_, _) => { if (capturing == action) EndCapture(); };
        }
        AddDiagnostics(body);
        Refresh();
    }

    private void AddDiagnostics(StackPanel body)
    {
        body.Children.Add(Heading(L.Pick("Диагностика", "Diagnostics")));
        body.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Small"),
            Text = L.Pick("Время, версии и коды ошибок хранятся на этом ПК. Переписка и файлы в отчёт не попадают. Выберите разделы для сохранения в TXT. Отчёт не отправляется автоматически.",
                "Times, versions and error codes stay on this PC. Reports exclude chat text and files. Select sections to save as TXT. Nothing is sent automatically.")
        });
        var choices = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var events = Choice(L.Pick("События приложения", "App events"));
        var crashes = Choice(L.Pick("Сбои приложения", "App crashes"));
        body.Children.Add(choices);
        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        body.Children.Add(actions);
        var reports = AddButton(L.Pick("Отчёты", "Reports"), "Soft");
        reports.ToolTip = L.Pick("Открыть папку отчётов", "Open reports folder");
        reports.Click += (_, _) => OpenFolder(false);
        var failures = AddButton(L.Pick("Сбои", "Crashes"), "Soft");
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

    private static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 10)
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
        foreach (var (alignment, color) in new[]
        {
            (HorizontalAlignment.Left, palette.Surface),
            (HorizontalAlignment.Right, palette.Primary)
        })
        {
            preview.Children.Add(new Border
            {
                HorizontalAlignment = alignment, Background = new SolidColorBrush(color), Margin = new Thickness(8, 3, 8, 3),
                Width = 55, Height = 10, CornerRadius = new CornerRadius(5)
            });
        }
        var card = new StackPanel();
        card.Children.Add(new Border { BorderBrush = new SolidColorBrush(palette.Outline), BorderThickness = new Thickness(1),
            Child = preview });
        var title = new TextBlock { TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 5, 0, 0) };
        card.Children.Add(title);
        var choice = new Button
        {
            Content = card, Tag = label, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(9, 8, 9, 6),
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
#endif

    private bool SaveChanges()
    {
        try
        {
            Edited.Save();
            Committed = Edited;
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
