using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SharedChat;

// The settings check and real tasks use the same local-only probes. A probe
// never gets a prompt, the user's CODEX_HOME, or the user's MCP configuration.
internal static class CodexCompatibility
{
    internal sealed record Installation(string Path, Version Package);
    internal sealed record Profile(string Version, IReadOnlyList<string> Flags)
    {
        internal bool Legacy => Flags.Count != AgentExecution.Disabled.Count;
    }

    internal static string PackageLabel(ClientSettings settings)
    {
        if (settings.UseStandaloneCodex)
            return L.Pick("Отдельный Codex CLI. Версию и подпись покажет проверка.",
                "Standalone Codex CLI. Run the check to verify its signature and version.");
        var app = CodexSetup.Installed();
        return app == null ? L.Pick("Codex для Windows не найден", "Codex for Windows not found")
            : L.Pick($"Приложение Codex {app.Package}", $"Codex app {app.Package}");
    }

    internal static Installation RequireInstallation()
    {
        try
        {
            if (CodexSetup.Installed() is { } app)
            {
                LocalReports.Codex("package", "ok", app.Package.ToString());
                return app;
            }
        }
        catch (Win32Exception ex) { throw Error("package", "win32", code: ex.NativeErrorCode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { throw Error("package", "io"); }
        LocalReports.Event("codex.cli-missing");
        throw Error("package", "missing");
    }

    internal static Task<string> CheckAsync(ClientSettings settings, CancellationToken token) => Task.Run(async () =>
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            using var app = CodexExecutable.Open(settings, true, limit.Token);
            var profile = await AgentExecution.Preflight(app.Path, limit.Token);
            limit.Token.ThrowIfCancellationRequested();
            settings.CodexCliSha256 = app.Sha256;
            var mode = profile.Legacy
                ? L.Pick("Режим совместимости", "Compatibility mode")
                : L.Pick("Стандартный режим", "Standard mode");
            return (settings.UseStandaloneCodex ? L.Pick("Подпись OpenAI проверена. ", "OpenAI signature verified. ") : "") +
                L.Pick($"Codex CLI {profile.Version}. {mode}. Проверки ограничений пройдены. Вход и ответ модели не проверялись.",
                $"Codex CLI {profile.Version}. {mode}. Restrictions verified. Sign-in and model responses were not tested.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw Error("probe", "timeout"); }
    }, token);

    internal static string ParseVersion(string output)
    {
        // Do not display arbitrary output or copy it to a report.
        const string n = @"(?:0|[1-9][0-9]{0,4})";
        var match = output.Length <= 80 ? Regex.Match(output.Trim(),
            @"\A(?:codex-cli|codex) (" + n + @"(?:\." + n + @"){2}(?:-(?:alpha|beta|rc)(?:\." + n + @"){0,2})?)\z") : Match.Empty;
        if (!match.Success || match.Groups[1].Length > 30) throw Error("version", "invalid");
        return match.Groups[1].Value;
    }

    internal static void CheckHelp(string version, string help)
    {
        var options = help.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var option in new[] { "--ignore-user-config", "--ephemeral", "--skip-git-repo-check", "--json" })
            if (!options.Contains(option, StringComparer.Ordinal))
                throw Error("help", "unsupported", version, option: option);
    }

    // Only allow omissions of later additions on older release lines. If an
    // older build advertises such a feature we still disable and verify it.
    private static bool Predates(string key, Version v) => v.Major == 0 && v.Minor >= 158 && key switch
    {
        "config_tools" => v.Minor < 176,
        "browser_annotation_api" => v.Minor < 161,
        "multi_env_copy_file" => v.Minor < 164,
        "mcp_connection_sharing" => v.Minor < 166,
        _ => false
    };

    internal static Profile Select(string version, string inventory)
    {
        var parsed = Version.Parse(version.Split('-')[0]);
        // Earlier CLIs may still advertise file-editing tools even with a
        // read-only profile. Feature names alone cannot attest those releases.
        if (parsed < new Version(0, 158, 0) || parsed == new Version(0, 158, 0) && version.Contains('-'))
            throw Error("features", "unsupported", version);
        var rows = ReadFlags(inventory, "features", version);
        var required = new List<string>();
        foreach (string key in AgentExecution.Disabled)
        {
            if (rows.ContainsKey(key)) required.Add(key);
            else if (!Predates(key, parsed)) throw Error("features", "missing", version, feature: key);
        }
        return new(version, required.AsReadOnly());
    }

    internal static void Verify(Profile profile, string restricted)
    {
        var rows = ReadFlags(restricted, "restricted", profile.Version);
        foreach (string key in AgentExecution.Disabled)
        {
            bool expected = profile.Flags.Contains(key);
            if (!rows.TryGetValue(key, out bool enabled))
            {
                if (expected) throw Error("restricted", "missing", profile.Version, feature: key);
                continue;
            }
            if (!expected || enabled)
                throw Error("restricted", enabled ? "enabled" : "invalid", profile.Version, feature: key);
        }
    }

    private static Dictionary<string, bool> ReadFlags(string listing, string stage, string version)
    {
        var found = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string line in listing.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var cells = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var key = cells[0];
            if (!AgentExecution.Disabled.Contains(key)) continue;
            if (cells is [_, "removed", _]) throw Error(stage, "removed", version, feature: key);
            if ((cells is not [_, "stable" or "experimental" or "deprecated", _] &&
                 cells is not [_, "under", "development", _]) || cells[^1] is not ("true" or "false"))
                throw Error(stage, "invalid", version, feature: key);
            if (!found.TryAdd(key, cells[^1] == "true")) throw Error(stage, "duplicate", version, feature: key);
        }
        if (found.Count == 0) throw Error(stage, "invalid", version);
        return found;
    }

