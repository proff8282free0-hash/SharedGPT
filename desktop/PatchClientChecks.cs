#if SHARED_GPT_SMOKE
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace SharedChat;

// This handler is the sole transport. No external traffic or launched application.
internal static class PatchClientChecks
{
    private const string Root = "https://github.com/proff8282free0-hash/SharedGPT/releases/download/v1.7.1/";
    private const string Manifest = Root + "SharedGPT-patch.json";
    private const string Archive = Root + "SharedGPT-patch.zip";
    private const string Asset = "https://release-assets.githubusercontent.com/github-production-release-asset/1/test";

    private static void Assert(bool value, string what)
    {
        if (!value) throw new InvalidOperationException("Patch check " + what);
    }

    private static async Task Reject<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private sealed class Interrupted(byte[] bytes, Action? interrupt = null) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            ValueTask.FromResult(ReadPart(buffer.Span, token));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            Task.FromResult(ReadPart(buffer.AsSpan(offset, count), token));
        private int ReadPart(Span<byte> buffer, CancellationToken token)
        {
            if (Position == 0) return base.Read(buffer[..8]);
            interrupt?.Invoke();
            token.ThrowIfCancellationRequested();
            throw new IOException("Interrupted test download.");
        }
    }

    private sealed class Mock : HttpMessageHandler
    {
        internal readonly Queue<(string Url, Func<HttpResponseMessage> Respond)> Replies = new();
        internal void Bytes(string url, byte[] payload) => Replies.Enqueue((url, () => new HttpResponseMessage
        {
            Content = new ByteArrayContent(payload)
        }));
        internal void Redirect(string url, string target) => Replies.Enqueue((url,
            () => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(target) } }));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var (expected, respond) = Replies.Dequeue();
            Assert(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == expected, "URL");
            Assert(request.Headers.Authorization == null && !request.Headers.Contains("Cookie"), "identity");
            return Task.FromResult(respond());
        }
    }

    internal static Task RunAsync() => Task.Run(CheckAsync);

    private static async Task CheckAsync()
    {
        var root = Directory.CreateTempSubdirectory("SharedGPT-PatchClient-");
        try
        {
            string home = root.CreateSubdirectory("installed").FullName;
            string cache = root.CreateSubdirectory("cache").FullName;
            string original = Path.Combine(home, "original.txt");
            File.WriteAllText(original, "untouched");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
            var mock = new Mock();
            using var http = new HttpClient(mock);
            var releases = new UpdateClient(http, publicKey, new Version(1, 7, 0), cache);
            byte[] bytes = RandomNumberGenerator.GetBytes(200001);
            string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            byte[] Sign(object value, bool corrupt = false)
            {
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value);
                byte[] signature = key.SignData(payload, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                if (corrupt) signature[0] ^= 1;
                return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
            }
            byte[] SignedPatch(string version = "1.7.1", long? size = null, bool corrupt = false) => Sign(new
            {
                format = "SharedGPT-Patch-v1", version, size = size ?? bytes.Length, sha256 = digest
            }, corrupt);
            byte[] manifest = SignedPatch();
            mock.Bytes("https://github.com/proff8282free0-hash/SharedGPT/releases/latest/download/SharedGPT-update.json",
                Sign(new { version = "1.7.1", size = 123, sha256 = new string('b', 64), notesRu = "", notesEn = "" }));
            var next = await releases.CheckAsync(default) ?? throw new InvalidOperationException();
            bool installed = false;
            int calls = 0;
            Action? afterStage = null;
            // Staging is the boundary under test. Other checks exercise real patch reconstruction.
            void Stage(string folder, string source, Version version, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Assert(source == home && version == next.Version, "stage inputs");
                Assert(Path.GetDirectoryName(folder) == cache && Path.GetFileName(folder).StartsWith("patch-") &&
                    Guid.TryParseExact(Path.GetFileName(folder)[6..], "N", out _), "workspace");
                Assert(File.ReadAllBytes(Path.Combine(folder, "SharedGPT-patch.json")).SequenceEqual(manifest) &&
                    File.ReadAllBytes(Path.Combine(folder, "SharedGPT-patch.zip")).SequenceEqual(bytes), "stage files");
                Directory.CreateDirectory(Path.Combine(folder, "ready"));
                File.WriteAllText(Path.Combine(folder, "ready", PatchPackage.Names[0]), "prepared");
                calls++;
                afterStage?.Invoke();
            }
            PatchClient Client(string path) => new((url, token) => releases.GetAsync(url, token, exactAsset: true),
                releases.IsVerifiedRelease, publicKey, home, path, () => installed, Stage);
            var patches = Client(cache);
            Task<string> Prepare() => patches.PrepareAsync(next, default);
            void Clean()
            {
                Assert(!Directory.EnumerateFileSystemEntries(cache).Any(), "cache cleanup");
                Assert(Directory.EnumerateFileSystemEntries(home).Single() == original &&
                    File.ReadAllText(original) == "untouched", "installation unchanged");
                Assert(mock.Replies.Count == 0, "transport requests");
            }
            await Reject<NotSupportedException>(Prepare);
            installed = true;
            await Reject<InvalidDataException>(() => Client(home).PrepareAsync(next, default));
            await Reject<InvalidDataException>(() => patches.PrepareAsync(next with { }, default));
            await Reject<OperationCanceledException>(() => patches.PrepareAsync(next, new CancellationToken(true)));
            foreach (string target in new[] { "https://example.test/", "http://github.com/",
                Root + "SharedGPT-Setup-1.7.1-x64.exe", "https://release-assets.githubusercontent.com/other" })
            {
                mock.Redirect(Manifest, target);
                await Reject<InvalidDataException>(Prepare);
            }
            mock.Replies.Enqueue((Manifest, () => new HttpResponseMessage(HttpStatusCode.NotFound)));
            await Reject<NotSupportedException>(Prepare);
            mock.Bytes(Manifest, manifest);
            mock.Replies.Enqueue((Archive, () => new HttpResponseMessage(HttpStatusCode.NotFound)));
            await Reject<NotSupportedException>(Prepare);
            foreach (var bad in new[] { new byte[65537], SignedPatch("1.7.2"), SignedPatch(size: 536870913) })
            {
                mock.Bytes(Manifest, bad);
                await Reject<InvalidDataException>(Prepare);
            }
            mock.Bytes(Manifest, SignedPatch(corrupt: true));
            await Reject<CryptographicException>(Prepare);
            foreach (var bad in new[] { bytes[..^1], new byte[bytes.Length] })
            {
                mock.Bytes(Manifest, manifest);
                mock.Bytes(Archive, bad);
                await Reject<InvalidDataException>(Prepare);
            }
            Assert(calls == 0, "no unverified staging");
            Clean();
            using var interrupted = new CancellationTokenSource();
            mock.Bytes(Manifest, manifest);
            mock.Replies.Enqueue((Archive, () => new HttpResponseMessage
            {
                Content = new StreamContent(new Interrupted(bytes, interrupted.Cancel))
            }));
            await Reject<OperationCanceledException>(() => patches.PrepareAsync(next, interrupted.Token));
            Assert(calls == 0 && interrupted.IsCancellationRequested, "cancel transfer");
            Clean();
            using var cancel = new CancellationTokenSource();
            afterStage = cancel.Cancel;
            mock.Bytes(Manifest, manifest);
            mock.Bytes(Archive, bytes);
            await Reject<OperationCanceledException>(() => patches.PrepareAsync(next, cancel.Token));
            Clean();
            afterStage = () => throw new NotSupportedException();
            mock.Bytes(Manifest, manifest);
            mock.Bytes(Archive, bytes);
            await Reject<NotSupportedException>(Prepare);
            Clean();
            afterStage = null;
            mock.Bytes(Manifest, manifest);
            mock.Replies.Enqueue((Archive, () => new HttpResponseMessage
            {
                Content = new StreamContent(new Interrupted(bytes))
            }));
            mock.Redirect(Archive, Asset);
            mock.Bytes(Asset, bytes);
            string path = await Prepare();
            Assert(calls == 3 && patches.IsPrepared(path, next) && !patches.IsPrepared(path, next with { }),
                "release identity and retry");
            patches.Discard(home);
            patches.Discard(cache);
            patches.Discard(path + Path.DirectorySeparatorChar);
            Assert(Directory.Exists(path), "discard ownership");
            patches.Discard(path);
            patches.Discard(path);
            Assert(!patches.IsPrepared(path, next), "retired workspace");
            Clean();

            // Cancelling must drop our prepared files without touching unrelated data.
            mock.Bytes(Manifest, manifest);
            mock.Bytes(Archive, bytes);
            string staged = await Prepare();
            string ready = Path.Combine(staged, "ready");
            string unrelated = Path.Combine(ready, "notes.txt");
            string other = Path.Combine(staged, "other.txt");
            string nested = Directory.CreateDirectory(Path.Combine(ready, "personal")).FullName;
            string extra = Directory.CreateDirectory(Path.Combine(staged, "reports")).FullName;
            File.WriteAllText(unrelated, "notes");
            File.WriteAllText(other, "untouched");
            patches.Discard(staged);
            Assert(!patches.IsPrepared(staged, next) &&
                Directory.Exists(nested) && Directory.Exists(extra) &&
                File.ReadAllText(unrelated) == "notes" && File.ReadAllText(other) == "untouched" &&
                !File.Exists(Path.Combine(ready, PatchPackage.Names[0])) &&
                !File.Exists(Path.Combine(staged, "SharedGPT-patch.json")) &&
                !File.Exists(Path.Combine(staged, "SharedGPT-patch.zip")), "discard only owned files");
            File.Delete(unrelated);
            File.Delete(other);
            Directory.Delete(nested);
            Directory.Delete(extra);
            Directory.Delete(ready);
            Directory.Delete(staged);
            Clean();
        }
        finally { root.Delete(recursive: true); }
    }
}
#endif
