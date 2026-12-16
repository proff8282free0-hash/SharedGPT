using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
#if SHARED_GPT_SMOKE
using UpdateService = SharedChat.UpdateSmoke;
#else
using UpdateService = SharedChat.Updates;
#endif

namespace SharedChat;

public partial class MainWindow
{
    private readonly CancellationTokenSource updateLifetime = new();
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private Task<UpdateInfo?>? updateCheck;
    private UpdateInfo? availableUpdate;
    private bool updatesStarted;
    private static string UpdateSetting => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharedGPTChat", "update-checks.txt");

    // Keep the installed version's notes available offline, even after a later release.
    private static string CurrentNotes => L.Pick(
        "• Отправляйте личные задания в Codex и Classic другого участника. Следите за статусом прямо в чате.\n• Ответ можно проверить и изменить или разрешить его автоматическую отправку автору. Для Classic вставьте запрос в пустой диалог и нажмите Enter.\n• Перетащите файл в беседу. Он останется в черновике до отправки.\n• В отчётах теперь видно, на каком этапе произошла ошибка.",
        "• Send private tasks to another member’s Codex or Classic and follow their status in the chat.\n• Review and edit the reply or allow it to go back to the sender automatically. For Classic, paste the request into an empty chat and press Enter.\n• Drop a file into a chat to attach it to your draft. Send when ready.\n• Reports now show which step failed.");

    private static bool installedNotesShown;

    private void ShowInstalledNotes()
    {
        if (!UpdateService.JustUpdated || installedNotesShown || closed || working || TutorialOpen || Shade.IsVisible) return;
        installedNotesShown = true;
        Dialog(L.Pick($"Что нового в {UpdateService.Current}", $"What’s new in {UpdateService.Current}"),
            CurrentNotes, L.Pick("Понятно", "Got it"), () => { Dismiss(); return Task.CompletedTask; });
        Alternate.Visibility = Visibility.Collapsed;
    }

    private void ApplyUpdateLabels()
    {
        string label = availableUpdate == null
            ? L.Pick("Обновления · ", "Updates · ") + UpdateService.Current
            : L.Pick("Новая версия · ", "Update to ") + availableUpdate.Version;
        SignInUpdates.Content = ShellUpdates.Content = label;
        SignInUpdates.Style = ShellUpdates.Style = Look(availableUpdate == null ? "Bare" : "Soft");
        SignInUpdates.ToolTip = ShellUpdates.ToolTip = L.Pick(
            $"Версия {UpdateService.Current}. Что нового и проверка обновлений на GitHub",
            $"Version {UpdateService.Current}. Release notes and update check on GitHub");
    }

