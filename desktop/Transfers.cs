using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace SharedChat;

// This type is local only. Only Name and Size are included in the wire format.
internal sealed record LocalFile
{
    internal string? FullPath { get; }
    internal string Name { get; }
    internal long Size { get; }
    private DateTime LastWriteUtc { get; }
    private readonly byte[]? inMemory;
    internal BitmapSource? Preview { get; }
    internal int PixelWidth { get; }
    internal int PixelHeight { get; }

    internal LocalFile(string path)
    {
        var info = new FileInfo(path);
        FullPath = info.FullName;
        Name = RemoteName(info.Name);
        Size = info.Length;
        LastWriteUtc = info.LastWriteTimeUtc;
        ChatService.CheckSize(Size);
    }

    // The compressed screenshot belongs to its draft. No disk path or persistent stream.
    internal LocalFile(byte[] encoded, BitmapSource preview, int width, int height)
    {
        ChatService.CheckSize(encoded.LongLength);
        inMemory = encoded;
        Size = encoded.LongLength;
        Preview = preview;
        PixelWidth = width;
        PixelHeight = height;
        var title = L.Pick("Снимок", "Screenshot");
        Name = $"{title}-{DateTime.Now:HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png";
    }

    internal static LocalFile Voice(byte[] wav) => new(wav);

    private LocalFile(byte[] wav)
    {
        if (!VoiceWave.Valid(wav))
            throw new ChatError(L.Pick("Некорректная запись голоса.", "Invalid voice recording."));
        ChatService.CheckSize(wav.LongLength);
        inMemory = (byte[])wav.Clone();
        Size = wav.LongLength;
        Name = $"Voice-{DateTime.Now:HHmmss}-{Guid.NewGuid():N}.wav";
    }

    internal static string RemoteName(string name)
    {
        name = Path.GetFileName(name);
        if (name.Length <= 180) return name;
        // Keep the extension visible even when the file name is longer than the service limit.
        string extension = Path.GetExtension(name);
        if (extension.Length > 120) throw new ChatError(L.Pick(
            "У файла слишком длинное расширение. Сократите его и выберите файл заново.",
            "The file extension is too long. Shorten it and select the file again."));
        int cut = 179 - extension.Length;
        if (char.IsHighSurrogate(name[cut - 1])) cut--;
        return name[..cut] + "…" + extension;
    }

    internal Stream Open()
    {
        if (inMemory != null) return new MemoryStream(inMemory, writable: false);
        var input = new FileStream(FullPath!, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (input.Length != Size || File.GetLastWriteTimeUtc(FullPath!) != LastWriteUtc)
                throw new ChatError(L.Pick("После выбора файл изменился. Прикрепите его заново.",
                    "The file has changed since you selected it. Attach it again."));
            return input;
        }
        catch { input.Dispose(); throw; }
    }
}

internal record Outgoing(string RoomId, string? RecipientId, string Text, LocalFile? File, Guid RequestId);
internal readonly record struct TransferStep(long Done, int Attempt = 0, bool Committing = false, long Transferred = 0,
    bool Checking = false);

