using System.Globalization;

namespace SharedChat;

internal record RoomPermissions(bool Post, bool Direct, bool Files, bool Ai, bool Invite)
{
    public Dictionary<string, bool> Values() => new()
    {
        ["post"] = Post, ["direct"] = Direct, ["files"] = Files, ["ai"] = Ai, ["invite"] = Invite
    };

    public void RequireSend(bool direct, bool hasFile, string text)
    {
        var first = text.AsSpan().TrimStart();
        bool task = ComputerHelp.HasMarker(text) || first.StartsWith("[SharedGPT:Codex]", StringComparison.OrdinalIgnoreCase) ||
                    first.StartsWith("[SharedGPT:Classic]", StringComparison.OrdinalIgnoreCase);
        if (task && !direct)
            throw new ChatError(L.Pick("Для задания ИИ выберите одного получателя.", "Choose one recipient for an AI task."));
        if (direct ? !Direct : !Post)
            throw new ChatError(direct
                ? L.Pick("Владелец запретил личные сообщения.", "The owner disabled private messages.")
                : L.Pick("Владелец запретил сообщения для всех.", "The owner disabled posting to everyone."));
        if (hasFile && !Files)
            throw new ChatError(L.Pick("Владелец запретил отправку файлов.", "The owner disabled file sharing."));
        if (task && !Ai)
            throw new ChatError(L.Pick("Владелец запретил задания для ИИ.", "The owner disabled AI tasks."));
    }
}

internal record RoomOverride(string UserId, Dictionary<string, bool> Permissions);
internal record RoomSettings(string Name, string Theme, string[] Emojis, long Version, RoomPermissions Permissions,
    RoomPermissions? Defaults = null, RoomOverride[]? Overrides = null);

// Edit a detached copy. Cancel must never change the rights used by the composer.
internal sealed class RoomEdit
{
    private readonly RoomSettings original;
    private readonly Dictionary<string, Dictionary<string, bool>> overrides;
    public Dictionary<string, bool> Defaults { get; }

    public RoomEdit(RoomSettings settings)
    {
        original = settings;
        Defaults = settings.Defaults!.Values();
        overrides = settings.Overrides!.ToDictionary(o => o.UserId, o => new Dictionary<string, bool>(o.Permissions));
    }

    public bool? Get(string id, string key) =>
        overrides.TryGetValue(id, out var rules) && rules.TryGetValue(key, out bool value) ? value : null;

    public void Set(string id, string key, bool? value)
    {
        if (value is bool allowed)
        {
            if (!overrides.TryGetValue(id, out var rules)) overrides[id] = rules = new();
            rules[key] = allowed;
        }
        else if (overrides.TryGetValue(id, out var existing))
        {
            existing.Remove(key);
            if (existing.Count == 0) overrides.Remove(id);
        }
    }

    // Keep ZWJ sequences, flags and skin tone modifiers intact. The server validates Unicode emoji.
    public static string[] ParseEmojis(string value)
    {
        var result = new List<string>();
        var graphemes = StringInfo.GetTextElementEnumerator(value);
        while (graphemes.MoveNext())
        {
            string item = graphemes.GetTextElement();
            if (string.IsNullOrWhiteSpace(item) || result.Contains(item)) continue;
            if (result.Count == 24)
                throw new ChatError(L.Pick("Можно добавить до 24 разных эмодзи.", "Add up to 24 different emoji."));
            result.Add(item);
        }
        return result.ToArray();
    }

    public Dictionary<string, object>? Changes(string roomId, string name, string theme, string emojiText)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 64)
            throw new ChatError(L.Pick("Введите название чата от 1 до 64 символов.", "Enter a chat name of 1 to 64 characters."));
        var emojis = ParseEmojis(emojiText);
        var patch = new Dictionary<string, object>();
        if (name != original.Name) patch["name"] = name;
        if (theme != original.Theme) patch["theme"] = theme;
        if (!emojis.SequenceEqual(original.Emojis)) patch["emojis"] = emojis;
        if (original.Defaults!.Values().Any(p => Defaults[p.Key] != p.Value)) patch["defaults"] = Defaults;
        var before = original.Overrides!;
        if (before.Length != overrides.Count || before.Any(o =>
            !overrides.TryGetValue(o.UserId, out var rules) || rules.Count != o.Permissions.Count ||
            o.Permissions.Any(p => !rules.TryGetValue(p.Key, out bool value) || value != p.Value)))
            patch["overrides"] = overrides.Select(p => new RoomOverride(p.Key, p.Value)).ToArray();
        if (patch.Count == 0) return null;
        patch["action"] = "updateRoom";
        patch["roomId"] = roomId;
        patch["version"] = original.Version;
        return patch;
    }
}

