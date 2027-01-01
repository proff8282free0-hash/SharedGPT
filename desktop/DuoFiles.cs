using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SharedChat;

// A selection belongs to the local owner. Suggestions can refer only to a
// numeric slot. Neither a model nor the peer supplies a path to the writer.
internal sealed class DuoFiles
{
    internal sealed record Entry(int Id, string Name, string Text)
    {
        public override string ToString() => $"Entry {Id}";
    }

    private const int ByteLimit = 32 * 1024, TextLimit = 24_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly object gate = new();
    private readonly Identity[] directories;
    private readonly Snapshot[] snapshots;
    private sealed record Snapshot(Identity Identity, long Written, byte[] Bytes, bool Bom, bool CrLf);
    private readonly record struct Identity(uint Volume, uint High, uint Low, long Created);
    internal string Folder { get; }
    internal IReadOnlyList<Entry> Files { get; private set; }
    internal string? LastBackupName { get; private set; }

    internal IReadOnlyList<(Entry File, int Size, string Sha256)> Diagnostics()
    {
        lock (gate)
            return Files.Select((entry, i) => (entry, snapshots[i].Bytes.Length,
                Convert.ToHexString(SHA256.HashData(snapshots[i].Bytes)))).ToArray();
    }

    private DuoFiles(string folder, Entry[] entries, Snapshot[] data, Identity[] parents)
    {
        Folder = folder;
        Files = Array.AsReadOnly(entries);
        snapshots = data;
        directories = parents;
    }

    private static ChatError Changed() => new(L.Pick(
        "Файлы или папка изменились либо недоступны. Выберите документы заново.",
        "The files or folder changed or are unavailable. Select the documents again."));

    private static ChatError InvalidText() => new(L.Pick(
        "Нужны обычные непустые документы UTF-8 до 32 КиБ каждый, всего до 24 000 знаков. Проверьте скрытые символы и переводы строк.",
        "Choose nonempty UTF-8 documents up to 32 KiB each and 24,000 characters in total. Check hidden characters and line endings."));

    private static ChatError Sensitive() => new(L.Pick(
        "В имени или тексте обнаружены признаки конфиденциальных данных. Исключите пароли, ключи и данные доступа.",
        "The name or text may contain sensitive information. Exclude passwords, keys and credentials."));

    private const RegexOptions Rules = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
    private static readonly Regex Device = new(@"^(con(in\$|out\$)?|prn|aux|nul|clock\$|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)", Rules);
    private static readonly Regex PrivateName = new(
        @"(secret|credential|password|passwd|token|cookie|api[-_ ]?key|private[-_ ]?key|id_rsa|парол|секрет|токен)" +
        @"|(^|[ ._-])(env|auth|oauth|session|vault|wallet|key|keys|login|keychain|netrc)([ ._-]|$)", Rules);
    private static readonly Regex PrivateText = new(
        @"-----BEGIN [^\r\n]*PRIVATE KEY-----|(?:sk-|github_pat_|gh[pousr]_|AKIA)[a-z0-9_-]{12,}" +
        @"|(?:bearer|basic)\s+[a-z0-9/+_.=-]{8,}|[a-z]+://[^/\s:]+:[^/\s]+@" +
        @"|(?:password|passwd|pwd|token|secret|api[-_ ]?key|private[-_ ]?key|authorization|cookie|пароль|токен|секрет)\s*['""]?\s*[:=]", Rules);