internal sealed partial class ChatService
{
    private static readonly HttpClient Parts = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None
    })
    {
        Timeout = TimeSpan.FromMinutes(3),
        MaxResponseContentBufferSize = Limit + 65536
    };

    private record UploadStart(string? UploadId, int PartSize, ChatMessage? Message, int ParallelParts = 1);
    private record Acknowledgement(bool Ok);
    private record FileKey(string Name, long Size, string Digest);
    private record OwnReference(string FileId, Guid RequestId);
    private record ForwardResult(ChatMessage? Message, bool MissingReference = false);

    // Per signed-in desktop session. No path, text, file bytes or persistent index.
    private OwnFiles? ownFiles;
    private sealed class OwnFiles(string owner)
    {
        internal string Owner => owner;
        private readonly Dictionary<FileKey, OwnReference> entries = [];

        internal OwnReference? Find(FileKey key)
        {
            lock (entries) return entries.GetValueOrDefault(key);
        }

        internal void Remember(FileKey key, OwnReference value)
        {
            lock (entries)
            {
                if (entries.Count >= 64 && !entries.ContainsKey(key)) entries.Remove(entries.Keys.First());
                entries[key] = value;
            }
        }
    }

    // Validate before the composer clears the draft. A malformed success response
    // may follow a real commit, so never retry with a different request ID here.
    internal static ChatMessage RequireTransferReceipt(ChatMessage? message, Outgoing draft, bool assistant,
        string? owner, string? forwardedId = null)
    {
        if (message == null || string.IsNullOrWhiteSpace(message.Id) || string.IsNullOrWhiteSpace(message.SenderId) ||
            owner != null && message.SenderId != owner || message.Source != (assistant ? "ai" : "chat") ||
            message.RecipientId != draft.RecipientId || message.Text != draft.Text ||
            (draft.File == null ? message.File != null :
                message.File is not { } file || string.IsNullOrWhiteSpace(file.Id) || file.Id == forwardedId ||
                file.Name != draft.File.Name || file.Size != draft.File.Size))
            throw new ChatError(L.Pick("Сервер не подтвердил отправку сообщения. Проверьте чат перед повторной отправкой.",
                "The server did not confirm the message. Check the chat before sending again."));
        return message;
    }

    private async Task<ChatMessage?> ForwardOwnFile(Outgoing draft, string owner, string fileId,
        Action<TransferStep> progress, CancellationToken ct)
    {
        var body = new
        {
            action = "forwardOwnFile", fileId, draft.RoomId, draft.RecipientId, draft.Text, draft.RequestId
        };
        var step = new TransferStep(0, Committing: true);
        progress(step);
        var response = await WithRetry(() => Request<ForwardResult>(body, DeviceToken, ct,
            caller: nameof(Upload)), step, progress, ct);
        // Only a definitive miss authorizes falling back to multipart with the SAME request ID.
        // An ambiguous or lost reply must never trigger a separate publication.
        if (response is { MissingReference: true, Message: null }) return null;
        if (response.MissingReference)
            throw new ChatError(L.Pick("Сервер не подтвердил повторную отправку файла. Проверьте чат.",
                "The server did not confirm the repeated file send. Check the chat."));
        var sent = RequireTransferReceipt(response.Message, draft, false, owner, fileId);
        progress(new(sent.File!.Size, Committing: true));
        return sent;
    }

    internal static void CheckSize(long size)
    {
        if (size is <= 0 or > MaxFileSize)
            throw new ChatError(L.Pick("Выберите непустой файл размером до 4 ГиБ включительно.",
                "Choose a nonempty file up to 4 GiB."));
    }

    internal static int PartLength(long size, long offset) => (int)Math.Min(size - offset, Limit);

    private HttpRequestMessage FileRequest(HttpMethod method, string query = "")
    {
        var req = new HttpRequestMessage(method, ApiOrigin + "/api/files" + query);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DeviceToken);
        return req;
    }

    private async Task<T> PostFile<T>(HttpContent data, CancellationToken ct, string query = "")
    {
        using var request = FileRequest(HttpMethod.Post, query);
        request.Content = data;
        using var response = await Parts.SendAsync(request, ct).ConfigureAwait(false);
        await RequireSuccess(response, true, ct, retryConflict: typeof(T) != typeof(UploadStart)).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false)
            ?? throw new ChatError(L.Pick("Пустой ответ сервера.", "The server returned an empty response."),
                transient: true, httpStatus: (int)response.StatusCode);
    }

    private async Task UploadPart(string uploadId, int part, byte[] buffer, int length, bool assistant, Action<int> sent, CancellationToken ct)
    {
        var data = new PartContent(buffer, length, sent);
        data.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        string query = $"?uploadId={Uri.EscapeDataString(uploadId)}&part={part}" + (assistant ? "&assistant=1" : "");
        var ack = await PostFile<Acknowledgement>(data, ct, query);
        if (!ack.Ok) throw new ChatError(L.Pick("Сервер не подтвердил получение части файла.",
            "The server did not confirm receipt of this file part."), transient: true);
    }

    private async Task<byte[]> GetPart(string id, int part, int length, CancellationToken ct, Action<int>? received = null)
    {
        using var request = FileRequest(HttpMethod.Get, $"?fileId={Uri.EscapeDataString(id)}&part={part}");
        // With headers-only completion, keep the same deadline for the body.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Parts.Timeout);
        var token = deadline.Token;
        using var response = await Parts.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await response.Content.LoadIntoBufferAsync(65536, token).ConfigureAwait(false);
            await RequireSuccess(response, true, token).ConfigureAwait(false);
        }
        if (response.StatusCode != HttpStatusCode.OK ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new ChatError(L.Pick("Сервер вернул неверный формат файла.", "The server returned an invalid file format."),
                httpStatus: (int)response.StatusCode);
        ChatError InvalidLength() => new(L.Pick("Сервер вернул неполную часть файла.",
            "The server returned an incomplete file part."), transient: true, httpStatus: (int)response.StatusCode);
        if (response.Content.Headers.ContentLength is long actual && actual != length) throw InvalidLength();
        var bytes = new byte[length];
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            for (int offset = 0; offset < length;)
            {
                int count = await stream.ReadAsync(bytes.AsMemory(offset, length - offset), token).ConfigureAwait(false);
                if (count == 0) throw InvalidLength();
                offset += count;
                received?.Invoke(offset);
            }
            if (await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0) throw InvalidLength();
        }
        catch (IOException ex) { throw new HttpRequestException("File transfer interrupted.", ex); }
        return bytes;
    }

    private static bool Recoverable(Exception error) => error is HttpRequestException or
        OperationCanceledException or JsonException or ChatError { Transient: true };

    // A server-side write lease can survive a disconnected request for up to 120 seconds.
    // Wait long enough for it to expire on the last retry only when the server confirmed contention.
    internal static TimeSpan RetryDelay(int retry, bool busy) =>
        TimeSpan.FromSeconds(retry switch { 0 => 1, 1 => 5, _ => busy ? 122 : 30 });

    internal static async Task<T> WithRetry<T>(Func<Task<T>> send, TransferStep step, Action<TransferStep> progress,
        CancellationToken ct, string? area = null)
    {
        bool busy = false;
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            long started = Stopwatch.GetTimestamp();
            try { return await send(); }
            catch (Exception ex) when (Recoverable(ex) && attempt < 3 && !ct.IsCancellationRequested)
            {
                busy |= ex is ChatError { HttpStatus: 409, Transient: true };
                if (area != null)
                    LocalReports.Operation(area, ex, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                progress(step with { Attempt = attempt + 1 });
                await Task.Delay(RetryDelay(attempt, busy), ct);
                progress(step);
            }
            catch (ChatError ex) when (ex.Transient)
            {
                throw new ChatError(ex.Message, ex.Expired, httpStatus: ex.HttpStatus);
            }
        }
    }

    private async Task<UploadStart> BeginUpload(object metadata, CancellationToken user)
    {
        // Once start is in flight, a cancelled client still needs its ID to free the server slot.
        // Bound that grace period even if the connection has gone away.
        using var waiting = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var stop = user.Register(() => waiting.CancelAfter(TimeSpan.FromSeconds(10)));
        user.ThrowIfCancellationRequested();
        return await PostFile<UploadStart>(JsonContent.Create(metadata), waiting.Token);
    }

    // Classic sends only to a specific participant selected for this action. The service validates membership.
    public Task<ChatMessage> SendFromClassic(string roomId, string recipientId, string text, LocalFile? file,
        Guid requestId, Action<TransferStep> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(roomId) || string.IsNullOrWhiteSpace(recipientId) ||
            recipientId.Trim() != recipientId || string.Equals(recipientId, "@all", StringComparison.OrdinalIgnoreCase))
            throw new ChatError(L.Pick("Для отправки из Classic выберите конкретного получателя в чате.",
                "To send from Classic, choose one recipient in the chat."));
        if (file == null && string.IsNullOrWhiteSpace(text))
            throw new ChatError(L.Pick("Выберите текст или файл для отправки.", "Select text or a file to send."));
        if (requestId == Guid.Empty)
            throw new ChatError(L.Pick("Создайте новый запрос на отправку.", "Start a new send request."));
        var draft = new Outgoing(roomId, recipientId, text, file, requestId);
        return file == null ? SendSingle(draft, null, true, progress, ct) : UploadCore(draft, true, progress, ct);
    }

    private async Task<ChatMessage> SendSingle(Outgoing draft, FileData? file, bool assistant,
        Action<TransferStep> progress, CancellationToken ct)
    {
        var body = new
        {
            action = assistant ? "assistantSend" : "send",
            draft.RoomId, draft.RecipientId, draft.Text, file, draft.RequestId
        };
        var step = new TransferStep(0, Committing: true);
        progress(step);
        var response = await WithRetry(() => Request<SendResponse>(body, DeviceToken, ct,
            caller: file == null ? nameof(SendSingle) : nameof(Upload)), step, progress, ct);
        var sent = RequireTransferReceipt(response.Message, draft, assistant, ownFiles?.Owner);
        if (file != null) progress(new(file.Data.LongLength, Committing: true));
        return sent;
    }

    public Task<ChatMessage> Upload(Outgoing draft, Action<TransferStep> progress, CancellationToken ct) =>
        UploadCore(draft, false, progress, ct);

    private async Task<ChatMessage> UploadCore(Outgoing draft, bool assistant, Action<TransferStep> progress, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        try { return await UploadFile(draft, assistant, progress, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LocalReports.Operation("upload", ex, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }

    private async Task<ChatMessage> UploadFile(Outgoing draft, bool assistant, Action<TransferStep> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var file = draft.File ?? throw new ArgumentException(L.Pick("Нет файла.", "No file selected."));
        await using var input = file.Open();
        // Keep the original API and format for attachments up to 5 MiB.
        if (file.Size <= Limit)
        {
            var data = new byte[(int)file.Size];
            await input.ReadExactlyAsync(data, ct);
            return await SendSingle(draft, new FileData(file.Name, data), assistant, progress, ct);
        }

        // Hash the same open, write-locked handle we will upload, not the path or its timestamp.
        // Run even cached disk reads off the UI thread, bounded in memory for 4 GiB files.
        var cache = assistant || file.FullPath == null ? null : ownFiles;
        FileKey? key = null;
        if (cache != null)
        {
            progress(new(0, Checking: true));
            var digest = await Task.Run(() => SHA256.HashDataAsync(input, ct).AsTask(), ct);
            ct.ThrowIfCancellationRequested();
            input.Position = 0;
            key = new(file.Name, file.Size, Convert.ToHexString(digest));
            if (cache.Find(key) is { } prior && prior.RequestId != draft.RequestId)
            {
                var sent = await ForwardOwnFile(draft, cache.Owner, prior.FileId, progress, ct);
                if (sent != null) return sent;
            }
            progress(new(0));
        }

        // Retries use the same requestId, part number and bytes. Never serialize the local path.
        object metadata = assistant
            ? new { action = "start", assistant = true, draft.RoomId, draft.RecipientId, draft.Text, draft.RequestId, file.Name, file.Size }
            : new { action = "start", draft.RoomId, draft.RecipientId, draft.Text, draft.RequestId, file.Name, file.Size };
        string scope = assistant ? "?assistant=1" : "";
        var start = await WithRetry(() => BeginUpload(metadata, ct), new(0), progress, ct, "upload");
        if (start.Message != null) return RequireTransferReceipt(start.Message, draft, assistant, ownFiles?.Owner);
        string uploadId = start.UploadId ?? throw new ChatError(L.Pick("Сервер не выдал номер загрузки.",
            "The server did not return an upload ID."));
        bool committing = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (start.PartSize != Limit) throw new ChatError(L.Pick("Сервер запросил неподдерживаемый размер части файла.",
                "The server requested an unsupported file part size."));
            await UploadWindow(input, file.Size, uploadId, start.ParallelParts, assistant, progress, ct);

            ct.ThrowIfCancellationRequested();
            var step = new TransferStep(file.Size, Committing: true);
            progress(step);
            ct.ThrowIfCancellationRequested();
            committing = true;
            var result = await WithRetry(() => PostFile<SendResponse>(JsonContent.Create(new { action = "complete", uploadId }), ct, scope), step, progress, ct, "upload");
            // A replay at "start" proves name and length only. Cache only after this stream's parts were acknowledged.
            var sent = RequireTransferReceipt(result.Message, draft, assistant, cache?.Owner ?? ownFiles?.Owner);
            if (cache != null && key != null)
                cache.Remember(key, new(sent.File!.Id, draft.RequestId));
            return sent;
        }
        catch
        {
            // A lost completion response may already have published the message. Retry by requestId instead.
            if (!committing || ct.IsCancellationRequested)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await WithRetry(() => PostFile<Acknowledgement>(JsonContent.Create(new { action = "abort", uploadId }), cleanup.Token, scope),
                        new(0), _ => { }, cleanup.Token);
                }
                catch (Exception ex) when (Recoverable(ex) || ex is ChatError) { }
            }
            throw;
        }
    }

    public async Task<string> SaveAttachment(Attachment file, string destination, Action<TransferStep> progress, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        try { return await SaveAttachmentCore(file, destination, progress, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LocalReports.Operation("download", ex, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }

    private async Task<string> SaveAttachmentCore(Attachment file, string destination, Action<TransferStep> progress, CancellationToken ct)
    {
        CheckSize(file.Size);
        var target = new FileInfo(destination);
        bool replacing = target.Exists;
        var modified = replacing ? target.LastWriteTimeUtc : default;
        long originalSize = replacing ? target.Length : 0L;
        var temp = Path.Combine(target.DirectoryName!, $".shared-chat-{Guid.NewGuid():N}.partial");
        bool ownsTemp = false;
        try
        {
            string digest;
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                ownsTemp = true;
                if (file.Size <= Limit)
                {
                    var data = await WithRetry(() => Download(file.Id, ct), new(0), progress, ct);
                    var bytes = RequireLegacyFile(file, data);
                    await output.WriteAsync(bytes, ct);
                    progress(new(file.Size));
                }
                else await DownloadWindow(file, output, progress, ct);
                await output.FlushAsync(ct);
                if (output.Length != file.Size) throw new ChatError(L.Pick("Файл сохранён не полностью.",
                    "The file was only partially saved."));
                // Fingerprint the actual completed file before the atomic rename, while still exclusive.
                output.Position = 0;
                digest = Convert.ToHexString(await SHA256.HashDataAsync(output, ct));
            }

            ct.ThrowIfCancellationRequested();
            // The marker follows the completed file on NTFS. Other file systems may not have alternate streams.
            try { File.WriteAllText(temp + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { }
            target.Refresh();
            if (replacing && (!target.Exists || target.LastWriteTimeUtc != modified || target.Length != originalSize))
                throw new ChatError(L.Pick("Файл назначения изменился во время скачивания. Выберите другое имя.",
                    "The destination file changed during the download. Choose another name."));
            ct.ThrowIfCancellationRequested();
            // Same-directory rename: never truncate the destination on cancellation or a failed download.
            File.Move(temp, target.FullName, overwrite: replacing);
            ownsTemp = false;
            return digest;
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    internal static byte[] RequireLegacyFile(Attachment expected, FileData? received)
    {
        if (received?.Data == null || received.Name != expected.Name || received.Data.LongLength != expected.Size)
            throw new ChatError(L.Pick("Имя или размер файла не совпадает. Повторите скачивание.",
                "The file name or size does not match. Download it again."));
        return received.Data;
    }
}
