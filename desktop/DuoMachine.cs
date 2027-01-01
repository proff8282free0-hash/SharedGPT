using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace SharedChat;

internal static class DuoMachine
{
    // Display stays in the owner's confirmation dialog. A copied or fabricated
    // record cannot supply the actual operation or reuse an earlier approval.
    internal sealed record Plan(string Display)
    {
        public override string ToString() => "Local .NET operation";
    }

    private sealed record Request(string Folder, string Project, bool Test, string Identity);
    private static readonly ConditionalWeakTable<Plan, Request> Pending = new();
    private static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolderOption.DoNotVerify);
    private static readonly string Host = Path.Combine(Programs, "dotnet", "dotnet.exe");

    internal static string Versions()
    {
        // Only numeric fields from two known files and version keys from the
        // standard Python and .NET installers. Never search PATH or invoke tools.
        static Version? FileVersion(string relative)
        {
            try
            {
                string path = Path.Combine(Programs, relative);
                using var pins = new Pins();
                pins.Open(path);
                var info = FileVersionInfo.GetVersionInfo(path);
                return info.FileMajorPart > 0 ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) : null;
            }
            catch (Exception) { return null; }
        }
        static Version? Registered(RegistryKey hive, string path, bool sdk = false)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key == null) return null;
                var names = sdk ? key.GetValueNames() : key.GetSubKeyNames();
                return names.Where(s => Regex.IsMatch(s, @"\A[0-9]{1,2}\.[0-9]{1,3}(\.[0-9]{1,4})?\z"))
                    .Select(Version.Parse).Max();
            }
            catch (Exception) { return null; }
        }
        const string python = @"SOFTWARE\Python\PythonCore";
        string Known(Version? version) => version?.ToString() ?? L.Pick("нет данных", "unknown");
        var py = new[] { Registered(Registry.CurrentUser, python), Registered(Registry.LocalMachine, python) }.Max();
        var sdk = Registered(Registry.LocalMachine, @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sdk", true);
        return "Git " + Known(FileVersion(@"Git\cmd\git.exe")) + " · Python " + Known(py) +
            " · Node.js " + Known(FileVersion(@"nodejs\node.exe")) + " · .NET SDK " + Known(sdk);
    }

    private static void CheckOwner()
    {
        using var user = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new ChatError(L.Pick("Откройте программу без прав администратора.",
                "Open the app without administrator privileges."));
    }

    private static bool ValidPath(string path) =>
        path is { Length: > 3 and < 260 } && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        path[3..].Split('\\').All(s => s.Length > 0 && s[0] != ' ' && s[^1] is not (' ' or '.') &&
            s.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')' or '+') &&
            !Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) && Path.GetFullPath(path) == path;

    private static bool MatchesFolder(string folder, string project) =>
        ValidPath(folder) && ValidPath(project) && Path.GetDirectoryName(project) == folder &&
        Path.GetFileName(project)[0] != '.' && Path.GetExtension(project).Equals(".csproj", StringComparison.OrdinalIgnoreCase);

    internal static Plan Prepare(string folder, string project, bool test)
    {
        CheckOwner();
        if (!MatchesFolder(folder, project))
            throw new ChatError(L.Pick("Выберите .csproj непосредственно в выбранной локальной папке.",
                "Select a .csproj directly inside the selected local folder."));
        try
        {
            using var pins = new Pins();
            string identity = pins.Snapshot(project);
            var request = new Request(folder, project, test, identity);
            var start = Command(request);
            string arguments = string.Join(" ", start.ArgumentList.Select(arg => arg == project ? "\"" + arg + "\"" : arg));
            var plan = new Plan(L.Pick("Рабочая папка", "Working directory") + "\n" + folder +
                "\n\n\"" + start.FileName + "\" " + arguments);
            Pending.Add(plan, request);
            return plan;
        }
        catch (Exception)
        {
            throw new ChatError(L.Pick("Проверьте доступ к проекту и .NET в Program Files. Ссылки и сетевые пути запрещены.",
                "Check the project and .NET in Program Files. Links and network paths are not allowed."));
        }
    }

    private static ProcessStartInfo Command(Request request)
    {
        var start = new ProcessStartInfo(Host)
        {
            WorkingDirectory = request.Folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(request.Test ? "test" : "build");
        start.ArgumentList.Add(request.Project);
        start.ArgumentList.Add("--no-restore");
        start.ArgumentList.Add("--disable-build-servers");
        start.Environment.Clear();
        foreach (string key in new[] { "SystemRoot", "WINDIR", "USERPROFILE", "APPDATA", "LOCALAPPDATA",
                     "ProgramData", "ProgramFiles", "USERNAME", "TEMP", "TMP", "USERDOMAIN" })
            if (Environment.GetEnvironmentVariable(key) is string value) start.Environment[key] = value;
        start.Environment["PATH"] = Path.GetDirectoryName(Host) + ";" + Environment.SystemDirectory;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["UseSharedCompilation"] = "false";
        return start;
    }

    private static Request Consume(Plan plan)
    {
        if (!Pending.TryGetValue(plan, out var request) || !Pending.Remove(plan))
            throw new ChatError(L.Pick("Выберите проект и подтвердите операцию заново.",
                "Select the project and confirm the operation again."));
        return request;
    }

    internal static async Task<string> Run(Plan plan, CancellationToken token)
    {
        var request = Consume(plan);
        token.ThrowIfCancellationRequested();
        CheckOwner();
        using var pins = new Pins();
        try
        {
            if (!MatchesFolder(request.Folder, request.Project) || pins.Snapshot(request.Project) != request.Identity)
                throw new IOException();
        }
        catch (Exception)
        {
            throw new ChatError(L.Pick("Проект или .NET изменился либо недоступен. Выберите проект заново.",
                "The project or .NET changed or is unavailable. Select the project again."));
        }

        try
        {
            using var process = new Process { StartInfo = Command(request) };
            token.ThrowIfCancellationRequested();
            if (!process.Start()) throw new IOException();
            try
            {
                process.StandardInput.Close();
                var output = ReadCounts(process.StandardOutput, token);
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                await Task.WhenAll(output, errors).WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                string summary = $"dotnet {(request.Test ? "test" : "build")} --no-restore · " +
                    L.Pick("код выхода ", "exit code ") + process.ExitCode;
                return request.Test ? summary + " · " + await output.ConfigureAwait(false) : summary;
            }
            catch
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().ConfigureAwait(false);
                }
                throw;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            throw new ChatError(L.Pick("Не удалось завершить операцию .NET. Проверьте проект локально.",
                "Could not finish the .NET operation. Check your project locally."));
        }
    }

    // Treat build output as untrusted. Keep a bounded window, never include
    // arbitrary output in a report, and never infer test success from exit 0.
    private static readonly Regex Counts = new(
        @"^(?:Passed!|Failed!)\s*-\s*Failed:\s*([0-9]{1,7}),\s*Passed:\s*([0-9]{1,7}),\s*Skipped:\s*([0-9]{1,7}),\s*Total:\s*([0-9]{1,7})(?:,|$)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static async Task<string> ReadCounts(TextReader reader, CancellationToken token)
    {
        char[] buffer = new char[4096];
        var line = new StringBuilder(256);
        long total = 0, passed = 0, failed = 0, skipped = 0;
        bool found = false;
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            for (int i = 0; i < read || (read == 0 && i == 0); ++i)
            {
                if (read > 0 && buffer[i] is not ('\r' or '\n'))
                {
                    if (line.Length < 256) line.Append(buffer[i]);
                    continue;
                }
                var match = Counts.Match(line.ToString());
                line.Clear();
                if (!match.Success) continue;
                int Count(int n) => int.Parse(match.Groups[n].Value, System.Globalization.CultureInfo.InvariantCulture);
                int f = Count(1), p = Count(2), s = Count(3), n = Count(4);
                if (f + p + s != n) continue;
                found = true;
                total += n;
                passed += p;
                failed += f;
                skipped += s;
            }
            if (read == 0) break;
        }
        return found ? L.Pick($"По отчёту тестов {total}, пройдено {passed}, ошибок {failed}, пропущено {skipped}",
            $"Reported tests {total}, passed {passed}, failed {failed}, skipped {skipped}") :
            L.Pick("Количество тестов не подтверждено", "Test count unconfirmed");
    }

    // Pin ancestors from the volume down without following links. Keep read-only
    // file handles open until dotnet exits so the approved files cannot be swapped.
    private sealed class Pins : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        private readonly StringBuilder identity = new();

        internal SafeFileHandle Open(string path)
        {
            if (!ValidPath(path) || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) throw new IOException();
            string current = path[..3];
            foreach (var part in path[3..].Split('\\'))
            {
                current = Path.Combine(current, part);
                bool dir = current != path;
                const uint noFollow = 0x200000, directory = 0x2000000;
                var file = CreateFileW(current, dir ? 0x80u : 0x80000000u, dir ? 3u : 1u,
                    IntPtr.Zero, 3, noFollow | (dir ? directory : 0), IntPtr.Zero);
                handles.Add(file);
                var actual = new StringBuilder(512);
                if (file.IsInvalid || GetFileType(file) != 1 || !GetFileInformationByHandle(file, out var info) ||
                    info.Attributes.HasFlag(FileAttributes.Directory) != dir ||
                    (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0 ||
                    (!dir && info.Links != 1) || GetFinalPathNameByHandleW(file, actual, 512, 0) is 0 or >= 512 ||
                    !actual.ToString().Equals(@"\\?\" + current, StringComparison.OrdinalIgnoreCase)) throw new IOException();
                identity.Append($"{info.Volume:X8}{info.High:X8}{info.Low:X8}{info.Created:X16}/");
            }
            return handles[^1];
        }

        internal string Snapshot(string project)
        {
            foreach (string path in new[] { project, Host })
            {
                var file = Open(path);
                long size = RandomAccess.GetLength(file);
                if (size is < 1 or > 8 * 1024 * 1024) throw new IOException();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[65536];
                for (long offset = 0; offset < size;)
                {
                    int read = RandomAccess.Read(file, buffer, offset);
                    if (read == 0) throw new IOException();
                    hash.AppendData(buffer, 0, read);
                    offset += read;
                }
                identity.Append(Convert.ToHexString(hash.GetHashAndReset()));
            }
            return identity.ToString();
        }

        public void Dispose()
        {
            for (int i = handles.Count - 1; i >= 0; --i) handles[i].Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Info
    {
        public FileAttributes Attributes;
        public long Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, High, Low;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle file);

#if SHARED_GPT_SMOKE
    internal static void SelfTest()
    {
        const string folder = @"C:\Test folder";
        string project = folder + @"\Проект.csproj";
        if (!MatchesFolder(folder, project)) throw new Exception("Valid local selection rejected");
        foreach (var bad in new[] { "local.csproj", @"\\host\share\x.csproj", @"\\?\C:\Test folder\x.csproj",
                     folder + @"\..\x.csproj", folder + @"\dir\x.csproj", folder + @"\NUL.csproj",
                     project + ":x.csproj", project + ".exe", project + " --build", folder + "\\A\u202E.csproj" })
            if (MatchesFolder(folder, bad)) throw new Exception("Invalid project path accepted");
        var request = new Request(folder, project, true, "");
        var command = Command(request);
        if (command.UseShellExecute || command.FileName != Host || command.WorkingDirectory != folder ||
            !command.ArgumentList.SequenceEqual(new[] { "test", project, "--no-restore", "--disable-build-servers" }))
            throw new Exception("Unexpected local command");
        var plan = new Plan("local");
        Pending.Add(plan, request);
        static void Reject(Plan candidate)
        {
            try { Consume(candidate); }
            catch (ChatError) { return; }
            throw new Exception("Unapproved or reused plan accepted");
        }
        Reject(plan with { });
        Consume(plan);
        Reject(plan);
        const string raw = "private-path\nPassed! - Failed: 0, Passed: 12, Skipped: 1, Total: 13, Duration: private-path";
        string counts = ReadCounts(new StringReader(raw), default).GetAwaiter().GetResult();
        if (counts.Contains("private-path") || !counts.Contains("13")) throw new Exception("Unsafe test summary");
        Console.WriteLine("PASS DuoMachine path, fixed command, one-use plan and numeric summary");
    }
#endif
}
