using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SharedChat;

// Local technical records only. Neither exception text nor CLI output, arguments,
// display names, file names, URLs or chat identifiers are diagnostic fields.
internal static partial class LocalReports
{
    private const int FileLimit = 64 * 1024;
    private const string Timestamp = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private static readonly object Gate = new();
    private static int crashing;

    private static bool Known(string code) => code is
        "app.start" or "app.exit" or "app.unobserved" or "app.error" or "app.request-failed" or
        "update.start" or "update.completed" or "update.failed" or "settings.save-failed" or
        "task.review" or "task.approved" or "task.verify" or "classic.wait" or "classic.matched" or
        "classic.wait-input" or "classic.wait-model" or "classic.context-refused" or "classic.window-timeout" or
        "duo.note" or "duo.continue" or "duo.invited" or "duo.accepted" or "duo.turn" or "duo.cancelled" or "duo.failed" or "duo.complete" or
        "task.accepted" or "task.running" or "task.result-ready" or "task.completed" or "task.failed" or "task.cancelled" or
        "reply.sent" or "reply.failed" or "reply.held" or "reply.unconfirmed" or "status.failed" or
        "reply.check-history" or "reply.confirmed-history" or "reply.history-unconfirmed" or
        "codex.start" or "codex.wait-model" or "codex.cli-missing" or "codex.workspace" or "codex.policy" or "codex.features" or
        "codex.mcp" or "codex.launch" or "codex.timeout" or "codex.cancelled" or "codex.exit" or
        "codex.output-limit" or "codex.notice" or "codex.startup-error" or "codex.turn-failed" or "codex.protocol" or
        "codex.unsafe-item" or "codex.incomplete" or "codex.invalid-text" or "codex.success";

    private static bool KnownFailure(string code) => code is
        "app.error" or "task.review-error" or "task.execute-error" or "task.reply-error";

    private static string VersionNumber => typeof(LocalReports).Assembly.GetName().Version!.ToString(3);
    private static string BuildId => typeof(LocalReports).Module.ModuleVersionId.ToString("N");

    internal static void Event(string code)
    {
        if (!Known(code)) return;
        Write(false, code, includeBuild: code == "app.start");
        CurrentTask.Value?.Phase(code);
    }

    // Flow only a pseudonymous reference across awaits. Never retain the message
    // ID, message, participants or task text in an execution context.
    private static readonly AsyncLocal<TaskScope?> CurrentTask = new();

