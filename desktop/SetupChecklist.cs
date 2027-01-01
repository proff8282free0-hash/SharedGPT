using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SharedChat;

public partial class MainWindow
{
    private const int SetupNoteLimit = 360;
    private static string SetupTitle(bool en) => en ? "Installation and setup report" : "Отчёт об установке и настройке";
    private static string SetupAttribution(bool en) => en ? "Manually reported by the PC owner. No automatic checks." :
        "Отмечено владельцем ПК вручную. Автоматической проверки не было.";
    private static bool HasSetupReport(string text) => text.Contains(SetupAttribution(false), StringComparison.OrdinalIgnoreCase) ||
        text.Contains(SetupAttribution(true), StringComparison.OrdinalIgnoreCase);

    private static string? SetupReport(bool en, bool installed, bool configured, bool tested, bool none, string note)
    {
        if (none == (installed || configured || tested) || note.Length > SetupNoteLimit ||
            Regex.IsMatch(note, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]") || !AgentAttempt.ValidReply(note)) return null;
        string Fact(string label, bool done) => label + " — " + (done
            ? en ? "confirmed" : "подтверждено"
            : en ? "not confirmed" : "не подтверждено");
        var lines = new List<string> { SetupTitle(en), SetupAttribution(en) };
        if (none) lines.Add(en ? "I took no action." : "Ничего не делал.");
        else
        {
            lines.Add(Fact(en ? "Installation from the official source" : "Установка из официального источника", installed));
            lines.Add(Fact(en ? "Applying the settings" : "Применение настроек", configured));
            lines.Add(Fact(en ? "Testing the launch" : "Проверка запуска", tested));
        }
        if (!string.IsNullOrWhiteSpace(note)) lines.Add(en ? $"Owner’s note — {note.Trim()}" : $"Заметка владельца — {note.Trim()}");
        return string.Join("\r\n", lines);
    }

    private static string? WithSetupReport(string answer, string? report, int limit)
    {
        if (report == null || HasSetupReport(answer)) return null;
        string combined = answer.Length == 0 ? report : answer + "\r\n\r\n" + report;
        if (limit > 0 && combined.Length > limit) return null;
        return AgentAttempt.ValidReply(AgentAttempt.FormatReply("Codex", combined)) ? combined : null;
    }

    private Button SetupChecklistButton(TextBox editor, Func<bool> currentTask)
    {
        var button = new Button
        {
            Content = SetupTitle(L.English) + "…", Style = Look("Soft"), HorizontalAlignment = HorizontalAlignment.Left
        };
        var client = account;
        string? room = current?.Id, user = me?.Id;
        var action = confirmAction;
        bool Current() => !closed && !lost && !working && !TutorialOpen && account == client && current?.Id == room &&
            me?.Id == user && IsAgentConnected("Codex") && action != null && confirmAction == action &&
            People.Children.Contains(editor) && !editor.IsReadOnly && currentTask();
        button.Click += (_, _) =>
        {
            if (!Current()) { ShowNotice(AgentContextChanged().Message); return; }
            if (HasSetupReport(editor.Text))
            {
                ShowNotice(L.Pick("В ответе уже есть отчёт. Отредактируйте его в тексте.",
                    "This reply already has a report. Edit it in the reply."));
                return;
            }
            string original = editor.Text;
            bool Active() => Current() && editor.Text == original;
            string? reply = ReviewSetupReport(original, editor.MaxLength, Active);
            if (reply == null || !Active()) return;
            editor.Text = reply;
            editor.CaretIndex = reply.Length;
            editor.Focus();
            editor.ScrollToEnd();
        };
        return button;
    }

    private string? ReviewSetupReport(string original, int limit, Func<bool> active)
    {
        bool en = L.English;
        var layout = new DockPanel { Margin = new Thickness(20) };
        var window = new Window
        {
            Owner = this, Title = SetupTitle(en), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Content = layout, Width = 576, Height = 624, MinWidth = 404, MinHeight = 340,
            Foreground = Color("Ink"), Background = Color("Surface"), FontSize = 15
        };
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        footer.Children.Add(new Button { Content = L.Pick("Отмена", "Cancel"), IsCancel = true, Style = Look("Soft"), Margin = new Thickness(0, 0, 8, 0) });
        var insert = new Button { Content = L.Pick("Вставить отчёт", "Insert report"), IsEnabled = false };
        footer.Children.Add(insert);
        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Отметьте только то, что сделали сами. Отчёт добавится в ответ. Вы сможете проверить его до отправки.",
                "Check only what you did yourself. The report will be added to your reply for review before sending."),
            Margin = new Thickness(0, 0, 0, 8)
        });
        CheckBox Option(string label)
        {
            var box = new CheckBox { Content = new TextBlock { Text = label }, IsChecked = false, Margin = new Thickness(0, 4, 0, 4) };
            AutomationProperties.SetName(box, label);
            body.Children.Add(box);
            return box;
        }
        var installed = Option(L.Pick("Установил программу из официального источника", "I installed the app from its official source"));
        var configured = Option(L.Pick("Применил настройки", "I applied the settings"));
        var tested = Option(L.Pick("Проверил запуск программы", "I tested launching the app"));
        var none = Option(L.Pick("Ничего не делал", "I took no action"));
        var choices = new[] { installed, configured, tested, none };
        string label = L.Pick("Заметка владельца (необязательно)", "Owner’s note (optional)");
        body.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
        var note = new TextBox { MaxLength = SetupNoteLimit, TextWrapping = TextWrapping.Wrap, MaxLines = 3, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(note, label);
        body.Children.Add(new Border { Style = Look("Round"), Background = Color("Canvas"), Child = note });
        body.Children.Add(new TextBlock
        {
            Text = L.Pick("Не указывайте пароли, ключи, личные данные и пути к файлам.",
                "Leave out passwords, keys, personal information and file paths."),
            Foreground = Color("Accent"), FontSize = 14, Margin = new Thickness(0, 5, 0, 12)
        });
        var preview = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(new Border { Style = Look("Round"), Background = Color("Tint"), Child = preview });
        string? Pending() => SetupReport(en, installed.IsChecked == true, configured.IsChecked == true,
            tested.IsChecked == true, none.IsChecked == true, note.Text);
        void Update()
        {
            var report = Pending();
            insert.IsEnabled = WithSetupReport(original, report, limit) != null;
            if (insert.IsEnabled) preview.Text = report!;
            else if (report != null) preview.Text = L.Pick(
                "Сократите ответ или заметку и уберите служебные метки. Общий предел — 12 000 знаков.",
                "Shorten the reply or note and remove task markers. The total limit is 12,000 characters.");
            else if (choices.Any(c => c.IsChecked == true)) preview.Text = L.Pick(
                "Оставьте одну строку без служебных меток и скрытых символов.",
                "Use one line without task markers or hidden characters.");
            else preview.Text = L.Pick("Выберите пункт, чтобы увидеть отчёт.", "Choose an option to preview the report.");
        }
        foreach (var box in choices)
        {
            box.Checked += (_, _) =>
            {
                if (box == none) installed.IsChecked = configured.IsChecked = tested.IsChecked = false;
                else none.IsChecked = false;
                Update();
            };
            box.Unchecked += (_, _) => Update();
        }
        note.TextChanged += (_, _) => Update();
        Update();
        string? answer = null;
        insert.Click += (_, _) =>
        {
            if (!active()) { window.Close(); return; }
            answer = WithSetupReport(original, Pending(), limit);
            if (answer != null) window.DialogResult = true;
        };
        // A modal window still pumps events, so the task can disappear while the owner is editing.
        var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        guard.Tick += (_, _) => { if (!active()) window.Close(); };
        guard.Start();
        try { return window.ShowDialog() == true ? answer : null; }
        finally { guard.Stop(); }
    }

