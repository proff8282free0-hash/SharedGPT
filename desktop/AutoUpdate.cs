using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
#if SHARED_GPT_SMOKE
using UpdateService = SharedChat.UpdateSmoke;
#else
using UpdateService = SharedChat.Updates;
#endif

namespace SharedChat;

public partial class MainWindow
{
    // One preference prevents a stale auto-install switch from surviving disabled checks.
    // Older versions wrote on/off. Only "auto" authorizes recurring updates.
    private static string ReadUpdateMode() => File.Exists(UpdateSetting) ? File.ReadAllText(UpdateSetting).Trim() : "on";

    private bool autoEnabled, autoPostponed, exitingForUpdate, sessionEnding;
    private CheckBox? autoChoice;
    private TextBlock? autoDetails;
    private string? autoStatus, onceMode;
    private CancellationTokenSource? staging;
    private UpdateInfo? candidate;
    private string? readyPatch;
    private bool CanStage => !closed && (onceMode != null || autoEnabled && !autoPostponed && updateTimer.IsEnabled);

    private void AddAutoUpdateChoice()
    {
        if (!UpdateService.IsInstalled) return;
        autoChoice = new CheckBox
        {
            FontSize = 14, Margin = new Thickness(1, 4, 0, 4),
            Content = new TextBlock { Text = L.Pick("Обновлять файлы программы при выходе",
                "Update app files on exit"), TextWrapping = TextWrapping.Wrap }
        };
        autoChoice.Click += (sender, _) => SaveUpdateMode(updateTimer.IsEnabled, ((CheckBox)sender).IsChecked == true);
        autoDetails = new TextBlock { Style = Look("Small"), Margin = new Thickness(20, 2, 0, 5) };
        People.Children.Add(autoChoice);
        People.Children.Add(autoDetails);
        RefreshAutoChoice();
    }

    private void RefreshAutoChoice()
    {
        if (autoChoice == null || autoDetails == null) return;
        autoChoice.IsEnabled = updateTimer.IsEnabled;
        autoChoice.IsChecked = autoEnabled;
        autoDetails.Text = autoStatus ?? (!updateTimer.IsEnabled
            ? L.Pick("Для автообновлений включите проверку при запуске.", "Enable startup checks for automatic updates.")
            : autoPostponed && autoEnabled
                ? L.Pick("Установка отложена до следующего запуска.", "Postponed until the next launch.")
                : L.Pick("При обычном выходе без черновиков и активных задач программа добавит новые файлы, заменит изменённые и перезапустится без мастера установки.",
                    "On a normal exit without drafts or active tasks, the app applies new and changed files without a setup wizard, then restarts."));
    }

