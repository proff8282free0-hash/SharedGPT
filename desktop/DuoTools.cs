using System.Globalization;
using System.Text.Json;

namespace SharedChat;

// Work only on owner-selected snapshots. Project results explicitly so that
// neither file names nor arbitrary content can cross the diagnostics boundary.
internal static class DuoTools
{
    private static string Bounded(object value, int limit)
    {
        string json = JsonSerializer.Serialize(value);
        if (json.Length > limit) throw new ChatError(L.Pick("Слишком большой отчёт.", "The report is too large."));
        return json;
    }

    // One to four unsigned decimal components. Compare numerically, with
    // omitted trailing components treated as zero (1.2 and 1.2.0 are equal).
    private static Version? Numeric(string? text)
    {
        if (text is not { Length: >= 1 and <= 43 }) return null;
        var parts = text.Split('.');
        if (parts.Length > 4) return null;
        int[] values = new int[4];
        for (int i = 0; i < parts.Length; ++i)
        {
            string part = parts[i];
            if (part.Length == 0 || part.Length > 1 && part[0] == '0' || !part.All(char.IsAsciiDigit) ||
                !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return null;
        }
        return new Version(values[0], values[1], values[2], values[3]);
    }

    private static (bool? Valid, string? Number) JsonInfo(DuoFiles.Entry file)
    {
        try
        {
            using var json = JsonDocument.Parse(file.Text, new JsonDocumentOptions { MaxDepth = 24_000 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return (true, null);
            JsonElement? version = null;
            foreach (var p in json.RootElement.EnumerateObject())
            {
                if (!p.Name.Equals("version", StringComparison.OrdinalIgnoreCase)) continue;
                if (version != null) return (true, null); // Ambiguous. Never select one of several values.
                version = p.Value;
            }
            if (version is not JsonElement value) return (true, null);
            string? number = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
            return (true, Numeric(number) == null ? null : number);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Plain text in a non-JSON document is not a syntax error.
            return (file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? false : null, null);
        }
    }

    internal static string Inspect(DuoFiles files) => Describe(files.Diagnostics());

    private static string Describe(IReadOnlyList<(DuoFiles.Entry File, int Size, string Sha256)> selected)
    {
        var files = selected.Select(item =>
        {
            var (jsonValid, version) = JsonInfo(item.File);
            return new { fileId = item.File.Id, bytes = item.Size, sha256 = item.Sha256, jsonValid, version };
        }).ToArray();
        var comparisons = new List<object>();
        foreach (var a in files)
        foreach (var b in files)
        {
            if (a.fileId >= b.fileId) continue;
            int? order = Numeric(a.version) is Version left && Numeric(b.version) is Version right
                ? Math.Sign(left.CompareTo(right)) : null;
            comparisons.Add(new
            {
                leftId = a.fileId, rightId = b.fileId,
                sameBytes = a.bytes == b.bytes && a.sha256 == b.sha256, versionOrder = order
            });
        }
        return Bounded(new { files, comparisons }, 4000);
    }

    internal static bool ValidQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 64) return false;
        for (int i = 0; i < query.Length; ++i)
        {
            if (char.IsSurrogate(query[i]) && !char.IsSurrogatePair(query, i)) return false;
            if (CharUnicodeInfo.GetUnicodeCategory(query, i) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return false;
            if (char.IsHighSurrogate(query[i])) ++i;
        }
        return true;
    }

    internal static string Search(DuoFiles files, string query) => Find(files.Files, query);

    private static string Find(IReadOnlyList<DuoFiles.Entry> selected, string query)
    {
        if (!ValidQuery(query)) throw new ChatError(L.Pick(
            "Для поиска введите до 64 знаков в одну строку без скрытых символов.",
            "Enter up to 64 characters on one line without hidden characters."));
        var files = new List<object>();
        foreach (var file in selected)
        {
            int matches = 0, number = 0;
            var lines = new List<int>();
            foreach (var line in file.Text.AsSpan().EnumerateLines())
            {
                ++number;
                var rest = line;
                int offset = rest.IndexOf(query.AsSpan(), StringComparison.Ordinal);
                if (offset >= 0 && lines.Count < 40) lines.Add(number);
                while (offset >= 0)
                {
                    ++matches;
                    rest = rest[(offset + query.Length)..];
                    offset = rest.IndexOf(query.AsSpan(), StringComparison.Ordinal);
                }
            }
            files.Add(new { fileId = file.Id, matches, lines });
        }
        return Bounded(new { files }, 2000);
    }

#if SHARED_GPT_SMOKE
    internal static void SelfTest(DuoFiles files)
    {
        static void Check(bool ok)
        {
            if (!ok) throw new Exception("DuoTools snapshot validation failed");
        }
        using var report = JsonDocument.Parse(Inspect(files));
        var rows = report.RootElement.GetProperty("files");
        var snapshots = files.Diagnostics();
        Check(rows.GetArrayLength() == snapshots.Count);
        for (int i = 0; i < snapshots.Count; i++)
        {
            var (entry, size, hash) = snapshots[i];
            Check(rows[i].GetProperty("fileId").GetInt32() == entry.Id &&
                rows[i].GetProperty("bytes").GetInt32() == size && size > 0 && hash.Length == 64 &&
                rows[i].GetProperty("sha256").GetString() == hash && hash.All(char.IsAsciiHexDigit));
        }
        string found = Search(files, "needle");
        Check(found.Length <= 2000 && !found.Contains("needle"));
        foreach (string bad in new[] { "", " ", "a\tb", "a\nb", "\u202e", "\u2066", "\u2028", "\ud800", "\udc00", new string('x', 65) })
        {
            try { Search(files, bad); }
            catch (ChatError) { continue; }
            throw new Exception("DuoTools accepted an invalid literal");
        }
        Check(ValidQuery("🧩") && ValidQuery(new string('x', 64)));
        var a = new DuoFiles.Entry(1, "private.json", """{"version":"1.10.0"}""");
        var b = new DuoFiles.Entry(2, "other.json", """{"version":1.2}""");
        var c = new DuoFiles.Entry(3, "copy.json", a.Text);
        string summary = Describe([(a, 20, new string('a', 64)), (b, 15, new string('b', 64)), (c, 20, new string('a', 64))]);
        using var sample = JsonDocument.Parse(summary);
        var pairs = sample.RootElement.GetProperty("comparisons");
        Check(!summary.Contains(".json") && pairs.GetArrayLength() == 3 &&
            pairs[0].GetProperty("versionOrder").GetInt32() == 1 && !pairs[0].GetProperty("sameBytes").GetBoolean() &&
            pairs[1].GetProperty("sameBytes").GetBoolean() && pairs[1].GetProperty("versionOrder").GetInt32() == 0);
        Check(JsonInfo(a with { Text = "{" }).Valid == false && JsonInfo(a with { Text = """{"v":{"version":1}}""" }).Number == null &&
            JsonInfo(a with { Text = """{"version":"1.2/path"}""" }).Number == null &&
            JsonInfo(a with { Text = """{"version":1,"Version":2}""" }).Number == null && Numeric("1.2") == Numeric("1.2.0"));
        var docs = Enumerable.Range(1, 5).Select(id => new DuoFiles.Entry(id, "hidden.txt",
            "skip\n" + string.Concat(Enumerable.Repeat(".*X.*\n", 50)))).ToArray();
        string hits = Find(docs, ".*");
        using var data = JsonDocument.Parse(hits);
        var hit = data.RootElement.GetProperty("files")[0];
        Check(!hits.Contains("hidden") && !hits.Contains(".*") && hit.GetProperty("matches").GetInt32() == 100 &&
            hit.GetProperty("lines").GetArrayLength() == 40 && hit.GetProperty("lines")[0].GetInt32() == 2);
        Console.WriteLine("OK DuoTools snapshot, JSON versions, byte comparisons, literal search and result limits");
    }
#endif
}
