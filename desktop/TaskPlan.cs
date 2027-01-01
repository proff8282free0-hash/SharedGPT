namespace SharedChat;

internal sealed record TaskMove(string From, string To);

// This is only the text of the local owner's plan. It grants no filesystem
// access. The caller must separately check the selected folder and actual files.
internal sealed class TaskPlan
{
    private const int MaxMoves = 16, PathLimit = 180, PartLimit = 64;
    private const string Arrow = " -> ";
    internal const int MaxLength = MaxMoves * (2 * PathLimit + 4 + 2); // separator and optional CRLF

    internal IReadOnlyList<TaskMove> Moves { get; }
    internal string Display => string.Join("\n", Moves.Select(m => m.From + Arrow + m.To));

    private TaskPlan(List<TaskMove> moves) => Moves = moves.AsReadOnly();

    // Record equality compares both strings ordinally. Even a change of folder
    // case or a different line order requires a fresh local approval.
    internal bool Same(TaskPlan other) => other != null && Moves.SequenceEqual(other.Moves);

    internal static TaskPlan Parse(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxLength) throw FormatError();
        string text = raw.Replace("\r\n", "\n");
        if (text.EndsWith('\n')) text = text[..^1];
        string[] lines = text.Split('\n');
        if (lines.Length > MaxMoves) throw FormatError();

        var moves = new List<TaskMove>(lines.Length);
        // All endpoints share one namespace. This excludes self moves, duplicate
        // inputs or outputs, swaps and chains, independently of the line order.
        var endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines)
        {
            int split = line.IndexOf(Arrow, StringComparison.Ordinal);
            if (split <= 0 || split != line.LastIndexOf(Arrow, StringComparison.Ordinal)) throw FormatError();
            string from = line[..split], to = line[(split + Arrow.Length)..];
            if (!TryFile(from, out string source) || !TryFile(to, out string target))
                throw new ChatError(L.Pick(
                    "Укажите обычный документ и не более двух вложенных папок. Разделяйте папки знаком «/». Системные имена и команды запрещены.",
                    "Use an ordinary document and up to two folders. Separate folders with a forward slash. System names and commands are not allowed."));
            if (!string.Equals(source, target, StringComparison.Ordinal))
                throw new ChatError(L.Pick(
                    "Сохраните имя файла и расширение с обеих сторон стрелки. Регистр букв должен совпадать.",
                    "Use the same file name and extension on both sides of the arrow, including capitalization."));
            if (!endpoints.Add(from) || !endpoints.Add(to))
                throw new ChatError(L.Pick(
                    "Каждый путь можно использовать только один раз. Выберите разные папки и уберите повторы и цепочки перемещений.",
                    "Use each path only once. Choose different folders and remove duplicates and chains of moves."));
            moves.Add(new TaskMove(from, to));
        }
        return new TaskPlan(moves);
    }

    private static ChatError FormatError() => new(L.Pick(
        "Введите от 1 до 16 перемещений, по одному на строку. Между путями ставьте стрелку -> с одним пробелом с каждой стороны.",
        "Enter 1 to 16 moves, one per line. Place -> between paths with one space on each side."));

    private static bool TryFile(string path, out string file)
    {
        file = "";
        if (path.Length is 0 or > PathLimit) return false;
        string[] parts = path.Split('/');
        if (parts.Length > 3) return false;
        for (int i = 0; i < parts.Length - 1; ++i)
            if (!SimpleName(parts[i])) return false;

        file = parts[^1];
        int dot = file.IndexOf('.');
        if (file.Length > PartLimit || dot <= 0 || !SimpleName(file[..dot])) return false;
        // Splitting on the FIRST dot also excludes multiple extensions. No
        // directory can be a file endpoint because directory names forbid dots.
        string extension = file[(dot + 1)..];
        if (!extension.All(char.IsAsciiLetter) || extension.ToUpperInvariant() is not ("TXT" or "MD" or "CSV" or "JPG" or "JPEG" or
            "PNG" or "PDF" or "JSON" or "INI" or "TOML" or "YAML" or "YML")) return false;

        // Exclude known automatic settings, build manifests and agent instructions.
        // Names alone cannot attest the safety of a document's contents.
        return file.ToUpperInvariant() is not (
            "DESKTOP.INI" or "AUTORUN.INI" or "WIN.INI" or "SYSTEM.INI" or "CONFIG.INI" or "SETTINGS.INI" or
            "AGENTS.MD" or "CLAUDE.MD" or "GEMINI.MD" or "SKILL.MD" or "COPILOT-INSTRUCTIONS.MD" or
            "CMAKELISTS.TXT" or "REQUIREMENTS.TXT" or "PACKAGE.JSON" or "PACKAGE-LOCK.JSON" or
            "GLOBAL.JSON" or "COMPOSER.JSON" or "DENO.JSON" or "TSCONFIG.JSON" or "JSCONFIG.JSON" or
            "CONFIG.JSON" or "SETTINGS.JSON" or "APPSETTINGS.JSON" or "LAUNCHSETTINGS.JSON" or
            "DEVCONTAINER.JSON" or "TASKS.JSON" or "LAUNCH.JSON" or "EXTENSIONS.JSON" or "MCP.JSON" or
            "CARGO.TOML" or "PYPROJECT.TOML" or "CONFIG.TOML" or "RUST-TOOLCHAIN.TOML" or "UV.TOML" or
            "CONFIG.YAML" or "CONFIG.YML" or "COMPOSE.YAML" or "COMPOSE.YML" or
            "DOCKER-COMPOSE.YAML" or "DOCKER-COMPOSE.YML");
    }

    private static bool SimpleName(string part)
    {
        if (part.Length is 0 or > PartLimit || part[0] == ' ' || part[^1] == ' ') return false;
        bool hasLetterOrDigit = false;
        foreach (char c in part)
        {
            if (c is ' ' or '-' or '_') continue;
            if (!char.IsAsciiLetterOrDigit(c) && c is not (>= '\u0400' and <= '\u045F')) return false;
            hasLetterOrDigit = true;
        }
        if (!hasLetterOrDigit) return false;
        string name = part.ToUpperInvariant();
        if (name is "CON" or "PRN" or "AUX" or "NUL") return false;
        return !(name.Length == 4 && name[..3] is ("COM" or "LPT") && char.IsAsciiDigit(name[3]));
    }

