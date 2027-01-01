using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SharedChat;

public partial class MainWindow
{
    // One scrollable document with persistent cancel/accept actions, including on small screens.
    private sealed class FolderDialog : Window
    {
        internal readonly StackPanel Body = new();
        internal readonly TextBlock Status = new() { Margin = new Thickness(0, 8, 0, 2), FontSize = 13 };
        internal readonly Button Accept = new() { IsEnabled = false };
        internal readonly Button Cancel = new() { IsCancel = true, Content = L.Pick("Отмена", "Cancel") };
        internal readonly List<TextBox> Pages = [];
        internal CheckBox? Consent;
        internal Button? Apply, Confirm, Tools;
        internal string? Answer;
        internal bool Finished, Writing, MachineOpen;

        internal FolderDialog(string title, string action)
        {
            Title = title;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Width = Math.Min(820, SystemParameters.WorkArea.Width);
            Height = Math.Min(720, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(470, Width);
            MinHeight = Math.Min(400, Height);
            FontSize = 14;
            SetResourceReference(BackgroundProperty, "Surface");
            SetResourceReference(ForegroundProperty, "Ink");
            var root = new DockPanel { Margin = new Thickness(22, 16, 22, 16) };
            Content = root;
            UseLayoutRounding = true;
            var footer = new StackPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            Status.SetResourceReference(ForegroundProperty, "Accent");
            AutomationProperties.SetLiveSetting(Status, AutomationLiveSetting.Polite);
            footer.Children.Add(Status);
            Cancel.SetResourceReference(StyleProperty, "Soft");
            Cancel.Margin = new Thickness(0, 0, 8, 0);
            Accept.Content = action;
            footer.Children.Add(new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
                Children = { Cancel, Accept }
            });
            root.Children.Add(new ScrollViewer
            {
                Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0)
            });
            var heading = Line(title);
            heading.SetResourceReference(StyleProperty, "Title");
            // Wait for the local operation's result before dismissing its owner.
            Closing += (_, e) => { if (Writing || MachineOpen) e.Cancel = true; };
            Closed += (_, _) => Finished = true;
        }

        internal TextBlock Line(string text, string brush = "Ink")
        {
            var label = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(ForegroundProperty, brush);
            Body.Children.Add(label);
            return label;
        }

        internal TextBox Page(string name, string text, bool editable = false)
        {
            Line(name).FontWeight = FontWeights.SemiBold;
            var box = new TextBox
            {
                Text = text, IsReadOnly = !editable, IsUndoEnabled = editable, IsReadOnlyCaretVisible = true,
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 78, MaxHeight = editable ? 158 : 170,
                FontFamily = new FontFamily(editable ? "Segoe UI" : "Consolas"), FontSize = 14
            };
            AutomationProperties.SetName(box, name);
            var border = new Border { Child = box, Margin = new Thickness(0, 0, 0, 12) };
            border.SetResourceReference(StyleProperty, "Round");
            border.SetResourceReference(Border.BackgroundProperty, "Canvas");
            Body.Children.Add(border);
            Pages.Add(box);
            return box;
        }

