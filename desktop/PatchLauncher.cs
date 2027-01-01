using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;

namespace SharedChat;

internal static partial class Updates
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SharedGPT.Windows.x64_is1";
    private const string Helper = "SharedGPT.Update.exe";
    private static string Cache => Path.Combine(Local, "SharedGPT.Updates");
    private static string ErrorFlag => Path.Combine(Cache, "pending-retry.txt");
    internal static bool JustUpdated { get; private set; }
    internal static bool UpdateFailed { get; private set; }

    private static string InstalledFolder()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string path || !Path.IsPathFullyQualified(path) ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed ||
            !Directory.EnumerateFiles(path, "unins???.exe").Any()) throw new InvalidDataException();
        PatchPackage.PlainDirectory(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static Process Start(string path, params string[] args)
    {
        var request = new ProcessStartInfo(path)
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!
        };
        foreach (var arg in args) request.ArgumentList.Add(arg);
        return Process.Start(request) ?? throw new IOException("Unable to start SharedGPT.");
    }

    private static string Workspace(string name)
    {
        if (!name.StartsWith("patch-", StringComparison.Ordinal) || !Guid.TryParseExact(name[6..], "N", out var id)
            || name != $"patch-{id:N}") throw new InvalidDataException();
        string folder = Path.Combine(Cache, name);
        PatchPackage.PlainDirectory(folder);
        return folder;
    }

    internal static void InstallPatchOnExit(string path, UpdateInfo update)
    {
        if (!IsPreparedPatch(path, update) || !IsInstalled || !IsVerifiedRelease(update)
            || update.Version <= Current || !Same(path, Workspace(Path.GetFileName(path)))) throw new InvalidDataException();
        try
        {
            string main = Path.Combine(InstalledFolder(), PatchPackage.Names[0]);
            if (!Same(main, Environment.ProcessPath)) throw new InvalidDataException();
            // The one-use helper is a local copy of this running application, never code from the download.
            string helper = Path.Combine(path, Helper);
            using var running = PatchPackage.Open(main);
            using (var copy = new FileStream(helper, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                running.CopyTo(copy);
            using var check = PatchPackage.Open(helper);
            if (PatchPackage.Digest(check) != PatchPackage.Digest(running)) throw new InvalidDataException();
            using var child = Start(helper, "--apply-update", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                update.Version.ToString(3));
        }
        catch { RememberFailure(); throw; }
    }

    private static void RememberFailure()
    {
        try
        {
            PatchPackage.PlainDirectory(Cache);
            using var flag = new FileStream(ErrorFlag, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception) { }
    }

    internal static void ClearWorkspace(string folder, bool removeHelper = true)
    {
        // Never follow a directory link or delete an unknown file in a cache supplied on the command line.
        try
        {
            PatchPackage.PlainDirectory(folder);
            File.Delete(Path.Combine(folder, "SharedGPT-patch.json"));
            File.Delete(Path.Combine(folder, "SharedGPT-patch.zip"));
            string ready = Path.Combine(folder, "ready");
            if (Directory.Exists(ready))
            {
                PatchPackage.PlainDirectory(ready);
                foreach (string file in PatchPackage.Names) File.Delete(Path.Combine(ready, file));
                Directory.Delete(ready);
            }
            if (removeHelper) File.Delete(Path.Combine(folder, Helper));
            Directory.Delete(folder);
        }
        catch (Exception) { } // A running helper may still own its image.
    }

    internal static void StartupFlags(string[] args)
    {
        if (!IsInstalled) return;
        try
        {
            if (args is ["--updated", var name] && Same(InstalledFolder(), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)))
            {
                string? folder = name == "local" ? null : Workspace(name);
                JustUpdated = true;
                if (folder != null)
                {
                    _ = Task.Run(async () => {
                        for (int i = 0; i < 10 && Directory.Exists(folder); i++)
                        {
                            await Task.Delay(750);
                            ClearWorkspace(folder);
                        }
                    });
                }
            }
            PatchPackage.PlainDirectory(Cache);
            UpdateFailed = !JustUpdated && File.Exists(ErrorFlag);
            File.Delete(ErrorFlag);
            // Reclaim one-use images left behind after a failed transaction or a restart blocked by Windows.
            foreach (var dir in Directory.EnumerateDirectories(Cache, "patch-????????????????????????????????").Take(32))
                if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-2) &&
                    File.Exists(Path.Combine(dir, Helper))) ClearWorkspace(Workspace(Path.GetFileName(dir)));
        }
        catch (Exception) { }
    }

    internal static int ApplyAfterExit(string[] args)
    {
        string? folder = null;
        try
        {
            if (args is not ["--apply-update", var parent, var version] || !int.TryParse(parent, out int pid) ||
                pid <= 0 || !Version.TryParse(version, out var next) || next <= Current ||
                next.Revision != -1 || next.Build < 0 || version != next.ToString(3)) return 2;
            using var user = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return 2;
            string name = new DirectoryInfo(AppContext.BaseDirectory).Name;
            string path = Workspace(name);
            if (!Same(Environment.ProcessPath, Path.Combine(path, Helper))) return 2;
            folder = path;
            Process? previous;
            try { previous = Process.GetProcessById(pid); }
            catch (ArgumentException) { previous = null; }
            using (previous)
                if (previous != null && !previous.WaitForExit(60_000)) throw new IOException();
            string installed = InstalledFolder();
            string main = Path.Combine(installed, PatchPackage.Names[0]);
            var expected = PatchPackage.Verify(folder, installed, next);
            using (var helper = PatchPackage.Open(Path.Combine(folder, Helper)))
                if (PatchPackage.Digest(helper) != expected[PatchPackage.Names[0]].Before ||
                    PatchPackage.FileVersion(main) != Current) throw new InvalidDataException();
            CompleteUpdate(folder, installed, next, expected, name);
            return 0;
        }
        catch (Exception)
        {
            if (folder != null) { RememberFailure(); ClearWorkspace(folder); }
            return 1;
        }
    }

    private static void CompleteUpdate(string folder, string installed, Version next,
        IReadOnlyDictionary<string,(string Before, string After)> expected, string name)
    {
        PatchInstall.Apply(folder, installed, next, expected);
        string main = Path.Combine(installed, PatchPackage.Names[0]);
        using var app = PatchPackage.Open(main);
        if (PatchPackage.Digest(app) != expected[PatchPackage.Names[0]].After ||
            PatchPackage.FileVersion(main) != next) throw new InvalidDataException();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, true);
            if (key != null && Same(installed, InstalledFolder())) key.SetValue("DisplayVersion", next.ToString(3));
        }
        catch (Exception) { } // Version metadata does not affect the committed files.
        using var restarted = Start(main, "--updated", name);
    }
}
