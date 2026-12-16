using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace SharedChat;

// Optional downloads, not shipped with SharedGPT.
// whisper.cpp (c) 2023-2026 The ggml authors, MIT https://github.com/ggml-org/whisper.cpp/blob/b5907/LICENSE
// Whisper (c) 2022 OpenAI, MIT https://github.com/openai/whisper/blob/main/LICENSE
internal static class VoiceWhisper
{
    private sealed record Asset(string Name, string Url, long Size, string Sha256);
    private static readonly Asset Engine = new("whisper-bin-x64.zip",
        "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip",
        9_168_428, "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b");
    private static readonly Asset Model = new("ggml-base-q5_1.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base-q5_1.bin",
        59_707_625, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898");

    // The pinned CPU build selects a backend at startup. Never extract the server, tools or arbitrary ZIP paths.
    private const string Cli = "whisper-cli.exe";
    private static readonly Dictionary<string, string> Runtime = new()
    {
        [Cli] = "5d6dfed3346283b7deda6059540903c9fcffb438bdb9691dbbef8703215e74ab",
        ["whisper.dll"] = "9b97c86cc0980bf630c673916b2ab7a3f8f591bc8ed59361210d21d111b61e79",
        ["ggml.dll"] = "854b3c776bf7b5dfe12dc64206a81fece241582d49adff87346b934e1f006361",
        ["ggml-base.dll"] = "8d39c07aa87336605b9f635a620dca54717a05ee469a0a8360a98548c13f79f0",
        ["ggml-cpu-x64.dll"] = "c693e520294a5c4c664676d32a5adbd4dd4afc737abd7f722299833d46807ad1",
        ["ggml-cpu-sse42.dll"] = "12750ca1f363f89aac65897eec07e263f529fd4935d0ee12922663c7904b95e2",
        ["ggml-cpu-sandybridge.dll"] = "7359322839c10611644a5f4905ae2bf94727f0d75199f7952c0156bbc07428a4",
        ["ggml-cpu-haswell.dll"] = "4f73242546d21ac9d969d7f0b65b59425b6735f200a282217e4bcdb1241b7412",
        ["ggml-cpu-alderlake.dll"] = "ad8f82b0844638d32ae3430164253c2959c6ced3df91dfe537bf4a4659a78192",
        ["ggml-cpu-cannonlake.dll"] = "ee77279108cabd969f343d59e1b276cd4865e253fd9a95ff2964a3ffc8deb1e1",
        ["ggml-cpu-cascadelake.dll"] = "5fc36128c3fd4bdd9695a15a6fb107f0ddae8dfdfff5ebeb2c164cb86fab6c44",
        ["ggml-cpu-skylakex.dll"] = "1677c24c9dfc47e78af1a23151c39d7275198bc6195c6d3c6b303ab845527d48",
        ["ggml-cpu-icelake.dll"] = "0c81fb0c1eb667d16704db6769746452204765948e0acccf5a4ac0c24d48de87"
    };

#if SHARED_GPT_SMOKE
    private static string Cache => Path.Combine(AppContext.BaseDirectory, "smoke-settings", "Whisper", "b5907-base-q5_1");
    internal static Task<string> TranscribeForTestAsync(string cacheDirectory, byte[] wav, IProgress<string> progress,
        CancellationToken token) => Transcribe(Path.GetFullPath(cacheDirectory), wav, progress, token, false);
#else
    private static string Cache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SharedGPTChat", "Whisper", "b5907-base-q5_1");
#endif
    private static readonly SemaphoreSlim Gate = new(1);
    private static volatile bool repair;

    // UI hint only. Always verify both files, including on offline runs.
    internal static bool IsCached
    {
        get
        {
            try
            {
                return !repair && Present(Engine) && Present(Model);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }

            static bool Present(Asset asset) => new FileInfo(Path.Combine(Cache, asset.Name)) is
                { Exists: true } file && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length == asset.Size;
        }
    }

    internal static Task<string> TranscribeAsync(byte[] wav, IProgress<string> progress, CancellationToken token,
        bool allowDownload = false) => Transcribe(Cache, wav, progress, token, allowDownload);

    // Keep the original ten-minute allowance on short recordings. Slower CPUs can
    // take several times the audio duration, so scale it for longer messages.
    internal static TimeSpan RecognitionTimeout(int wavBytes) =>
        TimeSpan.FromSeconds(Math.Max(600, 5 * VoiceWave.Duration(wavBytes).TotalSeconds));

    private static Task<string> Transcribe(string cache, byte[] wav, IProgress<string> progress,
        CancellationToken token, bool allowDownload) => Task.Run(async () =>
    {
        await Gate.WaitAsync(token);
        try
        {
            if (!VoiceWave.Valid(wav))
                throw new ChatError(L.Pick("Некорректная запись WAV.", "Invalid WAV recording."));
            if (!Path.IsPathFullyQualified(cache) || cache.StartsWith(@"\\", StringComparison.Ordinal))
                throw new IOException();
            if (!Directory.Exists(cache) && !allowDownload) throw Missing();
            Directory.CreateDirectory(cache);
            RejectLink(cache);
            RejectLink(Path.GetDirectoryName(cache)!);
            foreach (var dll in new[] { "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcomp140.dll" })
                if (!File.Exists(Path.Combine(Environment.SystemDirectory, dll))) throw RuntimeRequired();

            progress.Report(L.Pick("Проверяем файлы Whisper…", "Checking Whisper files…"));
            using var archive = await OpenAsset(cache, Engine, progress, token, allowDownload);
            using var model = await OpenAsset(cache, Model, progress, token, allowDownload);
            if (cache == Cache) repair = false;
            progress.Report(L.Pick("Распознаём речь на этом компьютере…", "Transcribing on this PC…"));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(RecognitionTimeout(wav.Length));
            return await RunAsync(cache, archive, wav, limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new ChatError(L.Pick("Время ожидания Whisper истекло. Попробуйте ещё раз.",
                "Whisper timed out. Please try again."));
        }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException)
        {
            token.ThrowIfCancellationRequested();
            throw new ChatError(L.Pick("Не удалось загрузить Whisper. Проверьте доступ к GitHub и Hugging Face.",
                "Could not download Whisper. Check your connection to GitHub and Hugging Face."));
        }
        catch (Exception ex) when (ex is InvalidDataException or CryptographicException)
        {
            token.ThrowIfCancellationRequested();
            throw new ChatError(L.Pick("Файлы Whisper не прошли проверку. Повторите загрузку.",
                "Whisper files failed verification. Please download them again."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            throw new ChatError(L.Pick("Не удалось открыть файлы Whisper. Проверьте права доступа и свободное место.",
                "Could not open Whisper files. Check folder permissions and available space."));
        }
        finally { Gate.Release(); }
    }, token);

    private static ChatError Missing() => new(L.Pick("Для расшифровки нужно скачать файлы Whisper.",
        "Download the Whisper files to transcribe audio."));
    private static ChatError RuntimeRequired() => new(L.Pick(
        "Для Whisper нужен Microsoft Visual C++ Redistributable v14 (x64). Установите его с сайта Microsoft.",
        "Whisper requires Microsoft Visual C++ Redistributable v14 (x64). Install it from Microsoft."));

    private static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
    }

    // Return the same handle that was hashed. On Windows FileShare.Read prevents replacement during inference.
    private static async Task<FileStream?> Verify(string path, long size, string sha256, CancellationToken token)
    {
        RejectLink(path);
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length == size && Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token)) == sha256)
            {
                stream.Position = 0;
                return stream;
            }
        }
        catch { stream.Dispose(); throw; }
        stream.Dispose();
        return null;
    }

    private static async Task<FileStream> OpenAsset(string cache, Asset asset, IProgress<string> progress,
        CancellationToken token, bool allowDownload)
    {
        var path = Path.Combine(cache, asset.Name);
        if (File.Exists(path) && await Verify(path, asset.Size, asset.Sha256, token) is { } existing) return existing;
        if (cache == Cache) repair = true;
        if (!allowDownload) throw Missing();
        var temp = Path.Combine(cache, Guid.NewGuid().ToString("N") + ".part");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            await Download(asset, output, progress, limit.Token);
            output.Dispose();
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
            return await Verify(path, asset.Size, asset.Sha256, token) ?? throw new InvalidDataException();
        }
        finally
        {
            output.Dispose();
            DeleteTemp(temp);
        }
    }

    // Independent GET client. No chat cookies, session credentials, recording or user-controlled URL.
    private static async Task Download(Asset asset, Stream output, IProgress<string> progress, CancellationToken token)
    {
        var label = asset == Engine ? L.Pick("Загрузка whisper.cpp", "Downloading whisper.cpp")
            : L.Pick("Загрузка модели Whisper", "Downloading the Whisper model");
        progress.Report(label + " · 0%");
        using var http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        var uri = new Uri(asset.Url);
        for (int hop = 0; hop <= 4; hop++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(asset == Engine ? uri.Host is "github.com" or "release-assets.githubusercontent.com"
                    : uri.Host is "huggingface.co" or "cas-bridge.xethub.hf.co" ||
                      uri.Host.EndsWith(".cdn.hf.co", StringComparison.Ordinal)))
                throw new HttpRequestException();
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                uri = new Uri(uri, next);
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
            if (response.Content.Headers.ContentLength is long length && length != asset.Size)
                throw new InvalidDataException();
            using var input = await response.Content.ReadAsStreamAsync(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536];
            long total = 0, percent = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) != 0)
            {
                total += count;
                if (total > asset.Size) throw new InvalidDataException();
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                if (total * 100 / asset.Size > percent)
                {
                    percent = total * 100 / asset.Size;
                    progress.Report($"{label} · {percent}%");
                }
            }
            if (total != asset.Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != asset.Sha256)
                throw new InvalidDataException();
            return;
        }
        throw new HttpRequestException();
    }

    private static async Task<string> RunAsync(string cache, FileStream archive, byte[] wav, CancellationToken token)
    {
        // ggml discovers DLLs in both the current and executable directories. Use one fresh directory for both.
        var dir = Path.Combine(cache, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        RejectLink(dir);
        var locks = new List<FileStream>();
        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var (name, sha256) in Runtime)
            {
                token.ThrowIfCancellationRequested();
                var entry = zip.GetEntry("Release/" + name) ?? throw new InvalidDataException();
                string path = Path.Combine(dir, name);
                using (var source = entry.Open())
                using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await source.CopyToAsync(destination, token);
                locks.Add(await Verify(path, entry.Length, sha256, token) ?? throw new InvalidDataException());
            }
            if (Directory.EnumerateFileSystemEntries(dir).Count() != Runtime.Count) throw new InvalidDataException();
            return await Recognize(dir, wav, token);
        }
        finally
        {
            foreach (var file in locks) file.Dispose();
            foreach (var name in Runtime.Keys) DeleteTemp(Path.Combine(dir, name));
            try { Directory.Delete(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void DeleteTemp(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<string> Recognize(string dir, byte[] wav, CancellationToken token)
    {
        var start = new ProcessStartInfo(Path.Combine(dir, Cli))
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            // b5907 requires an explicit output format when stdin is "-". Send text to stdout only.
            ArgumentList = { "-m", Path.Combine("..", Model.Name), "-l", "auto", "-ng", "-np", "-nt",
                "-otxt", "-of", "-", "-f", "-" }
        };
        // Do not inherit credentials, PATH or GGML_BACKEND_PATH. The WAV travels only over the local stdin pipe.
        start.Environment.Clear();
        start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["PATH"] = Environment.SystemDirectory;
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException();
        using var cancellation = token.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });
        var results = process.StandardOutput.ReadToEndAsync();
        var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            using var input = process.StandardInput;
            await input.BaseStream.WriteAsync(wav, token);
        }
        catch (IOException) { /* Early exit, report the process status below. */ }
        finally { await process.WaitForExitAsync(); }
        await diagnostics;
        var text = (await results).Trim();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode == unchecked((int)0xc0000135)) throw RuntimeRequired();
        if (process.ExitCode != 0)
            throw new ChatError(L.Pick("Whisper не удалось обработать запись.", "Whisper could not process this recording."));
        if (text.Length == 0) throw new ChatError(L.Pick("Речь не распознана.", "No speech was recognized."));
        return text;
    }
}
