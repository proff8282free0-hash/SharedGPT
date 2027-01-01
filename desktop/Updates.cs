using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace SharedChat;

internal sealed record UpdateInfo(Version Version, long Size, string Sha256, string NotesRu, string NotesEn);

internal static partial class Updates
{
    internal static string PatchKey => ReleaseKey;
    // Public key for SharedGPT release metadata. This is separate from Windows Authenticode.
    private const string ReleaseKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEeGvaTqVMlGFvRlKDME1jrw7BDMS/AaxkeP4HohmPSbsOP96zUXbxcoYg6SQVu6nelVHFJxa58zrgKwZmT9QZ3w==";
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static Version Current { get; } = new(typeof(Updates).Assembly.GetName().Version!.ToString(3));

    // Never use the chat HTTP client, session credentials or a browser's cookies for release checks.
    private static readonly UpdateClient Client = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false
    }) { Timeout = Timeout.InfiniteTimeSpan }, ReleaseKey, Current, Path.Combine(Local, "SharedGPT.Updates"));

    internal static bool IsInstalled
    {
        get
        {
            try
            {
                string path = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SharedGPT.Windows.x64_is1");
                string folder = key?.GetValue("InstallLocation") as string ?? Path.Combine(Local, "Programs", "SharedGPT");
                return string.Equals(path, Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)
                    && Directory.EnumerateFiles(path, "unins???.exe").Any();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    internal static Task<UpdateInfo?> CheckAsync(CancellationToken token) => Client.CheckAsync(token);
    internal static bool IsVerifiedRelease(UpdateInfo update) => Client.IsVerifiedRelease(update);
    internal static Task<HttpResponseMessage> GetReleaseAsync(string url, CancellationToken token) =>
        Client.GetAsync(url, token, exactAsset: true);
    internal static Task<string> DownloadAsync(UpdateInfo update, IProgress<int> progress, CancellationToken token) =>
        Client.DownloadAsync(update, progress, token);
    internal static void Discard(string path) => Client.Discard(path);
    internal static void Launch(string path, UpdateInfo update) => Client.Launch(path, update);
}

internal sealed class UpdateClient(HttpClient http, string publicKey, Version current, string cache)
{
    private const string Repo = "/proff8282free0-hash/SharedGPT/releases/";
    private const string Releases = "https://github.com" + Repo;
    private const int MaxManifest = 64 * 1024;
    private const long MaxInstaller = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };
    private sealed record Envelope(byte[] Payload, byte[] Signature);
    private sealed record Release(string Version, long Size, string Sha256, string NotesRu, string NotesEn);

    // Only the exact checked instance may start a download. A record copy cannot substitute a digest.
    private readonly ConditionalWeakTable<UpdateInfo, object> trusted = new();
    private readonly ConcurrentDictionary<string, UpdateInfo> downloads = new(StringComparer.Ordinal);

    internal bool IsVerifiedRelease(UpdateInfo update) => trusted.TryGetValue(update, out _);

    internal async Task<HttpResponseMessage> GetAsync(string url, CancellationToken token, bool exactAsset = false)
    {
        var origin = new Uri(url);
        var uri = origin;
        for (int hop = 0; hop <= 4; hop++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.Fragment.Length != 0 ||
                !(uri.Host == "github.com" && uri.AbsolutePath.StartsWith(Repo, StringComparison.Ordinal) &&
                    (!exactAsset || uri == origin) ||
                  uri.Host == "release-assets.githubusercontent.com" &&
                    (!exactAsset || uri.AbsolutePath.StartsWith("/github-production-release-asset/", StringComparison.Ordinal))))
                throw new InvalidDataException();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd($"SharedGPT/{current}");
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not Uri next)
                    throw new HttpRequestException("Release request failed.", null, response.StatusCode);
                uri = new Uri(uri, next);
            }
        }
        throw new HttpRequestException();
    }

    internal async Task<UpdateInfo?> CheckAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await GetAsync(Releases + "latest/download/SharedGPT-update.json", limit.Token)
                .ConfigureAwait(false);
            // Only a signed manifest can establish that there is no newer version.
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxManifest, limit.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            if (bytes.Length > MaxManifest) throw new InvalidDataException();
            var signed = JsonSerializer.Deserialize<Envelope>(bytes, Json);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (signed is not { Payload.Length: > 0, Signature.Length: 64 } ||
                !verifier.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new CryptographicException();

            var release = JsonSerializer.Deserialize<Release>(signed.Payload, Json);
            if (release is not { Size: > 0 and <= MaxInstaller, Sha256.Length: 64,
                    NotesRu.Length: <= 4096, NotesEn.Length: <= 4096 } ||
                !release.Sha256.All(Uri.IsHexDigit) ||
                !Version.TryParse(release.Version, out var version) || version.Build < 0 ||
                version.Revision != -1 || version.ToString(3) != release.Version)
                throw new InvalidDataException();
            if (version <= current) return null;
            var info = new UpdateInfo(version, release.Size, release.Sha256, release.NotesRu, release.NotesEn);
            trusted.Add(info, new object());
            return info;
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid update metadata.", ex); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
    }

    internal async Task<string> DownloadAsync(UpdateInfo update, IProgress<int> progress, CancellationToken token)
    {
        if (!IsVerifiedRelease(update) || !Path.IsPathFullyQualified(cache)) throw new InvalidDataException();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(30));
        string url = $"{Releases}download/v{update.Version}/SharedGPT-Setup-{update.Version}-x64.exe";
        string path = Path.Combine(cache, $"SharedGPT-{Guid.NewGuid():N}.exe");
        string partial = path + ".part";
        bool created = false;
        try
        {
            using var response = await GetAsync(url, limit.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != update.Size)
                throw new InvalidDataException();
            using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            if ((Directory.CreateDirectory(cache).Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            ClearOldDownloads();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                var buffer = new byte[65536];
                long total = 0;
                int percent = 0;
                progress.Report(0);
                while (true)
                {
                    int read;
                    try { read = await input.ReadAsync(buffer, limit.Token).ConfigureAwait(false); }
                    catch (IOException ex)
                    {
                        limit.Token.ThrowIfCancellationRequested();
                        throw new HttpRequestException("Setup download interrupted.", ex);
                    }
                    if (read == 0) break;
                    total += read;
                    if (total > update.Size) throw new InvalidDataException();
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), limit.Token).ConfigureAwait(false);
                    int next = (int)Math.Min(99, total * 100 / update.Size);
                    if (next != percent) progress.Report(percent = next);
                }
                if (total != update.Size || !Matches(hash.GetHashAndReset(), update))
                    throw new InvalidDataException();
            }
            // Preserve the Internet zone so Windows applies its normal download protections.
            await File.WriteAllTextAsync(partial + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", limit.Token)
                .ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            File.Move(partial, path);
            created = false;
            downloads[path] = update;
            try { progress.Report(100); }
            catch { Discard(path); throw; }
            return path;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
        finally { if (created) Remove(partial); }
    }

    private static bool Matches(byte[] hash, UpdateInfo update) =>
        Convert.ToHexString(hash).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase);

    internal FileStream OpenVerified(string path, UpdateInfo update)
    {
        if (!downloads.TryGetValue(path, out var known) || !ReferenceEquals(known, update))
            throw new InvalidDataException();
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length != update.Size || !Matches(SHA256.HashData(file), update))
                throw new InvalidDataException();
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    internal void Launch(string path, UpdateInfo update)
    {
        // Deny writes and deletion until the shell has started the verified file.
        using var locked = OpenVerified(path, update);
        using var process = Process.Start(new ProcessStartInfo(path)
        {
            WorkingDirectory = cache, UseShellExecute = true, Arguments = "/NORESTART"
        }) ?? throw new InvalidOperationException();
        downloads.TryRemove(path, out _);
    }

    internal void Discard(string path)
    {
        if (downloads.TryRemove(path, out _)) Remove(path);
    }

    // Setup can outlive the app. Retire only old files created by this downloader.
    private void ClearOldDownloads()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in new DirectoryInfo(cache).EnumerateFiles("SharedGPT-*.exe*"))
            {
                string name = file.Name;
                if (name.Length is not (46 or 51) || !name.StartsWith("SharedGPT-", StringComparison.Ordinal) ||
                    name[42..] is not (".exe" or ".exe.part") ||
                    !Guid.TryParseExact(name.AsSpan(10, 32), "N", out _) ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.LastWriteTimeUtc >= cutoff ||
                    downloads.ContainsKey(file.FullName)) continue;
                Remove(file.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
