using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SharedChat;

// A request can only select a pre-approved local plan. Received text never becomes
// a path, an executable, a shell command or a source of new rules.
internal sealed record LayoutRequest(bool Apply, TaskPlan Plan)
{
    // Recognize a pasted command even with a leading BOM. Parsing still insists
    // on an exact first line, so malformed requests cannot authorize any move.
    internal static string CommandStart(string task)
    {
        int i = 0;
        while (i < task.Length && (char.IsWhiteSpace(task[i]) ||
            char.GetUnicodeCategory(task[i]) == System.Globalization.UnicodeCategory.Format)) ++i;
        return task[i..];
    }

    internal static bool Reserved(string task)
    {
        var command = CommandStart(task);
        return command.StartsWith("/check", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("/apply", StringComparison.OrdinalIgnoreCase);
    }

    internal static LayoutRequest Parse(string task, string? attachment)
    {
        var lines = task.Replace("\r\n", "\n").Split('\n', 2);
        if (lines[0] is not ("/check" or "/apply") || (attachment != null) == (lines.Length == 2))
            throw new ChatError(L.Pick("Укажите /check или /apply и один образец в тексте либо во вложении.",
                "Use /check or /apply followed by one inline or attached layout."));
        return new(lines[0] == "/apply", TaskPlan.Parse(attachment ?? lines[1]));
    }
}

internal sealed record LayoutResult(string Summary, string Details);

internal sealed class LocalLayout
{
    private readonly string root;
    private readonly TaskPlan plan;
    private readonly Entry[] baseline;
    private int mayMove;
    private record Stamp(uint Drive, uint Hi, uint Lo, long Written, string Digest);
    private record Entry(Stamp? Source, Stamp? Destination)
    {
        internal bool Ready => Source != null && Destination == null;
        internal bool Correct => Source == null && Destination != null;
        internal bool Problem => !Ready && !Correct;
    }
    private readonly Dictionary<string, Stamp> folders;
    private LocalLayout(string root, TaskPlan plan, bool enabled, Batch batch)
    {
        this.root = root;
        this.plan = plan;
        baseline = batch.Entries.ToArray();
        folders = new(batch.Folders);
        mayMove = enabled ? 1 : 0;
    }

    // A smoke executable can only select folders in its own fresh synthetic profile.
    // Release always uses the Windows user profile, with no test override or environment setting.
#if SHARED_GPT_SMOKE
    internal static string ProfileRoot { get; } = Path.Combine(AppContext.BaseDirectory, "layout-profile-" + Guid.NewGuid().ToString("N"));
#else
    internal static string ProfileRoot => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#endif

