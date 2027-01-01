using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SharedChat;

internal static partial class LocalReports
{
    // Neither caller names nor server-provided error messages are log fields.
    internal static string OperationArea(string caller, string? failureCode = null) => failureCode switch
    {
        "task.review-error" => "task-review",
        "task.execute-error" => "task-execute",
        "task.reply-error" => "task-reply",
        _ => caller switch
        {
            "OnLoaded" => "startup",
            "Redeem" or "OnConnect" => "sign-in",
            "Logout" => "sign-out",
            "Home" or "RefreshRooms" => "room-list",
            "RenderRooms" or "RestoreLanguageView" => "room-open",
            "Create" => "room-create",
            "Preview" or "Join" => "room-join",
            "InviteCode" or "Revoke" => "room-invite",
            "OnManageRoom" or "UpdateRoom" => "room-settings",
            "DeleteRoom" => "room-delete",
            "OnVault" or "Vault" => "vault",
            "Read" or "ReadOlder" => "history",
            "Poll" => "poll",
            "Send" or "SendSingle" or "SendDraft" => "send",
            "EditMessage" => "edit",
            "DeleteMessage" => "delete",
            "Attach" or "AttachDroppedFile" => "attachment",
            "Upload" => "upload",
            "Download" or "AppendBubble" => "download",
            "PasteDraft" => "clipboard",
            "OnVoice" or "AddVoicePlayback" => "voice",
            "AttachClassicMenu" or "FindClassicFile" or "ForwardClassic" => "classic",
            "AddComputerHelpButton" => "task-review",
            "TaskStatusAsync" => "task-status",
            "TaskReplyAsync" => "task-reply",
            _ => failureCode == null ? "request" : "app"
        }
    };

    private static bool KnownArea(string area) => area is "app" or "startup" or "sign-in" or "sign-out"
        or "room-list" or "room-open" or "room-create" or "room-join" or "room-invite" or "room-settings"
        or "room-delete" or "vault" or "history" or "poll" or "send" or "edit" or "delete" or "attachment"
        or "upload" or "download" or "clipboard" or "voice" or "classic" or "task-review" or "task-execute"
        or "task-status" or "task-reply" or "update-check" or "update-download" or "request";

    private static bool KnownCategory(string category) => category is "session" or "room" or "denied"
        or "missing" or "conflict" or "limit" or "timeout" or "server" or "http" or "network" or "json"
        or "invalid" or "cancelled" or "io" or "access" or "crypto" or "clipboard" or "chat" or "transient"
        or "unexpected";

    private static string Category(string area, Exception error, int? status) => error switch
    {
        ChatError { Expired: true } => "session",
        ChatError { RoomUnavailable: true } => "room",
        _ when status == 401 => "session",
        _ when status == 403 => "denied",
        _ when status == 404 => "missing",
        _ when status == 409 => "conflict",
        _ when status is 413 or 429 => "limit",
        _ when status is 408 or 504 => "timeout",
        _ when status >= 500 => "server",
        _ when status >= 300 => "http",
        ChatError { Transient: true } => "transient",
        ChatError => "chat",
        TimeoutException or OperationCanceledException { InnerException: TimeoutException } => "timeout",
        OperationCanceledException => "cancelled",
        HttpRequestException => "network",
        JsonException => "json",
        InvalidDataException or FormatException => "invalid",
        IOException => "io",
        UnauthorizedAccessException => "access",
        CryptographicException => "crypto",
        COMException when area == "clipboard" => "clipboard",
        _ => "unexpected"
    };

    // Rolling window shared by foreground actions, retries and the background poll.
    private sealed class OperationWindow
    {
        private readonly Queue<(string Area, string Category, long At)> recent = new();

        internal bool Allow(string area, string category, long now)
        {
            lock (recent)
            {
                while (recent.TryPeek(out var first) && now - first.At >= 60_000) recent.Dequeue();
                if (recent.Count >= 24 || recent.Any(item => item.Area == area && item.Category == category))
                    return false;
                recent.Enqueue((area, category, now));
                return true;
            }
        }
    }

    private static readonly OperationWindow Operations = new();

    internal static void Operation(string operation, Exception error, long elapsedMs) =>
        Operation(operation, error, elapsedMs, null);

    internal static void Operation(string operation, Exception error, long elapsedMs, int? httpStatus) =>
        RecordOperation(operation, error, elapsedMs, httpStatus, Operations);