    private static bool ValidPart(string part) =>
        part.Length != 0 && part[0] != '.' && part[^1] is not (' ' or '.') &&
        part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Device.IsMatch(part) &&
        !part.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or
            UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static void CheckText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > TextLimit ||
            text.EnumerateRunes().Any(r => r.Value is not ('\n' or '\t') &&
                Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)) throw InvalidText();
        if (PrivateText.IsMatch(text)) throw Sensitive();
    }

    internal static DuoFiles Read(string folder, string[] paths)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || paths is not { Length: >= 1 and <= 5 } ||
                folder.Length < 4 || !char.IsAsciiLetter(folder[0]) || folder[1] != ':' || folder[2] != '\\' ||
                folder.Contains('/')) throw new InvalidDataException();
            folder = Path.TrimEndingDirectorySeparator(folder);
            if (!folder[3..].Split('\\').All(ValidPart) || Path.GetFullPath(folder) != folder ||
                new DriveInfo(folder[..3]).DriveType != DriveType.Fixed) throw new InvalidDataException();
            string[] selected = paths.ToArray();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in selected)
            {
                if (string.IsNullOrEmpty(path) || path.Contains('/') ||
                    !folder.Equals(Path.GetDirectoryName(path), StringComparison.Ordinal) ||
                    Path.GetFullPath(path) != path || !ValidPart(Path.GetFileName(path)) || !unique.Add(path) ||
                    Path.GetExtension(path).ToUpperInvariant() is not (".TXT" or ".MD" or ".CSV" or ".INI" or ".JSON" or ".YAML" or ".YML" or ".TOML"))
                    throw new InvalidDataException();
                if (PrivateName.IsMatch(Path.GetFileName(path))) throw Sensitive();
            }
            using var batch = new Batch(folder, null);
            var data = new Snapshot[selected.Length];
            var entries = new Entry[selected.Length];
            int chars = 0;
            for (int i = 0; i < selected.Length; i++)
            {
                var file = batch.Open(selected[i], false);
                var info = Inspect(file, selected[i], false);
                byte[] bytes = ReadBytes(file, info);
                bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
                string text = Utf8.GetString(bytes.AsSpan(bom ? 3 : 0));
                bool crlf = text.Contains("\r\n", StringComparison.Ordinal);
                if (crlf && text.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n')) throw InvalidText();
                text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
                CheckText(text);
                if ((chars += text.Length) > TextLimit) throw InvalidText();
                data[i] = new(info.Id, info.Written, bytes, bom, crlf);
                entries[i] = new(i + 1, Path.GetFileName(selected[i]), text);
            }
            return new DuoFiles(folder, entries, data, batch.Parents);
        }
        catch (ChatError) { throw; }
        catch (DecoderFallbackException) { throw InvalidText(); }
        catch (Exception)
        {
            throw new ChatError(L.Pick(
                "Выберите от 1 до 5 разных документов прямо в одной локальной папке. Проверьте формат и доступ. Ссылки и скрытые файлы не поддерживаются.",
                "Choose 1–5 different documents directly in one local folder. Check type and access. Links and hidden files are unsupported."));
        }
    }

    private byte[] Encode(int id, string newText)
    {
        if (id < 1 || id > Files.Count) throw Changed();
        CheckText(newText);
        if (Files[id - 1].Text == newText)
            throw new ChatError(L.Pick("Предложение не меняет текст.", "The proposal does not change the text."));
        if (Files.Where(f => f.Id != id).Sum(f => f.Text.Length) + newText.Length > TextLimit) throw InvalidText();
        var original = snapshots[id - 1];
        string text = original.CrLf ? newText.Replace("\n", "\r\n", StringComparison.Ordinal) : newText;
        try
        {
            byte[] data = Utf8.GetBytes(original.Bom ? "\uFEFF" + text : text);
            if (data.Length > ByteLimit) throw InvalidText();
            return data;
        }
        catch (EncoderFallbackException) { throw InvalidText(); }
    }

    internal void Validate(int id, string newText)
    {
        lock (gate) _ = Encode(id, newText);
    }

    internal void Verify()
    {
        lock (gate)
        {
            using var batch = LockSelection(0, out _);
        }
    }

    private Batch LockSelection(int writeId, out SafeFileHandle? target)
    {
        Batch? batch = null;
        target = null;
        try
        {
            batch = new Batch(Folder, directories);
            foreach (var entry in Files)
            {
                string path = Path.Combine(Folder, entry.Name);
                var snapshot = snapshots[entry.Id - 1];
                var file = batch.Open(path, entry.Id == writeId);
                var info = Inspect(file, path, false);
                if (snapshot.Identity != info.Id || snapshot.Written != info.Written ||
                    !ReadBytes(file, info).AsSpan().SequenceEqual(snapshot.Bytes)) throw Changed();
                if (entry.Id == writeId) target = file;
            }
            return batch;
        }
        catch (Exception)
        {
            batch?.Dispose();
            throw Changed();
        }
    }

    internal void Apply(int id, string newText)
    {
        lock (gate)
        {
            LastBackupName = null;
            byte[] updated = Encode(id, newText);
            var prior = snapshots[id - 1];
            var entries = Files.ToArray();
            entries[id - 1] = entries[id - 1] with { Text = newText };
            var next = Array.AsReadOnly(entries);
            string name = entries[id - 1].Name;
            string path = Path.Combine(Folder, name);
            string backupName = name + ".sharedgpt-" + Guid.NewGuid().ToString("N") + ".bak";
            string backupPath = Path.Combine(Folder, backupName);
            using var batch = LockSelection(id, out var selected);
            var file = selected ?? throw Changed();
            try
            {
                // CREATE_NEW and exclusive sharing: never open an existing
                // backup, even if a link was placed at the proposed path.
                var backup = batch.Open(backupPath, true, create: true);
                var backupId = Inspect(backup, backupPath, false).Id;
                WriteAndCheck(backup, backupPath, backupId, prior.Bytes);
                LastBackupName = backupName;
                var before = Inspect(file, path, false);
                if (before.Id != prior.Identity || before.Written != prior.Written ||
                    !ReadBytes(file, before).AsSpan().SequenceEqual(prior.Bytes)) throw Changed();
            }
            catch (ChatError) { throw; }
            catch (Exception)
            {
                throw new ChatError(L.Pick("Не удалось создать и проверить резервную копию. Исходный файл не изменён.",
                    "Could not create and verify the backup. The original file is unchanged."));
            }

            try
            {
                var saved = WriteAndCheck(file, path, prior.Identity, updated);
#if SHARED_GPT_SMOKE
                if (simulateWriteError) throw new IOException();
#endif
                snapshots[id - 1] = prior with { Written = saved.Written, Bytes = updated };
                Files = next;
            }
            catch (Exception)
            {
                try
                {
                    var restored = WriteAndCheck(file, path, prior.Identity, prior.Bytes, prior.Written);
                    snapshots[id - 1] = prior with { Written = restored.Written };
                }
                catch (Exception)
                {
                    throw new ChatError(L.Pick(
                        "Не удалось подтвердить восстановление файла. Сохраните резервную копию .bak рядом с исходным документом и проверьте содержимое.",
                        "Restoration could not be verified. Keep the .bak backup beside the original document and check its contents."));
                }
                throw new ChatError(L.Pick("Запись не удалась. Исходный текст восстановлен и проверен. Копия .bak сохранена.",
                    "Save failed. The original text was restored and verified. The .bak backup was retained."));
            }
        }
    }

    private static byte[] ReadBytes(SafeFileHandle file, Info info)
    {
        if (info.SizeHigh != 0 || info.SizeLow is 0 or > ByteLimit) throw InvalidText();
        var bytes = new byte[info.SizeLow];
        for (int offset = 0; offset < bytes.Length;)
        {
            int read = RandomAccess.Read(file, bytes.AsSpan(offset), offset);
            if (read == 0) throw new IOException();
            offset += read;
        }
        return bytes;
    }

    private static Info WriteAndCheck(SafeFileHandle file, string path, Identity id, byte[] bytes, long? restoreTime = null)
    {
        if (Inspect(file, path, false).Id != id) throw new IOException();
        RandomAccess.Write(file, bytes, 0);
        RandomAccess.SetLength(file, bytes.Length);
        // Explicit final timestamp avoids a delayed last-write update when
        // Windows closes the handle after the new snapshot has been taken.
        long written = restoreTime ?? DateTime.UtcNow.ToFileTimeUtc();
        if (!SetFileTime(file, IntPtr.Zero, IntPtr.Zero, ref written)) throw new IOException();
        RandomAccess.FlushToDisk(file);
        var info = Inspect(file, path, false);
        if (info.Id != id || !ReadBytes(file, info).AsSpan().SequenceEqual(bytes)) throw new IOException();
        return info;
    }

    private static Info Inspect(SafeFileHandle handle, string path, bool folder)
    {
        const FileAttributes blocked = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden |
            FileAttributes.Device | FileAttributes.Offline | FileAttributes.Encrypted;
        var actual = new StringBuilder(32768);
        if (handle.IsInvalid || GetFileType(handle) != 1 || !GetFileInformationByHandle(handle, out var info) ||
            info.Attributes.HasFlag(FileAttributes.Directory) != folder || (info.Attributes & blocked) != 0 ||
            (!folder && info.Links != 1) || GetFinalPathNameByHandleW(handle, actual, 32768, 0) is 0 or >= 32768 ||
            !actual.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase)) throw new IOException();
        return info;
    }

    // Pin each ancestor in turn, refusing reparse points before traversing
    // further. No directory enumeration or path-based replacement is needed.
    private sealed class Batch : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        internal Identity[] Parents { get; }

        internal Batch(string folder, Identity[]? expected)
        {
            string[] parts = folder[3..].Split('\\');
            Parents = new Identity[parts.Length];
            if (expected != null && expected.Length != parts.Length) throw new IOException();
            try
            {
                string path = folder[..3];
                for (int i = 0; i < parts.Length; ++i)
                {
                    path = Path.Combine(path, parts[i]);
                    var dir = Open(path, false, directory: true);
                    Parents[i] = Inspect(dir, path, true).Id;
                    if (expected != null && Parents[i] != expected[i]) throw new IOException();
                }
            }
            catch { Dispose(); throw; }
        }

        internal SafeFileHandle Open(string path, bool write, bool directory = false, bool create = false)
        {
            const uint attrs = 0x80, read = 0x80000000, modify = 0x40000000;
            const uint noFollow = 0x200000, backupSemantics = 0x2000000;
            var handle = CreateFileW(path, directory ? attrs : read | (write ? modify : 0u),
                directory ? 3u : write ? 0u : 1u, IntPtr.Zero, create ? 1u : 3u,
                noFollow | (directory ? backupSemantics : 0u), IntPtr.Zero);
            handles.Add(handle);
            if (handle.IsInvalid) throw new IOException();
            return handle;
        }

        public void Dispose()
        {
            for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Info
    {
        public FileAttributes Attributes;
        public long Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, High, Low;
        internal readonly Identity Id => new(Volume, High, Low, Created);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileTime(SafeFileHandle handle, IntPtr created, IntPtr accessed, ref long written);

#if SHARED_GPT_SMOKE
    private bool simulateWriteError;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    internal static void SelfTest()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("DuoFiles: " + detail);
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (ChatError) { return; }
            throw new InvalidOperationException("DuoFiles: rejected operation succeeded");
        }
        string folder = Path.Combine(AppContext.BaseDirectory, "duo-files-" + Guid.NewGuid().ToString("N"));
        string priorFolder = folder + "-saved";
        string a = Path.Combine(folder, "alpha.md"), b = Path.Combine(folder, "бета.txt");
        string other = Path.Combine(folder, "unselected.csv"), link = Path.Combine(folder, "alias.md");
        string renamed = Path.Combine(folder, "original.md");
        var backups = new List<string>();
        byte[] source = Utf8.GetBytes("\uFEFFfirst\r\nsecond\r\n");
        if (Directory.Exists(folder) || Directory.Exists(priorFolder)) throw new IOException();
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(a, source);
            File.WriteAllText(b, "unmodified\n");
            File.WriteAllBytes(other, [255, 0]);
            Reject(() => Read(folder, []));
            Reject(() => Read(folder, [a, a]));
            Reject(() => Read(folder, [a, b, a, b, a, b]));
            Reject(() => Read(folder, [other]));
            Reject(() => Read(folder, [Path.Combine(folder, "..", "alpha.md")]));
            Reject(() => Read(folder, [Path.Combine(folder, "sub", "alpha.md")]));
            Reject(() => Read(folder, [a + ":stream.txt"]));
            Reject(() => Read(folder, [@"\\host\share\file.txt"]));
            Reject(() => Read(folder, [Path.Combine(folder, "NUL.txt")]));
            if (CreateHardLinkW(link, a, IntPtr.Zero))
            {
                Reject(() => Read(folder, [a]));
                File.Delete(link);
            }
            File.WriteAllText(other, "password = synthetic");
            Reject(() => Read(folder, [other]));
            File.WriteAllText(other, "mixed\r\nline\n");
            Reject(() => Read(folder, [other]));
            File.WriteAllText(other, new string('я', ByteLimit / 2 + 1));
            Reject(() => Read(folder, [other]));
            File.WriteAllText(other, new string('x', TextLimit));
            Reject(() => Read(folder, [a, other]));
            var selection = Read(folder, [a, b]);
            var raw = selection.Diagnostics()[0];
            Check(raw.File == selection.Files[0] && raw.Size == source.Length &&
                raw.Sha256 == Convert.ToHexString(SHA256.HashData(source)), "raw BOM and CRLF diagnostics");
            Check(selection.Files.Count == 2 && selection.Files[0] == new Entry(1, "alpha.md", "first\nsecond\n")
                && selection.Files[1].Name == "бета.txt", "ordered basenames and normalized text");
            Reject(() => selection.Apply(0, "x"));
            Reject(() => selection.Apply(1, "secret: synthetic"));
            Reject(() => selection.Apply(1, "foo\u202Ebar"));
            Reject(() => selection.Apply(1, "first\nsecond\n"));
            Reject(() => selection.Apply(1, new string('x', TextLimit)));
            Reject(() => selection.Apply(1, new string('я', ByteLimit / 2)));
            File.WriteAllText(b, "changed");
            Reject(selection.Verify);
            Reject(() => selection.Apply(1, "next"));
            Check(File.ReadAllBytes(a).SequenceEqual(source), "changed sibling");
            File.WriteAllText(b, "unmodified\n");
            selection = Read(folder, [a, b]);
            File.Move(a, renamed);
            File.WriteAllBytes(a, source);
            Reject(selection.Verify);
            Reject(() => selection.Apply(1, "next"));
            File.Delete(renamed);
            selection = Read(folder, [a, b]);
            selection.Verify();
            selection.Apply(1, "новый\nтекст\n");
            string backup = Path.Combine(folder, selection.LastBackupName!);
            backups.Add(backup);
            Check(File.ReadAllBytes(backup).SequenceEqual(source) &&
                File.ReadAllBytes(a).SequenceEqual(Utf8.GetBytes("\uFEFFновый\r\nтекст\r\n")) &&
                File.ReadAllText(b) == "unmodified\n" && selection.Files[0].Text == "новый\nтекст\n", "exact save");
            selection.Verify();
            selection.simulateWriteError = true;
            Reject(() => selection.Apply(2, "short\n"));
            backups.Add(Path.Combine(folder, selection.LastBackupName!));
            Check(File.ReadAllText(b) == "unmodified\n" && File.ReadAllText(backups[1]) == "unmodified\n" &&
                File.ReadAllBytes(backup).SequenceEqual(source), "rollback and separate backup");
            selection.Verify();
            selection.simulateWriteError = false;
            selection.Apply(2, "final\n");
            backups.Add(Path.Combine(folder, selection.LastBackupName!));
            selection.Verify();
            Check(File.ReadAllBytes(b).SequenceEqual(Utf8.GetBytes("final\n")), "LF and no BOM");
            // Keep the file IDs while substituting the selected directory.
            Directory.Move(folder, priorFolder);
            try
            {
                Directory.CreateDirectory(folder);
                File.Move(Path.Combine(priorFolder, Path.GetFileName(a)), a);
                File.Move(Path.Combine(priorFolder, Path.GetFileName(b)), b);
                Reject(selection.Verify);
                Reject(() => selection.Apply(1, "next"));
            }
            finally
            {
                foreach (string file in new[] { a, b })
                    if (File.Exists(file)) File.Move(file, Path.Combine(priorFolder, Path.GetFileName(file)));
                Directory.Delete(folder);
                Directory.Move(priorFolder, folder);
            }
            Console.WriteLine("PASS DuoFiles selection, quotas, secrets, identity, BOM, LF/CRLF, backup and rollback");
        }
        finally
        {
            foreach (var file in backups.Concat(new[] { a, b, other, link, renamed })) File.Delete(file);
            Directory.Delete(folder);
        }
    }
#endif
}