    internal static void VerifyServers(string version, string json)
    {
        try
        {
            using var listing = JsonDocument.Parse(json);
            if (listing.RootElement.ValueKind != JsonValueKind.Array) throw Error("servers", "invalid", version);
            if (listing.RootElement.GetArrayLength() != 0) throw Error("servers", "enabled", version);
        }
        catch (JsonException) { throw Error("servers", "invalid", version); }
    }

    internal static System.Diagnostics.Process Start(System.Diagnostics.ProcessStartInfo info, string stage, string? version = null)
    {
        try { return System.Diagnostics.Process.Start(info) ?? throw Error(stage, "failed", version); }
        catch (Win32Exception ex) { throw Error(stage, "win32", version, ex.NativeErrorCode); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        { throw Error(stage, "io", version); }
    }

    internal static ChatError Error(string stage, string result, string? version = null,
        int? code = null, string? feature = null, string? option = null)
    {
        LocalReports.Codex(stage, result, version, code, feature);
        string step = stage switch
        {
            "standalone" => L.Pick("Отдельный CLI", "Standalone CLI"),
            "package" => L.Pick("Поиск приложения", "App detection"),
            "version" => L.Pick("Определение версии", "Version detection"),
            "features" => L.Pick("Список функций", "Feature list"),
            "help" => L.Pick("Параметры запуска", "Launch options"),
            "restricted" => L.Pick("Проверка ограничений", "Restriction check"),
            "servers" => L.Pick("Проверка MCP", "MCP check"),
            "analyze" => L.Pick("Выполнение задания", "Task execution"),
            "connect-get" => L.Pick("Чтение подключения MCP", "Reading MCP registration"),
            "connect-add" => L.Pick("Регистрация MCP", "Registering MCP"),
            "bridge" => L.Pick("Подключение модуля", "Connecting the bridge"),
            "policy" => L.Pick("Проверка системных настроек", "System policy check"),
            _ => L.Pick("Проверка совместимости", "Compatibility check")
        };
        string hint = result switch
        {
            "nonlocal" => L.Pick("Выберите codex.exe на локальном диске.", "Choose codex.exe on a local disk."),
            "unsigned" or "untrusted" => L.Pick("Windows не подтвердила подпись OpenAI. Проверьте установку официального CLI. Файл не запускался.",
                "Windows could not verify the OpenAI signature. Check your official CLI installation. The file was not run."),
            "changed" => L.Pick("Файл изменился или ещё не проверен. В разделе «Настройки» → «Codex» нажмите «Проверить Codex», затем «Сохранить».",
                "The file has changed or has not been verified. In Settings → Codex, select Check Codex, then Save."),
            "missing" when stage == "standalone" => L.Pick("Файл codex.exe не найден. Установите официальный CLI или выберите его файл.",
                "Could not find codex.exe. Install the official CLI or select its executable."),
            "io" when stage == "standalone" => L.Pick("Не удалось прочитать файл. Проверьте установку Codex CLI и доступ к нему.",
                "Could not read the file. Check your Codex CLI installation and file access."),
            "win32" => L.Pick($"Windows не запустила процесс (код {code}). ", $"Windows could not start the process (code {code}). ") +
                (code switch
                {
                    2 or 3 => L.Pick("Файл не найден. Проверьте установку.", "File not found. Check the installation."),
                    5 => L.Pick("Отказано в доступе. Откройте «Настройки» → «Codex» → «Найти и проверить CLI». Выберите проверенную версию и нажмите «Сохранить».",
                        "Access denied. Open Settings → Codex → Find and check CLI. Choose a verified version and select Save."),
                    193 or 216 => L.Pick("Проверьте совместимость приложения с этой версией Windows.",
                        "Check whether the app supports this Windows version."),
                    740 => L.Pick("Запуск требует повышенных прав. Проверьте установку приложения.",
                        "The executable requires elevation. Check the installation."),
                    _ => L.Pick("Проверьте установку и перезапустите Codex.", "Check the installation and restart Codex.")
                }),
            "exit" => L.Pick($"Процесс завершился с кодом {code}. ", $"Process exited with code {code}. ") +
                (stage == "analyze" ? L.Pick("Проверьте вход и доступ к модели.", "Check sign-in and model access.")
                    : L.Pick("Проверьте версию и установку Codex.", "Check the Codex version and installation.")),
            "unsupported" when stage == "features" => L.Pick("Для входящих заданий нужен Codex CLI 0.158.0 или новее. Обновите Codex.",
                "Incoming tasks require Codex CLI 0.158.0 or later. Update Codex."),
            "missing" when stage == "package" => L.Pick("Установите приложение Codex для Windows.",
                "Install the Codex app for Windows."),
            "timeout" => L.Pick("Истекло время ожидания. Повторите проверку.", "Timed out. Try again."),
            "io" => L.Pick("Не удалось запустить процесс или прочитать его вывод.", "Could not start the process or read its output."),
            "enabled" when stage == "servers" => L.Pick("Для задания должны быть отключены серверы MCP.",
                "MCP servers must be disabled for tasks."),
            "output-limit" => L.Pick("Слишком большой объём вывода.", "Too much output."),
            "policy" => L.Pick("Не удалось исключить системные настройки Codex.", "Could not rule out system-wide Codex settings."),
            _ => L.Pick("Совместимость не подтверждена. ", "Compatibility not verified. ") +
                (result switch
                {
                    "missing" or "unsupported" => L.Pick("Нет параметра", "Missing option"),
                    "duplicate" => L.Pick("Повтор параметра", "Duplicate option"),
                    "enabled" => L.Pick("Не удалось отключить", "Could not disable"),
                    "removed" => L.Pick("Параметр удалён", "Removed option"),
                    _ => L.Pick("Неожиданный формат", "Unexpected format")
                }) + ((feature ?? option) is { } key ? $" «{key}»." : ".") +
                L.Pick(" Обновите Codex.", " Update Codex.")
        };
        return new ChatError($"{(version == null ? "Codex" : "Codex CLI " + version)} · {step}. {hint}");
    }
}