    private void SaveUpdateMode(bool checks, bool install)
    {
        bool automatic = checks && install && UpdateService.IsInstalled;
        if (!automatic || onceMode != null)
        {
            // A failed write must never leave a pending patch armed in this session.
            autoEnabled = false;
            CancelStagedUpdate();
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UpdateSetting)!);
            string temp = UpdateSetting + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (file) file.Write(!checks ? "off"u8 : automatic ? "auto"u8 : "on"u8);
                File.Move(temp, UpdateSetting, true);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
            updateTimer.IsEnabled = checks;
            autoPostponed = false;
            autoEnabled = automatic;
            if (automatic) _ = CheckUpdates();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice(L.Pick("Не удалось сохранить настройку обновлений.", "Could not save your update preference."));
        }
        RefreshAutoChoice();
    }

    private Task DeferUpdate()
    {
        PostponeAutoUpdate();
        Dismiss();
        return Task.CompletedTask;
    }

    private Task RequestOnce(UpdateInfo update)
    {
        // Keep consent for this exact release only, without turning on recurring checks.
        if (availableUpdate != update || !UpdateService.IsInstalled)
            throw new ChatError(L.Pick("Повторите проверку обновлений.", "Check for updates again."));
        if (candidate == update && readyPatch != null)
        {
            Dismiss();
            ShowNotice(L.Pick("Обновление готово. Закройте программу, когда закончите работу.",
                "Update ready. Close the app when you finish working."));
            return Task.CompletedTask;
        }
        _ = StageUpdate(update, ReadUpdateMode());
        return Task.CompletedTask;
    }

    private void PostponeAutoUpdate()
    {
        autoPostponed = true;
        CancelStagedUpdate();
    }

    private void CancelStagedUpdate()
    {
        exitingForUpdate = false;
        candidate = null;
        staging?.Cancel();
        staging = null;
        if (readyPatch != null) UpdateService.DiscardPatch(readyPatch);
        readyPatch = autoStatus = onceMode = null;
        RefreshAutoChoice();
    }

    private async Task StageUpdate(UpdateInfo? update, string? approvedMode = null)
    {
        if (closed || update == null || !UpdateService.IsInstalled)
        {
            CancelStagedUpdate();
            return;
        }
        if (candidate == update) return;
        CancelStagedUpdate();
        onceMode = approvedMode;
        if (!CanStage) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        staging = request;
        candidate = update;
        string? path = null;
        try
        {
            autoStatus = L.Pick($"Подготовка новых файлов {update.Version}…", $"Preparing new files for {update.Version}…");
            RefreshAutoChoice();
            path = await UpdateService.PreparePatchAsync(update, request.Token);
            if (staging != request || request.IsCancellationRequested || !CanStage) return;
            readyPatch = path;
            path = null;
            autoStatus = L.Pick($"Файлы {update.Version} готовы. Выйдите без черновиков и активных задач. После обновления программа перезапустится. «Отложить» пропускает этот выход.",
                $"Files for {update.Version} are ready. Exit without drafts or active tasks. The app will restart after updating. Select Later to skip this exit.");
        }
        catch (Exception ex)
        {
            if (staging != request || request.IsCancellationRequested) return;
            candidate = null;
            onceMode = null;
            autoStatus = ex switch
            {
                NotSupportedException => L.Pick("Для текущей версии ещё нет набора файлов. Обновление отложено.",
                    "No file update is available for this version yet. Update postponed."),
                InvalidDataException or CryptographicException => L.Pick("Проверка новых файлов не пройдена. Замена отменена.",
                    "New files failed verification. No files will be replaced."),
                _ => L.Pick("Не удалось подготовить обновление. Повторите проверку позже.",
                    "Could not prepare the update. Check again later.")
            };
        }
        finally
        {
            if (path != null) UpdateService.DiscardPatch(path);
            if (staging == request)
            {
                staging = null;
                RefreshAutoChoice();
            }
        }
    }

    private void EndUpdateSession(object sender, SessionEndingCancelEventArgs e) => sessionEnding = true;

    private void CheckUpdateExit(object? sender, CancelEventArgs e)
    {
        // Closing runs before OnClosed clears pending AI work and the Classic panel.
        exitingForUpdate = false;
        if (e.Cancel || !CanStage || readyPatch == null || sessionEnding || Dispatcher.HasShutdownStarted ||
            Application.Current.MainWindow != this || closeAfterTransfer || working || TutorialOpen || scanning ||
            updateCheck != null || (Shade.Visibility == Visibility.Visible &&
                (autoChoice == null || !People.Children.Contains(autoChoice)))) return;
        try
        {
            EnsureReadyToUpdate();
            exitingForUpdate = true;
        }
        catch (ChatError) { } // Leave closure and all drafts under the user's control.
    }

    private void FinishUpdateExit()
    {
        // Only Closed transfers ownership of a complete patch to the helper. No waiting on downloads.
        try
        {
            if (!exitingForUpdate || sessionEnding || (!autoEnabled && onceMode == null) ||
                candidate == null || readyPatch == null || !UpdateService.IsInstalled ||
                ReadUpdateMode() != (onceMode ?? "auto")) return;
            UpdateService.InstallPatchOnExit(readyPatch, candidate);
            readyPatch = null;
        }
        catch (Exception)
        {
            // Verification, denied Windows prompt or missing file. Retry from a fresh check next launch.
        }
        finally { CancelStagedUpdate(); }
    }