    private static void RecordOperation(string operation, Exception error, long elapsedMs, int? httpStatus, OperationWindow window)
    {
        try
        {
            if (!KnownArea(operation)) return;
            httpStatus ??= error switch
            {
                ChatError chat => chat.HttpStatus,
                HttpRequestException { StatusCode: { } code } => (int)code,
                _ => null
            };
            if (httpStatus is < 100 or > 599) httpStatus = null;
            string category = Category(operation, error, httpStatus);
            if (!KnownCategory(category) || !window.Allow(operation, category, Environment.TickCount64)) return;
            string http = httpStatus is int status ? " http=" + status.ToString(CultureInfo.InvariantCulture) : "";
            string ms = Math.Clamp(elapsedMs, 0, 86_400_000).ToString(CultureInfo.InvariantCulture);
            Write(false, $"operation.failed area={operation} category={category}{http} elapsedMs={ms}");
        }
        catch (Exception) { } // Reporting must not mask the original exception.
    }

    private static bool ValidOperation(string details)
    {
        if (details.Length > 96) return false;
        var m = Regex.Match(details,
            @"\Aarea=([a-z-]+) category=([a-z]+)(?: http=[1-5][0-9]{2})? elapsedMs=(0|[1-9][0-9]{0,7})\z");
        return m.Success && KnownArea(m.Groups[1].Value) && KnownCategory(m.Groups[2].Value)
            && int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int ms)
            && ms <= 86_400_000;
    }

#if SHARED_GPT_SMOKE
    private static void CheckOperations()
    {
        const string marker = "private-path/secret.txt";
        if (OperationArea(marker) != "request" || OperationArea(marker, marker) != "app" ||
            OperationArea(marker, "task.execute-error") != "task-execute" || OperationArea("Poll") != "poll" ||
            Category("poll", new ChatError(marker, roomUnavailable: true), 403) != "room" ||
            Category("history", new JsonException(marker), 200) != "json" ||
            Category("upload", new HttpRequestException(marker), null) != "network")
            throw new Exception("Operation classification");
        var window = new OperationWindow();
        if (!window.Allow("poll", "network", 0) || window.Allow("poll", "network", 59_999))
            throw new Exception("Poll deduplication");
        for (int i = 0; i < 23; i++)
            if (!window.Allow(i.ToString(CultureInfo.InvariantCulture), "io", 59_999))
                throw new Exception("Operation rate limit too low");
        if (window.Allow("send", "io", 59_999) || !window.Allow("poll", "network", 60_000))
            throw new Exception("Operation rate limit");

        // Earlier smoke checks may already have hit the same categories. Don't share their rate limit.
        var isolated = new OperationWindow();
        RecordOperation(marker, new Exception(marker), 1, null, isolated);
        RecordOperation("poll", new ChatError(marker, httpStatus: 429), 21, null, isolated);
        RecordOperation("poll", new ChatError(marker, httpStatus: 413), 22, null, isolated);
        RecordOperation("update-check", new HttpRequestException(marker, null, System.Net.HttpStatusCode.ServiceUnavailable), -1, null, isolated);
        RecordOperation("update-download", new InvalidDataException(marker), long.MaxValue, 600, isolated);
        string report = Snapshot(true, false);
        if (report.Contains(marker) || !report.Contains("operation.failed area=poll category=limit http=429 elapsedMs=21")
            || report.Contains("area=poll category=limit http=413 elapsedMs=22")
            || !report.Contains("area=update-check category=server http=503 elapsedMs=0")
            || !report.Contains("area=update-download category=invalid elapsedMs=86400000"))
            throw new Exception("Operation redaction or limits");
        const string prefix = "2026-01-01T00:00:00.000Z 1.8.1 operation.failed ";
        const string valid = "area=poll category=limit http=429 elapsedMs=21";
        if (!Valid(prefix + valid, false) || Valid(prefix + valid, true) ||
            new[] { valid + " " + marker, valid + "\n", valid.Replace("poll", "unknown"), valid.Replace("limit", "text"),
                valid.Replace("429", "600"), valid.Replace("429", "099"), valid.Replace("21", "021"),
                valid.Replace("21", "86400001") }.Any(details => Valid(prefix + details, false)))
            throw new Exception("Operation export schema");
    }
#endif
}