#if SHARED_GPT_SMOKE
    internal static void SelfTest()
    {
        static void Check(bool success)
        {
            if (!success) throw new Exception("TaskPlan validation failed");
        }
        static void Reject(string text)
        {
            try { Parse(text); }
            catch (ChatError ex)
            {
                Check(!ex.Message.Contains("private-test", StringComparison.Ordinal));
                return;
            }
            throw new Exception("Invalid TaskPlan accepted");
        }

        const string first = "Входящие/notes.txt -> Архив/notes.txt";
        const string second = "текст.txt -> Мои файлы/2026-01/текст.txt";
        var sample = Parse(first + "\r\n" + second + "\r\n");
        Check(sample.Moves.Count == 2 && sample.Moves[1] == new TaskMove("текст.txt", "Мои файлы/2026-01/текст.txt"));
        Check(sample.Display == first + "\n" + second && sample.Same(Parse(sample.Display + "\n")));
        Check(!sample.Same(Parse(first)) && !sample.Same(Parse(second + "\n" + first)));
        Check(!sample.Same(Parse(sample.Display.Replace("Архив", "архив"))));
        Check(!sample.Same(Parse(sample.Display.Replace("notes.txt", "notes.TXT"))));
        foreach (string ext in new[] { "txt", "MD", "CSV", "jpg", "jpeg", "png", "PDF", "json", "ini", "toml", "yaml", "yml" })
        {
            string file = "пример_Ё-2." + ext;
            Check(Parse("A/B/" + file + Arrow + file).Moves[0].To == file);
        }

        string folder = new('a', PartLimit);
        string file50 = new string('b', 46) + ".txt";
        string full = folder + "/" + folder + "/" + file50;
        Check(full.Length == PathLimit && Parse(full + Arrow + file50).Moves.Count == 1);
        Reject(full + "x" + Arrow + file50 + "x");
        Reject(folder + "/" + folder + "/x" + file50 + Arrow + "x" + file50);
        Reject(folder + "x/a.txt -> a.txt");
        string file64 = new string('z', 60) + ".txt";
        Check(Parse(file64 + Arrow + "OK/" + file64).Moves.Count == 1);
        Reject("x" + file64 + Arrow + "OK/x" + file64);
        string batch = string.Join("\n", Enumerable.Range(1, 16).Select(i => $"{i}.txt -> B/{i}.txt"));
        Check(Parse(batch).Moves.Count == 16);
        Reject(batch + "\n17.txt -> B/17.txt");

        foreach (string text in new[] { "", "\n", first + "\n\n", "\n" + first, first + "\r", first + "\n \n" + second,
            "a.txt->B/a.txt", "a.txt  -> B/a.txt", "a.txt ->  B/a.txt", "a.txt -> B/a.txt -> C/a.txt",
            "A/a.txt -> A/a.txt", "A/a.txt -> a/a.txt", "a.txt -> B/A.txt", "a.txt -> B/a.TXT", "a.txt -> B/b.txt",
            first + "\n" + first, first + "\nвходящие/notes.txt -> C/notes.txt",
            first + "\nC/NOTES.TXT -> архив/NOTES.TXT", first + "\nАрхив/notes.txt -> C/notes.txt",
            first + "\nC/notes.txt -> Входящие/notes.txt", first + "\nАрхив/notes.txt -> Входящие/notes.txt" })
            Reject(text);

        foreach (string folderName in new[] { "", ".", "..", ".git", "a/b/c", "A//B", "/root", "//server", "C:",
            @"C:\private-test", @"\\host\share", @"..\outside", "NUL", "lPt1", "COM9", "Aux", "a.txt",
            "a ", " a", "a\tb", "a\u202eb", "a\u0000b", "a%20b", "%TEMP%", "a|b", "a;b", "a*b", "a?b", "a~1" })
            Reject(folderName + "/private-test.txt -> B/private-test.txt");
        foreach (string name in new[] { ".txt", "no-extension", "a.exe", "a.cmd.txt", "a..txt", "a.txt ", "a .txt",
            "a:stream.txt", "AUX.txt", "PrN.csv", "COM0.png", "LPT9.txt", "NUL.pdf", "con.ini", "LPT².txt",
            "a\uD800.txt", "a\u2066.txt", "a\u00A0b.txt", "a.c\u017Fv", "Desktop.Ini", "CONFIG.toml", "agents.md", "package.json",
            "tasks.json", "SKILL.md", "CMakeLists.txt", "docker-compose.yml" })
            Reject("private-test/" + name + Arrow + "B/" + name);
        Console.WriteLine("OK TaskPlan exact ordered approval, paths, extensions, device names, duplicates and chains");
    }
#endif
}