    private void StartUpdateChecks()
    {
        if (updatesStarted || closed) return;
        updatesStarted = true;
        Closing += CheckUpdateExit;
        Application.Current.SessionEnding += EndUpdateSession;
        updateTimer.Tick += async (_, _) => await CheckUpdates();
        try
        {
            string mode = ReadUpdateMode();
            if (mode == "off") return;
            autoEnabled = mode == "auto" && UpdateService.IsInstalled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        updateTimer.Start();
        _ = CheckUpdates();
    }

    private void StopUpdateChecks()
    {
        Closing -= CheckUpdateExit;
        Application.Current.SessionEnding -= EndUpdateSession;
        FinishUpdateExit();
        updateTimer.Stop();
        updateLifetime.Cancel();
        updateLifetime.Dispose();
    }

    private void ToggleUpdateChecks(object sender, RoutedEventArgs e)
    {
        var choice = (CheckBox)sender;
        SaveUpdateMode(choice.IsChecked == true, false);
        choice.IsChecked = updateTimer.IsEnabled;
    }

    private async void OnUpdates(object sender, RoutedEventArgs e) => await CheckUpdates(manual: true);

    private async Task CheckUpdates(bool manual = false)
    {
        if (closed || (!manual && !updateTimer.IsEnabled)) return;
        CheckBox? panel = manual ? UpdateDialog(L.Pick("Проверяем GitHub…", "Checking GitHub…")) : null;
        // A manual check can join the request started at launch.
        Task<UpdateInfo?>? request = null;
        string status;
        UpdateInfo? found = null;
        try
        {
            request = updateCheck ??= UpdateService.CheckAsync(updateLifetime.Token);
            found = await request;
            if (closed || (!manual && !updateTimer.IsEnabled)) return;
            availableUpdate = found;
            ApplyUpdateLabels();
            _ = StageUpdate(found);
            status = L.Pick("Новых версий не найдено.", "No newer version found.");
        }
        catch (Exception ex)
        {
            if (closed) return;
            availableUpdate = null;
            ApplyUpdateLabels();
            CancelStagedUpdate();
            status = ex is CryptographicException or InvalidDataException
                ? L.Pick("Не удалось проверить подлинность обновления. Установка недоступна.",
                    "Could not verify the update. Installation is unavailable.")
                : L.Pick("Не удалось проверить обновления. Проверьте подключение и повторите попытку.",
                    "Could not check for updates. Check your connection and try again.");
        }
        finally { if (updateCheck == request) updateCheck = null; }
        // Never interrupt the chat or replace another dialog after a slow response.
        if (!closed && panel != null && People.Children.Contains(panel)) UpdateDialog(status, found);
    }

    private CheckBox UpdateDialog(string status, UpdateInfo? update = null)
    {
        string title = L.Pick("Версия ", "Version ") + UpdateService.Current;
        string installed = L.Pick($"Что нового в {UpdateService.Current}", $"What’s new in {UpdateService.Current}") + "\n" + CurrentNotes;
        if (update == null) Dialog(title, status + "\n\n" + installed);
        else
        {
            bool installedApp = UpdateService.IsInstalled;
            string action = installedApp
                ? L.Pick("«При выходе» скачает новые и изменённые файлы для этой версии без мастера. Закройте программу, когда закончите работу. После обновления она перезапустится.",
                    "Apply on exit downloads new and changed files for this version without a wizard. Close the app when you finish working. It will restart after updating.")
                : L.Pick("После загрузки программа закроется и откроется мастер установки.",
                    "After the download, the app will close and the setup wizard will open.");
            if (!installedApp) action += L.Pick(
                " Версия из ZIP останется в своей папке. Откройте установленную копию и заново подключите Codex при смене пути.",
                " Your ZIP copy will stay in its folder. Open the installed copy and reconnect Codex if the path changes.");
            string next = L.Pick("Новая версия ", "New version ") + update.Version +
                (installedApp ? "" : " · " + Bytes(update.Size));
            string notes = L.Pick(update.NotesRu, update.NotesEn);
            Dialog(title, next + "\n" + action + "\n\n" + notes + "\n\n" + installed,
                installedApp ? L.Pick("При выходе", "Apply on exit") : L.Pick("Обновить", "Update"),
                () => installedApp ? RequestOnce(update) : InstallUpdate(update),
                alternate: L.Pick("Отложить", "Later"), secondary: DeferUpdate);
            Alternate.Focus();
        }
        var choice = new CheckBox
        {
            IsChecked = updateTimer.IsEnabled,
            Content = L.Pick("Проверять при запуске и каждые 6 часов", "Check at startup and every 6 hours"),
            FontSize = 14, Foreground = Color("Ink"), Margin = new Thickness(1, 3, 0, 5)
        };
        choice.Click += ToggleUpdateChecks;
        People.Children.Add(choice);
        AddAutoUpdateChoice();
        PeopleScroll.Visibility = Visibility.Visible;
        PeopleScroll.ScrollToTop();
        return choice;
    }

    private void EnsureReadyToUpdate()
    {
        if (transfer != null || classicJob != null || AgentTaskBusy || agentTrust?.Running != null)
            throw new ChatError(L.Pick("Дождитесь завершения передачи или задания ИИ.",
                "Wait for the transfer or AI task to finish."));
        if (Code.Text.Length > 0 || Draft.Text.Length > 0 || attachment != null || classicAttachment != null || retry != null ||
            drafts.Any(d => d.Key != current?.Id && (d.Value.Text.Length > 0 || d.Value.File != null || d.Value.Retry != null)))
            throw new ChatError(L.Pick("Сначала завершите вход или сохраните черновики и вложения во всех чатах.",
                "Finish signing in or save all drafts and attachments before updating."));
    }

    private async Task InstallUpdate(UpdateInfo update)
    {
        EnsureReadyToUpdate();
        // A cancelled or failed manual attempt must not turn into a later automatic launch.
        PostponeAutoUpdate();
        string? path = null;
        try
        {
            await Transfer(L.Pick("Загрузка обновления", "Downloading update"), "SharedGPT " + update.Version,
                update.Size, async (show, token) =>
                {
                    var progress = new Progress<int>(p =>
                    {
                        if (transfer?.Token == token) show(new TransferStep(update.Size * p / 100));
                    });
                    try { path = await UpdateService.DownloadAsync(update, progress, token); }
                    catch (System.Net.Http.HttpRequestException) when (!token.IsCancellationRequested)
                    {
                        throw new ChatError(L.Pick("Связь прервалась. Откройте «Обновления» и нажмите «Обновить» ещё раз.",
                            "Connection lost. Open Updates and select Update to try again."));
                    }
                    token.ThrowIfCancellationRequested();
                    return true;
                }, downloading: true);
            if (closed || closeAfterTransfer) return;
            EnsureReadyToUpdate();
            UpdateService.Launch(path!, update);
            path = null;
            Close();
        }
        catch (ChatError) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or CryptographicException)
        {
            throw new ChatError(L.Pick("Проверка обновления не пройдена. Установщик не запущен.",
                "The update failed verification. Setup was not started."));
        }
        catch (Exception)
        {
            throw new ChatError(L.Pick("Не удалось получить или запустить установщик. Повторите попытку позже.",
                "Could not download or start setup. Try again later."));
        }
        finally { if (path != null) UpdateService.Discard(path); }
    }
}
