using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace SharedChat;

internal static partial class CodexSetup
{
    // Match the publisher as well as the app name. Ignore the current directory and PATH.
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    private const string BridgeHash = "7EE7682A9653B24CA9EFC628CDBA095B71892F9E6DB7BEC096FB8E24C280361B";
    private const string Preview13BridgeHash = "356292E8259FC13B335C8DA21FE6B1A757AE7BC8ACE8B5ABB413C0ED81246C07";
    private const string Preview6To12BridgeHash = "6CA9D8656311843CD607CDEFD406A468CD84850A188F8C02DABBE24B5041F101";
    private const string Stable182BridgeHash = "97D48C7E0C82537EE6A57A0D042CE22B74474E3AAAA34BA174E8C3BE87EC0438";
    private const string LegacyBridgeHash = "3AAE188FA5FAF4C5F46E4766FB9710A4438270B6BDB6BE0F931874124E2BB12F";
    private const string PreviousBridgeHash = "5B39E49E3878EEDF6EDB9859220AE96CADABAEDB6B3C4D81662CB87508887EC2";
    private const int MoreSpace = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count,
        [Out] IntPtr[]? packageFullNames, ref uint bufferLength, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, StringBuilder? path);

    internal static string? Locate() => Installed()?.Path;

    internal static CodexCompatibility.Installation? Installed()
    {
        uint count = 0, chars = 0;
        if (GetPackagesByPackageFamily(Family, ref count, null, ref chars, IntPtr.Zero) != MoreSpace ||
            count is 0 or > 1024 || chars is 0 or > 1024 * 1024) return null;
        var packageNames = new IntPtr[count];
        IntPtr buffer = Marshal.AllocHGlobal(checked((int)chars * sizeof(char)));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, packageNames, ref chars, buffer) != 0) return null;
            CodexCompatibility.Installation? latest = null;
            foreach (var pointer in packageNames)
            {
                string? packageName = Marshal.PtrToStringUni(pointer);
                if (packageName == null) continue;
                var parts = packageName.Split('_');
                if (parts.Length < 2 || !Version.TryParse(parts[1], out var version) || version.Revision < 0 ||
                    (latest != null && latest.Package >= version)) continue;
                uint size = 0;
                if (GetPackagePathByFullName(packageName, ref size, null) != MoreSpace || size is 0 or > 32768) continue;
                var path = new StringBuilder((int)size);
                if (GetPackagePathByFullName(packageName, ref size, path) != 0) continue;
                var cli = Path.Combine(path.ToString(), "app", "resources", "codex.exe");
                if (Path.IsPathFullyQualified(cli) && File.Exists(cli)) latest = new(cli, version);
            }
            return latest;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static bool Verified(Stream file, bool previous = false)
    {
        string digest = Convert.ToHexString(SHA256.HashData(file));
        return digest == BridgeHash || (previous && digest is Preview13BridgeHash or Preview6To12BridgeHash or LegacyBridgeHash or PreviousBridgeHash or Stable182BridgeHash);
    }

    private const string Server = "shared-gpt-chat";
    private const string FileName = "SharedGpt.Mcp.exe";
    internal sealed record Move(string Previous, string Destination);

    private static ChatError Custom() => new(L.Pick(
        "В Codex уже есть другое или настроенное вручную подключение shared-gpt-chat. Проверьте его параметры в разделе MCP. Автоперенос недоступен.",
        "Codex has a different or customized shared-gpt-chat entry. Review it in MCP settings. It cannot be moved automatically."));
    private static ChatError Unconfirmed() => new(L.Pick(
        "Не удалось подтвердить путь к модулю. Проверьте shared-gpt-chat в настройках MCP в Codex и повторите подключение.",
        "Could not verify the module path. Check shared-gpt-chat in Codex MCP settings and try connecting again."));

    // Only the exact, enabled stdio shape emitted for our default CLI registration is eligible.
    private static string RegisteredPath(string json, string? currentBridge = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var entry = doc.RootElement;
            if (entry.GetProperty("name").GetString() != Server) throw Custom();
            if (entry.GetProperty("enabled").ValueKind == JsonValueKind.False)
                throw new ChatError(L.Pick("Подключение shared-gpt-chat отключено. Включите его в настройках MCP в Codex и повторите попытку.",
                    "The shared-gpt-chat connection is disabled. Enable it in Codex MCP settings and try again."));
            var transport = entry.GetProperty("transport");
            if (entry.EnumerateObject().Count() != 8 || entry.GetProperty("enabled").ValueKind != JsonValueKind.True ||
                new[] { "disabled_reason", "enabled_tools", "disabled_tools", "startup_timeout_sec" }
                    .Any(name => entry.GetProperty(name).ValueKind != JsonValueKind.Null) ||
                transport.EnumerateObject().Count() != 6 || transport.GetProperty("type").GetString() != "stdio" ||
                transport.GetProperty("args").GetArrayLength() != 0 || transport.GetProperty("env_vars").GetArrayLength() != 0 ||
                transport.GetProperty("env").ValueKind != JsonValueKind.Null || transport.GetProperty("cwd").ValueKind != JsonValueKind.Null)
                throw Custom();
            string path = transport.GetProperty("command").GetString() ?? throw Custom();
            // The longer file-transfer timeout is allowed only for a matching, pinned module.
            // Never migrate a customized entry or discard any configuration options.
            var timeout = entry.GetProperty("tool_timeout_sec");
            if (timeout.ValueKind != JsonValueKind.Null &&
                (currentBridge == null || !string.Equals(path, currentBridge, StringComparison.OrdinalIgnoreCase) ||
                 timeout.ValueKind != JsonValueKind.Number || !timeout.TryGetDouble(out double seconds) || seconds != 600))
                throw Custom();
            return path;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { throw Custom(); }
    }

    // 'mcp get' can omit custom TOML options. Accept only the simple stanza produced by 'mcp add'.
    // Do not try to edit or serialize the config, or interpret ambiguous multiline/escaped keys.
    private static bool StandardEntry(IEnumerable<string> lines, string path)
    {
        bool inEntry = false, found = false;
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.Contains("'''") || line.Contains("\"\"\"")) return false;
            if (inEntry && !found && line == $"command = '{path}'")
            {
                found = true;
                continue;
            }
            if (!inEntry && !found && line == "[mcp_servers.shared-gpt-chat]")
            {
                inEntry = true;
                continue;
            }
            if (line.Contains(Server, StringComparison.OrdinalIgnoreCase)) return false;
            int equals = line.IndexOf('=');
            string key = equals < 0 || line.StartsWith('[') ? line : line[..equals];
            if (key.Contains("\\u", StringComparison.OrdinalIgnoreCase) && key.Contains('"')) return false;
            if (line.StartsWith('[')) inEntry = false;
            if (inEntry) return false;
        }
        return found;
    }

    private static void RequireStandardEntry(string path)
    {
        string home = Environment.GetEnvironmentVariable("CODEX_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        string file = Path.Combine(home, "config.toml");
        try
        {
            if (!Path.IsPathFullyQualified(home) || new FileInfo(file).Length > 8 * 1024 * 1024 ||
                !StandardEntry(File.ReadLines(file, new UTF8Encoding(false, true)), path))
                throw Custom();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { throw Custom(); }
    }

    private static bool LocalPath(string path)
    {
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.Any(c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator) ||
            !string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase)) return false;
        var invalid = Path.GetInvalidFileNameChars();
        return path[3..].Split('\\').All(part => part.Length > 0 && part.IndexOfAny(invalid) < 0 &&
            !part.EndsWith('.') && !part.EndsWith(' '));
    }

    private static FileStream LockBridge(string path, bool previous)
    {
        if (!LocalPath(path)) throw Custom();
        try
        {
            string current = path[..3];
            if (new DriveInfo(current).DriveType is not (DriveType.Fixed or DriveType.Removable)) throw Custom();
            foreach (string part in path[3..].Split('\\'))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw Custom();
            }
            var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (stream.Length <= 1024 * 1024 && Verified(stream, previous)) return stream;
                if (previous) throw Custom();
                throw new ChatError(L.Pick("Версия модуля Codex отличается. Переустановите программу из одного комплекта.",
                    "The Codex module does not match this app. Reinstall both files from the same package."));
            }
            catch { stream.Dispose(); throw; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ChatError(previous
                ? L.Pick("Прежний модуль недоступен. Восстановите его или проверьте старую запись shared-gpt-chat в настройках MCP в Codex. Путь не изменён.",
                    "Cannot access the previous module. Restore it or review the old shared-gpt-chat entry in Codex MCP settings. The path was not changed.")
                : L.Pick("Не удаётся открыть SharedGpt.Mcp.exe рядом с программой. Установите полный комплект.",
                    "Cannot open SharedGpt.Mcp.exe next to the app. Install the complete package."));
        }
    }

    private static async Task<string?> Invoke(string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        string stage = args switch
        {
            ["mcp", "get", ..] => "connect-get",
            ["mcp", "add", ..] => "connect-add",
            _ => "bridge"
        };
        using var process = CodexCompatibility.Start(start, stage);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(output, process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token),
                process.WaitForExitAsync(deadline.Token)).WaitAsync(deadline.Token);
            if (process.ExitCode == 0) return await output;
            // "mcp get" also returns non-zero for a missing entry on first connect.
            if (stage == "connect-get")
            {
                LocalReports.Codex(stage, "exit", code: process.ExitCode);
                return null;
            }
            throw CodexCompatibility.Error(stage, "exit", code: process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw CodexCompatibility.Error(stage, "timeout");
        }
    }

    // Called only by the two explicit confirmation buttons. No setup work at startup.
    internal static async Task<Move?> Connect(ClientSettings settings, Move? confirmed = null)
    {
        using var app = await Task.Run(() => CodexExecutable.Open(settings, false, CancellationToken.None));
        return await ConnectCore(app.Path, Path.Combine(AppContext.BaseDirectory, FileName), confirmed);
    }

    private static async Task<Move?> ConnectCore(string cli, string bridge, Move? confirmed)
    {
        using var destination = LockBridge(bridge, false);
        var entry = await Invoke(cli, "mcp", "get", Server, "--json");
        string? previous = entry == null ? null : RegisteredPath(entry, bridge);
        if (confirmed == null && (previous == null || string.Equals(previous, bridge, StringComparison.OrdinalIgnoreCase)))
        {
            // First-time and repeat connections retain the pinned bridge's own conflict checks.
            if (await Invoke(bridge, "--connect", cli) == null) throw Unconfirmed();
            return null;
        }
        if (previous == null) throw Unconfirmed();
        var move = new Move(previous, bridge);
        if (confirmed != null && confirmed != move)
            throw new ChatError(L.Pick("Настройки Codex изменились. Начните подключение заново.",
                "Codex settings changed. Start connecting again."));
        if (string.Equals(previous, bridge, StringComparison.OrdinalIgnoreCase)) throw Unconfirmed();
        using var source = LockBridge(previous, true);
        RequireStandardEntry(previous);
        if (confirmed == null) return move;

        // Both binaries and the original settings have just been rechecked. Never remove the old entry first.
        if (await Invoke(cli, "mcp", "add", Server, "--", bridge) == null) throw Unconfirmed();
        var after = await Invoke(cli, "mcp", "get", Server, "--json") ?? throw Unconfirmed();
        if (!string.Equals(RegisteredPath(after), bridge, StringComparison.OrdinalIgnoreCase) ||
            await Invoke(bridge, "--connect", cli) == null) throw Unconfirmed();
        return null;
    }
}

