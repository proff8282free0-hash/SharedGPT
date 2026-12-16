using System.Text.RegularExpressions;

namespace SharedChat;

internal enum CommandKind { ThisFile, NamedFile, Message, LastAnswer, NextAnswer, NextAnswerFile, Task }

/// <summary>Recognize a whole user turn. Never search an answer or infer a missing destination.</summary>
internal sealed record ClassicCommand(CommandKind Kind, string Recipient, string Payload, string? Model = null)
{
    private static readonly string[] TaskModels = ["Codex", "Classic"];
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking;
    private static readonly Regex Verb = new(@"\A(?:отправь|перешли|(?<english>send|forward)) +", Options);
    private static readonly Regex Word = new(@"\A\p{L}[\p{L}\p{M}]*(?:['’-]\p{L}[\p{L}\p{M}]*)*\z", Options);
    private static readonly Regex Handle = new(@"\A@[\p{L}\p{M}0-9._-]+\z", Options);
    private static readonly Regex Named = new(@" +файл +", Options);
    private static readonly Regex NamedEnglish = new(@" +file +", Options);
    private static readonly Regex Compound = new(
        @"\b(?:отправь(?:те)?|перешли(?:те)?|пошли(?:те)?|передай(?:те)?|разошли(?:те)?|пришли(?:те)?|скинь(?:те)?|если|иначе|затем|заодно|send|forward|resend|if|unless|otherwise|then)\b",
        Options);
    private static readonly Regex OtherTarget = new(
        @"(?:\b(?:и|а|или|либо|также|ещ[её]|and|or|but|also|to) +|[,;] *)@?[\p{L}\p{M}\d._'’-]+(?: +[\p{L}\p{M}'’-]+){0,2} *:", Options);
    private static readonly Regex AnotherTask = new(@"\b(?:задание +(?:Codex|Classic)|a +(?:Codex|Classic) +task) *:", Options);
    private static readonly Regex LocalPath = new(@"(?:^|[\s""'«])(?:[a-z]:|\.{1,2}|~)?[\\/]\S", Options);
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "всем", "всех", "все", "всё", "каждому", "обоим", "обеим", "никому", "группе", "участникам", "чату",
        "all", "everyone", "here", "channel", "members", "мне", "себе", "нам", "им", "ему", "ей", "тебе",
        "и", "или", "либо", "да", "а", "но", "тоже", "также", "ещё", "еще", "потом", "затем", "пожалуйста",
        "не", "ни", "когда", "если", "тогда", "пока", "после", "сначала", "только", "вместо", "кроме", "сразу",
        "в", "на", "для", "из", "от", "по", "до", "к", "с", "при", "без", "как", "бы", "же", "ли", "лично",
        "этот", "это", "эту", "эти", "файл", "файлы", "файлом", "ответ", "ответы", "сообщение", "сообщения",
        "anyone", "someone", "everybody", "both", "each", "every", "group", "chat", "team", "people",
        "me", "myself", "you", "him", "her", "us", "them", "we", "our", "my", "your", "their", "it",
        "a", "an", "the", "this", "that", "and", "or", "to", "from", "as", "for", "with", "without", "but",
        "if", "when", "unless", "then", "before", "after", "instead", "except", "also", "not", "no", "only",
        "please", "now", "later", "cc", "bcc", "file", "files", "answer", "message", "send", "forward",
        "задание", "задания", "задачу", "task", "tasks"
    };

    private static string Words(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool ValidRecipient(string value)
    {
        if (value.Length is 0 or > 101) return false;
        if (value[0] == '@')
            return Handle.IsMatch(value) && value.Any(char.IsLetterOrDigit) &&
                   !value.Contains("..") && !Excluded.Contains(value[1..]);
        var words = value.Split(' ');
        return words.Length <= 3 && words.All(w => Word.IsMatch(w) && !Excluded.Contains(w));
    }

    private static bool UnsafeCharacter(char c) =>
        char.IsControl(c) || c is '\u2028' or '\u2029' ||
        char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;

    private static ClassicCommand? Build(CommandKind kind, string recipient, string payload = "")
    {
        recipient = Words(recipient);
        return ValidRecipient(recipient) ? new(kind, recipient, payload) : null;
    }

    // Only the explicit, single-line user command can construct a task. Never treat a
    // forwarded answer or a marker typed inside an ordinary message as a new request.
    private bool IsValidTask() => Kind == CommandKind.Task && Model is ("Codex" or "Classic") &&
        ValidRecipient(Recipient) && !string.IsNullOrWhiteSpace(Payload) && !Payload.Any(UnsafeCharacter) &&
        !MessageActions.Protected(Payload) && !AnotherTask.IsMatch(Payload) &&
        Payload.Length + AgentExecution.Prefix(Model).Length + 1 <= AgentExecution.TextLimit;

    internal string TaskText() => IsValidTask() ? AgentExecution.Prefix(Model!) + "\n" + Payload :
        throw new ChatError(L.Pick("Проверьте адресата, помощника и текст задания.",
            "Check the recipient, assistant and task text."));

    internal static void CheckAnswer(string text)
    {
        if (MessageActions.Protected(text))
            throw new ChatError(L.Pick("В ответе есть служебная метка задания. Ответ не отправлен.",
                "The answer contains a task marker. Nothing was sent."));
    }

    internal static ClassicCommand? Parse(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > 12300 || prompt.Any(UnsafeCharacter) ||
            MessageActions.Protected(prompt)) return null;
        string text = prompt.Replace('\u00a0', ' ').Trim(' ');
        var verb = Verb.Match(text);
        if (!verb.Success) return null;
        string body = text[verb.Length..];
        if (body.Length == 0 || Compound.IsMatch(body)) return null;
        bool english = verb.Groups["english"].Success;
        if (english && verb.Groups["english"].Value.Equals("forward", StringComparison.OrdinalIgnoreCase) &&
            !Words(body).StartsWith("this file to ", StringComparison.OrdinalIgnoreCase)) return null;

        int colon = body.IndexOf(':');
        if (colon >= 0)
        {
            string left = Words(body[..colon]);
            string payload = body[(colon + 1)..].Trim(' ');
            if (string.IsNullOrWhiteSpace(payload) || payload.Length > AgentExecution.TextLimit || payload[0] == ':' ||
                OtherTarget.IsMatch(payload) || LocalPath.IsMatch(payload)) return null;
            if (text.StartsWith(english ? "send " : "отправь ", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string model in TaskModels)
                {
                    string suffix = english ? $" a {model} task" : $" задание {model}";
                    if (!left.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    var command = new ClassicCommand(CommandKind.Task, left[..^suffix.Length], payload, model);
                    return command.IsValidTask() ? command : null;
                }
            }
            if (english)
            {
                if (left.EndsWith(" the answer as a file", StringComparison.OrdinalIgnoreCase))
                    return Build(CommandKind.NextAnswerFile, left[..^" the answer as a file".Length], payload);
                if (left.EndsWith(" the answer", StringComparison.OrdinalIgnoreCase))
                    return Build(CommandKind.NextAnswer, left[..^" the answer".Length], payload);
                if (left.StartsWith("a message to ", StringComparison.OrdinalIgnoreCase))
                    left = left["a message to ".Length..];
                return Build(CommandKind.Message, left, payload);
            }
            if (left.EndsWith(" ответ файлом", StringComparison.OrdinalIgnoreCase))
                return Build(CommandKind.NextAnswerFile, left[..^" ответ файлом".Length], payload);
            if (left.EndsWith(" ответ", StringComparison.OrdinalIgnoreCase))
                return Build(CommandKind.NextAnswer, left[..^" ответ".Length], payload);
            if (left.EndsWith(" сообщение", StringComparison.OrdinalIgnoreCase))
                left = left[..^" сообщение".Length];
            return Build(CommandKind.Message, left, payload);
        }

        string plain = Words(body);
        // A final period on a trailing @handle could be either punctuation or part of someone else's name.
        if (plain.EndsWith('.') && (plain.StartsWith("этот файл @", StringComparison.OrdinalIgnoreCase) ||
            (english && plain.Contains(" to @", StringComparison.OrdinalIgnoreCase)))) return null;
        if (plain.EndsWith('.') || plain.EndsWith('!')) plain = plain[..^1].TrimEnd(' ');
        if (english)
        {
            if (plain.StartsWith("this file to ", StringComparison.OrdinalIgnoreCase))
                return Build(CommandKind.ThisFile, plain["this file to ".Length..]);
            if (plain.StartsWith("this answer to ", StringComparison.OrdinalIgnoreCase))
                return Build(CommandKind.LastAnswer, plain["this answer to ".Length..]);
            if (plain.EndsWith(" this file", StringComparison.OrdinalIgnoreCase))
                return Build(CommandKind.ThisFile, plain[..^" this file".Length]);
            if (body.StartsWith("file ", StringComparison.OrdinalIgnoreCase))
            {
                int to = body.LastIndexOf(" to ", StringComparison.OrdinalIgnoreCase);
                if (to <= "file ".Length) return null;
                return NamedFile(body[(to + 4)..], body["file ".Length..to].Trim(' '));
            }
            var file = NamedEnglish.Match(body);
            return file.Success ? NamedFile(body[..file.Index], body[(file.Index + file.Length)..]) : null;
        }
        if (plain.StartsWith("этот файл ", StringComparison.OrdinalIgnoreCase))
            return Build(CommandKind.ThisFile, plain["этот файл ".Length..]);
        if (plain.EndsWith(" этот файл", StringComparison.OrdinalIgnoreCase))
            return Build(CommandKind.ThisFile, plain[..^" этот файл".Length]);
        if (plain.EndsWith(" этот ответ", StringComparison.OrdinalIgnoreCase))
            return Build(CommandKind.LastAnswer, plain[..^" этот ответ".Length]);

        var marker = Named.Match(body);
        return marker.Success ? NamedFile(body[..marker.Index], body[(marker.Index + marker.Length)..]) : null;
    }

    // Preserve the actual file name, including spaces between quotation marks.
    private static ClassicCommand? NamedFile(string recipient, string name)
    {
        if (name.Length >= 2 && ((name[0] == '«' && name[^1] == '»') || (name[0] == '"' && name[^1] == '"')))
            name = name[1..^1];
        else if (name.Any(char.IsWhiteSpace)) return null;
        if (name.Length is 0 or > 180 || name != name.Trim() || name.EndsWith('.') ||
            name.Contains("..") || name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '«', '»']) >= 0)
            return null;
        return Build(CommandKind.NamedFile, recipient, name);
    }

    internal Person Resolve(Person[] members, string meId)
    {
        if (!ValidRecipient(Recipient) || string.IsNullOrWhiteSpace(meId))
            throw new ChatError(L.Pick("Укажите одного участника чата.", "Choose one chat member."));
        // Do not prefer an exact name over another person's matching first/last name.
        // Include the sender and possible collisions between @handles and ID suffixes.
        var matches = members.Where(Matches).Take(2).ToArray();
        if (matches.Length > 1)
            throw new ChatError(L.Pick("Нашлось несколько участников. Уточните полное имя или укажите @ и последние 6 символов ID.",
                "More than one person matches. Use their full name or @ followed by the last 6 characters of their ID."));
        if (matches.Length == 0)
            throw new ChatError(L.Pick("Получатель не найден в выбранном чате. Проверьте имя или укажите @ и последние 6 символов ID.",
                "No match in this chat. Check the name or use @ followed by the last 6 characters of the person's ID."));
        if (matches[0].Id == meId || string.IsNullOrWhiteSpace(matches[0].Id) ||
            string.Equals(matches[0].Id, "@all", StringComparison.OrdinalIgnoreCase))
            throw new ChatError(L.Pick("Укажите другого участника чата.", "Choose another chat member."));
        return matches[0];
    }

    private bool Matches(Person person)
    {
        if (string.IsNullOrWhiteSpace(person.Id) || string.IsNullOrWhiteSpace(person.Name)) return false;
        string display = person.Name.Trim();
        // Compare canonically equivalent spellings without removing accents or translating display names.
        if (!display.Any(char.IsSurrogate)) display = display.Normalize();
        string recipient = Recipient.Normalize();
        if (Recipient[0] == '@')
        {
            string key = recipient[1..];
            return (key.Length == 6 && person.Id.EndsWith(key, StringComparison.OrdinalIgnoreCase)) ||
                   string.Equals(display.StartsWith('@') ? display[1..] : display, key, StringComparison.OrdinalIgnoreCase);
        }
        var wanted = recipient.Split(' ');
        var names = display.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length > names.Length) return false;
        bool MatchAt(int start)
        {
            for (int i = 0; i < wanted.Length; i++)
                if (!NamePart(names[start + i], wanted[i], names.Length > 1)) return false;
            return true;
        }
        return MatchAt(0) || (wanted.Length < names.Length && MatchAt(names.Length - wanted.Length));
    }

    private static bool NamePart(string original, string requested, bool fullName)
    {
        string name = original.ToLowerInvariant().Replace('ё', 'е');
        string word = requested.ToLowerInvariant().Replace('ё', 'е');
        if (name == word) return true;
        if (!Word.IsMatch(name) || word.Any(c => c is < 'а' or > 'я')) return false;
        // Only direct, one-letter Latin correspondences (Ivan, Anna, Petrov). No guessing digraphs.
        if (name[0] is >= 'a' and <= 'z')
        {
            const string latin = "abvgdeziklmnoprstuf";
            const string russian = "абвгдезиклмнопрстуф";
            var letters = name.ToCharArray();
            for (int i = 0; i < letters.Length; i++)
            {
                int index = latin.IndexOf(letters[i]);
                if (index < 0) return false;
                letters[i] = russian[index];
            }
            name = new string(letters);
            if (name == word) return true;
        }
        if (name.Length < 2) return false;
        if (name == "павел") return word == "павлу";
        if (name == "лев") return word == "льву";
        if (name.EndsWith("ия")) return word == name[..^1] + "и";
        if (name.EndsWith("ая")) return word == name[..^2] + "ой";
        if (name.EndsWith("яя")) return word == name[..^2] + "ей";
        if (name.EndsWith("ский") || name.EndsWith("цкий") || name.EndsWith("ый") || name.EndsWith("ой"))
            return word == name[..^2] + "ому";
        if (fullName && (name.EndsWith("ова") || name.EndsWith("ева") || name.EndsWith("ина") || name.EndsWith("ына")) &&
            word == name[..^1] + "ой") return true;
        return name[^1] switch
        {
            'а' or 'я' => word == name[..^1] + "е",
            'й' => word == name[..^1] + "ю",
            'ь' => word == name[..^1] + (name == "любовь" ? "и" : "ю"),
            'б' or 'в' or 'г' or 'д' or 'ж' or 'з' or 'к' or 'л' or 'м' or 'н' or 'п' or 'р' or 'с' or 'т'
                or 'ф' or 'х' or 'ц' or 'ч' or 'ш' or 'щ' => word == name + "у",
            _ => false
        };
    }
}
