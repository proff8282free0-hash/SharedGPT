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
    private static string MissingUpdate => L.Pick("Файл обновления недоступен. Повторите проверку позже.",
        "The update file is unavailable. Check again later.");

    private static string DisplayVersion => UpdateService.Current.ToString()
#if SHARED_GPT_PREVIEW
        + " Preview"
#endif
        ;

    private static string CurrentNotes => L.Pick(
        "• После краткого обрыва загрузка продолжится автоматически. После скачивания выберите «Открыть файл» в чате.\n• Модуль Codex передаёт файлы по частям и повторяет только неподтверждённые запросы.\n• Поиск по списку чатов и сообщениям. Личные ответы можно проверить перед отправкой.\n• В настройках теперь есть разделы. Попробуйте тему до сохранения или настройте клавиши.",
        "• Uploads resume automatically after brief interruptions. Select Open file in the chat after downloading.\n• The Codex module sends files in parts and only retries unconfirmed requests.\n• Search your chats and messages. Review private replies before sending them.\n• Settings are organized into sections. Preview themes or change keyboard shortcuts.");

    private static bool installedNotesShown;

    private void ShowInstalledNotes()
    {
        if (!UpdateService.JustUpdated || installedNotesShown || closed || working || TutorialOpen || Shade.IsVisible) return;
        installedNotesShown = true;
        Dialog(L.Pick($"Что нового в {DisplayVersion}", $"What’s new in {DisplayVersion}"),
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
            $"Версия {DisplayVersion}. Что нового и проверка обновлений на GitHub",
            $"Version {DisplayVersion}. Release notes and update check on GitHub");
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
        long started = Environment.TickCount64;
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
            LocalReports.Operation("update-check", ex, Environment.TickCount64 - started);
            availableUpdate = null;
            ApplyUpdateLabels();
            CancelStagedUpdate();
            status = ex is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? MissingUpdate
                : ex is CryptographicException or InvalidDataException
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
        string title = L.Pick("Версия ", "Version ") + DisplayVersion;
        string installed = L.Pick($"Что нового в {DisplayVersion}", $"What’s new in {DisplayVersion}") + "\n" + CurrentNotes;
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
        if (reviewDrafts.Count != 0 || agentTrust?.Replies.Any(r => r.Result.Delivery != AgentDelivery.Sent) == true)
            throw new ChatError(L.Pick("Сначала откройте «Задания ИИ» и проверьте оставшиеся у вас ответы.",
                "Open AI tasks and review your local replies first."));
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
        long started = Environment.TickCount64;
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
                    catch (System.Net.Http.HttpRequestException ex) when (!token.IsCancellationRequested)
                    {
                        LocalReports.Operation("update-download", ex, Environment.TickCount64 - started);
                        if (ex.StatusCode == System.Net.HttpStatusCode.NotFound) throw new ChatError(MissingUpdate);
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
            LocalReports.Operation("update-download", ex, Environment.TickCount64 - started);
            throw new ChatError(L.Pick("Проверка обновления не пройдена. Установщик не запущен.",
                "The update failed verification. Setup was not started."));
        }
        catch (OperationCanceledException)
        {
            throw new ChatError(L.Pick("Скачивание отменено.", "Download canceled."));
        }
        catch (Exception ex)
        {
            LocalReports.Operation("update-download", ex, Environment.TickCount64 - started);
            throw new ChatError(L.Pick("Не удалось получить или запустить установщик. Повторите попытку позже.",
                "Could not download or start setup. Try again later."));
        }
        finally { if (path != null) UpdateService.Discard(path); }
    }
}