    private static string? TaskHeader(string messageId, string model, bool automatic)
    {
        if (string.IsNullOrWhiteSpace(messageId) || messageId.Length > 256 ||
            model is not ("Codex" or "Classic")) return null;
        try
        {
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(messageId));
            return "task.trace ref=" + Convert.ToHexString(digest.AsSpan(0, 6)) +
                " model=" + model + " mode=" + (automatic ? "auto" : "review");
        }
        catch (CryptographicException) { return null; }
    }

    private sealed class TaskScope(string? header, TaskScope? previous) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private int closed;

        internal void Phase(string phase)
        {
            if (header == null || Volatile.Read(ref closed) != 0 || !KnownPhase(phase)) return;
            long elapsed = phase == "start" ? 0 : Stopwatch.GetElapsedTime(started).Ticks / TimeSpan.TicksPerMillisecond;
            Write(false, header + " phase=" + phase + " elapsedMs=" + elapsed.ToString(CultureInfo.InvariantCulture));
        }

        public void Dispose()
        {
            // A child task may retain a captured execution context after the run ends.
            if (Interlocked.Exchange(ref closed, 1) == 0 && ReferenceEquals(CurrentTask.Value, this))
                CurrentTask.Value = previous;
        }
    }

    internal static IDisposable BeginTask(string messageId, string model, bool automatic)
    {
        var scope = new TaskScope(TaskHeader(messageId, model, automatic), CurrentTask.Value);
        CurrentTask.Value = scope;
        scope.Phase("start");
        return scope;
    }

    internal static void ReviewedReply(string messageId, string model, bool confirmedByHistory = false)
    {
        // Confirmation may happen long after the run. Do not time user review
        // or associate it with whichever task happens to be active now.
        if (TaskHeader(messageId, model, false) is string header)
            Write(false, header + " phase=" + (confirmedByHistory ? "reply.confirmed-history" : "reply.sent") + " elapsedMs=0");
    }

    private static bool KnownPhase(string phase)
    {
        if (phase == "start") return true;
        if (phase.StartsWith("check.", StringComparison.Ordinal))
        {
            var fields = phase.Split('.');
            return fields.Length == 3 && ValidCodex(fields[1], fields[2], null, null, null);
        }
        return Known(phase) && (phase.StartsWith("task.", StringComparison.Ordinal) ||
            phase.StartsWith("classic.", StringComparison.Ordinal) ||
            phase.StartsWith("codex.", StringComparison.Ordinal) ||
            phase.StartsWith("reply.", StringComparison.Ordinal) || phase == "status.failed");
    }

    private static bool ValidTraceLine(string details)
    {
        var match = Regex.Match(details,
            @"\Aref=[0-9A-F]{12} model=(?:Codex|Classic) mode=(?:auto|review) " +
            @"phase=(?<phase>[a-z0-9.-]+) elapsedMs=(?<ms>0|[1-9][0-9]{0,18})\z");
        if (!match.Success || !long.TryParse(match.Groups["ms"].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out long elapsed)) return false;
        string phase = match.Groups["phase"].Value;
        return KnownPhase(phase) && (phase != "start" || elapsed == 0);
    }

    // CLI diagnostics are closed fields, never raw command output. Use the same
    // allowlists for live events and for lines recovered from older log files.
    private static bool ValidCodex(string stage, string result, string? version, int? code, string? feature)
    {
        if (stage is not ("package" or "standalone" or "version" or "help" or "features" or "restricted" or "servers" or
            "analyze" or "connect-get" or "connect-add" or "bridge" or "policy" or "probe")) return false;
        if (result is not ("ok" or "legacy" or "missing" or "win32" or "exit" or "timeout" or "cancelled" or
            "invalid" or "unsupported" or "duplicate" or "enabled" or "removed" or "output-limit" or
            "io" or "failed" or "policy" or "unavailable" or "untrusted" or "changed" or "nonlocal" or "unsigned")) return false;
        if (code.HasValue && result is not ("win32" or "exit")) return false;
        if (feature != null && !AgentExecution.Disabled.Contains(feature, StringComparer.Ordinal)) return false;

        // A three-part CLI version (optionally prerelease) or four-part package version.
        const string part = @"(?:0|[1-9][0-9]{0,4})";
        const string pattern = @"\A" + part + @"(?:\." + part + @"){2}(?:\." + part +
            @"|-(?:alpha|beta|rc)(?:\." + part + @"){0,2})?\z";
        return version == null || (version.Length <= 30 && Regex.IsMatch(version, pattern));
    }

    internal static void Codex(string stage, string result, string? version = null,
        int? code = null, string? feature = null)
    {
        if (!ValidCodex(stage, result, version, code, feature)) return;
        var details = new StringBuilder("codex.check stage=").Append(stage).Append(" result=").Append(result);
        if (version != null) details.Append(" version=").Append(version);
        if (code.HasValue) details.Append(" code=").Append(code.Value.ToString(CultureInfo.InvariantCulture));
        if (feature != null) details.Append(" feature=").Append(feature);
        Write(false, details.ToString());
        CurrentTask.Value?.Phase("check." + stage + "." + result);
    }

    private static bool ValidCodexLine(string details)
    {
        var fields = details.Split(' ');
        if (fields.Length is < 2 or > 5) return false;
        int index = 0;
        string? Take(string prefix) =>
            index < fields.Length && fields[index].StartsWith(prefix, StringComparison.Ordinal)
                ? fields[index++][prefix.Length..] : null;

        if (Take("stage=") is not string stage || Take("result=") is not string result) return false;
        string? version = Take("version=");
        int? code = null;
        if (Take("code=") is string number)
        {
            if (!int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) ||
                number != value.ToString(CultureInfo.InvariantCulture)) return false;
            code = value;
        }
        string? feature = Take("feature=");
        return index == fields.Length && ValidCodex(stage, result, version, code, feature);
    }

    internal static void Failure(string code, Exception error)
    {
        if (KnownFailure(code)) WriteException(false, code, error);
    }

    // Only the first unhandled exception is recorded. Do not retain the exception.
    internal static void Crash(Exception? error, bool ui)
    {
        if (Interlocked.Exchange(ref crashing, 1) != 0) return;
        WriteException(true, ui ? "crash.ui" : "crash.runtime", error);
    }

    private static void WriteException(bool crash, string code, Exception? error)
    {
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
            var details = new StringBuilder(code).Append(' ').Append(category).Append(' ')
                .Append((error?.HResult ?? 0).ToString("X8", CultureInfo.InvariantCulture));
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
            Write(crash, details.ToString(), includeBuild: true);
        }
        catch (Exception) { } // Diagnostics must not change the original exception handling.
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

    private static void Write(bool crash, string details, bool includeBuild = false)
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
                var prefix = DateTime.UtcNow.ToString(Timestamp, CultureInfo.InvariantCulture) + " " + VersionNumber + " ";
                // Keep every exception beside its own module ID across rotation
                // and overlapping sessions. Never infer it from an earlier launch.
                var line = prefix + details + "\n";
                if (includeBuild) line = prefix + "app.build id=" + BuildId + "\n" + line;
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
    private static bool Valid(string line, bool crash) => Valid(line, crash, out _);

    private static bool Valid(string line, bool crash, out bool mayHaveBuild)
    {
        mayHaveBuild = false;
        if (line.Length > 240) return false;
        var fields = line.Split(' ', 4);
        if (fields.Length < 3 ||
            !DateTime.TryParseExact(fields[0], Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) ||
            stamp.ToString(Timestamp, CultureInfo.InvariantCulture) != fields[0] ||
            !Version.TryParse(fields[1], out var version) || version.Build < 0 ||
            version.ToString(3) != fields[1]) return false;
        if (fields.Length == 3)
        {
            mayHaveBuild = fields[2] == "app.start";
            return !crash && Known(fields[2]);
        }
        if (fields[2] == "app.build") return Regex.IsMatch(fields[3], @"\Aid=[0-9a-f]{32}\z");
        if (fields[2] == "codex.check") return !crash && ValidCodexLine(fields[3]);
        if (fields[2] == "operation.failed") return !crash && ValidOperation(fields[3]);
        if (fields[2] == "task.trace") return !crash && ValidTraceLine(fields[3]);
        bool exception = crash ? fields[2] is "crash.ui" or "crash.runtime" : KnownFailure(fields[2]);
        mayHaveBuild = exception && Regex.IsMatch(fields[3],
            @"\A(io|access|http|json|memory|null|argument|operation|com|other) [0-9A-F]{8}( [0-9A-F]{8}\+[0-9A-F]{8}){0,6}\z");
        return mayHaveBuild;
    }

    private static string Snapshot(bool events, bool crashes)
    {
        if (!events && !crashes) throw new ArgumentException();
        var result = new StringBuilder("SharedGPT ").AppendLine(VersionNumber)
#if SHARED_GPT_PREVIEW
            // Older sessions can share these logs. Identify only the exporting build.
            .AppendLine("Exported by SharedGPT Preview")
#endif
            .Append("Windows ").AppendLine(Environment.OSVersion.Version.ToString())
            .Append(".NET ").AppendLine(Environment.Version.ToString())
            .Append("BuildId ").AppendLine(BuildId)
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
                string? build = null;
                while (reader.ReadLine() is { } line)
                {
                    if (!Valid(line, crash, out bool mayHaveBuild)) { build = null; continue; }
                    const string marker = " app.build ";
                    if (line.Contains(marker, StringComparison.Ordinal)) { build = line; continue; }
                    // Export only adjacent matching pairs. Legacy events remain
                    // readable and are not attributed to the exporting build.
                    if (build != null && mayHaveBuild &&
                        line.StartsWith(build[..(build.IndexOf(marker, StringComparison.Ordinal) + 1)], StringComparison.Ordinal))
                        result.AppendLine(build);
                    build = null;
                    result.AppendLine(line);
                }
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
    private static void CheckCodex(string current)
    {
        const string cli = "0.169.0-alpha.11.1", package = "26.1212.4238.0";
        const string marker = "SyntheticRawOutput";
        int before = File.ReadAllLines(current).Length;
        Codex("package", "ok", package);
        Codex("version", "legacy", cli);
        Codex("connect-get", "win32", code: 5);
        Codex("analyze", "exit", cli, int.MinValue);
        Codex("probe", "timeout");
        Codex("restricted", "unsupported", "0.178.0", feature: "shell_tool");
        Codex("standalone", "untrusted");
        Codex("standalone", "changed");
        Codex("standalone", "nonlocal");
        Codex("standalone", "unsigned");
        Codex("standalone", "win32", code: 2);
        foreach (var feature in AgentExecution.Disabled) Codex("features", "removed", feature: feature);

        Codex(marker, "ok");
        Codex("probe", marker);
        Codex("version", "ok", cli + "\n" + marker);
        Codex("package", "ok", package + ".1");
        Codex("version", "ok", "0.178.0-" + marker);
        Codex("version", "ok", "０.178.0");
        Codex("servers", "ok", code: 5);
        Codex("features", "enabled", feature: "SHELL_TOOL");
        Codex("features", "enabled", feature: "shell_tool " + marker);
        Event("codex.check");
        string[] paths = [@"C:\Synthetic\codex.exe", @"\\synthetic\share\codex.exe",
            @"..\Synthetic\codex.exe", "/synthetic/codex.exe", "file:///C:/Synthetic/codex.exe"];
        foreach (var path in paths)
        {
            Codex(path, "nonlocal");
            Codex("standalone", path);
            Codex("standalone", "changed", version: path);
            Codex("standalone", "untrusted", feature: path);
        }

        string[] expected = [
            "stage=package result=ok version=" + package,
            "stage=version result=legacy version=" + cli,
            "stage=connect-get result=win32 code=5",
            "stage=analyze result=exit version=" + cli + " code=-2147483648",
            "stage=probe result=timeout",
            "stage=restricted result=unsupported version=0.178.0 feature=shell_tool",
            "stage=standalone result=untrusted",
            "stage=standalone result=changed",
            "stage=standalone result=nonlocal",
            "stage=standalone result=unsigned",
            "stage=standalone result=win32 code=2",
            ..AgentExecution.Disabled.Select(f => "stage=features result=removed feature=" + f)
        ];
        var added = File.ReadAllLines(current).Skip(before).ToArray();
        if (added.Length != expected.Length) throw new Exception("Unexpected Codex diagnostic count");
        var report = Snapshot(true, false);
        for (int i = 0; i < added.Length; i++)
        {
            string line = added[i];
            if (!Valid(line, false) || Valid(line, true) || !report.Contains(line) ||
                line.Split(' ', 3)[2] != "codex.check " + expected[i])
                throw new Exception("Unsafe or incomplete Codex diagnostic");
        }

        // A log edited after capture is not trusted when creating a TXT file.
        const string prefix = "2026-01-01T00:00:00.000Z 1.8.2 codex.check ";
        string[] forged = [
            "stage=" + marker + " result=ok", "stage=probe result=" + marker,
            "stage=features result=enabled feature=" + marker,
            "stage=version result=ok version=0.178.0-" + marker,
            "stage=package result=ok version=26.1212.4238.0-alpha.1",
            "stage=analyze result=exit code=-2147483649", "stage=analyze result=exit code=+2",
            "stage=analyze result=exit code=02", "stage=analyze result=exit code=2 code=2",
            "stage=probe result=ok code=5", "stage=probe  result=ok",
            "stage=help result=ok stderr=" + marker, "stage=help result=ok " + marker,
            ..paths.Select(path => "stage=standalone result=nonlocal path=" + path),
            ..paths.Select(path => "stage=standalone result=changed version=" + path),
            ..paths.Select(path => "stage=standalone result=unsigned feature=" + path)
        ];
        File.AppendAllLines(current, forged.Select(line => prefix + line), Encoding.ASCII);
        if (Snapshot(true, false) != report) throw new Exception("Forged Codex diagnostic exported");
    }

    private static void CheckHandledFailures(string current, string crash)
    {
        string[] stages = ["task.review", "task.approved", "task.verify", "classic.wait", "classic.matched", "app.error"];
        string[] failures = ["app.error", "task.review-error", "task.execute-error", "task.reply-error"];
        int before = File.ReadAllLines(current).Length;
        foreach (var code in stages) Event(code);
        const string marker = "SyntheticExceptionDetail";
        var error = new InvalidOperationException(marker);
        try { throw error; }
        catch (InvalidOperationException ex)
        {
            foreach (var code in failures) Failure(code, ex);
            Failure("app.start", ex);
            Failure("crash.ui", ex);
            Failure(marker, ex);
        }

        var added = File.ReadAllLines(current).Skip(before).ToArray();
        if (added.Length != stages.Length + 2 * failures.Length || new FileInfo(crash).Length != 0)
            throw new Exception("Handled failure count or section");
        string report = Snapshot(true, false);
        string build = "app.build id=" + BuildId;
        foreach (var line in added)
        {
            if (!Valid(line, false) || Valid(line, true) != line.EndsWith(build, StringComparison.Ordinal) ||
                line.Contains(marker) || !report.Contains(line))
                throw new Exception("Unsafe or missing handled failure");
        }
        if (!added.Take(stages.Length).Select(line => line.Split(' ', 3)[2]).SequenceEqual(stages))
            throw new Exception("Unexpected build marker for a plain event");
        for (int i = 0; i < failures.Length; i++)
        {
            int position = stages.Length + i * 2;
            string module = added[position], failure = added[position + 1];
            string expected = $"{failures[i]} operation {error.HResult:X8} 06";
            if (!module.EndsWith(build, StringComparison.Ordinal) ||
                !failure.StartsWith(module.Replace(build, expected), StringComparison.Ordinal) ||
                !report.Contains(module + Environment.NewLine + failure))
                throw new Exception("Expected matching build marker and handled exception");
        }

        string prefix = "2026-01-01T00:00:00.000Z 1.8.1 ";
        const string metadata = " io 80070002";
        if (!Valid(prefix + "app.error" + metadata, false) ||
            !Valid(prefix + "crash.runtime" + metadata, true) ||
            Valid(prefix + "task.review-error", false) || Valid(prefix + "app.start" + metadata, false) ||
            Valid(prefix + "crash.ui" + metadata, false) || Valid(prefix + "app.error operation BAD", false) ||
            Valid(prefix + "app.error " + marker + " 80070002", false) ||
            Valid(prefix + "app.error" + metadata + string.Concat(Enumerable.Repeat(" 06000001+00000000", 7)), false))
            throw new Exception("Invalid diagnostics schema");
        File.AppendAllText(current, added[^1] + " " + marker + "\n", Encoding.ASCII);
        if (Snapshot(true, false).Contains(marker)) throw new Exception("Malformed report exported");
    }

    private static void CheckTaskTrace(string current)
    {
        const string first = "СинтетическоеЗадание-45", second = "SyntheticTask-88";
        const string a = "ref=AC5AE7BB97AE model=Codex mode=auto phase=";
        const string b = "ref=AEBDA8D9A5F6 model=Classic mode=review phase=";
        int before = File.ReadAllLines(current).Length;
        Task.Run(async () =>
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task late;
            using (BeginTask(first, "Codex", true))
            {
                late = Task.Run(async () => { await release.Task; Event("reply.failed"); });
                await Task.Delay(20);
                Event("task.running");
                using (BeginTask(second, "Classic", false))
                {
                    await Task.Yield();
                    Event("classic.wait");
                    Event("task.completed");
                }
                using (BeginTask(second, second, true)) Event("task.failed");
                Event("app.error");
                Event("task.trace");
                Event("task." + second);
                Codex("standalone", "untrusted", feature: second);
                Codex("connect-get", "win32", code: 5);
                Event("reply.sent");
            }
            release.SetResult();
            await late;
            Event("task.verify");
            ReviewedReply(second, "Classic");
            ReviewedReply(first, second);
            ReviewedReply("", "Codex");
        }).GetAwaiter().GetResult();

        var added = File.ReadLines(current).Skip(before).ToArray();
        if (added.Any(line => line.Contains(first) || line.Contains(second)) ||
            !added.Any(line => line.EndsWith(" task.running", StringComparison.Ordinal)))
            throw new Exception("Raw ID or missing legacy task event");
        string[] phases = [a + "start", a + "task.running", b + "start", b + "classic.wait",
            b + "task.completed", a + "check.connect-get.win32", a + "reply.sent", b + "reply.sent"];
        var traces = added.Where(line => line.Contains(" task.trace ")).ToArray();
        var report = Snapshot(true, false);
        if (traces.Length != phases.Length) throw new Exception("Task context leaked or missing");
        for (int i = 0; i < traces.Length; i++)
        {
            string line = traces[i];
            if (!Valid(line, false) || Valid(line, true) || !report.Contains(line) ||
                !line.Contains(" task.trace " + phases[i] + " elapsedMs=") ||
                (i == 1 && line.EndsWith("=0")) || (i == traces.Length - 1 && !line.EndsWith("=0")))
                throw new Exception("Task reference, phase, mode or elapsed time");
        }

        const string stamp = "2026-01-01T00:00:00.000Z 1.9.0 ";
        const string prefix = stamp + "task.trace ";
        foreach (var code in new[] { "reply.held", "reply.unconfirmed", "reply.failed", "reply.check-history",
            "reply.confirmed-history", "reply.history-unconfirmed", "classic.wait-input", "classic.wait-model",
            "classic.context-refused", "classic.window-timeout", "codex.wait-model", "task.result-ready" })
            if (!Valid(stamp + code, false) || !Valid(prefix + a + code + " elapsedMs=12", false))
                throw new Exception("Missing task reply outcome");
        const string sample = a + "task.running elapsedMs=1";
        string[] invalid = [
            sample.Replace("AC5AE7BB97AE", second), sample.Replace("AC5AE7BB97AE", "ac5ae7bb97ae"),
            sample.Replace("AC5AE7BB97AE", "1234567890123"), sample.Replace("Codex", "other"),
            sample.Replace("auto", "manual"), sample.Replace("task.running", "app.start"),
            a + "task.unknown elapsedMs=0", a + "reply.unknown elapsedMs=0", a + "check.standalone.other elapsedMs=1",
            a + "check.other.ok elapsedMs=0", a + "start elapsedMs=2", sample + " " + second,
            a + "reply.sent elapsedMs=-1", a + "reply.sent elapsedMs=00",
            a + "reply.sent elapsedMs=9223372036854775808"
        ];
        if (!Valid(prefix + a + "status.failed elapsedMs=9223372036854775807", false))
            throw new Exception("Trace duration bound");
        File.AppendAllLines(current, invalid.Select(line => prefix + line), Encoding.ASCII);
        if (Snapshot(true, false) != report) throw new Exception("Forged task trace exported");
    }

    internal static void Check()
    {
        const string secret = "private-text/attachment.txt";
        string events = Folder(false), crashes = Folder(true);
        if (!events.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) ||
            !crashes.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) || events == crashes)
            throw new Exception("Diagnostics require isolated, distinct folders");
        CheckOperations();
        var current = Path.Combine(events, "current.log");
        File.WriteAllText(current, new string('x', FileLimit - 1) + "\n", Encoding.ASCII);
        Event("app.start");
        string build = "app.build id=" + BuildId;
        var startup = File.ReadAllLines(current);
        if (startup.Length != 2 || !startup[0].EndsWith(build) ||
            startup[1] != startup[0].Replace(build, "app.start"))
            throw new Exception("Startup build marker or rotation");
        Event("codex.start");
        Event(secret);
        if (new FileInfo(Path.Combine(events, "previous.log")).Length != FileLimit ||
            File.ReadAllText(current).Contains(secret)) throw new Exception("Report bounds or event allowlist");
        File.AppendAllText(current, File.ReadLines(current).Last() + " " + secret + "\n");
        using (File.Open(current, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Event("codex.success"); // Locked reports must not interrupt the application.
            Codex("probe", "cancelled");
            Failure("app.error", new IOException());
        }
        var crash = Path.Combine(crashes, "current.log");
        File.WriteAllText(crash, "", Encoding.ASCII);
        CheckHandledFailures(current, crash);
        CheckCodex(current);
        CheckTaskTrace(current);
        try { throw new IOException(secret); }
        catch (Exception ex) { Crash(ex, true); Crash(ex, false); }
        finally { Interlocked.Exchange(ref crashing, 0); }
        var records = File.ReadAllLines(crash);
        if (records.Length != 2 || !records[0].EndsWith(build) || records[1].Contains(secret) ||
            !records[1].StartsWith(records[0].Replace(build, "crash.ui io "), StringComparison.Ordinal))
            throw new Exception("Crash data or duplicate");
        File.AppendAllText(crash, records[1] + " " + secret + "\n");
        const string stamp = "2026-01-01T00:00:00.000Z 1.8.2 ";
        const string oldBuild = "app.build id=abcdef0123456789abcdef0123456789";
        if (!Valid(stamp + oldBuild, true) || Valid(stamp + oldBuild + "0", true) ||
            Valid(stamp + oldBuild.Replace("abcdef", "ABCDEF"), false) || Valid(stamp + oldBuild + " " + secret, false))
            throw new Exception("Build ID grammar");
        File.AppendAllText(current, stamp + oldBuild + "\n" + stamp + "app.exit\n", Encoding.ASCII);
        File.AppendAllText(current, stamp + oldBuild + "\n" + stamp + "app.error\n", Encoding.ASCII);
        File.AppendAllText(crash, stamp + oldBuild + "\n" + records[1] + "\n", Encoding.ASCII);
        var report = Snapshot(true, false);
        var failure = Snapshot(false, true);
        string export = Path.Combine(events, "demo.txt");
        Save(export, true, true);
        string both = File.ReadAllText(export);
        string header = "SharedGPT " + VersionNumber + Environment.NewLine;
#if SHARED_GPT_PREVIEW
        header += "Exported by SharedGPT Preview" + Environment.NewLine;
#endif
        foreach (string text in new[] { report, failure, both })
            if (!text.StartsWith(header + "Windows ", StringComparison.Ordinal) ||
                !text.Contains(Environment.NewLine + "BuildId " + BuildId + Environment.NewLine) ||
                !text.Contains(build) || text.Contains(oldBuild))
                throw new Exception("Incorrect diagnostic export header");
        if (failure.Contains("codex.check") || both.Contains("SyntheticRawOutput") ||
            !both.Contains("codex.check stage=connect-get result=win32 code=5") ||
            !both.Contains("codex.check stage=standalone result=nonlocal") ||
            !both.Contains("codex.check stage=analyze result=exit version=0.169.0-alpha.11.1 code=-2147483648"))
            throw new Exception("Incomplete or unsafe Codex diagnostics export");
        if (report.Contains("crash.ui") || failure.Contains("codex.start") || failure.Contains("task.review-error") ||
            !report.Contains("codex.start") || !failure.Contains("crash.ui") ||
            both.Contains(secret) || !both.Contains("codex.start") || !both.Contains("crash.ui") ||
            !both.Contains("task.review-error operation "))
            throw new Exception("Report separation or redaction");
        Console.WriteLine("OK local reports and crashes, rotation, locked file, private data excluded, selective export");
    }
#endif
}
