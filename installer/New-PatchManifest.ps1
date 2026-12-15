#requires -Version 7.2
# Sign a reviewed SharedGPT-patch.zip with the existing release owner's DPAPI key.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Patch,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9A-Fa-f]{64}\z')][string]$ExpectedSha256,
    [string]$KeyPath = (Join-Path $env:LOCALAPPDATA 'SharedGPT-Release\update-signing-key.dpapi')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Signing requires the Windows profile of the release owner.' }
$desktop = Join-Path (Split-Path -Parent $PSScriptRoot) 'desktop'
$source = Get-Content -LiteralPath (Join-Path $desktop 'Updates.cs') -Raw
$keys = [regex]::Matches($source, 'const string ReleaseKey\s*=\s*"(?<spki>[A-Za-z0-9+/=]+)"')
if ($keys.Count -ne 1) { throw 'Expected one update verification key.' }
$version = ([xml](Get-Content -LiteralPath (Join-Path $desktop 'SharedChat.csproj') -Raw)).Project.PropertyGroup.Version
$format = 'SharedGPT-Patch-v1'
$file = Get-Item -LiteralPath $Patch
if ($file -isnot [IO.FileInfo] -or $file.Name -cne 'SharedGPT-patch.zip' -or
    $version -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z' -or ([version]$version).ToString(3) -cne $version) {
    throw 'Check the release version and patch filename.'
}
$destination = Join-Path $file.DirectoryName 'SharedGPT-patch.json'
if (Test-Path -LiteralPath $destination) { throw 'Patch manifest already exists.' }

# Keep the approved ZIP locked for reading through signature creation. Never run or extract its contents.
$stream = [IO.File]::Open($file.FullName, 'Open', 'Read', 'Read')
try {
    if ($stream.Length -le 0 -or $stream.Length -gt 512MB -or
        (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ine $ExpectedSha256) {
        throw 'Check the patch ZIP size and approved SHA-256.'
    }
    $stream.Position = 0
    $archive = [IO.Compression.ZipArchive]::new($stream, 'Read', $true)
    try {
        $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $bases = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -cnotmatch '\Afrom/([0-9a-f]{64})/(patch\.json|[0-7]\.dat)\z' -or
                !$paths.Add($entry.FullName) -or $entry.Length -le 0 -or $entry.Length -gt 256MB) {
                throw 'Invalid patch ZIP entry.'
            }
            $base = $Matches[1]
            [void]$bases.Add($base)
            if ($Matches[2] -cne 'patch.json') { continue }
            if ($entry.Length -gt 128KB) { throw 'Oversized patch metadata.' }
            $reader = [IO.StreamReader]::new($entry.Open(), [Text.UTF8Encoding]::new($false,$true), $false)
            try { $doc = [Text.Json.JsonDocument]::Parse($reader.ReadToEnd()) }
            finally { $reader.Dispose() }
            try {
                $root = $doc.RootElement
                $files = $root.GetProperty('files')
                if ($root.GetProperty('format').GetString() -cne $format -or
                    $root.GetProperty('version').GetString() -cne $version -or
                    $files.GetArrayLength() -ne 8 -or $files[0].GetProperty('before').GetString() -cne $base) {
                    throw 'Patch metadata does not match the project version, format or baseline.'
                }
            } finally { $doc.Dispose() }
        }
        if ($bases.Count -notin 1..16) { throw 'Expected 1 to 16 baselines.' }
        foreach ($base in $bases) {
            if (!$paths.Contains("from/$base/patch.json")) { throw 'Missing patch metadata.' }
            foreach ($index in 1..7) {
                if (!$paths.Contains("from/$base/$index.dat")) { throw 'Missing auxiliary file.' }
            }
        }
    } finally { $archive.Dispose() }

    $payload = [ordered]@{
        format = $format
        version = $version
        size = $stream.Length
        sha256 = $ExpectedSha256.ToLowerInvariant()
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress))
    $protectedKey = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $KeyPath).Path)
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $secret = [Security.Cryptography.ProtectedData]::Unprotect(
            $protectedKey, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        try {
            $read = 0
            $key.ImportPkcs8PrivateKey($secret,[ref]$read)
            if ($read -ne $secret.Length -or $key.KeySize -ne 256 -or
                [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne $keys[0].Groups['spki'].Value) {
                throw 'The verification key in the application does not match the signing key.'
            }
        } finally { [Array]::Clear($secret,0,$secret.Length) }
        $signature = $key.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
    } finally { $key.Dispose() }

    $manifest = [ordered]@{
        payload = [Convert]::ToBase64String($bytes)
        signature = [Convert]::ToBase64String($signature)
    }
    $envelope = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))
    if ($envelope.Length -gt 65536) { throw 'Patch manifest is too large.' }
    $output = [IO.File]::Open($destination, 'CreateNew', 'Write', 'None')
    try { $output.Write($envelope,0,$envelope.Length) } finally { $output.Dispose() }
} finally { $stream.Dispose() }
Get-FileHash -LiteralPath $destination -Algorithm SHA256
