using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SharedChat;

// Local technical records only. Neither exception text nor CLI output, arguments,
// display names, file names, URLs or chat identifiers are diagnostic fields.
internal static class LocalReports
{
    private const int FileLimit = 64 * 1024;
    private const string Timestamp = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private static readonly object Gate = new();
    private static int crashing;

    private static bool Known(string code) => code is
        "app.start" or "app.exit" or "app.unobserved" or "app.error" or "app.request-failed" or
        "update.start" or "update.completed" or "update.failed" or "settings.save-failed" or
        "task.accepted" or "task.running" or "task.completed" or "task.failed" or "task.cancelled" or
        "reply.sent" or "reply.failed" or "status.failed" or
        "codex.start" or "codex.cli-missing" or "codex.workspace" or "codex.policy" or "codex.features" or
        "codex.mcp" or "codex.launch" or "codex.timeout" or "codex.cancelled" or "codex.exit" or
        "codex.output-limit" or "codex.notice" or "codex.turn-failed" or "codex.protocol" or
        "codex.unsafe-item" or "codex.incomplete" or "codex.invalid-text" or "codex.success";

    private static string VersionNumber => typeof(LocalReports).Assembly.GetName().Version!.ToString(3);

    internal static void Event(string code)
    {
        if (Known(code)) Write(false, code);
    }

