#if SHARED_GPT_SMOKE
using System.IO;
using System.Runtime.InteropServices;

namespace SharedChat;

internal static class CompatibilityChecks
{
    private static void CheckDiscovery()
    {
        var temp = Directory.CreateTempSubdirectory("sharedgpt-private-test-");
        try
        {
            string profile = Path.Combine(temp.FullName, "Пользователь Тест");
            string local = Path.Combine(profile, "AppData", "Local");
            string roaming = Path.Combine(profile, "AppData", "Roaming");
            string npm = Path.Combine(roaming, "npm", "node_modules", "@openai");
            string installer = Path.Combine(local, @"Programs\OpenAI\Codex\bin\codex.exe");
            string bin = Path.Combine(local, @"OpenAI\Codex\bin");
            string first = Path.Combine(bin, "0123456789abcdef", "codex.exe");
            string second = Path.Combine(bin, "FEDCBA9876543210", "codex.exe");
            string vendor = @"vendor\x86_64-pc-windows-msvc\bin\codex.exe";
            string nested = Path.Combine(npm, @"codex\node_modules\@openai\codex-win32-x64", vendor);
            string hoisted = Path.Combine(npm, "codex-win32-x64", vendor);
            string bundled = Path.Combine(npm, "codex", vendor);
            string arm = Path.Combine(npm, @"codex-win32-arm64\vendor\aarch64-pc-windows-msvc\bin\codex.exe");
            static void Fake(string path, string content = "unsigned private-test")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }
            void Expect(Architecture architecture, params string[] expected)
            {
                if (!CodexExecutable.Discover(local, roaming, profile, architecture).SequenceEqual(expected))
                    throw new Exception("Unexpected Codex CLI discovery");
            }
            string log = Path.Combine(LocalReports.Folder(false), "current.log");
            string[] Failures() => File.Exists(log) ? File.ReadLines(log)
                .Where(line => line.Contains("codex.check stage=standalone ")).ToArray() : [];
            var before = Failures();
            Fake(Path.Combine(profile, ".codex", "codex.exe"));
            Fake(Path.Combine(roaming, "Codex", "codex.exe"));
            Fake(Path.Combine(roaming, "npm", "codex.cmd"));
            Fake(Path.Combine(temp.FullName, "Другой профиль", @"AppData\Local\Programs\OpenAI\Codex\bin\codex.exe"));
            Fake(Path.Combine(bin, "0123456789abcde", "codex.exe"));
            Fake(Path.Combine(bin, "0123456789abcdef0", "codex.exe"));
            Fake(Path.Combine(bin, "abcdefg012345678", "codex.exe"));
            Fake(Path.Combine(bin, "1000000000000000", "ChatGPT.exe"));
            Fake(Path.Combine(bin, "2000000000000000", "nested", "codex.exe"));
            Directory.CreateDirectory(Path.Combine(bin, "3000000000000000", "codex.exe"));
            Fake(Path.Combine(bin, "4000000000000000"));
            Fake(arm);
            Expect(Architecture.X64);
            Expect(Architecture.Arm64, arm);
            Fake(second, "private-test second binary");
            Expect(Architecture.X64, second);
            Fake(first, "private-test first binary");
            Expect(Architecture.X64, first, second);
            Fake(nested);
            Expect(Architecture.X64, first, second, nested);
            Fake(installer);
            Fake(hoisted);
            Fake(bundled);
            Expect(Architecture.X64, installer, first, second, nested, hoisted, bundled);
            Expect(Architecture.Arm64, installer, first, second, arm);
            for (int i = 0; i < 33; i++) Directory.CreateDirectory(Path.Combine(bin, $"extra-{i}"));
            Expect(Architecture.X64, installer, nested, hoisted, bundled);
            if (CodexExecutable.Discover("", "", "", Architecture.X64).Length != 0 ||
                CodexExecutable.Discover("relative", ".", profile, Architecture.X64).Length != 0)
                throw new Exception("A missing profile must never fall back to the working directory");
            if (!Failures().SequenceEqual(before))
                throw new Exception("Passive discovery logged a failure for an unselected candidate");

            var selection = new ClientSettings { UseStandaloneCodex = true,
                CodexCliPath = Path.Combine(bin, "3000000000000000", "codex.exe") };
            try
            {
                using var result = CodexExecutable.Open(selection, true, default);
                throw new Exception("A directory was accepted as an executable");
            }
            catch (ChatError ex) when (!ex.Message.Contains("private-test") && !ex.Message.Contains(profile)) { }
            if (Failures().LastOrDefault()?.Contains("result=nonlocal") != true || Failures().SequenceEqual(before))
                throw new Exception("Explicit CLI validation should record its own failure");
            selection.CodexCliPath = second;
            try
            {
                using var result = CodexExecutable.Open(selection, true, default);
                throw new Exception("Discovery bypassed Authenticode verification");
            }
            catch (ChatError ex) when (!ex.Message.Contains("private-test") && !ex.Message.Contains(profile)) { }
        }
        finally { temp.Delete(recursive: true); }
        Console.WriteLine("OK silent Codex CLI discovery for isolated Windows profiles, installer, versioned bin, npm, language and architecture");
    }

    internal static void Run(string all)
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new Exception("Codex compatibility: " + reason);
        }

        static void Reject(Action operation, string? expected = null)
        {
            try { operation(); }
            catch (ChatError ex)
            {
                Check(!ex.Message.Contains("private-test") && (expected == null || ex.Message.Contains(expected)),
                    "wrong failure or leaked data");
                return;
            }
            throw new Exception("Codex compatibility: accepted an unsafe or malformed profile");
        }

        CheckDiscovery();
        var original = new ClientSettings();
        var copy = original.Copy();
        copy.UseStandaloneCodex = true;
        copy.CodexCliSha256 = new string('A', 64);
        copy.CodexCliPath = @"C:\private-test\codex.exe";
        Check(!original.UseStandaloneCodex && copy.Copy().CodexCliPath == copy.CodexCliPath &&
            copy.Copy().CodexCliSha256 == copy.CodexCliSha256, "CLI preferences");
        foreach (var path in new[] { @"\\private-test\disk\codex.exe", "codex.exe", @"\codex.exe",
            @"C:\private-test\..\codex.exe", @"C:\private-test\shell.cmd", @"\\?\C:\private-test\codex.exe",
            @"C:\private-test:a\codex.exe", @"C:private-test\codex.exe", @"..\codex.exe" })
        {
            copy.CodexCliPath = path;
            Reject(() => CodexExecutable.Open(copy, true, default).Dispose());
        }
        var temp = System.IO.Directory.CreateTempSubdirectory("sharedgpt-private-test-");
        copy.CodexCliPath = System.IO.Path.Combine(temp.FullName, "codex.exe");
        try
        {
            Reject(() => CodexExecutable.Open(copy, false, default).Dispose());
            System.IO.File.WriteAllText(copy.CodexCliPath, "unsigned private-test");
            Reject(() => CodexExecutable.Open(copy, false, default).Dispose());
            Reject(() => CodexExecutable.Open(copy, true, default).Dispose());
            try
            {
                CodexExecutable.Open(copy, true, new CancellationToken(true)).Dispose();
                throw new Exception("cancelled verification succeeded");
            }
            catch (OperationCanceledException) { }
        }
        finally
        {
            System.IO.File.Delete(copy.CodexCliPath);
            temp.Delete();
        }
        Console.WriteLine("OK Codex CLI selection, local path, signature, cancellation and pin fail closed");
        foreach (var version in new[] { "0.147.0", "0.178.0-alpha.5", "0.169.0-alpha.11.1", "0.176.1", "0.170.0-rc.1" })
            Check(CodexCompatibility.ParseVersion($"codex-cli {version}\r\n") == version, "version");
        foreach (var invalid in new[] { "", "0.158.0", "codex-cli 0.145.000", "codex-cli 0.145",
                     "codex-cli 0.158.0\nprivate-test", "codex-cli 0.1.0-private-test", "codex-cli 1.0.0.0", "codex-cli 0.169.0-alpha.11.1.2", "codex-cli 0.169.0-alpha.01.1" })
            Reject(() => CodexCompatibility.ParseVersion(invalid));

        const string help = "  --ignore-user-config\n--ephemeral  --skip-git-repo-check  --json";
        CodexCompatibility.CheckHelp("0.158.0", help);
        foreach (var arg in help.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            Reject(() => CodexCompatibility.CheckHelp("0.158.0", help.Replace(arg, arg + "-private-test")), arg);
        CodexCompatibility.VerifyServers("0.158.0", "[]");
        foreach (string value in new[] { "[{\"name\":\"private-test\"}]", "{}", "bad private-test" })
            Reject(() => CodexCompatibility.VerifyServers("0.158.0", value));

        var later = new Dictionary<string, int>
        {
            ["browser_annotation_api"] = 161, ["multi_env_copy_file"] = 164,
            ["mcp_connection_sharing"] = 166, ["config_tools"] = 176
        };
        static string Rows(IEnumerable<string> keys) => string.Join("\r\n", keys.Select(x => x + "  under development  false"));
        foreach (var minor in new[] { 158, 159, 160, 161, 163, 164, 165, 166, 175, 176, 178 })
        {
            string version = $"0.{minor}.0";
            var flags = AgentExecution.Disabled.Where(key => later.GetValueOrDefault(key) <= minor).ToArray();
            string frozen = Rows(flags);
            var profile = CodexCompatibility.Select(version, frozen.Replace("false", "true"));
            CodexCompatibility.Verify(profile, frozen);
            Check(profile.Flags.SequenceEqual(flags) && profile.Legacy == (minor < 176), "legacy profile");
            foreach (var command in new[] { AgentExecution.Command.Restricted, AgentExecution.Command.Servers, AgentExecution.Command.Analyze })
            {
                var info = AgentExecution.StartInfo("codex.exe", "workspace", command, "probe", profile);
                var args = info.ArgumentList;
                Check(args.Select((v, i) => (v, i)).Where(x => x.v == "--disable")
                    .Select(x => args[x.i + 1]).SequenceEqual(flags), "probe and execution diverged");
                Check(args.Contains("permissions.sharedgpt.network.enabled=false") && args.Contains("mcp_servers={}") &&
                    args.Contains("web_search=\"disabled\"") && !args.Contains("--sandbox"), "weaker config");
            }
            foreach (var key in flags)
            {
                var missing = Rows(flags.Where(k => k != key));
                Reject(() => CodexCompatibility.Select(version, missing), key);
                Reject(() => CodexCompatibility.Verify(profile, missing), key);
            }
            Reject(() => CodexCompatibility.Verify(profile, frozen.Replace("false", "true")), "shell_tool");
            Reject(() => CodexCompatibility.Select(version, frozen + "\nview_image stable false"), "view_image");
            Reject(() => CodexCompatibility.Select(version, frozen.Replace("under development", "removed")));
            Reject(() => CodexCompatibility.Verify(profile, frozen.Replace("false", "private-test")));
            if (minor < 176) Reject(() => CodexCompatibility.Verify(profile, all));
        }
        var backport = CodexCompatibility.Select("0.158.1", all);
        Check(!backport.Legacy, "all advertised flags must be verified, even in a backport");
        CodexCompatibility.Verify(backport, all);
        foreach (var old in new[] { "0.145.0", "0.147.0", "0.157.1", "0.158.0-alpha.1" })
            Reject(() => CodexCompatibility.Select(old, all), "0.158.0");
        foreach (var stage in new[] { "unexpected", "stable extra", "development", "removed", "under maintenance" })
        {
            string invalid = all.Replace("shell_tool  stable", "shell_tool  " + stage);
            Reject(() => CodexCompatibility.Select("0.178.0", invalid), "shell_tool");
            Reject(() => CodexCompatibility.Verify(backport, invalid), "shell_tool");
        }
        Reject(() => CodexCompatibility.Select("1.0.0", all.Replace("config_tools", "absent")), "config_tools");
        Reject(() => CodexCompatibility.Select("0.178.0", ""));
        foreach (var command in new[] { AgentExecution.Command.Features, AgentExecution.Command.Help, AgentExecution.Command.Version })
        {
            var info = AgentExecution.StartInfo("codex.exe", "workspace", command, "empty");
            Check(info.Environment["CODEX_HOME"] == "empty" && !info.ArgumentList.Contains("--disable") &&
                !info.ArgumentList.Contains("-") && !info.Environment.ContainsKey("OPENAI_API_KEY"), "unrestricted inventory");
        }
        Console.WriteLine("OK Codex CLI version detection, 11 feature profiles, fail-closed checks, private diagnostics");
    }
}
#endif
