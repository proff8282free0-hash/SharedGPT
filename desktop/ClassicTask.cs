using System.Windows;

namespace SharedChat;

internal static partial class ClassicWindows
{
    private static ChatError TaskContextRefused(Request start, string message)
    {
        if (start.IsPrivateTask) LocalReports.Event("classic.context-refused");
        return new ChatError(message);
    }

    // A blank, newly opened conversation is the baseline. Some Classic versions
    // expose only the submitted turn, not the contents of the draft editor.
    // ReadAnswer still verifies the exact one-use prompt before consuming a reply.
    internal static bool FreshTaskPage(string page, int count) =>
        count == 0 && (page == "/" || page.StartsWith("/?", StringComparison.Ordinal) || LocalPage(page));

    private static Request? TaskPreview(IntPtr window, string expected)
    {
        if (GetForegroundWindow() != window || !IsClassic(window)) return null;
        try
        {
            var (doc, page) = Document(window);
            var region = Transcript(doc);
            if (!FreshTaskPage(page, Turns(region).Length) || region != null && Generating(region) ||
                GetForegroundWindow() != window) return null;
            return new Request(page, Key(doc), Clean(expected), []) { IsPrivateTask = true };
        }
        catch (ChatError) { return null; }
    }

    internal static async Task<Request> WaitForTask(IntPtr window, string expected, CancellationToken token)
    {
        while (IsClassic(window))
        {
            token.ThrowIfCancellationRequested();
            var preview = await Task.Run(() => TaskPreview(window, expected), token)
                .WaitAsync(TimeSpan.FromSeconds(6), token);
            if (preview != null) return preview;
            await Task.Delay(250, token);
        }
        throw new ChatError(L.Pick("Окно Classic закрыто.", "The Classic window was closed."));
    }
}

public partial class MainWindow
{
    // Consent to run a task does not enable commands, reuse a selected attachment,
    // type into another app or grant permission to send any subsequent response.
    private async Task<string> CaptureClassicReply(string payload, Person author, Func<Task> started,
        CancellationTokenSource lifetime)
    {
        if (classicJob != null) throw new ChatError(L.Pick("Дождитесь отправки из Classic или отмените её.",
            "Wait for the current Classic delivery or cancel it first."));
        if (classicAttachment != null) throw new ChatError(L.Pick(
            "Сначала отправьте или уберите файл на панели Classic.", "Send or remove the file on the Classic panel first."));
        ClearIntent();
        if (classicAutomatic != null) classicAutomatic.IsChecked = false;
        if (classicAsFile != null) classicAsFile.IsChecked = false;
        ShowClassicOptions();
        // The per-run identifier prevents accidentally accepting a previous copy of an identical prompt.
        // Keep the envelope on one line. The serialized task and attachment retain
        // all their JSON-escaped line breaks; the rich editor cannot split our header.
        string expected = $"Request {Guid.NewGuid():N} " + payload.Replace('\n', ' ');
        await EnableClassic(false);
        var token = lifetime.Token;
        token.ThrowIfCancellationRequested();
        if (!IsAgentConnected("Classic") || classicPanel == null || classicHint == null || classicPeople == null ||
            classicJob != null || commandMode || classicAttachment != null) throw AgentContextChanged();
        var window = classicWindow;
        var hint = classicHint;
        var to = classicPeople.Items.OfType<Target>().SingleOrDefault(p => p.Id == author.Id);
        if (to == null) throw AgentContextChanged();
        classicPeople.SelectedItem = to;
        classicJob = lifetime;
        ShowClassicOptions();
        try
        {
            Clipboard.SetText(expected);
            LocalReports.Event("classic.wait");
            hint.Text = L.Pick("Откройте новый пустой чат в Classic и дождитесь подсказки здесь.",
                "Open a new, empty Classic chat and wait for the next instruction here.");
            var request = await ClassicWindows.WaitForTask(window, expected, token);
            token.ThrowIfCancellationRequested();
            LocalReports.Event("classic.wait-input");
            hint.Text = L.Pick("Вставьте задание (Ctrl + V) и нажмите Enter в Classic. Не меняйте текст и диалог.",
                "Paste the task (Ctrl + V) and press Enter in Classic. Keep this text and conversation unchanged.");
            string answer = await ClassicWindows.Wait(window, request, token, async () =>
            {
                LocalReports.Event("classic.matched");
                await started();
                LocalReports.Event("classic.wait-model");
                hint.Text = L.Pick("Classic готовит ответ. Оставьте этот диалог открытым.",
                    "Classic is responding. Keep this conversation open.");
            });
            token.ThrowIfCancellationRequested();
            if (classicJob != lifetime || classicWindow != window || commandMode ||
                classicPeople?.SelectedItem is not Target recipient || recipient.Id != author.Id)
                throw AgentContextChanged();
            return answer;
        }
        catch (TimeoutException)
        {
            LocalReports.Event("classic.window-timeout");
            throw new ChatError(L.Pick("Окно Classic не отвечает. Ответ не отправлен.",
                "The Classic window is not responding. No reply was sent."));
        }
        finally
        {
            if (classicJob == lifetime)
            {
                classicJob = null;
                // The panel may have been used before this task. Leave commands off and
                // clear the target so a separate reply cannot go to the previous author.
                if (classicPeople != null) classicPeople.SelectedItem = null;
                ShowClassicOptions();
                hint.Text = L.Pick("Вернитесь в общий чат для проверки результата.",
                    "Return to the shared chat to check the result.");
            }
        }
    }
}
