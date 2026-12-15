using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SharedChat;

internal sealed record PatchInfo(string Format, string Version, long Size, string Sha256);

internal static class PatchPackage
{
    internal static readonly string[] Names = [
        "Общий чат GPT.exe", "SharedGpt.Mcp.exe", "Начать здесь.txt", "Start here.txt",
        "Подключить Codex.cmd", "Отключить Codex.cmd", "Connect Codex.cmd", "Disconnect Codex.cmd"
    ];
    private const string Format = "SharedGPT-Patch-v1";
    private const int AppLimit = 256 << 20;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 8, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private sealed record Envelope(byte[] Payload, byte[] Signature);
    private sealed record Recipe(string Format, string Version, Target[] Files);
    private sealed record Target(string Name, long Size, string Sha256, string Before, Part[] Parts);
    private sealed record Part(long Offset, int Length);

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("Invalid update package.");
    }

    private static bool Hash(string s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigitLower);
    private static T Read<T>(byte[] bytes) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException(); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid patch metadata.", ex); }
    }

    internal static PatchInfo VerifyManifest(byte[] envelope, Version expectedVersion, string publicKey)
    {
        Require(envelope.Length is > 0 and <= 65536);
        var signed = Read<Envelope>(envelope);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        if (signed.Signature.Length != 64 || !verifier.VerifyData(signed.Payload, signed.Signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException();
        var info = Read<PatchInfo>(signed.Payload);
        Require(info.Format == Format && expectedVersion.Build >= 0 && expectedVersion.Revision == -1 &&
            expectedVersion.ToString(3) == info.Version && info.Size is > 0 and <= (512L << 20) && Hash(info.Sha256));
        return info;
    }

    internal static FileStream Open(string path)
    {
        Require((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    internal static string Digest(Stream stream)
    {
        stream.Position = 0;
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static void PlainDirectory(string path)
    {
        for (DirectoryInfo? dir = new(path); dir != null; dir = dir.Parent)
            Require((dir.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory);
    }

    internal static Version FileVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        Require(info.FilePrivatePart == 0);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
    }

    private static byte[] ReadExact(Stream stream, long count)
    {
        byte[] bytes = new byte[checked((int)count)];
        stream.ReadExactly(bytes);
        Require(stream.ReadByte() == -1);
        return bytes;
    }

    internal static void Stage(string folder, string installed, Version expectedVersion, CancellationToken token) =>
        Verify(folder, installed, expectedVersion, true, token);

    // Reopen the pinned archive in the helper. Nothing in ready/ is trusted without the signed target hashes.
    internal static IReadOnlyDictionary<string,(string Before, string After)> Verify(string folder, string installed,
        Version expectedVersion, bool stage = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        PlainDirectory(folder);
        PlainDirectory(installed);
        using var envelope = Open(Path.Combine(folder, "SharedGPT-patch.json"));
        Require(envelope.Length is > 0 and <= 65536);
        var info = VerifyManifest(ReadExact(envelope, envelope.Length), expectedVersion, Updates.PatchKey);
        using var archive = Open(Path.Combine(folder, "SharedGPT-patch.zip"));
        Require(archive.Length == info.Size && Digest(archive) == info.Sha256);
        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
        Require(zip.Entries.Count is >= 1 and <= 144);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
            Require(Regex.IsMatch(e.FullName, @"\Afrom/[0-9a-f]{64}/(?:patch\.json|[0-7]\.dat)\z") &&
                e.Length is > 0 and <= AppLimit && entries.TryAdd(e.FullName, e));

        string main = Path.Combine(installed, Names[0]);
        using var original = Open(main);
        Require(original.Length is > 0 and <= AppLimit && FileVersion(main) < expectedVersion);
        string before = Digest(original);
        string prefix = $"from/{before}/";
        if (!entries.TryGetValue(prefix + "patch.json", out var index)) throw new NotSupportedException();
        Require(index.Length <= 128 * 1024);
        using var recipe = index.Open();
        var plan = Read<Recipe>(ReadExact(recipe, index.Length));
        Require(plan.Format == Format && plan.Version == info.Version && plan.Files.Length == Names.Length);
        string ready = Path.Combine(folder, "ready");
        if (stage)
        {
            Require(!Directory.Exists(ready));
            Directory.CreateDirectory(ready);
        }
        PlainDirectory(ready);
        var hashes = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        byte[] buffer = new byte[128 * 1024];
        for (int i = 0; i < Names.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var target = plan.Files[i] ?? throw new InvalidDataException();
            Require(target.Name == Names[i] && Hash(target.Before) && Hash(target.Sha256) &&
                target.Size > 0 && target.Size <= (i == 0 ? AppLimit : 16 << 20) &&
                target.Parts.Length is > 0 and <= 4096);
            if (i == 0) Require(target.Before == before);
            string source = Path.Combine(installed, Names[i]);
            if (i > 0 && File.Exists(source))
            {
                using var old = Open(source);
                Require(old.Length <= (16 << 20) && Digest(old) == target.Before);
            }
            hashes.Add(Names[i], (target.Before, target.Sha256));
            long total = 0, literals = 0;
            foreach (var part in target.Parts)
            {
                if (part == null) throw new InvalidDataException();
                Require(part.Length > 0 && (total += part.Length) <= target.Size);
                if (part.Offset == -1) literals += part.Length;
                else Require(i == 0 && part.Offset >= 0 && part.Offset <= original.Length - part.Length);
            }
            entries.TryGetValue(prefix + i + ".dat", out var data);
            Require(total == target.Size && (data?.Length ?? 0) == literals);
            string path = Path.Combine(ready, Names[i]);
            if (stage)
            {
                using var literal = data?.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                foreach (var part in target.Parts)
                {
                    if (part.Offset >= 0) original.Position = part.Offset;
                    Stream input = part.Offset == -1 ? literal! : original;
                    for (int left = part.Length; left > 0;)
                    {
                        token.ThrowIfCancellationRequested();
                        int n = Math.Min(left, buffer.Length);
                        input.ReadExactly(buffer, 0, n);
                        output.Write(buffer, 0, n);
                        left -= n;
                    }
                }
                Require(literal == null || literal.ReadByte() == -1);
                output.Flush(true);
            }
            using var result = Open(path);
            Require(result.Length == target.Size && Digest(result) == target.Sha256);
            if (i == 0) Require(FileVersion(path) == expectedVersion);
        }
        return hashes;
    }
}
