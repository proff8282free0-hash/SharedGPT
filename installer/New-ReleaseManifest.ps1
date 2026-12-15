#requires -Version 7.2
# Sign only a reviewed setup file. The key must stay outside the source and artifact directories.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][ValidateLength(1,4096)][string]$NotesRu,
    [Parameter(Mandatory)][ValidateLength(1,4096)][string]$NotesEn,
    [string]$KeyPath = (Join-Path $env:LOCALAPPDATA 'SharedGPT-Release\update-signing-key.dpapi')
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Signing requires the Windows profile of the release owner.' }
$desktop = Join-Path (Split-Path -Parent $PSScriptRoot) 'desktop'
$source = Get-Content -LiteralPath (Join-Path $desktop 'Updates.cs') -Raw
$match = [regex]::Match($source, 'const string ReleaseKey\s*=\s*"(?<spki>[A-Za-z0-9+/=]+)"')
if (!$match.Success) { throw 'No update verification key found.' }
$version = ([xml](Get-Content -LiteralPath (Join-Path $desktop 'SharedChat.csproj') -Raw)).Project.PropertyGroup.Version
$file = Get-Item -LiteralPath $Installer
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $file.Name -cne "SharedGPT-Setup-$version-x64.exe" -or
    $file.Length -le 0 -or $file.Length -gt 512MB -or $file.VersionInfo.FileVersion.Trim() -ne "$version.0" -or
    (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $ExpectedSha256) {
    throw 'Check the release version, installer and approved SHA-256.'
}
$release = [ordered]@{
    version = $version
    size = $file.Length
    sha256 = $ExpectedSha256.ToLowerInvariant()
    notesRu = $NotesRu
    notesEn = $NotesEn
}
$bytes = [Text.Encoding]::UTF8.GetBytes(($release | ConvertTo-Json -Compress))
$destination = Join-Path $file.DirectoryName 'SharedGPT-update.json'
$key = [Security.Cryptography.ECDsa]::Create()
try {
    $secret = [Security.Cryptography.ProtectedData]::Unprotect(
        [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $KeyPath).Path),
        $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    try {
        $read = 0
        $key.ImportPkcs8PrivateKey($secret,[ref]$read)
        if ($read -ne $secret.Length -or $key.KeySize -ne 256 -or
            [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne $match.Groups['spki'].Value) {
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
if ($envelope.Length -gt 65536) { throw 'Shorten the release notes.' }
$stream = [IO.File]::Open($destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $stream.Write($envelope,0,$envelope.Length) } finally { $stream.Dispose() }
Get-FileHash -LiteralPath $destination -Algorithm SHA256
