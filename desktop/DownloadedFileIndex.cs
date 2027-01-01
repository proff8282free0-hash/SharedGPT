using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharedChat;

// Contains only a person's local download locations. Never serialize this index into a chat or report.
internal sealed class DownloadedFileIndex
{
    internal sealed record Entry(string Path, string Sha256, long Size);
    private sealed record Stored(string Room, string MessageId, string FileId, Entry Value);
    private const int Capacity = 200;
    private const int MaxStorageBytes = 4 * 1024 * 1024;
    private readonly object gate = new();
    private readonly string? storage;
    private readonly byte[]? entropy;
    private readonly List<Stored> entries = [];

    internal DownloadedFileIndex(string ownerId)
    {
        if (!ValidKey(ownerId)) return;
        try
        {
            // Deriving both the file name and the DPAPI entropy from the account ID
            // separates different SharedGPT accounts using the same Windows profile.
            entropy = SHA256.HashData(Encoding.UTF8.GetBytes("SharedGPT.DownloadedFileIndex.v1\0" + ownerId));
#if SHARED_GPT_SMOKE
            string directory = AppContext.BaseDirectory;
#else
            string directory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharedGPTChat");
#endif
            if (!System.IO.Path.IsPathFullyQualified(directory)) return;
            storage = System.IO.Path.Combine(directory, "downloads-v1-" + Convert.ToHexString(entropy).ToLowerInvariant() + ".dat");
            Load();
        }
        catch (Exception ex) when (StorageFailure(ex)) { }
    }

    private static bool ValidKey(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256;

    private static bool Valid(Stored? item) =>
        item != null && ValidKey(item.Room) && ValidKey(item.MessageId) && ValidKey(item.FileId) &&
        item.Value is { } entry && entry.Size is > 0 and <= ChatService.MaxFileSize &&
        entry.Path is { Length: > 0 and <= 32767 } && System.IO.Path.IsPathFullyQualified(entry.Path) &&
        entry.Path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) < 0 &&
        entry.Sha256 is { Length: 64 } && entry.Sha256.All(Uri.IsHexDigit);

    private int Index(string room, string messageId, string fileId) =>
        entries.FindIndex(item => item.Room == room && item.MessageId == messageId && item.FileId == fileId);

    internal Entry? Find(string room, string messageId, string fileId)
    {
        lock (gate)
        {
            int index = Index(room, messageId, fileId);
            return index < 0 ? null : entries[index].Value;
        }
    }

    internal void Put(string room, string messageId, string fileId, Entry entry)
    {
        var item = new Stored(room, messageId, fileId, entry);
        if (!Valid(item)) return;
        lock (gate)
        {
            int index = Index(room, messageId, fileId);
            if (index >= 0) entries.RemoveAt(index);
            entries.Add(item);
            if (entries.Count > Capacity) entries.RemoveAt(0);
            Persist();
        }
    }

    internal void Forget(string room, string messageId, string fileId)
    {
        lock (gate)
        {
            int index = Index(room, messageId, fileId);
            if (index < 0) return;
            entries.RemoveAt(index);
            Persist();
        }
    }

    private static bool StorageFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        CryptographicException or JsonException or NotSupportedException or ArgumentException or SecurityException;

    private void Load()
    {
        if (storage == null || entropy == null) return;
        byte[]? clear = null;
        try
        {
            using var input = new FileStream(storage, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is <= 0 or > MaxStorageBytes) return;
            var data = new byte[(int)input.Length];
            input.ReadExactly(data);
            clear = ProtectedData.Unprotect(data, entropy, DataProtectionScope.CurrentUser);
            if (clear.Length > MaxStorageBytes) return;
            var saved = JsonSerializer.Deserialize<Stored[]>(clear);
            if (saved == null || saved.Length > Capacity || saved.Any(item => !Valid(item)) ||
                saved.Select(item => (item.Room, item.MessageId, item.FileId)).Distinct().Count() != saved.Length)
                return;
            entries.AddRange(saved);
        }
        catch (Exception ex) when (StorageFailure(ex)) { }
        finally { if (clear != null) CryptographicOperations.ZeroMemory(clear); }
    }

    private void Persist()
    {
        if (storage == null || entropy == null) return;
        string? temp = null;
        bool ownsTemp = false;
        byte[]? clear = null;
        try
        {
            clear = JsonSerializer.SerializeToUtf8Bytes(entries);
            if (clear.Length > MaxStorageBytes) return;
            byte[] data = ProtectedData.Protect(clear, entropy, DataProtectionScope.CurrentUser);
            if (data.Length > MaxStorageBytes) return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(storage)!);
            // The previous durable index survives a failed write or failed replacement.
            temp = storage + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                output.Write(data);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, storage, overwrite: true);
            ownsTemp = false;
        }
        catch (Exception ex) when (StorageFailure(ex)) { }
        finally
        {
            if (clear != null) CryptographicOperations.ZeroMemory(clear);
            if (ownsTemp && temp != null)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (StorageFailure(ex)) { }
            }
        }
    }
}
