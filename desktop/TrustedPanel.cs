using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SharedChat;

internal sealed record TrustOptions(bool Share, bool Attachments, bool AiOnly, string? Folder, TaskPlan? Plan, bool Apply)
{
    public override string ToString() => nameof(TrustOptions);
}

public partial class MainWindow
{
    // Reject network locations, roots and links before entering a folder. The caller
    // must independently recheck the selected location at the time of each operation.
    private static bool TrustedLocalFolder(string path)
    {
        if (path.Length <= 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(2).IndexOfAny(':', '/', '\0') >= 0 ||
            path.Any(c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator) ||
            !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return false;
        var home = LocalLayout.ProfileRoot;
        if (string.IsNullOrEmpty(home) || !path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var relative = path[(home.Length + 1)..].Split('\\');
        if (relative.Length < 2 || relative[0].Equals("AppData", StringComparison.OrdinalIgnoreCase)) return false;
        string folder = path[..3];
        if (new DriveInfo(folder).DriveType != DriveType.Fixed) return false;
        foreach (var part in path[3..].Split('\\'))
        {
            if (part.Length == 0 || part[0] == '.' || part[^1] is ' ' or '.' || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;
            folder = Path.Combine(folder, part);
            if ((File.GetAttributes(folder) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return false;
        }
        return true;
    }

    private void OpenTrustedPanel(Person peer, string? sample, Func<TrustOptions, Task> grant)
    {
        if (closed || TutorialOpen || account == null || current?.IsVault != false ||
            string.IsNullOrWhiteSpace(peer.Id) || peer.Id == me.Id || peer.Id.Any(char.IsWhiteSpace) ||
            peer.Id.Equals("@all", StringComparison.OrdinalIgnoreCase) || !members.Contains(peer))
        {
            ShowNotice(AgentContextChanged().Message);
            return;
        }

        var client = account;
        string user = me.Id, room = current.Id;
        string name = AgentName(peer);
        bool open = true;
        bool Here() => open && !closed && account == client && me?.Id == user &&
            current is { IsVault: false } && current.Id == room && members.Contains(peer);
        TextBlock Text(string text, string brush = "Muted") => new()
        {
            Text = text, Foreground = Color(brush), TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 19
        };
        CheckBox Option(string id, string label, bool initial = false)
        {
            var title = Text(label, "Ink");
            title.FontWeight = FontWeights.SemiBold;
            var box = new CheckBox
            {
                IsChecked = initial, Content = title, Margin = new Thickness(0, 7, 0, 1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetAutomationId(box, id);
            AutomationProperties.SetName(box, label);
            return box;
        }
        var aiOnly = Option("TrustAIOnly", L.Pick("Только задачи с пометкой «через ИИ»", "Only tasks marked as sent via AI"), true);
        var files = Option("TrustFiles", L.Pick("Принимать текстовые вложения", "Accept text attachments"));
        var share = Option("TrustShare", L.Pick("Отвечать автору лично без моей проверки", "Reply privately to the sender without my review"));
        var local = Option("TrustLocal", L.Pick("Сверять список файлов в одной папке на этом ПК", "Check a file list in one folder on this PC"));
        var apply = Option("TrustApply", L.Pick(
            "Разрешаю один перенос по точному образцу только по /apply, без перезаписи файлов",
            "Allow a one-time move matching this exact plan only on /apply, without overwriting files"));
        var consent = Option("TrustConsent", L.Pick(
            $"Разрешаю обрабатывать новые личные задачи от участника «{name}» без подтверждения каждой, только на выбранных условиях.",
            $"Allow new private tasks from {name} without asking me each time, only under the conditions selected here."));
        var preview = new TextBox
        {
            Text = sample ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxLength = TaskPlan.MaxLength, MinHeight = 48, MaxHeight = 130, VerticalAlignment = VerticalAlignment.Top,
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsUndoEnabled = false
        };
        AutomationProperties.SetName(preview, L.Pick("Согласованный образец", "Agreed plan"));
        var details = new StackPanel();
        var choose = new Button
        {
            Style = Look("Soft"), Content = L.Pick("Выбрать папку…", "Choose folder…"),
            Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 10, 0)
        };
        string noFolder = L.Pick("Папка не выбрана", "No folder selected");
        var location = Text(noFolder, "Ink");
        string? folder = null;
        var problem = Text("", "Accent");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        TaskPlan? Parsed() => local.IsChecked == true ? TaskPlan.Parse(preview.Text) : null;

        async Task Submit()
        {
            if (!Here() || !People.Children.Contains(consent) || consent.IsChecked != true ||
                roomSettings?.Permissions is not { Ai: true, Direct: true } rights ||
                files.IsChecked == true && !rights.Files) throw AgentContextChanged();
            var plan = Parsed();
            if (local.IsChecked == true && (folder == null || plan == null))
                throw new ChatError(L.Pick("Выберите папку и проверьте образец.", "Choose a folder and review the plan."));
            var options = new TrustOptions(share.IsChecked == true, files.IsChecked == true,
                aiOnly.IsChecked != false, plan == null ? null : folder, plan, plan != null && apply.IsChecked == true);
            consent.IsChecked = false;
            await grant(options);
            if (Here() && People.Children.Contains(consent)) Dismiss();
        }

        string allow = L.Pick("Разрешить", "Allow");
        Dialog(L.Pick("Доверенные задачи Codex", "Trusted Codex tasks"),
            L.Pick($"Чат «{current.Name}» · {name}", $"Chat “{current.Name}” · {name}"), allow, Submit);
        var width = DialogCard.MaxWidth;
        var height = PeopleScroll.MaxHeight;
        var padding = DialogCard.Padding;
        var style = Alternate.Style;
        resetTaskPanel = () =>
        {
            open = false;
            folder = null;
            preview.Clear();
            DialogCard.MaxWidth = width;
            DialogCard.Padding = padding;
            PeopleScroll.MaxHeight = height;
            Alternate.Style = style;
            Confirm.ClearValue(IsEnabledProperty);
        };
        DialogCard.MaxWidth = 652;
        DialogCard.Padding = new Thickness(22, 16, 22, 16);
        Alternate.Style = Look("Soft");
        PeopleScroll.MaxHeight = double.PositiveInfinity;
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        DialogBodyScroll.ScrollToTop();
        var summary = Text(L.Pick(
            $"До {AgentTrustSession.Limit} новых личных задач без ограничения по времени. Работают по очереди, даже в фоне. Облачный Codex получит текст и использует ваш лимит.",
            $"Up to {AgentTrustSession.Limit} new private tasks with no time limit. Tasks run one at a time, even in the background. Cloud Codex receives the text and uses your allowance."), "Accent");
        summary.FontWeight = FontWeights.SemiBold;
        People.Children.Add(new Border
        {
            Background = Color("Tint"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Child = summary
        });
        void Add(CheckBox box, string explanation)
        {
            People.Children.Add(box);
            var text = Text(explanation);
            text.Margin = new Thickness(19, 0, 0, 2);
            People.Children.Add(text);
        }
        Add(aiOnly, L.Pick(
            "Сервер видит отправку через ИИ этого аккаунта, но не различает Codex и Classic. Снимите отметку, чтобы принимать и задачи, написанные вручную.",
            "The server marks AI sends from this account. It cannot tell Codex from Classic. Uncheck to also accept manually written tasks."));
        bool filePermission = roomSettings?.Permissions.Files == true;
        files.IsEnabled = filePermission;
        if (!filePermission)
            files.ToolTip = L.Pick("В этой беседе нет разрешения на файлы.", "File sharing is disabled in this chat.");
        ToolTipService.SetShowOnDisabled(files, true);
        Add(files, L.Pick("Облачный Codex получит текст из TXT, MD, CSV и JSON в UTF-8 до 32 КиБ.\nКоманды /check и /apply обрабатываются только на этом ПК.",
            "Cloud Codex receives text from UTF-8 TXT, MD, CSV and JSON files up to 32 KiB.\nCommands /check and /apply are processed only on this PC."));
        Add(share, L.Pick("Автор видит статус. Без этой отметки ответы останутся у вас в «Заданиях ИИ».\nПо /setup отчёт об установке вы всегда отправляете вручную.",
            "The sender sees task status. Leave this off to keep replies in AI tasks for your review.\nFor /setup, you always send the installation report manually."));
        Add(local, L.Pick("Команда /check только сверяет образец. Файлы и локальные пути не отправляются. В автоответе только счётчики.",
            "/check only compares the plan. Files and local paths stay on this PC. Automatic replies contain counts only."));
        details.Margin = new Thickness(19, 6, 0, 6);
        People.Children.Add(details);
        var row = new DockPanel();
        row.Children.Add(choose);
        row.Children.Add(location);
        details.Children.Add(row);
        var tip = Text(L.Pick(
            "Выберите вложенную папку проекта в своём профиле Windows на локальном несъёмном диске, например в «Документах». AppData и ссылки не подходят. Подпапки из образца должны существовать. Введите от 1 до 16 строк по образцу",
            "Choose a nested project folder in your Windows profile on a fixed local drive, for example in Documents. AppData and links are excluded. The plan's subfolders must exist. Enter 1 to 16 lines using this format"));
        tip.Margin = new Thickness(0, 6, 0, 2);
        details.Children.Add(tip);
        details.Children.Add(Text(L.Pick("Входящие/notes.txt -> Архив/notes.txt", "Inbox/notes.txt -> Archive/notes.txt"), "Ink"));
        details.Children.Add(new Border { Child = preview, Style = Look("Round"), Background = Color("Canvas"), Margin = new Thickness(0, 5, 0, 2) });
        details.Children.Add(problem);
        details.Children.Add(apply);
        var revoke = Text(L.Pick("Заменит прежнее разрешение. Отозвать можно под заголовком чата. Смена чата, выход или отключение Codex отменят разрешение.",
            "Replaces prior permission. Revoke under the chat title. Switching chats, signing out or disconnecting Codex ends permission."));
        revoke.Margin = new Thickness(0, 8, 0, 2);
        People.Children.Add(revoke);
        People.Children.Add(consent);

        void RefreshTrust()
        {
            if (!open) return;
            bool enabled = local.IsChecked == true;
            details.Visibility = Vis(enabled);
            Confirm.Content = enabled ? L.Pick("Сверить список", "Review changes") : allow;
            string error = "";
            if (enabled)
            {
                try { _ = Parsed(); }
                catch (ChatError ex) { error = ex.Message; }
            }
            problem.Text = error;
            problem.Visibility = Vis(error.Length > 0);
            bool ready = Here() && (files.IsChecked != true || roomSettings?.Permissions.Files == true) &&
                (!enabled || (folder != null && error.Length == 0));
            apply.IsEnabled = enabled && ready;
            consent.IsEnabled = ready;
            Confirm.IsEnabled = ready && consent.IsChecked == true;
        }
        void Changed(bool plan)
        {
            if (!open) return;
            consent.IsChecked = false;
            if (plan) apply.IsChecked = false;
            RefreshTrust();
        }
        foreach (var box in new[] { aiOnly, files, share, local, apply })
        {
            box.Checked += (_, _) => Changed(box == local);
            box.Unchecked += (_, _) => Changed(box == local);
        }
        preview.TextChanged += (_, _) => Changed(true);
        consent.Checked += (_, _) => RefreshTrust();
        consent.Unchecked += (_, _) => RefreshTrust();
        choose.Click += (_, _) =>
        {
            if (!Here() || local.IsChecked != true || working) return;
            var picker = new OpenFolderDialog { Title = L.Pick("Папка проекта", "Project folder"), Multiselect = false, AddToRecent = false, DereferenceLinks = false };
            try
            {
                if (picker.ShowDialog(this) != true || !Here()) return;
                folder = TrustedLocalFolder(picker.FolderName) ? picker.FolderName : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException or NotSupportedException)
            {
                folder = null;
            }
            location.Text = folder ?? noFolder;
            Changed(true);
            if (folder == null) ShowNotice(L.Pick("Выберите вложенную папку своего профиля Windows на локальном несъёмном диске, вне AppData и без ссылок.",
                "Choose a nested folder in your Windows profile on a fixed local drive, outside AppData and without links."));
        };
        RefreshTrust();
        aiOnly.Focus();
    }

#if SHARED_GPT_SMOKE
    private void CheckTrustedPanel(Action<string> snapshot)
    {
        var saved = (Draft.Text, selected, attachment, retry, agentTrust, current, account);
        var style = (DialogCard.MaxWidth, DialogCard.Padding, PeopleScroll.MaxHeight, Alternate.Style);
        var peer = members.First(p => p.Id != me.Id);
        string sample = L.Pick("Входящие/notes.txt -> Архив/notes.txt", "Inbox/notes.txt -> Archive/notes.txt");
        string suffix = L.English ? "-en" : "";
        OpenTrustedPanel(peer, sample, _ => throw new Exception("Grant during smoke"));
        CheckBox Get(string id) => People.Children.OfType<CheckBox>().Single(b => AutomationProperties.GetAutomationId(b) == id);
        var only = Get("TrustAIOnly");
        var local = Get("TrustLocal");
        var grant = Get("TrustConsent");
        var section = People.Children.OfType<StackPanel>().Single();
        var apply = section.Children.OfType<CheckBox>().Single();
        var input = section.Children.OfType<Border>().Select(b => b.Child).OfType<TextBox>().Single();
        if (Confirm.IsEnabled || only.IsChecked != true || local.IsChecked != false || grant.IsChecked != false ||
            Get("TrustFiles").IsChecked != false || Get("TrustShare").IsChecked != false || apply.IsChecked != false ||
            section.Visibility != Visibility.Collapsed || !DialogInfo.Text.Contains(AgentName(peer)))
            throw new Exception("Trusted defaults or peer");
        if (!People.Children.OfType<Border>().Select(b => b.Child).OfType<TextBlock>()
            .Any(t => t.Text.Contains(L.Pick("без ограничения по времени", "no time limit"))))
            throw new Exception("Trusted tasks missing duration notice");
        snapshot("trusted" + suffix);
        if (Confirm.ActualHeight < 30 || DialogCard.ActualHeight > 643 || DialogBodyScroll.ScrollableHeight > 1)
            throw new Exception($"Trusted layout at 1034x670 {DialogCard.ActualHeight} / {DialogBodyScroll.ScrollableHeight}");
        foreach (var option in new[] { only, Get("TrustShare"), Get("TrustFiles"), local })
        {
            grant.IsChecked = true;
            if (!Confirm.IsEnabled) throw new Exception("Trusted consent unavailable");
            option.IsChecked = option.IsChecked != true;
            if (Confirm.IsEnabled || grant.IsChecked != false) throw new Exception("Trusted stale consent");
        }
        if (input.Text != sample || section.Visibility != Visibility.Visible || apply.IsEnabled || grant.IsEnabled ||
            Confirm.Content as string != L.Pick("Сверить список", "Review changes"))
            throw new Exception("Trusted plan or missing folder");
        DialogBodyScroll.ScrollToBottom();
        snapshot("trusted-plan" + suffix);
        if (DialogBodyScroll.ScrollableHeight <= 0 || Confirm.ActualHeight < 30) throw new Exception("Trusted plan scroll");
        input.SelectedText = "bad";
        if (Confirm.IsEnabled || apply.IsEnabled || grant.IsChecked != false) throw new Exception("Trusted edited plan");
        local.IsChecked = false;
        if (Confirm.IsEnabled || apply.IsChecked != false || section.Visibility != Visibility.Collapsed)
            throw new Exception("Trusted disabled plan");
        Alternate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Shade.Visibility != Visibility.Collapsed || confirmAction != null || resetTaskPanel != null ||
            saved != (Draft.Text, selected, attachment, retry, agentTrust, current, account) ||
            style != (DialogCard.MaxWidth, DialogCard.Padding, PeopleScroll.MaxHeight, Alternate.Style))
            throw new Exception("Trusted panel did not restore the chat");
        Console.WriteLine("OK Trusted panel " + (L.English ? "EN" : "RU") + ", defaults, consent reset, plan, scroll and cancel");
    }
#endif
}