internal sealed partial class ChatService
{
    private record SettingsResult(RoomSettings Settings);
    private record DeletionResult(bool Ok);

    public async Task<RoomSettings> UpdateRoom(Dictionary<string, object> changes) =>
        (await Request<SettingsResult>(changes, DeviceToken)).Settings;

    public async Task DeleteRoom(string roomId, long version, string confirmName)
    {
        var result = await Request<DeletionResult>(new { action = "deleteRoom", roomId, version, confirmName }, DeviceToken);
        if (!result.Ok) throw new ChatError(L.Pick("Сервер не подтвердил удаление.", "The server did not confirm deletion."));
    }
}

#if SHARED_GPT_SMOKE
internal static class RoomChecks
{
    internal static void Run()
    {
        static void Denied(Action operation)
        {
            try { operation(); }
            catch (ChatError) { return; }
            throw new Exception("Room action should have been rejected.");
        }

        var defaults = new RoomPermissions(false, true, true, false, false);
        defaults.RequireSend(true, true, "private");
        Denied(() => defaults.RequireSend(false, false, "group"));
        Denied(() => defaults.RequireSend(true, false, "  [sharedGPT:codeX] task"));
        Denied(() => (defaults with { Direct = false }).RequireSend(true, false, "private"));
        Denied(() => (defaults with { Files = false }).RequireSend(true, true, "file"));
        var enabled = defaults with { Ai = true, Post = true };
        enabled.RequireSend(true, true, "[SharedGPT:Classic] task");
        Denied(() => enabled.RequireSend(false, false, "[SharedGPT:Classic] task"));

        var emoji = RoomEdit.ParseEmojis("👩🏽‍💻 🇦🇷❤️ 👩🏽‍💻");
        if (!emoji.SequenceEqual(new[] { "👩🏽‍💻", "🇦🇷", "❤️" })) throw new Exception("Broken emoji sequence.");
        Denied(() => RoomEdit.ParseEmojis(string.Concat(Enumerable.Range(0x1F600, 25).Select(char.ConvertFromUtf32))));

        var original = new RoomSettings("Team", "ocean", emoji, 31, enabled, defaults,
            [new("a", new() { ["direct"] = false }), new("b", new() { ["files"] = true })]);
        var edit = new RoomEdit(original);
        string text = string.Join(" ", emoji);
        Denied(() => edit.Changes("r", "  ", "ocean", text));
        if (edit.Changes("r", "Team", "ocean", text) != null || edit.Get("b", "direct") != null)
            throw new Exception("Unchanged editor should be clean and retain inheritance.");
        edit.Set("a", "direct", null);
        edit.Set("b", "invite", false);
        edit.Defaults["invite"] = true;
        var patch = edit.Changes("r", " Team ", "sunset", "")!;
        var json = System.Text.Json.JsonSerializer.SerializeToElement(patch, System.Text.Json.JsonSerializerOptions.Web);
        var list = json.GetProperty("overrides");
        if (json.GetProperty("action").GetString() != "updateRoom" || json.GetProperty("version").GetInt64() != 31 ||
            json.GetProperty("roomId").GetString() != "r" || json.GetProperty("theme").GetString() != "sunset" ||
            json.GetProperty("emojis").GetArrayLength() != 0 || !json.GetProperty("defaults").GetProperty("invite").GetBoolean() ||
            json.TryGetProperty("name", out _) || list.GetArrayLength() != 1 || list[0].GetProperty("userId").GetString() != "b" ||
            list[0].GetProperty("permissions").GetProperty("invite").GetBoolean() ||
            !list[0].GetProperty("permissions").GetProperty("files").GetBoolean() ||
            original.Overrides![1].Permissions.ContainsKey("invite") || original.Defaults!.Invite)
            throw new Exception("Room patch damaged original rights, omitted fields or member overrides.");
        Console.WriteLine("OK room permissions, Unicode emoji, versioned updates and member exceptions");
    }
}
#endif