        internal CheckBox Agreement(string text)
        {
            var box = new CheckBox
            {
                IsChecked = false, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 10)
            };
            AutomationProperties.SetName(box, text);
            Body.Children.Add(box);
            return Consent = box;
        }

        internal Button OfferTools(DuoFiles files, Func<Task>? verifyAccess = null, CancellationToken token = default)
        {
            var button = Tools = new Button
            {
                Content = L.Pick("Инструменты ПК…", "PC tools…"), HorizontalAlignment = HorizontalAlignment.Left,
                MinHeight = 34, Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 0, 10), ToolTip = L.Pick(
                    "Посмотреть доступные проверки и выбрать, какими результатами делиться с Codex.",
                    "View available checks and choose which results to share with Codex.")
            };
            button.SetResourceReference(StyleProperty, "Soft");
            button.Click += (_, _) =>
            {
                if (!button.IsEnabled || Finished || !IsVisible || Writing || MachineOpen || token.IsCancellationRequested) return;
                MachineOpen = true;
                button.IsEnabled = false;
                try { DuoMachineUi.Show(this, files, verifyAccess, token); }
                catch (Exception ex)
                {
                    Status.Text = ex is ChatError ? ex.Message : L.Pick("Не удалось открыть инструменты ПК.",
                        "Could not open PC tools.");
                }
                finally
                {
                    MachineOpen = false;
                    button.IsEnabled = true;
                    if (token.IsCancellationRequested && !Finished) Close();
                }
            };
            Body.Children.Add(button);
            return button;
        }

        internal void Preview(DuoFiles files)
        {
            Status.Text = "";
            Line(L.Pick("Проверьте выбранные файлы. Поиск ограничен ими, путь папки остаётся на этом ПК. Собеседник увидит проверенный вами ответ.",
                "Review the selected files. Search is limited to them, and the folder path stays on this PC. The other member sees the reply you review."));
            Line(DuoPrivacy, "Accent").FontWeight = FontWeights.SemiBold;
            Line(L.Pick($"Выбрано файлов: {files.Files.Count}", $"Selected files: {files.Files.Count}")).FontWeight = FontWeights.SemiBold;
            Line(files.Folder, "Muted");
            foreach (var file in files.Files) Page(file.Name, file.Text);
            OfferTools(files);
            var consent = Agreement(L.Pick("Разрешаю передавать облачному Codex имена, тексты и диагностику этих файлов, а также только выбранные мной сводки инструментов ПК на время этой задачи. Каждую правку подтвержу отдельно.",
                "Share these file names, texts and diagnostics with cloud Codex for this task, along with only the PC tool summaries I select. I will approve each file change separately."));
            consent.Checked += (_, _) => Accept.IsEnabled = true;
            consent.Unchecked += (_, _) => Accept.IsEnabled = false;
            Accept.Click += (_, _) => { if (IsVisible && !MachineOpen && consent.IsChecked == true) DialogResult = true; };
        }
    }

    private static FolderDialog FolderConsent() => new(L.Pick("Файлы для моего Codex", "Files for my Codex"),
        L.Pick("Разрешить чтение", "Allow reading"));

    private DuoFiles? PickDuoFiles()
    {
        if (closed) return null;
        var folder = new OpenFolderDialog
        {
            Title = L.Pick("Выберите локальную папку без ссылок", "Choose a local folder without links"),
            Multiselect = false, AddToRecent = false, DereferenceLinks = false
        };
        try
        {
            if (folder.ShowDialog(this) != true || closed) return null;
            var picker = new OpenFileDialog
            {
                Title = L.Pick("1–5 файлов из этой папки · UTF-8 · до 32 КиБ каждый · всего до 24 000 знаков",
                    "1–5 files in this folder · UTF-8 · up to 32 KiB each · 24,000 characters total"),
                InitialDirectory = folder.FolderName, CheckFileExists = true, CheckPathExists = true,
                AddToRecent = false, RestoreDirectory = true, Multiselect = true, DereferenceLinks = false,
                AddExtension = false, Filter = L.Pick("Текст и настройки", "Text and settings") +
                    "|*.txt;*.md;*.csv;*.ini;*.json;*.yaml;*.yml;*.toml"
            };
            if (picker.ShowDialog(this) != true || closed) return null;
            string directory = folder.FolderName;
            string[] paths = picker.FileNames;
            var dialog = FolderConsent();
            dialog.Owner = this;
            dialog.Status.Text = L.Pick("Проверяем выбранные файлы на этом ПК…", "Checking the selected files on this PC…");
            DuoFiles? files = null;
            dialog.Loaded += async (_, _) =>
            {
                try
                {
                    var snapshot = await Task.Run(() => DuoFiles.Read(directory, paths));
                    if (dialog.Finished || closed) return;
                    dialog.Preview(snapshot);
                    files = snapshot;
                }
                catch (Exception ex)
                {
                    if (!dialog.Finished) dialog.Status.Text = ex is ChatError ? ex.Message : L.Pick(
                        "Не удалось прочитать выбранные файлы. Проверьте папку и формат UTF-8.",
                        "Could not read the selected files. Check the folder and UTF-8 encoding.");
                }
            };
            return dialog.ShowDialog() == true && !closed && dialog.Consent?.IsChecked == true ? files : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or COMException or System.Security.SecurityException)
        {
            ShowNotice(L.Pick("Не удалось выбрать локальные файлы. Проверьте папку и права доступа.",
                "Could not select local files. Check the folder and your access."));
            return null;
        }
    }

    // Localized suggestions only. Never pass a request from the model to the tools dialog.
    private static string? FolderRequestHint(string? request) => request switch
    {
        "versions" => L.Pick("Codex предлагает проверить версии Git, Python, Node.js и .NET. Это необязательно. Вы сами решаете, проверить ли версии и передать ли сводку.",
            "Codex suggests checking Git, Python, Node.js and .NET versions. This is optional. You decide whether to check versions and share a summary."),
        "build" => L.Pick("Codex предлагает собрать проект .NET. Это необязательно. Вы сами выбираете доверенный файл .csproj и команду, затем подтверждаете один запуск.",
            "Codex suggests building a .NET project. This is optional. Choose a trusted .csproj and command yourself, then approve a single run."),
        "test" => L.Pick("Codex предлагает запустить тесты проекта .NET. Это необязательно. Вы сами выбираете доверенный файл .csproj и команду, затем подтверждаете один запуск.",
            "Codex suggests running the .NET project tests. This is optional. Choose a trusted .csproj and command yourself, then approve a single run."),
        _ => null
    };

    private static FolderDialog FolderReview(DuoFiles files, DuoSuggestions reply, string peer,
        Func<Task> verifyAccess, CancellationToken token)
    {
        var dialog = new FolderDialog(L.Pick("Проверить ответ Codex", "Review the Codex reply"),
            L.Pick("Отправить ответ", "Send reply"));
        dialog.Line(L.Pick($"Лично для «{peer}». Проверьте текст ниже. Он попадёт в переписку и запросы обоих Codex.",
            $"Private reply to “{peer}”. Check the text below. It will go into the chat and both Codex assistants’ requests."));
        dialog.Line(DuoPrivacy, "Accent");
        var answer = dialog.Page(L.Pick("Только этот текст будет отправлен", "Only this text will be sent"), reply.Answer, true);
        var count = dialog.Line("", "Muted");
        if (FolderRequestHint(reply.Request) is { } hint)
            dialog.Line(hint, "Accent").FontWeight = FontWeights.SemiBold;
        var tools = dialog.OfferTools(files, verifyAccess, token);
        if (reply.Search is { } query)
            dialog.Line(L.Pick($"Локальный поиск по выбранным файлам — «{query}». Запрос и результат получит ваш Codex на следующем ходу.",
                $"Local search in the selected files — “{query}”. Your Codex will receive the query and result on its next turn."), "Muted");
        bool busy = false, confirming = false, applied = false;
        string? otherVersion = reply.NewText;
        string Text() => answer.Text.Replace("\r\n", "\n");
        bool CanSend() => !busy && !confirming && !dialog.MachineOpen && !token.IsCancellationRequested &&
            DuoSuggestions.IsAnswer(files, Text(), otherVersion);
        void Refresh()
        {
            dialog.Accept.IsEnabled = CanSend();
            tools.IsEnabled = !busy && !confirming && !dialog.MachineOpen;
            answer.IsReadOnly = busy;
            string length = $"{Text().Length} / {DuoProtocol.AnswerLimit}";
            count.Text = busy || confirming || dialog.Accept.IsEnabled ? length :
                length + L.Pick(" · Проверьте длину. Уберите имена файлов, цитаты из них, служебные метки и скрытые символы.",
                    " · Check the length. Remove file names, copied passages, protocol markers and hidden characters.");
        }
        answer.TextChanged += (_, _) => Refresh();
        dialog.Accept.Click += (_, _) =>
        {
            if (!dialog.IsVisible || !CanSend()) return;
            dialog.Answer = Text();
            dialog.DialogResult = true;
        };
        Refresh();
        if (reply.FileId is not int id || reply.NewText is not string proposed)
        {
            dialog.Line(L.Pick("Изменений файлов нет.", "No file changes."), "Muted");
            return dialog;
        }

        files.Validate(id, proposed);
        var file = files.Files.Single(item => item.Id == id);
        string previous = file.Text;
        string path = Path.Combine(files.Folder, file.Name);
        dialog.Line(L.Pick("Правка только на этом ПК", "Change on this PC only"), "Accent").FontWeight = FontWeights.SemiBold;
        dialog.Line(path);
        dialog.Line(L.Pick("Правка необязательна. После сохранения она останется на ПК даже при отмене отправки ответа.",
            "The change is optional. Once saved, it stays on this PC even if you cancel sending the reply."), "Muted");
        var before = dialog.Page(L.Pick("До", "Before"), previous);
        var after = dialog.Page(L.Pick("После", "After"), proposed);
        // Compare the rendered strings so WPF's CRLF conversion cannot shift the selection.
        string left = before.Text, right = after.Text;
        int first = 0, end = 0, limit = Math.Min(left.Length, right.Length);
        while (first < limit && left[first] == right[first]) first++;
        while (end < limit - first && left[^(end + 1)] == right[^(end + 1)]) end++;
        foreach (var page in new[] { before, after })
        {
            page.IsInactiveSelectionHighlightEnabled = true;
            page.Select(first, page.Text.Length - first - end);
            page.Loaded += (_, _) =>
            {
                int line = page.GetLineIndexFromCharacterIndex(first);
                if (line > 0) page.ScrollToLine(line - 1);
            };
        }
        var apply = dialog.Apply = new Button
        {
            Content = L.Pick("Применить к файлу…", "Apply to file…"), HorizontalAlignment = HorizontalAlignment.Left
        };
        apply.SetResourceReference(StyleProperty, "Soft");
        dialog.Body.Children.Add(apply);
        var consent = dialog.Agreement(L.Pick(
            $"Подтверждаю замену текста в «{file.Name}» на вариант «После». Если исходная версия изменилась, запись будет отклонена. Резервная копия останется рядом.",
            $"Replace the text in “{file.Name}” with the version shown under After. If the original changed, the write will be rejected. A backup will stay beside it."));
        var back = new Button { Content = L.Pick("Без правки", "Skip change"), Margin = new Thickness(0, 0, 8, 0) };
        back.SetResourceReference(StyleProperty, "Soft");
        var confirm = dialog.Confirm = new Button { Content = L.Pick("Заменить текст", "Replace text"), IsEnabled = false };
        var actions = new WrapPanel { Children = { back, confirm } };
        dialog.Body.Children.Add(actions);
        void Confirming(bool show)
        {
            confirming = show;
            consent.IsChecked = false;
            confirm.IsEnabled = false;
            consent.Visibility = actions.Visibility = Vis(show);
            apply.Visibility = Vis(!show && !applied);
            Refresh();
        }
        Confirming(false);
        apply.Click += (_, _) =>
        {
            if (busy || confirming || applied || dialog.MachineOpen || token.IsCancellationRequested) return;
            Confirming(true);
            consent.Focus();
            actions.BringIntoView();
        };
        back.Click += (_, _) => { if (!busy) Confirming(false); };
        consent.Checked += (_, _) => confirm.IsEnabled = confirming && !busy && !applied && !token.IsCancellationRequested;
        consent.Unchecked += (_, _) => confirm.IsEnabled = false;
        confirm.Click += async (_, _) =>
        {
            if (busy || applied || dialog.MachineOpen || !confirming || consent.IsChecked != true ||
                !dialog.IsVisible || token.IsCancellationRequested) return;
            busy = true;
            back.IsEnabled = consent.IsEnabled = confirm.IsEnabled = false;
            Refresh();
            dialog.Status.Text = L.Pick("Проверяем доступ к задаче…", "Checking access to the task…");
            try
            {
                await verifyAccess();
                if (token.IsCancellationRequested || !dialog.IsVisible || dialog.Finished) return;
                dialog.Writing = true;
                dialog.Cancel.IsEnabled = false;
                dialog.Status.Text = L.Pick("Сохраняем файл и резервную копию…", "Saving the file and backup…");
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    files.Apply(id, proposed);
                }, token);
                applied = true;
                otherVersion = previous;
                dialog.Status.Text = L.Pick($"Сохранён «{file.Name}». Копия рядом — {files.LastBackupName}",
                    $"Saved “{file.Name}”. Backup in the same folder — {files.LastBackupName}");
            }
            catch (Exception ex)
            {
                if (!dialog.Finished) dialog.Status.Text = ex is ChatError ? ex.Message : L.Pick(
                    "Не удалось подтвердить правку. Проверьте доступ и текущую версию файла.",
                    "Could not confirm the change. Check your access and the current file version.");
                if (!dialog.Finished && dialog.Writing && files.LastBackupName is { } backup)
                    dialog.Status.Text += L.Pick($" Копия рядом — {backup}", $" Backup in the same folder — {backup}");
            }
            finally
            {
                dialog.Writing = busy = false;
                if (!dialog.Finished)
                {
                    if (token.IsCancellationRequested) dialog.Close();
                    else
                    {
                        dialog.Cancel.IsEnabled = back.IsEnabled = consent.IsEnabled = true;
                        Confirming(false);
                    }
                }
            }
        };
        return dialog;
    }

    private string? ReviewFolderReply(DuoFiles files, DuoSuggestions reply, string peer,
        Func<Task> verifyAccess, CancellationToken token)
    {
        if (closed || token.IsCancellationRequested) return null;
        var dialog = FolderReview(files, reply, peer, verifyAccess, token);
        dialog.Owner = this;
        using var cancel = token.Register(() =>
        {
            _ = dialog.Dispatcher.InvokeAsync(() => { if (!dialog.Finished && !dialog.Writing && !dialog.MachineOpen) dialog.Close(); });
        });
        return dialog.ShowDialog() == true && !closed && !token.IsCancellationRequested ? dialog.Answer : null;
    }

