using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace SharedChat;

public partial class MainWindow
{
    private void OnSettings(object sender, RoutedEventArgs e)
    {
        if (closed || working || transfer != null || classicJob != null || TutorialOpen || Shade.IsVisible) return;
        var dialog = new SettingsWindow(this, preferences);
        if (dialog.ShowDialog() != true) return;
        preferences = dialog.Edited;
        ApplySettings();
    }
}

internal sealed class SettingsWindow : Window
{
    internal ClientSettings Edited { get; private set; }

    private readonly Dictionary<AppTheme, (Button Button, TextBlock Caption)> themes = [];
    private readonly Dictionary<ChatAction, Button> keys = [];
    private readonly TextBlock feedback = new() { FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
    private readonly CheckBox transcribe = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private ChatAction? capturing;

    private Brush Paint(string name) => (Brush)FindResource(name);

    internal SettingsWindow(Window owner, ClientSettings current)
    {
        Edited = current.Copy();
        Owner = owner;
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
        body.Children.Add(Heading(L.Pick("Тема приложения", "App theme")));
        var picker = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 0) };
        body.Children.Add(picker);
        foreach (var theme in Enum.GetValues<AppTheme>())
        {
            picker.Children.Add(ThemeButton(theme));
        }

        body.Children.Add(Heading(L.Pick("Голосовые сообщения", "Voice messages")));
        string caption = L.Pick("Расшифровывать голосовые сообщения на этом компьютере",
            "Transcribe voice messages on this computer");
        transcribe.Content = new TextBlock { Text = caption, Foreground = Paint("Ink"), Margin = new Thickness(5, 0, 0, 0) };
        AutomationProperties.SetName(transcribe, caption);
        body.Children.Add(transcribe);

        body.Children.Add(Heading(L.Pick("Сочетания клавиш", "Keyboard shortcuts")));
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Нажмите на сочетание и введите новое. Shift+Enter добавляет строку, F5 обновляет чат.",
                "Select a shortcut and press new keys. Shift+Enter adds a line. F5 refreshes the chat."),
            Style = (Style)FindResource("Small"), Margin = new Thickness(0, 0, 0, 7)
        });
        foreach (var action in Enum.GetValues<ChatAction>())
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
                feedback.Text = action == ChatAction.Send
                    ? L.Pick("Enter, Ctrl+Enter или Ctrl с буквой. Esc отменяет ввод.",
                        "Use Enter, Ctrl+Enter or Ctrl with a letter. Esc cancels.")
                    : L.Pick("Ctrl или Ctrl+Shift с буквой или цифрой, F1–F12 кроме F5. Esc отменяет ввод.",
                        "Use Ctrl or Ctrl+Shift with a letter or digit, or F1–F12 except F5. Esc cancels.");
            };
            key.LostKeyboardFocus += (_, _) => { if (capturing == action) EndCapture(); };
        }
        Refresh();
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
            feedback.Text = action == ChatAction.Send
                ? L.Pick("Попробуйте Enter, Ctrl+Enter или Ctrl с буквой.", "Try Enter, Ctrl+Enter or Ctrl with a letter.")
                : L.Pick("Это сочетание недоступно. Попробуйте Ctrl с буквой.", "Unavailable shortcut. Try Ctrl with a letter.");
            return;
        }
        foreach (var (other, used) in Edited.Shortcuts)
        {
            if (other == action || used != chord) continue;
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
        try
        {
            Edited.Save();
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            feedback.Text = L.Pick("Не удалось сохранить настройки. Проверьте доступ к папке приложения.",
                "Could not save your settings. Check access to the application data folder.");
        }
    }
}
