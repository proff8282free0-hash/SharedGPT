using System.IO;
using System.Text.RegularExpressions;

namespace SharedChat;

internal sealed partial class ChatService
{
    private const int ClassicPageLimit = 64;

    private static void CheckClassicName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 180 || name != name.Trim() ||
            name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Any(c => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9]) *(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ChatError(L.Pick("Укажите только имя файла с расширением, без пути.",
                "Enter the file name and extension without a folder path."));
    }

    internal async Task<Attachment> ClassicFile(string? name, CancellationToken ct) =>
        (await FindClassicFile(name, ct)).File;

    private async Task<(Room Vault, Attachment File)> FindClassicFile(string? name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (name != null) CheckClassicName(name);
        // Home only lists rooms. Vault() creates one, so it must never be used for a lookup.
        var home = await Request<Home>(new { action = "home" }, DeviceToken, ct);
        var vaults = home.Rooms.Where(room => room.IsVault).ToArray();
        if (vaults.Length == 0)
            throw new ChatError(L.Pick("Откройте «Файлы для ИИ» и добавьте файл в личную папку.",
                "Open AI Files and add a file to your private folder."));
        if (vaults.Length != 1 || vaults[0].OwnerId != home.Me.Id || string.IsNullOrWhiteSpace(vaults[0].Id))
            throw new ChatError(L.Pick("Не удалось подтвердить владельца личной папки.",
                "Could not verify the owner of the private folder."));

        var vault = vaults[0];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? before = null, newest = null;
        Attachment? found = null;
        for (int page = 0; ; page++)
        {
            ct.ThrowIfCancellationRequested();
            if (page >= ClassicPageLimit)
                throw new ChatError(L.Pick("В личной папке слишком много сообщений для проверки. Выберите файл вручную.",
                    "Your private folder has too many messages to check. Select the file manually."));
            var history = await Read(vault.Id, before, ct);
            if (history.Members.Length != 1 || history.Members[0].Id != home.Me.Id ||
                (history.Messages.Length == 0 && (history.More || before != null)))
                throw new ChatError(L.Pick("Не удалось проверить содержимое личной папки.",
                    "Could not verify the contents of your private folder."));
            newest ??= history.Messages.LastOrDefault()?.Id;
            foreach (var item in history.Messages)
            {
                if (item.SenderId != home.Me.Id || item.RecipientId != null ||
                    string.IsNullOrWhiteSpace(item.Id) || !seen.Add(item.Id))
                    throw new ChatError(L.Pick("Не удалось проверить историю личной папки.",
                        "Could not verify the history of your private folder."));
                if (item.File is not { } file) continue;
                if (name != null && !string.Equals(name, file.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null)
                    throw new ChatError(name == null
                        ? L.Pick("В «Файлы для ИИ» несколько файлов. Укажите точное имя с расширением.",
                            "AI Files contains several files. Specify the exact file name and extension.")
                        : L.Pick("В «Файлы для ИИ» несколько файлов с таким именем. Укажите уникальное имя.",
                            "Several files in AI Files share this name. Choose a file with a unique name."));
                found = file;
            }
            if (!history.More) break;
            // The server returns each page oldest first, and excludes the cursor itself.
            before = history.Messages[0].Id;
        }

        if (found == null)
            throw new ChatError(name == null
                ? L.Pick("Добавьте файл в «Файлы для ИИ».", "Add a file to AI Files.")
                : L.Pick("Файл с таким именем не найден в «Файлы для ИИ». Проверьте имя и расширение.",
                    "No file with this name was found in AI Files. Check the name and extension."));
        CheckClassicName(found.Name);
        CheckSize(found.Size);
        if (string.IsNullOrWhiteSpace(found.Id))
            throw new ChatError(L.Pick("Не удалось распознать вложение.", "Could not identify the attachment."));
        // New uploads land at the head and would not be covered by older cursors.
        if (before != null && (await Read(vault.Id, ct: ct)).Messages.LastOrDefault()?.Id != newest)
            throw new ChatError(L.Pick("Пока шла проверка, личная папка изменилась. Повторите команду.",
                "Your private folder changed during the check. Repeat the command."));
        ct.ThrowIfCancellationRequested();
        return (vault, found);
    }

    internal async Task<ChatMessage> ForwardClassic(string roomId, string recipientId, Attachment file,
        Guid requestId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(roomId) || string.IsNullOrWhiteSpace(recipientId) ||
            roomId.Any(char.IsWhiteSpace) || recipientId.Any(char.IsWhiteSpace) ||
            string.Equals(recipientId, "@all", StringComparison.OrdinalIgnoreCase))
            throw new ChatError(L.Pick("Выберите конкретного получателя в чате.", "Choose one recipient in the chat."));
        if (requestId == Guid.Empty)
            throw new ChatError(L.Pick("Создайте новый запрос на отправку.", "Start a new send request."));
        if (file == null || string.IsNullOrWhiteSpace(file.Id) || string.IsNullOrWhiteSpace(file.Name))
            throw new ChatError(L.Pick("Выберите вложение из «Файлы для ИИ».", "Choose an attachment from AI Files."));

        // Do not accept an accessible attachment from a different conversation, even with the same name.
        var (vault, current) = await FindClassicFile(file.Name, ct);
        if (file != current) throw new ChatError(L.Pick("Выбранный файл не совпадает с файлом в личной папке.",
            "The selected file does not match the one in your private folder."));
        if (recipientId == vault.OwnerId || roomId == vault.Id)
            throw new ChatError(L.Pick("Выберите другого участника общего чата.", "Choose another member of the shared chat."));

        var body = new { action = "assistantSend", roomId, recipientId, text = "", fileId = file.Id, requestId };
        var response = await WithRetry(() => Request<SendResponse>(body, DeviceToken, ct),
            new TransferStep(0, Committing: true), _ => { }, ct);
        var sent = response.Message;
        if (sent == null || string.IsNullOrWhiteSpace(sent.Id) || sent.Source != "ai" ||
            sent.SenderId != vault.OwnerId || sent.RecipientId != recipientId || sent.Text != "" ||
            sent.File is not { } copy || string.IsNullOrWhiteSpace(copy.Id) || copy.Id == file.Id ||
            copy.Size != file.Size || copy.Name != file.Name)
            throw new ChatError(L.Pick("Сервер не подтвердил адресную пересылку. Проверьте чат перед новой отправкой.",
                "The server did not confirm delivery to the selected recipient. Check the chat before sending again."));
        return sent;
    }
}
