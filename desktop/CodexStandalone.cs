using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;
using F = System.IO.Path;

namespace SharedChat;

// Keep the selected file open, denying writes/deletion through verification,
// local probes, and the final invocation. Never search PATH or invoke a shell.
internal sealed class CodexExecutable : IDisposable
{
    private readonly FileStream? file;
    internal string Path { get; }
    internal string Sha256 { get; }

    private CodexExecutable(string path, FileStream? file = null, string sha256 = "")
        => (Path, this.file, Sha256) = (path, file, sha256);
    public void Dispose() => file?.Dispose();
    private static ChatError Fail(string reason) => CodexCompatibility.Error("standalone", reason);

    private static string KnownFolder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    private static string InstallerPath(string local) =>
        F.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");

    private static string VersionedBin(string local) => F.Combine(local, "OpenAI", "Codex", "bin");
    private sealed class InvalidLocation : Exception { }
    private static bool SkipLocation(Exception ex) => ex is InvalidLocation or IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;

    // The version identifier is opaque. Never infer which version is newest from
    // its name or directory order, or choose from a truncated list of candidates.
    private static IEnumerable<string> VersionedPaths(string local)
    {
        const int limit = 32;
        var bin = Resolve(VersionedBin(local), "", directory: true);
        var entries = Directory.EnumerateFileSystemEntries(bin, "*", SearchOption.TopDirectoryOnly)
            .Take(limit + 1).ToArray();
        if (entries.Length > limit) return [];
        return entries.Where(entry => F.GetFileName(entry) is { Length: 16 } id && id.All(Uri.IsHexDigit))
            .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
            .Select(entry => F.Combine(entry, "codex.exe"));
    }

    // The installer's public entry point, versioned binaries and OpenAI's npm layouts.
    // No PATH, executable shims, profile enumeration or shell.
    internal static string[] Discover() => Discover(
        KnownFolder(Environment.SpecialFolder.LocalApplicationData),
        KnownFolder(Environment.SpecialFolder.ApplicationData),
        KnownFolder(Environment.SpecialFolder.UserProfile), RuntimeInformation.OSArchitecture);

    internal static string[] Discover(string local, string roaming, string profile, Architecture architecture)
    {
        var candidates = new List<string>();
        if (F.IsPathFullyQualified(local))
        {
            candidates.Add(InstallerPath(local));
            try { candidates.AddRange(VersionedPaths(local)); }
            catch (Exception ex) when (SkipLocation(ex)) { }
        }
        if (F.IsPathFullyQualified(roaming) && architecture is Architecture.X64 or Architecture.Arm64)
        {
            string modules = F.Combine(roaming, "npm", "node_modules", "@openai");
            string cli = F.Combine(modules, "codex");
            string platform = architecture == Architecture.Arm64 ? "codex-win32-arm64" : "codex-win32-x64";
            string target = architecture == Architecture.Arm64 ? "aarch64-pc-windows-msvc" : "x86_64-pc-windows-msvc";
            string binary = F.Combine("vendor", target, "bin", "codex.exe");
            candidates.Add(F.Combine(cli, "node_modules", "@openai", platform, binary));
            candidates.Add(F.Combine(modules, platform, binary));
            candidates.Add(F.Combine(cli, binary));
        }

        var found = new List<string>();
        foreach (var candidate in candidates)
        {
            try
            {
                // Only the official installer uses junctions into its private package.
                // Never enumerate that directory or follow arbitrary profile links.
                string allowed = candidate == InstallerPath(local) && F.IsPathFullyQualified(profile)
                    ? F.Combine(profile, ".codex", "packages", "standalone") + @"\" : "";
                Resolve(candidate, allowed);
                found.Add(candidate);
            }
            catch (Exception ex) when (SkipLocation(ex))
            {
                // Finding a file isn't a trust decision. The user can also pick one manually.
            }
        }
        return found.ToArray();
    }

    internal static CodexExecutable Open(ClientSettings settings, bool checking, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!settings.UseStandaloneCodex)
            return new(CodexCompatibility.RequireInstallation().Path);

