using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SharedChat;

internal record Person(string Id, string Name);
internal record Room(string Id, string Name, string OwnerId, bool IsVault = false);
internal record Invitation(string Code, long ExpiresAt);
internal record Home(Person Me, Room[] Rooms, bool CanForwardOwnFile = false);
internal record Attachment(string Id, string Name, long Size);
internal record FileData(string Name, byte[] Data);
internal record ChatMessage(string Id, string SenderId, string? RecipientId, string Text, long CreatedAt, Attachment? File, string Source,
    int Revision = 0, long? EditedAt = null, string? TaskReplyTo = null);
internal record History(Person[] Members, ChatMessage[] Messages, bool More, RoomSettings? Settings = null,
    long ChangesVersion = 0, Dictionary<string, string>? TaskStates = null);
internal record SendRequest(string RoomId, string? RecipientId, string Text, FileData? File, Guid RequestId)
{
    public string Action => "send";
}
internal sealed class ChatError(string message, bool expired = false, bool transient = false, bool roomUnavailable = false,
    int? httpStatus = null) : Exception(message)
{
    public bool Expired => expired;
    public bool Transient => transient;
    public bool RoomUnavailable => roomUnavailable;
    internal int? HttpStatus => httpStatus;
}

/// <summary>Браузер остаётся единственным клиентом, видящим пароль или cookie ChatGPT.</summary>
internal sealed partial class ChatService(string token)
{
    public const string Origin = "https://obshchiy-chat-gpt.gleamingorbit12.chatgpt.site";
    private const string ApiOrigin = Origin;
    private string DeviceToken => token;
    public const int Limit = 5 * 1024 * 1024;
    public const long MaxFileSize = 4L * 1024 * 1024 * 1024;

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(45),
        MaxResponseContentBufferSize = 12 * 1024 * 1024
    };

    private record ErrorResponse(string? Error);
    private record Session(string Token);
    private record RoomResponse(Room Room);
    private record SendResponse(ChatMessage Message);

    private static async Task<T> Request<T>(object body, string? session, CancellationToken ct = default,
        bool messageAction = false, [CallerMemberName] string caller = "")
    {
        long start = Stopwatch.GetTimestamp();
        int? status = null;
        try
        {
            var endpoint = messageAction ? "/api/messages" : "/api/chat";
            using var request = new HttpRequestMessage(HttpMethod.Post, ApiOrigin + endpoint) { Content = JsonContent.Create(body) };
            if (session != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session);
            using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
            status = (int)response.StatusCode;
            await RequireSuccess(response, session != null, ct).ConfigureAwait(false);
            return await response.Content.ReadFromJsonAsync<T>(ct) ??
                throw new ChatError(L.Pick("Пустой ответ сервера.", "The server returned an empty response."), httpStatus: status);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LocalReports.Operation(LocalReports.OperationArea(caller), ex, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, status);
            throw;
        }
    }

    private static async Task RequireSuccess(HttpResponseMessage response, bool authenticated, CancellationToken ct, bool retryConflict = false)
    {
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized && authenticated)
                throw new ChatError(L.Pick("Сеанс завершён. Войдите заново.", "Your session has expired. Sign in again."), true,
                    httpStatus: (int)response.StatusCode);
            string? detail = null;
            try { detail = (await response.Content.ReadFromJsonAsync<ErrorResponse>(ct))?.Error; }
            catch (JsonException) { }
            // A quota response contains the action the user can take. Never replace it with an offline warning.
            throw new ChatError(detail == null
                ? L.Pick("Сервис недоступен. Попробуйте позже.", "The service is unavailable. Try again later.")
                : L.Service(detail),
                transient: (int)response.StatusCode is 408 or >= 500 ||
                    (retryConflict && response.StatusCode == HttpStatusCode.Conflict &&
                        detail == "Загрузка уже обрабатывается. Повторите попытку."),
                roomUnavailable: response.StatusCode == HttpStatusCode.Forbidden && detail == "Нет доступа к этому чату.",
                httpStatus: (int)response.StatusCode);
        }
    }

    public static async Task<string> Redeem(string code) =>
        (await Request<Session>(new { action = "redeem", code }, null)).Token;

    public async Task<Home> Home()
    {
        var home = await Request<Home>(new { action = "home" }, token);
        if (!home.CanForwardOwnFile) ownFiles = null;
        else if (ownFiles?.Owner != home.Me.Id) ownFiles = new OwnFiles(home.Me.Id);
        return home;
    }

    public Task Logout()
    {
        ownFiles = null;
        return Request<object>(new { action = "logout" }, token);
    }
    public async Task<Room> Create(string name) =>
        (await Request<RoomResponse>(new { action = "create", name }, token)).Room;
    public async Task<Room> Vault() =>
        (await Request<RoomResponse>(new { action = "vault" }, token)).Room;
    public async Task<Invitation> InviteCode(string roomId)
    {
        var result = await Request<Invitation>(new { action = "inviteCode", roomId }, token);
        return result with { Code = FormatCode(result.Code) };
    }
    public Task Revoke(string roomId) => Request<object>(new { action = "revoke", roomId }, token);
    public async Task<Room> Preview(string ticket) =>
        (await Request<RoomResponse>(new { action = "preview", token = ticket }, token)).Room;
    public async Task<Room> Join(string ticket) =>
        (await Request<RoomResponse>(new { action = "join", token = ticket }, token)).Room;
    public Task<History> Read(string roomId, string? before = null, CancellationToken ct = default, bool polling = false) =>
        Request<History>(before is null ? new { action = "history", roomId } : (object)new { action = "history", roomId, before },
            token, ct, caller: polling ? "Poll" : nameof(Read));
    public async Task<ChatMessage> Send(SendRequest request, CancellationToken ct = default) =>
        (await Request<SendResponse>(request, token, ct)).Message;
    public Task<FileData> Download(string fileId, CancellationToken ct = default) =>
        Request<FileData>(new { action = "download", fileId }, token, ct);

    public static string Compact(string text) =>
        string.Concat(text.Where(c => c != '-' && !char.IsWhiteSpace(c))).ToUpperInvariant();

    public static string FormatCode(string text)
    {
        var code = Compact(text);
        if (code.Length == 10)
            throw new ChatError(L.Pick(
                "Код входа в аккаунт подходит только для авторизации. Попросите у владельца код чата из 16 символов.",
                "This code is for signing in. Ask the chat owner for a 16-character invitation code."));
        if (!Regex.IsMatch(code, @"^[A-HJ-NP-Z2-9]{16}$"))
            throw new ChatError(L.Pick(
                "Проверьте код чата. В нём 16 латинских букв и цифр. Можно вставить старую ссылку.",
                "Check the invitation code. It contains 16 letters and digits. You can also paste an older invitation link."));
        return $"{code[..4]}-{code[4..8]}-{code[8..12]}-{code[12..]}";
    }

    public static string Ticket(string text)
    {
        if (Uri.TryCreate(text.Trim(), UriKind.Absolute, out var link) &&
            link.GetLeftPart(UriPartial.Authority) == Origin && link.AbsolutePath == "/" &&
            string.IsNullOrEmpty(link.Fragment) && Regex.IsMatch(link.Query, @"^\?join=[a-f0-9]{64}$"))
            return link.Query["?join=".Length..];
        return FormatCode(text);
    }
}

internal static class SessionStorage
{
    private static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharedGPTChat");
    private static string SessionPath => Path.Combine(DirectoryPath, "session.dat");

    public static void Forget()
    {
        try { File.Delete(SessionPath); }
        catch (DirectoryNotFoundException) { }
    }
    public static void Save(string token)
    {
        Directory.CreateDirectory(DirectoryPath);
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(SessionPath, bytes);
    }
    public static string? Read()
    {
        if (!File.Exists(SessionPath)) return null;
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(SessionPath), null, DataProtectionScope.CurrentUser));
    }
}