public partial class MainWindow
{
    private Task ConfirmCodex()
    {
        Dialog(L.Pick("Подключить Codex?", "Connect Codex?"),
            L.Pick("В настройках Codex появится модуль shared-gpt-chat. Он сможет читать доступные вам чаты и отправлять сообщения и файлы от вашего имени по вашему запросу.\n\nСохраните папку с программой на месте.",
                "This adds shared-gpt-chat to your Codex settings. When you ask, it can read your chats and send messages and files on your behalf.\n\nKeep the app folder in its current location."),
            L.Pick("Подключить", "Connect"), () => ConnectCodex(null));
        return Task.CompletedTask;
    }

    private async Task ConnectCodex(CodexSetup.Move? confirmed)
    {
        var move = await CodexSetup.Connect(preferences.Copy(), confirmed);
        if (move != null)
        {
            Dialog(L.Pick("Перенести подключение Codex?", "Move the Codex connection?"),
                L.Pick("Оба модуля проверены. Изменится путь в Codex. Прежняя папка останется на месте.",
                    "Both modules were verified. Only the Codex path will change. The old folder will stay in place.") +
                L.Pick("\n\nПрежний путь\n", "\n\nCurrent path\n") + move.Previous +
                L.Pick("\n\nНовый путь\n", "\n\nNew path\n") + move.Destination,
                L.Pick("Перенести", "Move"), () => ConnectCodex(move));
            return;
        }
        Dialog(L.Pick("Codex подключён", "Codex connected"),
            (confirmed == null ? "" : L.Pick("Перезапустите Codex, чтобы применить новый путь.\n\n",
                "Restart Codex to use the new path.\n\n")) +
            L.Pick("Откройте новый диалог в Codex и попросите показать ваши чаты в «Общем чате GPT».\n\nЧтобы отключить модуль, запустите «Отключить Codex.cmd» в папке программы.",
                "Open a new conversation in Codex and ask it to list your chats in Shared GPT Chat.\n\nTo disconnect, run “Disconnect Codex.cmd” from the app folder."),
            L.Pick("Готово", "Done"), () => { Dismiss(); return Task.CompletedTask; });
        Alternate.Visibility = Visibility.Collapsed;
    }
}