        FileStream? locked = null;
        try
        {
            // Empty paths saved by earlier versions still mean the installer path.
            // Never silently switch a verified selection to a different installation.
            string local = KnownFolder(Environment.SpecialFolder.LocalApplicationData);
            string target = settings.CodexCliPath.Length == 0 ? InstallerPath(local) : settings.CodexCliPath;
            bool versioned = target.StartsWith(VersionedBin(local) + @"\", StringComparison.OrdinalIgnoreCase);
            string path = Resolve(target, versioned ? "" : null);
            locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
            var physical = new StringBuilder(32768);
            uint count = GetFinalPathNameByHandleW(locked.SafeFileHandle, physical, (uint)physical.Capacity, 0);
            if (count == 0 || count >= physical.Capacity ||
                !string.Equals(physical.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
                throw Fail("nonlocal");
            if (locked.Length is <= 0 or > 1073741824) throw Fail("untrusted");
            string digest;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var chunk = new byte[128 * 1024];
                int read;
                while ((read = locked.Read(chunk)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(chunk, 0, read);
                }
                digest = Convert.ToHexString(hash.GetHashAndReset());
            }
            if (!checking && !string.Equals(digest, settings.CodexCliSha256, StringComparison.Ordinal))
                throw Fail("changed");

            locked.Position = 0;
            token.ThrowIfCancellationRequested();
            Trust.Verify(path, locked);
            token.ThrowIfCancellationRequested();
            LocalReports.Codex("standalone", "ok");
            var result = new CodexExecutable(path, locked, digest);
            locked = null;
            return result;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        { throw Fail("missing"); }
        catch (Exception ex) when (ex is InvalidLocation or ArgumentException or NotSupportedException)
        { throw Fail("nonlocal"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { throw Fail("io"); }
        catch (Exception ex) when (ex is CryptographicException or DllNotFoundException or EntryPointNotFoundException)
        { throw Fail("untrusted"); }
        finally { locked?.Dispose(); }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    private static void Local(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(2).IndexOfAny(':', '/', '\0') >= 0 ||
            !string.Equals(F.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
            throw new InvalidLocation();
    }

    // The official Windows installer can use directory junctions for bin/current.
    // Resolve each before descending. Do not follow a link to another kind of volume.
    // Passive discovery must not produce diagnostics for rejected candidates.
    // Open translates a rejection to a user-facing error for the selected file.
    private static string Resolve(string path, string? discoveryRoot = null, bool directory = false)
    {
        if (!directory && !string.Equals(F.GetFileName(path), "codex.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidLocation();
        for (int links = 0; links <= 8; links++)
        {
            Local(path);
            var parts = path[3..].Split('\\');
            string current = path[..3];
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Length == 0 || part[^1] is ' ' or '.') throw new InvalidLocation();
                current = F.Combine(current, part);
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) == 0)
                {
                    bool mustBeDirectory = directory || i != parts.Length - 1;
                    if (((attributes & FileAttributes.Directory) != 0) != mustBeDirectory)
                        throw new InvalidLocation();
                    if (i == parts.Length - 1) return current;
                    continue;
                }
                if (i == parts.Length - 1 || discoveryRoot == "" ||
                    new DirectoryInfo(current).LinkTarget is not string destination)
                    throw new InvalidLocation();
                if (!F.IsPathRooted(destination)) destination = F.GetFullPath(destination, F.GetDirectoryName(current)!);
                if (discoveryRoot != null && !destination.StartsWith(discoveryRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidLocation();
                Local(destination);
                path = F.Combine(destination, F.Combine(parts[(i+1)..]));
                break;
            }
        }
        throw new InvalidLocation();
    }

    private static class Trust
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Subject
        {
            public uint Size;
            public IntPtr Name, Handle, KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Data
        {
            public uint Size;
            public IntPtr Policy, Client;
            public uint UI, Revocation, Choice;
            public IntPtr Subject;
            public uint Action;
            public IntPtr State, URL;
            public uint Flags, Context;
            public IntPtr Signature;
        }

        // Prefixes of CRYPT_PROVIDER_SGNR and CRYPT_PROVIDER_CERT.
        [StructLayout(LayoutKind.Sequential)]
        private struct Signer
        {
            public uint Size, LowTime, HighTime, Count;
            public IntPtr Certificates;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Certificate
        {
            public uint Size;
            public IntPtr Context;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref Data data);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, int counter, uint counterIndex);

        private static bool OpenAI(IntPtr state)
        {
            if (state == IntPtr.Zero) return false;
            var provider = WTHelperProvDataFromStateData(state);
            if (provider == IntPtr.Zero) return false;
            var first = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
            if (first == IntPtr.Zero) return false;
            var signer = Marshal.PtrToStructure<Signer>(first);
            if (signer.Count == 0 || signer.Certificates == IntPtr.Zero) return false;
            var ctx = Marshal.PtrToStructure<Certificate>(signer.Certificates).Context;
            if (ctx == IntPtr.Zero) return false;
            using var cert = new X509Certificate2(ctx);
            const string publisher = "OpenAI OpCo, LLC";
            return cert.GetNameInfo(X509NameType.SimpleName, false) == publisher &&
                cert.SubjectName.EnumerateRelativeDistinguishedNames().Any(rdn =>
                    !rdn.HasMultipleElements && rdn.GetSingleElementType().Value == "2.5.4.10" &&
                    rdn.GetSingleElementValue() == publisher);
        }

        internal static void Verify(string path, FileStream file)
        {
            Guid policy = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            var subject = new Subject
            {
                Size = (uint)Marshal.SizeOf<Subject>(), Name = Marshal.StringToHGlobalUni(path),
                Handle = file.SafeFileHandle.DangerousGetHandle()
            };
            var data = new Data
            {
                Size = (uint)Marshal.SizeOf<Data>(), UI = 2, Choice = 1, Action = 1,
                Flags = 0x1000 | 0x2000 // cached URLs only, reject MD2/MD4
            };
            try
            {
                data.Subject = Marshal.AllocHGlobal((int)subject.Size);
                Marshal.StructureToPtr(subject, data.Subject, false);
                int status = WinVerifyTrust(new IntPtr(-1), ref policy, ref data);
                if (status == unchecked((int)0x800B0100)) throw Fail("unsigned");
                // Use the leaf from the exact chain validated by Windows.
                if (status != 0 || !OpenAI(data.State)) throw Fail("untrusted");
            }
            finally
            {
                if (data.State != IntPtr.Zero)
                {
                    data.Action = 2;
                    WinVerifyTrust(new IntPtr(-1), ref policy, ref data);
                }
                Marshal.FreeHGlobal(data.Subject);
                Marshal.FreeHGlobal(subject.Name);
                GC.KeepAlive(file);
            }
        }
    }
}
