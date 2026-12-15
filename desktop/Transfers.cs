using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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
internal readonly record struct TransferStep(long Done, int Attempt = 0, bool Committing = false);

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

    private record UploadStart(string? UploadId, int PartSize, ChatMessage? Message);
    private record Acknowledgement(bool Ok);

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
            ?? throw new ChatError(L.Pick("Пустой ответ сервера.", "The server returned an empty response."), transient: true);
    }

    private async Task UploadPart(string uploadId, int part, byte[] buffer, int length, bool assistant, CancellationToken ct)
    {
        var data = new ByteArrayContent(buffer, 0, length);
        data.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        string query = $"?uploadId={Uri.EscapeDataString(uploadId)}&part={part}" + (assistant ? "&assistant=1" : "");
        var ack = await PostFile<Acknowledgement>(data, ct, query);
        if (!ack.Ok) throw new ChatError(L.Pick("Сервер не подтвердил получение части файла.",
            "The server did not confirm receipt of this file part."), transient: true);
    }

    private async Task<byte[]> GetPart(string id, int part, int length, CancellationToken ct)
    {
        using var request = FileRequest(HttpMethod.Get, $"?fileId={Uri.EscapeDataString(id)}&part={part}");
        using var response = await Parts.SendAsync(request, ct).ConfigureAwait(false);
        await RequireSuccess(response, true, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new ChatError(L.Pick("Сервер вернул неверный формат файла.", "The server returned an invalid file format."));
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length != length)
            throw new ChatError(L.Pick("Сервер вернул неполную часть файла.",
                "The server returned an incomplete file part."), transient: true);
        return bytes;
    }

    private static bool Recoverable(Exception error) => error is HttpRequestException or
        OperationCanceledException or JsonException or ChatError { Transient: true };

    internal static async Task<T> WithRetry<T>(Func<Task<T>> send, TransferStep step, Action<TransferStep> progress, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { return await send(); }
            catch (Exception ex) when (Recoverable(ex) && attempt < 3 && !ct.IsCancellationRequested)
            {
                progress(step with { Attempt = attempt + 1 });
                await Task.Delay(600 << attempt, ct);
                progress(step);
            }
            catch (ChatError ex) when (ex.Transient)
            {
                throw new ChatError(ex.Message, ex.Expired);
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
        var response = await WithRetry(() => Request<SendResponse>(body, DeviceToken, ct), step, progress, ct);
        if (file != null) progress(new(file.Data.LongLength));
        return response.Message;
    }

    public Task<ChatMessage> Upload(Outgoing draft, Action<TransferStep> progress, CancellationToken ct) =>
        UploadCore(draft, false, progress, ct);

    private async Task<ChatMessage> UploadCore(Outgoing draft, bool assistant, Action<TransferStep> progress, CancellationToken ct)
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

        // Retries use the same requestId, part number and bytes. Never serialize the local path.
        object metadata = assistant
            ? new { action = "start", assistant = true, draft.RoomId, draft.RecipientId, draft.Text, draft.RequestId, file.Name, file.Size }
            : new { action = "start", draft.RoomId, draft.RecipientId, draft.Text, draft.RequestId, file.Name, file.Size };
        string scope = assistant ? "?assistant=1" : "";
        var start = await WithRetry(() => BeginUpload(metadata, ct), new(0), progress, ct);
        if (start.Message != null) return start.Message;
        string uploadId = start.UploadId ?? throw new ChatError(L.Pick("Сервер не выдал номер загрузки.",
            "The server did not return an upload ID."));
        bool committing = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (start.PartSize != Limit) throw new ChatError(L.Pick("Сервер запросил неподдерживаемый размер части файла.",
                "The server requested an unsupported file part size."));
            byte[] buffer = new byte[Limit];
            int part = 1;
            for (long offset = 0; offset < file.Size; part++)
            {
                int length = PartLength(file.Size, offset);
                await input.ReadExactlyAsync(buffer.AsMemory(0, length), ct);
                await WithRetry(async () =>
                {
                    await UploadPart(uploadId, part, buffer, length, assistant, ct);
                    return true;
                }, new(offset), progress, ct);
                offset += length;
                progress(new(offset));
            }

            ct.ThrowIfCancellationRequested();
            var step = new TransferStep(file.Size, Committing: true);
            progress(step);
            ct.ThrowIfCancellationRequested();
            committing = true;
            var result = await WithRetry(() => PostFile<SendResponse>(JsonContent.Create(new { action = "complete", uploadId }), ct, scope), step, progress, ct);
            return result.Message;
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

    public async Task SaveAttachment(Attachment file, string destination, Action<TransferStep> progress, CancellationToken ct)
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
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                ownsTemp = true;
                int part = 1;
                for (long offset = 0; offset < file.Size; part++)
                {
                    int length = PartLength(file.Size, offset);
                    var bytes = await WithRetry(() => file.Size <= Limit
                        ? GetLegacyFile(file.Id, ct) : GetPart(file.Id, part, length, ct),
                        new(offset), progress, ct);
                    if (bytes.Length != length) throw new ChatError(L.Pick("Размер файла не совпадает. Повторите загрузку.",
                        "The file size does not match. Download it again."));
                    await output.WriteAsync(bytes, ct);
                    offset += length;
                    progress(new(offset));
                }
                await output.FlushAsync(ct);
                if (output.Length != file.Size) throw new ChatError(L.Pick("Файл сохранён не полностью.",
                    "The file was only partially saved."));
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
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    private async Task<byte[]> GetLegacyFile(string id, CancellationToken ct) => (await Download(id, ct)).Data;
}