#if SHARED_GPT_SMOKE
    private void CheckDuoFolderUi(DuoFiles files, DuoSuggestions reply)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var read = FolderConsent();
        bool verified = false;
        var review = FolderReview(files, reply, "Test", () => { verified = true; throw new ChatError("test"); }, CancellationToken.None);
        try
        {
            read.Preview(files);
            if (read.Tools == null || read.Accept.IsEnabled || read.Pages.Count != files.Files.Count || read.Pages.Any(b => !b.IsReadOnly) ||
                read.Consent?.IsChecked != false) throw new Exception("File reading preapproved or preview missing");
            read.Consent.IsChecked = true;
            if (!read.Accept.IsEnabled) throw new Exception("Missing read consent");
            read.Consent.IsChecked = false;
            if (read.Accept.IsEnabled) throw new Exception("Stale read consent");
            string? shared = DuoMachineUi.ForModel(files);
            foreach (var request in new string?[] { null, "versions", "build", "test", "unrecognized" })
            {
                var suggestion = reply with { FileId = null, NewText = null, Request = request };
                var local = FolderReview(files, suggestion, "Test", () => { verified = true; throw new ChatError("test"); }, CancellationToken.None);
                try
                {
                    if (local.Tools == null || !local.Accept.IsEnabled || local.Pages.Count != 1 ||
                        local.Pages[0].Text.Replace("\r\n", "\n") != reply.Answer || local.Answer != null ||
                        local.MachineOpen || verified || DuoMachineUi.ForModel(files) != shared)
                        throw new Exception("A tool hint altered the reply or started an operation");
                    int index = local.Body.Children.IndexOf(local.Tools);
                    string? hint = FolderRequestHint(request);
                    if ((hint != null) != (request is "versions" or "build" or "test") ||
                        hint != null && (index < 1 || local.Body.Children[index - 1] is not TextBlock label || label.Text != hint))
                        throw new Exception("Missing or unexpected local tool hint");
                }
                finally { local.Close(); }
            }
            if (review.Pages.Count != 3 || !review.Accept.IsEnabled || review.Pages[0].IsReadOnly ||
                review.Pages.Skip(1).Any(b => !b.IsReadOnly) || review.Consent?.IsChecked != false ||
                review.Confirm?.IsEnabled != false || review.Apply == null) throw new Exception("Unsafe initial reply state");
            var editor = review.Pages[0];
            editor.Text = "[SharedGPT:Duo]";
            if (review.Accept.IsEnabled) throw new Exception("Protocol marker passed as reply");
            editor.Text = files.Files[0].Name;
            if (review.Accept.IsEnabled) throw new Exception("Local file name leaked into reply");
            editor.Text = files.Folder;
            if (review.Accept.IsEnabled) throw new Exception("Local folder leaked into reply");
            editor.Text = reply.Answer;
            Click(review.Apply);
            if (review.Accept.IsEnabled || review.Confirm.IsEnabled || review.Tools?.IsEnabled != false || verified)
                throw new Exception("Change preapproved or tools available during confirmation");
            review.Consent.IsChecked = true;
            if (!review.Confirm.IsEnabled || verified || review.Answer != null) throw new Exception("Premature write or reply");
            review.Consent.IsChecked = false;
            if (review.Confirm.IsEnabled) throw new Exception("Stale change approval");
            Console.WriteLine("OK Duo folder UI, read consent, editable reply, separate local change approval");
        }
        finally { read.Close(); review.Close(); }
    }
#endif
}
