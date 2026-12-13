using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

// The two commands are handled outside the stdio loop. None of the tools can configure Codex.
internal static class Setup
{
    const string Name = "shared-gpt-chat";
    static string Codex(string cli, string args)
    {
        var start = new ProcessStartInfo(cli, "mcp " + args) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true
        };
        using (var process = Process.Start(start))
        {
            process.BeginErrorReadLine();
            var value = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException();
            return value;
        }
    }

    static Json Existing(string cli)
    {
        foreach (var item in new JavaScriptSerializer().Deserialize<Json[]>(Codex(cli, "list --json")))
            if (string.Equals(item["name"] as string, Name, StringComparison.OrdinalIgnoreCase)) return item;
        return null;
    }

    static bool IsOurs(Json server, string path)
    {
        if (server == null || (string)server["name"] != Name) return false;
        var transport = (Json)server["transport"];
        return (string)transport["type"] == "stdio" &&
            string.Equals((string)transport["command"], path, StringComparison.OrdinalIgnoreCase);
    }

    internal static int Run(string[] args)
    {
        if (args.Length != 2 || (args[0] != "--connect" && args[0] != "--disconnect") ||
            !Path.IsPathRooted(args[1]) || !string.Equals(Path.GetFileName(args[1]), "codex.exe", StringComparison.OrdinalIgnoreCase))
            return 1;
        string cli = args[1];
        string path = Assembly.GetExecutingAssembly().Location;
        try
        {
            var server = Existing(cli);
            if (server != null && !IsOurs(server, path))
            {
                Console.WriteLine(L.Pick("В Codex уже есть другое подключение shared-gpt-chat. Отключите его из исходной папки. Настройки сохранены.", "Codex already has a different shared-gpt-chat connection. Disconnect it from the original folder. Your settings are unchanged."));
                return 1;
            }
            if (args[0] == "--connect")
            {
                if (server == null) Codex(cli, "add " + Name + " -- \"" + path + "\"");
                var current = Existing(cli);
                if (!IsOurs(current, path) || !(bool)current["enabled"]) throw new InvalidOperationException();
                Console.WriteLine(L.Pick("«Общий чат GPT» подключён к Codex. Сохраните эту папку на месте.", "Shared GPT Chat is connected to Codex. Keep this folder in place."));
                Console.WriteLine(L.Pick("Войдите в программу и откройте новый диалог Codex. Попросите показать ваши чаты в «Общем чате GPT».", "Sign in to the app and start a new conversation in Codex. Ask Codex to list your chats in Shared GPT Chat."));
            }
            else
            {
                if (server != null) Codex(cli, "remove " + Name);
                if (Existing(cli) != null) throw new InvalidOperationException();
                Console.WriteLine(L.Pick("Подключение отключено. Перезапустите Codex, чтобы закрыть ранее запущенные сеансы.", "Disconnected. Restart Codex to close existing sessions."));
            }
            return 0;
        }
        catch
        {
            Console.WriteLine(L.Pick("Не удалось подтвердить изменение. Проверьте подключение shared-gpt-chat в настройках MCP в Codex.", "Could not verify the change. Check the shared-gpt-chat connection in Codex MCP settings."));
            return 1;
        }
    }
}