    // Only the first unhandled exception is recorded. Do not retain the exception.
    internal static void Crash(Exception? error, bool ui)
    {
        if (Interlocked.Exchange(ref crashing, 1) != 0) return;
        try
        {
            var category = error switch
            {
                IOException => "io",
                UnauthorizedAccessException => "access",
                System.Net.Http.HttpRequestException => "http",
                System.Text.Json.JsonException => "json",
                OutOfMemoryException => "memory",
                NullReferenceException => "null",
                ArgumentException => "argument",
                InvalidOperationException => "operation",
                System.Runtime.InteropServices.COMException => "com",
                _ => "other"
            };
            var details = new StringBuilder(ui ? "crash.ui " : "crash.runtime ");
            details.Append(category).Append(' ').Append((error?.HResult ?? 0).ToString("X8"));
            // Assembly-local method numbers + IL offsets are useful with the
            // matching build. Do not stringify the exception or a stack frame.
            if (error is not null and not OutOfMemoryException)
            {
                try
                {
                    int count = 0;
                    foreach (var frame in new StackTrace(error, false).GetFrames())
                    {
                        var method = frame.GetMethod();
                        if (method == null || method.Module != typeof(LocalReports).Module) continue;
                        details.Append($" {method.MetadataToken:X8}+{frame.GetILOffset():X8}");
                        if (++count == 6) break;
                    }
                }
                catch (Exception) { } // Missing metadata must not suppress the record.
            }
            Write(true, details.ToString());
        }
        catch (Exception) { } // Let the original exception propagate through WPF / CLR.
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected link in diagnostics directory.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal static string Folder(bool crashes)
    {
#if SHARED_GPT_SMOKE
        var root = Path.Combine(AppContext.BaseDirectory, "smoke-reports");
#else
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) throw new IOException();
        var root = Path.Combine(local, "SharedGPTChat");
#endif
        RejectLink(root);
        var path = Path.Combine(root, crashes ? "Crashes" : "Reports");
        RejectLink(path);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(bool crash, string details)
    {
        try
        {
            if (!Monitor.TryEnter(Gate, 100)) return;
            try
            {
                var folder = Folder(crash);
                var current = Path.Combine(folder, "current.log");
                var previous = Path.Combine(folder, "previous.log");
                RejectLink(current);
                var line = DateTime.UtcNow.ToString(Timestamp, CultureInfo.InvariantCulture) + " " +
                    VersionNumber + " " + details + "\n";
                var file = new FileInfo(current);
                if (file.Exists && file.Length + line.Length > FileLimit)
                {
                    RejectLink(previous);
                    File.Move(current, previous, true);
                }
                File.AppendAllText(current, line, Encoding.ASCII);
            }
            finally { Monitor.Exit(Gate); }
        }
        catch (Exception) { } // Disk full, locked or unavailable. Diagnostics are best effort.
    }

    // Export only recognized records. Never archive a folder or copy raw logs.
    private static bool Valid(string line, bool crash)
    {
        if (line.Length > 240) return false;
        var fields = line.Split(' ', 4);
        if (fields.Length != (crash ? 4 : 3) ||
            !DateTime.TryParseExact(fields[0], Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) ||
            stamp.ToString(Timestamp, CultureInfo.InvariantCulture) != fields[0] ||
            !Version.TryParse(fields[1], out var version) || version.Build < 0 ||
            version.ToString(3) != fields[1]) return false;
        if (!crash) return Known(fields[2]);
        return (fields[2] is "crash.ui" or "crash.runtime") && Regex.IsMatch(fields[3],
            @"\A(io|access|http|json|memory|null|argument|operation|com|other) [0-9A-F]{8}( [0-9A-F]{8}\+[0-9A-F]{8}){0,6}\z");
    }

    private static string Snapshot(bool events, bool crashes)
    {
        if (!events && !crashes) throw new ArgumentException();
        var result = new StringBuilder("SharedGPT ").AppendLine(VersionNumber)
            .Append("Windows ").AppendLine(Environment.OSVersion.Version.ToString())
            .Append(".NET ").AppendLine(Environment.Version.ToString())
            .AppendLine("UTC  Version  Event  [Category HRESULT Method+IL ...]");
        lock (Gate)
        {
            if (events) Section(false);
            if (crashes) Section(true);
        }
        return result.ToString();

        void Section(bool crash)
        {
            var folder = Folder(crash);
            result.AppendLine().AppendLine(crash ? "[Crashes]" : "[Reports]");
            foreach (var name in new[] { "previous.log", "current.log" })
            {
                var file = Path.Combine(folder, name);
                RejectLink(file);
                if (!File.Exists(file)) continue;
                using var stream = File.OpenRead(file);
                if (stream.Length > FileLimit) continue;
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
                while (reader.ReadLine() is { } line)
                    if (Valid(line, crash)) result.AppendLine(line);
            }
        }
    }

    internal static void Save(string path, bool events, bool crashes)
    {
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        var bytes = Encoding.UTF8.GetBytes(Snapshot(events, crashes));
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(bytes);
            File.Move(pending, path, true);
        }
        catch
        {
            File.Delete(pending);
            throw;
        }
    }

#if SHARED_GPT_SMOKE
    internal static void Check()
    {
        const string secret = "private-text/attachment.txt";
        string events = Folder(false), crashes = Folder(true);
        if (!events.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) ||
            !crashes.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) || events == crashes)
            throw new Exception("Diagnostics require isolated, distinct folders");
        var current = Path.Combine(events, "current.log");
        File.WriteAllText(current, new string('x', FileLimit - 1) + "\n", Encoding.ASCII);
        Event("codex.start");
        Event(secret);
        if (new FileInfo(Path.Combine(events, "previous.log")).Length != FileLimit ||
            File.ReadAllText(current).Contains(secret)) throw new Exception("Report bounds or event allowlist");
        File.AppendAllText(current, File.ReadAllText(current).TrimEnd() + " " + secret + "\n");
        using (File.Open(current, FileMode.Open, FileAccess.Read, FileShare.None))
            Event("codex.success"); // Locked reports must not interrupt the application.
        var crash = Path.Combine(crashes, "current.log");
        File.WriteAllText(crash, "", Encoding.ASCII);
        try { throw new IOException(secret); }
        catch (Exception ex) { Crash(ex, true); Crash(ex, false); }
        finally { Interlocked.Exchange(ref crashing, 0); }
        var records = File.ReadAllLines(crash);
        if (records.Length != 1 || records[0].Contains(secret) || !records[0].Contains("crash.ui io "))
            throw new Exception("Crash data or duplicate");
        File.AppendAllText(crash, records[0] + " " + secret + "\n");
        var report = Snapshot(true, false);
        var failure = Snapshot(false, true);
        string export = Path.Combine(events, "demo.txt");
        Save(export, true, true);
        string both = File.ReadAllText(export);
        if (report.Contains("crash.ui") || failure.Contains("codex.start") ||
            !report.Contains("codex.start") || !failure.Contains("crash.ui") ||
            both.Contains(secret) || !both.Contains("codex.start") || !both.Contains("crash.ui"))
            throw new Exception("Report separation or redaction");
        Console.WriteLine("OK local reports and crashes, rotation, locked file, private data excluded, selective export");
    }
#endif
}
