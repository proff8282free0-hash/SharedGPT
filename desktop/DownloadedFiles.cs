using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SharedChat;

public partial class MainWindow
{
    private DownloadedFileIndex? downloadedFiles;

    // Windows opens a known data type only on an explicit click. For executables,
    // scripts, shortcuts and unknown types, the only local action is Reveal.
    private static readonly HashSet<string> OpenableDownloads = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".json", ".csv", ".xml", ".pdf", ".docx", ".xlsx", ".pptx",
        ".odt", ".ods", ".odp", ".rtf", ".zip", ".7z", ".rar",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".heic",
        ".mp3", ".wav", ".ogg", ".opus", ".m4a", ".flac", ".mp4", ".mov", ".avi", ".mkv", ".webm"
    };

    private static bool CanOpenCopy(Attachment file, string path) =>
        OpenableDownloads.Contains(Path.GetExtension(path)) &&
        string.Equals(Path.GetExtension(file.Name), Path.GetExtension(path), StringComparison.OrdinalIgnoreCase);

    private static bool LocalCopyPath(string path)
    {
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(3).Contains(':') || path.Contains('"') || path.Any(char.IsControl) ||
            !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return false;
        if (new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
        // Walk from the volume down, so we never traverse a directory link.
        string currentPath = path[..3];
        foreach (var name in path[3..].Split('\\'))
        {
            if (name.Length == 0 || name.EndsWith(' ') || name.EndsWith('.')) return false;
            currentPath = Path.Combine(currentPath, name);
            if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    private static async Task<FileStream?> VerifyCopy(DownloadedFileIndex.Entry entry)
    {
        FileStream? stream = null;
        try
        {
            if (!LocalCopyPath(entry.Path)) return null;
            stream = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length != entry.Size) return null;
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
            if (!string.Equals(digest, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
            var verified = stream;
            stream = null;
            return verified;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally { stream?.Dispose(); }
    }

    private static ProcessStartInfo OpenCopyAction(string path, bool reveal)
    {
        if (!reveal) return new(path) { UseShellExecute = true, Verb = "open" };
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false, Arguments = "/select,\"" + path + "\""
        };
    }

    private async Task UseSavedCopy(ChatService client, string room, ChatMessage message,
        DownloadedFileIndex index, DownloadedFileIndex.Entry saved, bool reveal)
    {
        var file = message.File!;
        bool Current() => !closed && account == client && current?.Id == room && downloadedFiles == index &&
            messages.Contains(message) && VisibleMessage(message) && index.Find(room, message.Id, file.Id) == saved;
        if (!Current()) throw MessageActions.Changed();
        using var locked = await Task.Run(() => VerifyCopy(saved));
        if (!Current()) throw MessageActions.Changed();
        if (locked == null || saved.Size != file.Size)
        {
            index.Forget(room, message.Id, file.Id);
            RenderFeed(NearEnd);
            throw new ChatError(L.Pick("Копия недоступна или изменена. Скачайте файл ещё раз.",
                "This copy is unavailable or has changed. Download it again."));
        }
        var start = OpenCopyAction(saved.Path, reveal || !CanOpenCopy(file, saved.Path));
        try
        {
#if SHARED_GPT_SMOKE
            openedForCheck = start;
#else
            using var opened = Process.Start(start);
#endif
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new ChatError(L.Pick("Windows не удалось открыть файл. Выберите «Показать в папке» и проверьте приложение для этого типа файлов.",
                "Windows could not open this file. Select Show in folder and check the default app for this file type."));
        }
    }

    private void AddDownloadActions(StackPanel body, ChatMessage message, Button primary, TextBlock action)
    {
        var file = message.File!;
        var client = account;
        var room = current?.Id;
        var index = downloadedFiles;
        var saved = room == null ? null : index?.Find(room, message.Id, file.Id);
        bool canOpen = saved != null && CanOpenCopy(file, saved.Path);
        bool Active() => account == client && current?.Id == room && index == downloadedFiles &&
            Feed.Children.OfType<Border>().Any(b => ReferenceEquals(b.Child, body)) && messages.Contains(message) && VisibleMessage(message);

        async Task SaveAgain()
        {
            if (!Active() || client == null || room == null) throw MessageActions.Changed();
            await SaveFile(client, room, message);
        }

        body.Children.Add(primary);
        if (saved == null || room == null || index == null || client == null)
        {
            AutomationProperties.SetAutomationId(primary, "DownloadFile");
            primary.Click += async (_, _) => await Run(SaveAgain);
            return;
        }
        Task Open(bool folder)
        {
            if (!Active()) throw MessageActions.Changed();
            return UseSavedCopy(client, room, message, index, saved, folder);
        }
        action.Text = canOpen ? L.Pick("Открыть файл", "Open file") : L.Pick("В папке", "Show in folder");
        primary.ToolTip = saved.Path;
        AutomationProperties.SetName(primary, action.Text + " · " + file.Name);
        AutomationProperties.SetAutomationId(primary, canOpen ? "OpenDownloadedFile" : "RevealDownload");
        primary.Click += async (_, _) => await Run(() => Open(!canOpen));

        var links = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        void Add(string id, string label, Func<Task> onClick)
        {
            var button = new Button
            {
                Style = Look("Bare"), Content = label, FontSize = 12, Foreground = Color("Accent"),
                Padding = new Thickness(7, 3, 7, 3), MinHeight = 28, Margin = new Thickness(0, 0, 4, 0)
            };
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetName(button, label + " · " + file.Name);
            button.Click += async (_, _) => await Run(onClick);
            links.Children.Add(button);
        }
        if (canOpen) Add("RevealDownload", L.Pick("Показать в папке", "Show in folder"), () => Open(true));
        Add("DownloadAgain", L.Pick("Скачать ещё раз", "Download again"), SaveAgain);
        body.Children.Add(links);
    }

#if SHARED_GPT_SMOKE
    private ProcessStartInfo? openedForCheck;
#endif
}
