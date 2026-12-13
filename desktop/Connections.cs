using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace SharedChat;

internal static class CodexSetup
{
    // Match the publisher as well as the app name. Ignore the current directory and PATH.
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    private const string BridgeHash = "5B39E49E3878EEDF6EDB9859220AE96CADABAEDB6B3C4D81662CB87508887EC2";
    private const int MoreSpace = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string packageFamilyName, ref uint count,
        [Out] IntPtr[]? packageFullNames, ref uint bufferLength, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string packageFullName, ref uint pathLength, StringBuilder? path);

    internal static string? Locate()
    {
        uint count = 0, chars = 0;
        if (GetPackagesByPackageFamily(Family, ref count, null, ref chars, IntPtr.Zero) != MoreSpace ||
            count is 0 or > 1024 || chars is 0 or > 1024 * 1024) return null;
        var packageNames = new IntPtr[count];
        IntPtr buffer = Marshal.AllocHGlobal(checked((int)chars * sizeof(char)));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, packageNames, ref chars, buffer) != 0) return null;
            foreach (var pointer in packageNames)
            {
                string? packageName = Marshal.PtrToStringUni(pointer);
                if (packageName == null) continue;
                uint size = 0;
                if (GetPackagePathByFullName(packageName, ref size, null) != MoreSpace || size is 0 or > 32768) continue;
                var path = new StringBuilder((int)size);
                if (GetPackagePathByFullName(packageName, ref size, path) != 0) continue;
                var cli = Path.Combine(path.ToString(), "app", "resources", "codex.exe");
                if (Path.IsPathFullyQualified(cli) && File.Exists(cli)) return cli;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return null;
    }

    internal static bool Verified(Stream file) => Convert.ToHexString(SHA256.HashData(file)) == BridgeHash;

    // Invoked only by the confirmation button. No discovery, writes or app launches at startup.
    public static async Task Connect()
    {
        string bridge = Path.Combine(AppContext.BaseDirectory, "SharedGpt.Mcp.exe");
        if (!File.Exists(bridge)) throw new ChatError(L.Pick("Распакуйте архив целиком. Для подключения рядом с программой нужен SharedGpt.Mcp.exe.",
            "Extract the entire archive. SharedGpt.Mcp.exe must be in the same folder as the app."));
        using var locked = File.Open(bridge, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Verified(locked)) throw new ChatError(L.Pick("Версия модуля Codex отличается. Возьмите SharedGpt.Mcp.exe из того же архива, что и программу.",
            "This Codex module does not match the app. Use SharedGpt.Mcp.exe from the same archive."));
        var cli = Locate() ?? throw new ChatError(L.Pick("Приложение Codex для Windows не найдено. Если у вас только командная строка Codex, запустите «Подключить Codex.cmd» из архива.",
            "Could not find Codex for Windows. If you only use the Codex CLI, run “Connect Codex.cmd” from the extracted folder."));
        var start = new ProcessStartInfo(bridge)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "--connect", cli }
        };
        using var process = Process.Start(start) ?? throw new ChatError(L.Pick("Не удалось запустить модуль Codex.", "Could not start the Codex module."));
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
        catch (TimeoutException) { throw new ChatError(L.Pick("Нет ответа от Codex. Проверьте раздел MCP в настройках Codex.",
            "Codex did not respond. Check the MCP section of your Codex settings.")); }
        if (process.ExitCode != 0) throw new ChatError(L.Pick("Не удалось подтвердить подключение. Если уже подключили модуль из другой папки, сначала отключите его там.",
            "Could not confirm the connection. If you connected from a different folder, disconnect it there first."));
    }
}

public partial class MainWindow
{
    private Task ConfirmCodex()
    {
        Dialog(L.Pick("Подключить Codex?", "Connect Codex?"),
            L.Pick("В настройках Codex появится модуль shared-gpt-chat. Он сможет читать доступные вам чаты и отправлять сообщения и файлы от вашего имени по вашему запросу.\n\nСохраните папку с программой на месте.",
                "This adds shared-gpt-chat to your Codex settings. When you ask, it can read your chats and send messages and files on your behalf.\n\nKeep the app folder in its current location."),
            L.Pick("Подключить", "Connect"), async () =>
            {
                await CodexSetup.Connect();
                Dialog(L.Pick("Codex подключён", "Codex connected"),
                    L.Pick("Откройте новый диалог в Codex и попросите показать ваши чаты в «Общем чате GPT».\n\nЧтобы отключить модуль, запустите «Отключить Codex.cmd» в папке программы.",
                        "Open a new conversation in Codex and ask it to list your chats in Shared GPT Chat.\n\nTo disconnect, run “Disconnect Codex.cmd” from the app folder."),
                    L.Pick("Готово", "Done"), () => { Dismiss(); return Task.CompletedTask; });
                Alternate.Visibility = Visibility.Collapsed;
            });
        return Task.CompletedTask;
    }
}