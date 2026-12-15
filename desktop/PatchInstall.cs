using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SharedChat;

// The helper has already authenticated the manifest and checked the version and install location.
// Only the eight release files may change. The staging directory remains owned by the helper.
internal static class PatchInstall
{
    private const string Program = "Общий чат GPT.exe";

    private sealed class Change(string scratch, string target, bool present, string before, string after)
    {
        private readonly string prefix = Path.Combine(scratch, Path.GetFileName(target));
        internal string Target => target;
        internal string Fresh => prefix + ".new";
        internal string Backup => prefix + ".bak";
        internal bool Present => present;
        internal string Before => before;
        internal string After => after;
        internal bool Created, Attempted, Replaced;
    }

    internal static void Apply(string folder, string installed, Version expectedVersion,
        IReadOnlyDictionary<string, (string Before, string After)> expectedHashes)
    {
        ArgumentNullException.ThrowIfNull(expectedVersion);
        ArgumentNullException.ThrowIfNull(expectedHashes);
        if (expectedVersion <= new Version(0, 0, 0, 0)) throw new InvalidDataException();
        string ready = Path.GetFullPath(Path.Combine(folder, "ready"));
        installed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installed));
        if (ready.Equals(installed, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var names = PatchPackage.Names;
        var hashes = new Dictionary<string, (string Before, string After)>(expectedHashes, StringComparer.Ordinal);
        if (names.Length != 8 || !names.Contains(Program) || hashes.Count != names.Length ||
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            names.Any(n => n != Path.GetFileName(n) || !hashes.TryGetValue(n, out var h) ||
                !ValidHash(h.Before) || !ValidHash(h.After))) throw new InvalidDataException();

        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(installed.ToUpperInvariant())));
        string scratch = Path.Combine(installed, ".sharedgpt-patch-" + Guid.NewGuid().ToString("N"));
        bool created = false;
        using var mutex = new Mutex(false, @"Local\SharedGPT.Patch." + id);
        try { if (!mutex.WaitOne(0)) throw new IOException("An update is already in progress."); }
        catch (AbandonedMutexException) { /* Revalidate all files under the newly acquired lock. */ }
        try
        {
            CheckDirectory(installed);
            CheckDirectory(ready);
            var files = Directory.GetFileSystemEntries(ready);
            if (files.Length != names.Length || files.Any(p => !hashes.ContainsKey(Path.GetFileName(p))))
                throw new InvalidDataException();
            if (Directory.Exists(scratch)) throw new InvalidDataException();
            Directory.CreateDirectory(scratch);
            created = true;
            CheckDirectory(scratch);
            var changes = new List<Change>();
            try
            {
                // Prepare and verify every file before changing any installed path. Main executable last.
                foreach (string name in names.OrderBy(n => n == Program))
                {
                    string target = Path.Combine(installed, name);
                    var (before, after) = hashes[name];
                    bool present = RegularFile(target);
                    if (!present && name == Program) throw new InvalidDataException();
                    // A running MCP bridge can stay open when the signed update does not replace it.
                    bool unchanged = present && before.Equals(after, StringComparison.OrdinalIgnoreCase);
                    if (present) VerifyFile(target, before, unchanged ? FileShare.Read : FileShare.None);
                    string source = Path.Combine(ready, name);
                    if (!RegularFile(source)) throw new InvalidDataException();
                    using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    Verify(input, after);
                    if (unchanged) continue;
                    var change = new Change(scratch, target, present, before, after);
                    changes.Add(change);
                    CheckDirectory(scratch);
                    using var output = File.Open(change.Fresh, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                    change.Created = true;
                    input.Position = 0;
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                    Verify(output, after);
                }
                foreach (var change in changes)
                {
                    RetryBusy(() =>
                    {
                        // Repeat the full precondition checks on each attempt. In particular,
                        // never retry ReplaceFile if it already moved the original to .bak.
                        CheckDirectory(scratch);
                        CheckHash(change.Fresh, change.After, FileShare.None);
                        if (RegularFile(change.Target) != change.Present || RegularFile(change.Backup))
                            throw new InvalidDataException();
                        if (change.Present) CheckHash(change.Target, change.Before, FileShare.None);
                        change.Attempted = true;
                        if (change.Present) File.Replace(change.Fresh, change.Target, change.Backup);
                        else File.Move(change.Fresh, change.Target);
                        change.Replaced = true;
                    });
                    if (change.Present) VerifyFile(change.Backup, change.Before);
#if SHARED_GPT_SMOKE
                    PatchInstallChecks.AfterSwap?.Invoke(Path.GetFileName(change.Target));
#endif
                }
                CheckDirectory(installed);
                foreach (string name in names)
                {
                    string target = Path.Combine(installed, name);
                    VerifyFile(target, hashes[name].After,
                        changes.Any(c => c.Target == target) ? FileShare.None : FileShare.Read);
                }
            }
            catch (Exception failure)
            {
                var errors = new List<Exception> { failure };
                for (int i = changes.Count - 1; i >= 0; i--)
                {
                    var change = changes[i];
                    if (!change.Attempted) continue;
                    try { Restore(scratch, change); }
                    catch (Exception rollbackFailure) { errors.Add(rollbackFailure); }
                }
                // A failed rollback keeps its original .bak for recovery.
                if (errors.Count > 1) throw new AggregateException(errors);
                throw;
            }
            finally
            {
                foreach (var change in changes)
                    if (change.Created && !change.Replaced) TryClean(scratch, change.Fresh);
            }
            // Backup cleanup cannot invalidate a verified commit.
            foreach (var change in changes)
                if (change.Present) TryClean(scratch, change.Backup, change.Before);
        }
        finally
        {
            try { if (created) RemoveEmptyDirectory(scratch); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static void Restore(string scratch, Change change)
    {
        CheckDirectory(scratch);
        // ReplaceFile can fail after Windows has renamed the original to the backup path.
        if (!change.Replaced && (!change.Present || !RegularFile(change.Backup))) return;
        if (change.Present) VerifyFile(change.Backup, change.Before);
        if (RegularFile(change.Target))
        {
            try { VerifyFile(change.Target, change.After); }
            catch (InvalidDataException) when (change.Replaced)
            {
                // Preserve an unexpected post-swap edit without leaving the broken release active.
                if (!RegularFile(change.Target)) throw;
                File.Move(change.Target, change.Fresh);
            }
        }
        if (change.Present)
        {
            File.Move(change.Backup, change.Target, overwrite: true);
            VerifyFile(change.Target, change.Before);
        }
        else File.Delete(change.Target);
    }

    private static bool ValidHash(string hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    private static void CheckDirectory(string path)
    {
        for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
            if ((File.GetAttributes(dir.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                != FileAttributes.Directory) throw new InvalidDataException();
    }

    private static bool RegularFile(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new InvalidDataException();
        return true;
    }

    private static void VerifyFile(string path, string expected, FileShare sharing = FileShare.None) =>
        RetryBusy(() => CheckHash(path, expected, sharing));

    private static void CheckHash(string path, string expected, FileShare sharing)
    {
        if (!RegularFile(path)) throw new InvalidDataException();
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, sharing);
        Verify(input, expected);
    }

    private static void RetryBusy(Action operation, bool removingDirectory = false)
    {
        // A newly written file can have transient readers. Keep the requested sharing mode
        // throughout the retries. A genuine lock still aborts before the next replacement.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (IOException ex) when (attempt < (removingDirectory ? 7 : 4) &&
                ((ex.HResult & 0xffff) is 32 or 33 || removingDirectory && (ex.HResult & 0xffff) == 145))
            {
                Thread.Sleep(5 << attempt);
            }
        }
    }

    private static void Verify(FileStream file, string expected)
    {
        file.Position = 0;
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A patch file failed its integrity check.");
    }

    private static void TryClean(string scratch, string path, string? expected = null)
    {
        try
        {
            CheckDirectory(scratch);
            if (expected != null) VerifyFile(path, expected);
            if (RegularFile(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    internal static void RemoveEmptyDirectory(string scratch)
    {
        // Windows may briefly keep a .bak.tmp entry after a replacement. Wait only for this
        // transaction's directory to empty. Never remove unknown entries or recovery backups.
        RetryBusy(() =>
        {
            CheckDirectory(scratch);
            Directory.Delete(scratch, recursive: false);
        }, removingDirectory: true);
    }
}
