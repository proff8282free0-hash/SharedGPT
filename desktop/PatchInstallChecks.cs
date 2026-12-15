#if SHARED_GPT_SMOKE
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SharedChat;

// All "executables" are inert UTF-8 test strings. No installed copy, helper or network is used.
internal static class PatchInstallChecks
{
    internal static Action<string>? AfterSwap;

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Patch transaction: " + detail);
    }

    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("Unexpected patch success.");
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static void Run()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "patch-check-" + Guid.NewGuid().ToString("N"));
        string installed = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
        string ready = Directory.CreateDirectory(Path.Combine(root, "ready")).FullName;
        string Target(string name) => Path.Combine(installed, name);
        string Source(string name) => Path.Combine(ready, name);
        const string main = "Общий чат GPT.exe";
        string[] names = PatchPackage.Names;
        var helpers = names.Where(n => n != main).ToArray();
        string same = helpers[0], first = helpers[1], missing = helpers[2];
        string Old(string name) => "old " + name;
        string New(string name) => name == same || name == missing ? Old(name) : "new " + name;
        string[] personal = ["my notes.txt", main + ".new", main + ".bak"];
        foreach (string name in personal) File.WriteAllText(Target(name), "personal");
        var hashes = new Dictionary<string, (string Before, string After)>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            if (name != missing) File.WriteAllText(Target(name), Old(name));
            File.WriteAllText(Source(name), New(name));
            hashes[name] = (Hash(Old(name)).ToLowerInvariant(), Hash(New(name)));
        }
        File.SetLastWriteTimeUtc(Target(same), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime stamp = File.GetLastWriteTimeUtc(Target(same));
        void Apply() => PatchInstall.Apply(root, installed, new Version(1, 7, 1), hashes);
        void Validate(bool updated)
        {
            Check(File.GetLastWriteTimeUtc(Target(same)) == stamp, "rewrote matching helper");
            foreach (string name in names)
            {
                if (!updated && name == missing) Check(!File.Exists(Target(name)), "created absent helper");
                else Check(File.ReadAllText(Target(name)) == (updated ? New(name) : Old(name)), name);
                Check(File.ReadAllText(Source(name)) == New(name), "changed source " + name);
            }
            Check(personal.All(n => File.ReadAllText(Target(n)) == "personal"), "modified personal data");
            Check(Directory.GetFileSystemEntries(installed).Length == names.Length + personal.Length - (updated ? 0 : 1),
                "transaction files left behind");
        }

        File.WriteAllText(Target(first), "unexpected local change");
        Reject(Apply);
        Check(File.ReadAllText(Target(first)) == "unexpected local change", "overwrote a local change");
        File.WriteAllText(Target(first), Old(first));
        File.Delete(Target(main));
        Reject(Apply);
        File.WriteAllText(Target(main), Old(main));
        hashes["../my notes.txt"] = hashes[first];
        Reject(Apply);
        hashes.Remove("../my notes.txt");
        File.WriteAllText(Source("extra.dat"), "extra");
        Reject(Apply);
        File.Delete(Source("extra.dat"));
        File.WriteAllText(Source(main), "corrupted");
        Reject(Apply);
        File.WriteAllText(Source(main), New(main));
        Validate(false);
        Reject(() => PatchInstall.Apply(root, installed, new Version(0, 0, 0), hashes));
        using (File.Open(Target(first), FileMode.Open, FileAccess.Read, FileShare.Read)) Reject(Apply);
        Validate(false);

        // The link resolves to bytes with the correct digest. Only a link check can reject it.
        string outside = Path.Combine(root, "outside.txt");
        File.WriteAllText(outside, New(main));
        File.Delete(Source(main));
        bool link = false;
        try { File.CreateSymbolicLink(Source(main), outside); link = true; }
        catch (Exception ex) when (ex is PlatformNotSupportedException or UnauthorizedAccessException ||
            (ex is IOException && (ex.HResult & 0xFFFF) == 1314))
        {
            Console.WriteLine("SKIP patch symlink case, creating links is not permitted here.");
        }
        if (link)
        {
            Reject(Apply);
            File.Delete(Source(main));
            Check(File.ReadAllText(outside) == New(main), "changed link target");
        }
        File.Delete(outside);
        File.WriteAllText(Source(main), New(main));

        // Lock the main executable only after replacing a helper and restoring a missing one.
        FileStream? block = null;
        AfterSwap = name =>
        {
            if (name != missing) return;
            Check(File.ReadAllText(Target(first)) == New(first) && File.Exists(Target(missing)), "failure too early");
            block = File.Open(Target(main), FileMode.Open, FileAccess.Read, FileShare.None);
        };
        try { Reject(Apply); }
        finally { AfterSwap = null; block?.Dispose(); }
        Check(block != null, "lock did not interrupt a real transaction");
        Validate(false);

        // A user edit made during staging must not be overwritten when its turn arrives.
        AfterSwap = name =>
        {
            if (name == first) File.WriteAllText(Target(main), "changed after preflight");
        };
        try { Reject(Apply); }
        finally { AfterSwap = null; }
        Check(File.ReadAllText(Target(main)) == "changed after preflight", "destroyed late local change");
        File.WriteAllText(Target(main), Old(main));
        Validate(false);

        bool reachedLast = false;
        AfterSwap = name =>
        {
            if (name != main) return;
            reachedLast = true;
            throw new IOException("Synthetic failure after the last swap.");
        };
        try { Reject(Apply); }
        finally { AfterSwap = null; }
        Check(reachedLast, "post-swap rollback did not run");
        Validate(false);

        using (File.Open(Target(same), FileMode.Open, FileAccess.Read, FileShare.Read)) Apply();
        Validate(true);
        foreach (string name in names) { File.Delete(Target(name)); File.Delete(Source(name)); }
        foreach (string name in personal) File.Delete(Target(name));
        PatchInstall.RemoveEmptyDirectory(installed);
        PatchInstall.RemoveEmptyDirectory(ready);
        PatchInstall.RemoveEmptyDirectory(root);
        Console.WriteLine("OK checked patch, mismatched base, late lock, rollback, restored helper, busy unchanged MCP, untouched files");
    }
}
#endif
