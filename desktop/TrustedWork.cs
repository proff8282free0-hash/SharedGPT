using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    // Detailed lists are never used as a model prompt or as the automatic reply.
    private readonly List<(string User, string Room, string Text)> layoutHistory = [];

    private bool ApproveLayout(Person peer, LocalLayout layout)
    {
        bool allow = false;
        var body = new DockPanel { Margin = new Thickness(20) };
        var window = new Window
        {
            Owner = this, Title = L.Pick("Список изменений", "Change list"), Content = body,
            Background = Color("Surface"), Foreground = Color("Ink"), Width = 650, Height = 470,
            MinHeight = 370, MinWidth = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        bool blocked = layout.Armed && layout.Conflicts;
        var header = new TextBlock
        {
            Text = AgentName(peer) + "\n" + (blocked
                ? L.Pick("Есть конфликт или отсутствует файл. Разрешить перенос нельзя. Исправьте список или включите только сверку.",
                    "File missing or conflict. Correct the list or choose check only.")
                : layout.Armed ? L.Pick("При точном совпадении образца разрешить один перенос этих файлов без нового вопроса? Список останется на этом ПК.",
                    "Allow one move of these files without another prompt if the layout matches exactly? Details stay on this PC.")
                : L.Pick("Разрешить только сверку. Файлы останутся на своих местах.",
                    "Allow checks only. Files will stay in their current locations.")),
            FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,12)
        };
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,12,0,0) };
        var cancel = new Button { Content = L.Pick("Назад", "Back"), Style = Look("Soft"), IsCancel = true, Margin = new Thickness(0,0,10,0) };
        var ok = new Button { Content = layout.Armed ? L.Pick("Разрешить один перенос", "Allow one move")
            : L.Pick("Разрешить сверку", "Allow checks"), IsEnabled = !blocked };
        ok.Click += (_, _) => { allow = true; window.DialogResult = true; };
        bar.Children.Add(cancel);
        bar.Children.Add(ok);
        DockPanel.SetDock(bar, Dock.Bottom);
        body.Children.Add(bar);
        body.Children.Add(new TextBox { Text = layout.Preview, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            Background = Color("Tint"), Foreground = Color("Ink"), Padding = new Thickness(10),
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return window.ShowDialog() == true && allow && !blocked;
    }

    private void AddChangeList(StackPanel panel)
    {
        if (current == null || account == null) return;
        var entries = layoutHistory.Where(e => e.User == me.Id && e.Room == current.Id).Reverse().ToArray();
        if (entries.Length == 0) return;
        var button = new Button { Style = Look("Soft"), Content = L.Pick($"Список изменений на этом ПК · {entries.Length}",
            $"Changes on this PC · {entries.Length}"), Margin = new Thickness(0,5,0,0) };
        button.Click += (_, _) =>
        {
            if (account == null || current?.Id != entries[0].Room || me.Id != entries[0].User) return;
            string detail = string.Join("\n\n", entries.Select(e => e.Text));
            Dialog(L.Pick("Список изменений", "Change list"),
                L.Pick("Последние операции в этой беседе. Подробности доступны до выхода из аккаунта или закрытия программы. Файл отчёта содержит местные пути.",
                    "Recent activity in this chat until sign-out or exit. The saved report contains local paths."),
                L.Pick("Сохранить на ПК…", "Save locally…"), async () =>
                {
                    if (account == null || current?.Id != entries[0].Room || me.Id != entries[0].User) throw AgentContextChanged();
                    var picker = new Microsoft.Win32.SaveFileDialog { Filter = "TXT|*.txt", DefaultExt = ".txt",
                        AddToRecent = false, Title = L.Pick("Сохранить отчёт в новый файл TXT", "Save report to a new TXT file"),
                        FileName = $"SharedGPT-changes-{DateTime.Now:yyyyMMdd-HHmmss}.txt", OverwritePrompt = false };
                    if (picker.ShowDialog(this) != true) return;
                    string path = picker.FileName;
                    if (account == null || current?.Id != entries[0].Room || me.Id != entries[0].User || closed)
                        throw AgentContextChanged();
                    await SaveChangesReport(path, detail);
                    Dismiss();
                });
            AgentPreviewText(L.Pick("Только на этом ПК", "Only on this PC"), detail).MaxHeight = 310;
        };
        panel.Children.Add(button);
    }

    private static async Task SaveChangesReport(string path, string detail)
    {
        try
        {
            if (path.Length < 4 || path[1] != ':' || !Path.IsPathFullyQualified(path) ||
                path.AsSpan(2).Contains(':') || new DriveInfo(path[..3]).DriveType != DriveType.Fixed ||
                !Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)) throw new IOException();
            var directory = Path.GetDirectoryName(path) ?? throw new IOException();
            string parent = path[..3];
            foreach (string part in directory[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                parent = Path.Combine(parent, part);
                if (File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            }
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await target.WriteAsync(System.Text.Encoding.UTF8.GetBytes(detail));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new ChatError(L.Pick("Выберите новое имя TXT в обычной папке на локальном диске. Существующие файлы не заменяются.",
                "Choose a new TXT name in a regular local folder. Existing files are not replaced."));
        }
    }

    private async Task<string> RunApprovedLayout(AgentTrustSession grant, ChatMessage message, LayoutRequest request, CancellationToken token)
    {
        if (account is not { } client || grant.Layout == null || agentTrust != grant ||
            !TrustStillValid(grant) || grant.Running != message) throw AgentContextChanged();
        var history = await client.Read(grant.RoomId, ct: token);
        token.ThrowIfCancellationRequested();
        if (client != account || agentTrust != grant || !TrustStillValid(grant) ||
            history.Settings?.Version != grant.RoomVersion || !history.Messages.Contains(message) ||
            history.Settings?.Permissions is not { Direct: true, Ai: true } rights || message.File != null && !rights.Files ||
            !history.Members.Contains(grant.Member!) || !history.Members.Contains(me) ||
            history.TaskStates?.GetValueOrDefault(message.Id) != "running") throw AgentContextChanged();
        var result = await Task.Run(() => grant.Layout.Process(request, token), token);
        if (client == account && me.Id == grant.RecipientId)
        {
            layoutHistory.Add((grant.RecipientId, grant.RoomId,
                $"{DateTime.Now:g} · {AgentName(grant.Member!)} · #{message.Id[..Math.Min(8, message.Id.Length)]}\n{result.Details}"));
            if (layoutHistory.Count > 30) layoutHistory.RemoveAt(0);
        }
        token.ThrowIfCancellationRequested();
        return L.Pick("Локальная сверка SharedGPT. ", "SharedGPT local check. ") + result.Summary;
    }

    private static bool SetupRequest(string text) => LayoutRequest.CommandStart(text).StartsWith("/setup", StringComparison.OrdinalIgnoreCase);

    private async Task<AgentResult> RunTrustedAgentTaskAsync(ChatMessage message, AgentTrustSession grant)
    {
        if (agentTrust != grant || grant.Running != message || !grant.Matches(current?.Id, me.Id, message) ||
            !AgentExecution.TryParse(message.Text, out var model, out var task) || model != "Codex") throw AgentContextChanged();
        var token = grant.Token;
        string? contents = null;
        if (message.File is { } file)
        {
            if (!grant.Attachments || !CanReceiveAgentTask(message, model)) throw AgentContextChanged();
            var client = account!;
            if (await VerifyAgentPeer(message.SenderId, true, token, grant, message) != grant.Member) throw AgentContextChanged();
            contents = AgentExecution.Decode(file, await client.Download(file.Id, token));
        }
        token.ThrowIfCancellationRequested();
        if (agentTrust != grant || !TrustStillValid(grant) || !CanReceiveAgentTask(message, model)) throw AgentContextChanged();
        if (LayoutRequest.Reserved(task))
        {
            LayoutRequest? request = null;
            try { request = LayoutRequest.Parse(task, contents); }
            catch (ChatError) { /* A reserved command cannot fall through to a model. */ }
            return await ExecuteAgentTask(message, model, "", grant.AutoReply, token, grant, request);
        }
        return await ExecuteAgentTask(message, model, AgentExecution.Prompt(task, contents),
            grant.AutoReply && !SetupRequest(task), token, grant);
    }
}