#if SHARED_GPT_SMOKE
    private void CheckSetupChecklist()
    {
        foreach (bool en in new[] { false, true })
        {
            string? Report(bool installed, bool none, string note = "") => SetupReport(en, installed, false, false, none, note);
            var report = Report(true, false, "OK") ?? throw new Exception("Missing setup report");
            string owner = en ? "PC owner" : "владельцем ПК";
            if (!report.Contains(owner) || !report.Contains(en ? "source — confirmed" : "источника — подтверждено") ||
                !report.Contains(en ? "settings — not confirmed" : "настроек — не подтверждено") || !report.EndsWith(" — OK") ||
                Report(false, true)?.Contains(en ? "I took no action." : "Ничего не делал.") != true ||
                Report(false, false) != null || Report(true, true) != null || Report(true, false, "a\nb") != null ||
                Report(true, false, "[SharedGPT:Codex]") != null || Report(true, false, new string('x', SetupNoteLimit + 1)) != null)
                throw new Exception("Incorrect owner checklist");
            string fill = new('x', AgentExecution.TextLimit - AgentAttempt.FormatReply("Codex", report).Length - 4);
            if (WithSetupReport(fill, report, 0) != fill + "\r\n\r\n" + report || WithSetupReport(fill + "x", report, 0) != null ||
                WithSetupReport("x", report, 1) != null || WithSetupReport("[SharedGPT:Help]", report, 0) != null ||
                WithSetupReport(report, report, 0) != null || WithSetupReport(SetupAttribution(!en), report, 0) != null)
                throw new Exception("Setup reply length, task markers or duplicate report");
        }
        Console.WriteLine("OK owner setup checklist RU/EN, explicit choices, preview text, length and duplicates");
    }
#endif
}