    internal static LocalLayout Prepare(string selected, TaskPlan plan, bool apply, CancellationToken token)
    {
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
            string home = ProfileRoot;
            if (string.IsNullOrEmpty(home) || !Path.IsPathFullyQualified(selected) ||
                !root.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ||
                root.Length < 4 || root[1] != ':' || new DriveInfo(root[..3]).DriveType != DriveType.Fixed ||
                root[(home.Length + 1)..].Split('\\').Length < 2 ||
                root[(home.Length + 1)..].Split('\\')[0].Equals("AppData", StringComparison.OrdinalIgnoreCase) ||
                root.Split('\\').Any(s => s.StartsWith('.') || s.EndsWith(' ') || s.EndsWith('.') ||
                    s.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
                        or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)))
                throw new IOException();
            using var batch = new Batch(root, plan, false, token);
            return new LocalLayout(root, plan, apply, batch);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ChatError(L.Pick(
                "Выберите вложенную папку проекта внутри профиля Windows на локальном несъёмном диске, например в «Документах» или на рабочем столе. AppData не подходит. Подпапки из образца должны существовать. Недоступные файлы, ссылки и общий размер больше 64 МиБ не поддерживаются.",
                "Choose a nested project folder within your Windows profile on a fixed local drive, for example in Documents or on the desktop. AppData is excluded. The plan's subfolders must exist. Inaccessible files, links and totals over 64 MiB are not supported."));
        }
    }

    internal bool Conflicts => baseline.Any(x => x.Problem);
    internal bool Armed => Volatile.Read(ref mayMove) != 0;
    internal void Disarm() => Interlocked.Exchange(ref mayMove, 0);
    internal string Preview => Describe(baseline, new HashSet<int>());
    private string Describe(IReadOnlyList<Entry> entries, HashSet<int> moved)
    {
        var list = new StringBuilder(root).AppendLine();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            string state = moved.Contains(i) ? L.Pick("Перенесён", "Moved") :
                e.Ready ? (Armed ? L.Pick("К переносу", "Pending move") : L.Pick("В исходной папке", "At source")) :
                e.Correct ? L.Pick("На месте", "In place") :
                e.Source == null ? L.Pick("Файл отсутствует", "Missing") : L.Pick("Конфликт имён", "Name conflict");
            list.AppendLine($"{i+1}. {state} · {plan.Moves[i].From} → {plan.Moves[i].To}");
        }
        return list.ToString();
    }

    private static LayoutResult Blocked(string summary) => new(summary, summary);

    internal LayoutResult Process(LayoutRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!plan.Same(request.Plan)) return Blocked(L.Pick(
            "Образец не совпадает с разрешённым. Изменений нет.", "The layout does not match the permission. No changes."));
        if (request.Apply && Interlocked.Exchange(ref mayMove, 0) != 1)
            return Blocked(L.Pick("Перенос не разрешён или уже использован. Изменений нет.",
                "Move permission is missing or already used. No changes."));
        try
        {
            using var batch = new Batch(root, plan, request.Apply, token);
            var entries = batch.Entries;
            var moved = new HashSet<int>();
            LayoutResult Report(string summary) => new(summary, summary + Environment.NewLine + Describe(entries, moved));
            if (folders.Count != batch.Folders.Count || folders.Any(f => !batch.Folders.TryGetValue(f.Key, out var v) || v != f.Value))
                return Blocked(L.Pick("Папки изменились. Перенос отменён.", "Folders changed. Move cancelled."));
            int ready = entries.Count(e => e.Ready), correct = entries.Count(e => e.Correct), issues = entries.Count(e => e.Problem);
            if (!request.Apply) return Report(L.Pick(
                $"Сверка завершена. На месте {correct}, к переносу {ready}, проблем {issues}. Изменений нет.",
                $"Checked. In place {correct}, pending moves {ready}, issues {issues}. No changes."));
            if (issues != 0 || !baseline.SequenceEqual(entries)) return Report(L.Pick(
                "Файлы изменились или есть конфликт. Ничего не перенесено. Требуется новая сверка.",
                "Files changed or conflict. Nothing moved. Review the layout again."));
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (!entries[i].Ready) continue;
                    token.ThrowIfCancellationRequested();
                    batch.Rename(i, false);
                    moved.Add(i);
                    // Cancellation during the last rename must also reach the rollback.
                    token.ThrowIfCancellationRequested();
                }
            }
            catch
            {
                foreach (int i in moved.OrderDescending().ToArray())
                    try { batch.Rename(i, true); moved.Remove(i); } catch { /* Report the unresolved moves. */ }
                return Report(L.Pick($"Перенос прерван. Осталось перемещённых файлов {moved.Count}. Проверьте список на ПК.",
                    $"Move interrupted. Files still moved {moved.Count}. Review the list on the PC."));
            }
            return Report(L.Pick($"Проверено {entries.Count}. Перенесено {moved.Count}. Уже на месте {correct}. Без перезаписи.",
                $"Checked {entries.Count}. Moved {moved.Count}. Already in place {correct}. No overwrites."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Blocked(L.Pick("Не удалось сверить файлы. Ничего не перенесено.",
                "Files could not be verified. No files moved."));
        }
    }

    // Retain every parent without delete sharing. Pin each source by file ID,
    // size-bounded content digest and write time. Rename its open handle with
    // ReplaceIfExists = false. No destination is created during validation.
    private sealed class Batch : IDisposable
    {
        private readonly Dictionary<string, SafeFileHandle> locks = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Source, string Destination)> paths = [];
        internal readonly Dictionary<string, Stamp> Folders = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<Entry> Entries = [];
        private long bytes;
        private const FileAttributes Unsafe = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden |
            FileAttributes.Device | FileAttributes.Offline | FileAttributes.Encrypted;

        internal Batch(string root, TaskPlan plan, bool write, CancellationToken token)
        {
            try
            {
                string path = root[..3];
                foreach (var item in root[3..].Split('\\'))
                {
                    path = Path.Combine(path, item);
                    LockFolder(path);
                }
                string Expand(string relative)
                {
                    var parts = relative.Split('/');
                    string dir = root;
                    foreach (var part in parts[..^1])
                    {
                        dir = Path.Combine(dir, part);
                        LockFolder(dir);
                    }
                    var full = Path.Combine(dir, parts[^1]);
                    if (full.Length >= 248 || !full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                        throw new IOException();
                    return full;
                }
                foreach (var move in plan.Moves)
                {
                    token.ThrowIfCancellationRequested();
                    string from = Expand(move.From), to = Expand(move.To);
                    paths.Add((from, to));
                    Entries.Add(new(Check(from, false, write, token), Check(to, false, false, token)));
                }
            }
            catch { Dispose(); throw; }
        }
        private void LockFolder(string path)
        {
            if (!Folders.ContainsKey(path))
                Folders.Add(path, Check(path, true, false, default) ?? throw new IOException());
        }

        private Stamp? Check(string path, bool folder, bool write, CancellationToken token)
        {
            const uint attrs = 0x80, read = 0x80000000, deleteAccess = 0x10000;
            const uint noFollow = 0x200000, directory = 0x2000000;
            var h = CreateFileW(path, folder ? attrs : read | (write ? deleteAccess : 0u),
                folder ? 3u : 1u, IntPtr.Zero, 3, noFollow | (folder ? directory : 0u), IntPtr.Zero);
            if (h.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                h.Dispose();
                if (error == 2 && !folder) return null;
                throw new IOException();
            }
            locks.Add(path, h);
            var actual = new StringBuilder(512);
            if (!GetFileInformationByHandle(h, out var info) || (info.Attributes & Unsafe) != 0 ||
                info.Attributes.HasFlag(FileAttributes.Directory) != folder ||
                GetFinalPathNameByHandleW(h, actual, 512, 0) is 0 or >= 512 ||
                !actual.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase)) throw new IOException();
            if (folder) return new(info.Volume, info.High, info.Low, 0, "");
            if (info.Links != 1 || info.SizeHigh != 0 || (bytes += info.SizeLow) > 64L * 1024 * 1024) throw new IOException();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[65536];
            long offset = 0;
            while (offset < info.SizeLow)
            {
                token.ThrowIfCancellationRequested();
                int n = RandomAccess.Read(h, buffer, offset);
                if (n <= 0) throw new IOException();
                hash.AppendData(buffer, 0, n);
                offset += n;
            }
            return new(info.Volume, info.High, info.Low, ((long)info.WriteHigh << 32) | info.WriteLow,
                Convert.ToHexString(hash.GetHashAndReset()));
        }

        internal void Rename(int index, bool undo)
        {
            var (from, to) = paths[index];
            string destination = undo ? from : to;
            byte[] name = Encoding.Unicode.GetBytes(destination);
            // Windows x64 FILE_RENAME_INFO, pointer-aligned RootDirectory = NULL.
            if (IntPtr.Size != 8) throw new IOException();
            byte[] data = new byte[20 + name.Length + 2];
            BitConverter.GetBytes(name.Length).CopyTo(data, 16);
            name.CopyTo(data, 20);
            if (!SetFileInformationByHandle(locks[from], 3, data, (uint)data.Length)) throw new IOException();
        }

        public void Dispose()
        {
            foreach (var h in locks.Values) h.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public FileAttributes Attributes;
            public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, High, Low;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll")]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
        [DllImport("kernel32.dll")]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, byte[] data, uint length);
    }
}
