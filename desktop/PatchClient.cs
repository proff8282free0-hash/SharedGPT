using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace SharedChat;

internal static partial class Updates
{
    // Lazy initialization avoids depending on the order of static fields in partial classes.
    private static readonly Lazy<PatchClient> Patches = new(() => new PatchClient(
        GetReleaseAsync, IsVerifiedRelease, PatchKey, AppContext.BaseDirectory,
        Cache, () => IsInstalled, PatchPackage.Stage));

    internal static Task<string> PreparePatchAsync(UpdateInfo update, CancellationToken token) =>
        Patches.Value.PrepareAsync(update, token);

    internal static void DiscardPatch(string path) => Patches.Value.Discard(path);

    internal static bool IsPreparedPatch(string folder, UpdateInfo update) =>
        Patches.Value.IsPrepared(folder, update);
}

internal sealed class PatchClient(Func<string, CancellationToken, Task<HttpResponseMessage>> getRelease,
    Func<UpdateInfo, bool> verified, string publicKey, string home, string cache, Func<bool> installed,
    Action<string, string, Version, CancellationToken> stage)
{
    private const string Releases = "https://github.com/proff8282free0-hash/SharedGPT/releases/download/";
    private const string Manifest = "SharedGPT-patch.json";
    private const string Archive = "SharedGPT-patch.zip";
    private const int MaxManifest = 64 * 1024;
    private readonly ConcurrentDictionary<string, UpdateInfo> prepared = new(StringComparer.Ordinal);

    internal async Task<string> PrepareAsync(UpdateInfo update, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The signed release identifies a newer version. Its size and hash describe Setup,
        // never the differential archive, which has its own separately signed manifest.
        if (!verified(update) || !Path.IsPathFullyQualified(cache) || !Path.IsPathFullyQualified(home))
            throw new InvalidDataException();
        if (!installed()) throw new NotSupportedException();
        var source = Path.GetFullPath(home + Path.DirectorySeparatorChar);
        var target = Path.GetFullPath(cache + Path.DirectorySeparatorChar);
        if (target.StartsWith(source, StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        PatchPackage.PlainDirectory(home);

        string url = $"{Releases}v{update.Version}/";
        string folder = Path.Combine(cache, $"patch-{Guid.NewGuid():N}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool created = false;
        try
        {
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var envelope = await RetryAsync(() => ReadManifestAsync(url + Manifest, limit.Token), limit.Token)
                .ConfigureAwait(false);
            var info = PatchPackage.VerifyManifest(envelope, update.Version, publicKey);
            if (info.Size is <= 0 or > 512L * 1024 * 1024) throw new InvalidDataException();
            limit.Token.ThrowIfCancellationRequested();
            limit.CancelAfter(TimeSpan.FromMinutes(30));
            PatchPackage.PlainDirectory(Path.GetDirectoryName(cache) ?? throw new InvalidDataException());
            Directory.CreateDirectory(cache);
            PatchPackage.PlainDirectory(cache);
            if (Directory.Exists(folder)) throw new InvalidDataException();
            Directory.CreateDirectory(folder);
            created = true;
            PatchPackage.PlainDirectory(folder);
            await using (var file = new FileStream(Path.Combine(folder, Manifest), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                await file.WriteAsync(envelope, limit.Token).ConfigureAwait(false);
            await DownloadArchiveAsync(url + Archive, folder, info.Size, info.Sha256, limit.Token)
                .ConfigureAwait(false);
            PatchPackage.PlainDirectory(folder);
            if (!installed()) throw new NotSupportedException();
            await Task.Run(() => stage(folder, home, update.Version, limit.Token), limit.Token).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            PatchPackage.PlainDirectory(folder);
            prepared[folder] = update;
            created = false;
            return folder;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
        finally { if (created) Remove(folder); }
    }

    private async Task<byte[]> ReadManifestAsync(string url, CancellationToken token)
    {
        using var response = await getRelease(url, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new NotSupportedException();
        if (response.Content.Headers.ContentLength is > MaxManifest) throw new InvalidDataException();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer = new byte[MaxManifest + 1];
        int total;
        try { total = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false); }
        catch (IOException ex) { throw new HttpRequestException("Patch manifest interrupted.", ex); }
        if (total is 0 or > MaxManifest) throw new InvalidDataException();
        return buffer[..total];
    }

    internal bool IsPrepared(string folder, UpdateInfo update) =>
        prepared.TryGetValue(folder, out var known) && ReferenceEquals(known, update);

    internal void Discard(string folder)
    {
        if (prepared.TryRemove(folder, out _)) Remove(folder);
    }

    // Called only for a newly created workspace or a path recorded by this instance.
    private static void Remove(string folder)
    {
        try
        {
            PatchPackage.PlainDirectory(folder);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    // A retry starts at the original asset URL, never at an expired CDN redirect.
    private static async Task<T> RetryAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return await action().ConfigureAwait(false); }
            catch (HttpRequestException ex) when (attempt < 2 &&
                (ex.StatusCode == null || ex.StatusCode is HttpStatusCode.RequestTimeout or
                HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError))
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1), token).ConfigureAwait(false);
            }
        }
    }

    private async Task DownloadArchiveAsync(string url, string folder, long size, string sha256,
        CancellationToken token)
    {
        string destination = Path.Combine(folder, Archive);
        await RetryAsync(async () =>
        {
            using var response = await getRelease(url, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new NotSupportedException();
            if (response.Content.Headers.ContentLength is long length && length != size)
                throw new InvalidDataException();
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            PatchPackage.PlainDirectory(folder);
            bool created = false;
            try
            {
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                created = true;
                var buffer = new byte[65536];
                long total = 0;
                while (true)
                {
                    int count;
                    try { count = await input.ReadAsync(buffer, token).ConfigureAwait(false); }
                    catch (IOException ex) { throw new HttpRequestException("Patch stream interrupted.", ex); }
                    if (count == 0) break;
                    total += count;
                    if (total > size) throw new InvalidDataException();
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
                if (total != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                return true;
            }
            catch
            {
                if (created)
                {
                    PatchPackage.PlainDirectory(folder);
                    File.Delete(destination);
                }
                throw;
            }
        }, token).ConfigureAwait(false);
    }
}