#if SHARED_GPT_SMOKE
    // Called after the manual update checks in Smoke.cs. Never invokes the production patch client.
    private async Task CheckAutoUpdateSmoke()
    {
        static void Require(bool ok, string action)
        {
            if (!ok) throw new Exception("Automatic updates: " + action);
        }
        Require(Path.GetFullPath(UpdateSetting).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase),
            "test setting must be inside smoke directory");
        int downloads = UpdateSmoke.Downloads, launches = UpdateSmoke.Launches;
        var savedMain = Application.Current.MainWindow;
        try
        {
            Application.Current.MainWindow = this;
            UpdateSmoke.Next = new UpdateInfo(new Version(9, 0, 0), 1024, new string('b', 64), "Новая", "New");
            SaveUpdateMode(true, true);
            Require(!autoEnabled && UpdateSmoke.AutoPatches == 0, "portable ZIP opted in");
            UpdateSmoke.IsInstalled = true;
            await CheckUpdates(true);
            Require(autoChoice?.IsChecked == false && UpdateSmoke.AutoPatches == 0, "must require explicit opt-in");
            SaveUpdateMode(true, true);
            Require(readyPatch != null && ReadUpdateMode() == "auto" && UpdateSmoke.AutoLaunches == 0, "stage only");
            await CheckUpdates(true);
            Require(UpdateSmoke.AutoPatches == 1, "duplicate preparation");
            Dismiss();

            void Blocked(string name, bool cancelled = false)
            {
                CheckUpdateExit(this, new CancelEventArgs(cancelled));
                Require(!exitingForUpdate && readyPatch != null, name);
            }
            Blocked("cancelled close", true);
            Draft.Text = "Keep draft";
            Blocked("draft");
            Require(Draft.Text == "Keep draft", "draft changed");
            Draft.Clear();
            drafts.Add("other", ("another draft", null, null, null));
            Blocked("draft in another room");
            drafts.Remove("other");
            working = true;
            Blocked("foreground action");
            working = false;
            closeAfterTransfer = true;
            Blocked("cancelled transfer");
            closeAfterTransfer = false;
            sessionEnding = true;
            Blocked("session shutdown");
            sessionEnding = false;

            var other = new MainWindow();
            other.StartUpdateChecks();
            Require(other.readyPatch != null, "saved opt-in");
            other.Close();
            Require(UpdateSmoke.AutoLaunches == 0, "language switch");
            SaveUpdateMode(true, false);
            Require(!autoEnabled && readyPatch == null && UpdateSmoke.AutoDiscards >= 1, "opt-out");
            int discarded = UpdateSmoke.AutoDiscards;
            UpdateSmoke.DuringPatch = () => SaveUpdateMode(false, false);
            SaveUpdateMode(true, true);
            UpdateSmoke.DuringPatch = null;
            Require(readyPatch == null && !autoEnabled && UpdateSmoke.AutoDiscards == discarded + 1,
                "late download after opt-out");

            UpdateSmoke.Failure = new CryptographicException();
            int patches = UpdateSmoke.AutoPatches;
            SaveUpdateMode(true, true);
            Require(readyPatch == null && UpdateSmoke.AutoPatches == patches, "unverified manifest");
            UpdateSmoke.Failure = null;
            foreach (var error in new Exception[] { new NotSupportedException(), new InvalidDataException() })
            {
                UpdateSmoke.PatchFailure = error;
                await CheckUpdates();
                Require(readyPatch == null && autoStatus != null, "invalid or unavailable patch");
            }
            UpdateSmoke.PatchFailure = null;
            await CheckUpdates();
            await DeferUpdate();
            await CheckUpdates();
            Require(readyPatch == null && UpdateSmoke.AutoLaunches == 0, "Later");

            SaveUpdateMode(true, true);
            CheckUpdateExit(this, new CancelEventArgs());
            File.WriteAllText(UpdateSetting, "off");
            FinishUpdateExit();
            Require(UpdateSmoke.AutoLaunches == 0 && readyPatch == null, "revocation in another instance");
            SaveUpdateMode(true, true);
            CheckUpdateExit(this, new CancelEventArgs());
            Require(exitingForUpdate && UpdateSmoke.AutoLaunches == 0, "premature launch");
            FinishUpdateExit();
            FinishUpdateExit();
            Require(UpdateSmoke.AutoLaunches == 1 && UpdateSmoke.Downloads == downloads && UpdateSmoke.Launches == launches,
                "exactly one hand-off and no setup");
            SaveUpdateMode(false, false);
            await CheckUpdates(true);
            Require(readyPatch == null && !autoEnabled, "automatic patch after opt-out");
            await confirmAction!();
            Require(readyPatch != null && onceMode == "off" && ReadUpdateMode() == "off", "one-time consent");
            UpdateSmoke.Next = UpdateSmoke.Next! with { Version = new Version(10, 0, 0) };
            await CheckUpdates(true);
            Require(readyPatch == null && onceMode == null, "one-time choice transferred to a different release");
            await confirmAction!();
            Dismiss();
            CheckUpdateExit(this, new CancelEventArgs());
            FinishUpdateExit();
            Require(UpdateSmoke.AutoLaunches == 2 && UpdateSmoke.Downloads == downloads &&
                UpdateSmoke.Launches == launches && ReadUpdateMode() == "off", "one-time patch without recurring consent");
            UpdateSmoke.JustUpdated = true;
            ShowInstalledNotes();
            Require(DialogInfo.Text == CurrentNotes && installedNotesShown, "no release notes after restart");
            Dismiss();
            ShowInstalledNotes();
            Require(DialogInfo.Text == "", "release notes shown twice");
            Console.WriteLine("OK opt-in patch, cancelled close, drafts, busy state, deferral, revocation and no Setup");
        }
        finally
        {
            Application.Current.MainWindow = savedMain;
            UpdateSmoke.IsInstalled = false;
            UpdateSmoke.JustUpdated = installedNotesShown = false;
            UpdateSmoke.DuringPatch = null;
            UpdateSmoke.PatchFailure = UpdateSmoke.Failure = null;
            UpdateSmoke.Next = null;
            availableUpdate = null;
            ApplyUpdateLabels();
            SaveUpdateMode(false, false);
            File.Delete(UpdateSetting);
        }
    }
#endif
}

#if SHARED_GPT_SMOKE
internal static partial class UpdateSmoke
{
    internal static bool JustUpdated;
    internal static int AutoLaunches, AutoDiscards, AutoPatches;
    internal static Action? DuringPatch;
    internal static Exception? PatchFailure;

    internal static Task<string> PreparePatchAsync(UpdateInfo update, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AutoPatches++;
        DuringPatch?.Invoke();
        return PatchFailure == null ? Task.FromResult("mock-patch") : Task.FromException<string>(PatchFailure);
    }

    internal static void InstallPatchOnExit(string path, UpdateInfo update)
    {
        if (path == "mock-patch" && update == Next) AutoLaunches++;
    }

    internal static void DiscardPatch(string path) => AutoDiscards++;
}
#endif
