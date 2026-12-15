#requires -Version 7.0
<#
.SYNOPSIS
Build a Windows setup from an approved SharedGPT ZIP and return its SHA-256.
.DESCRIPTION
Supply the approved ZIP digest independently. IsccPath must point to a trusted
Inno Setup compiler. This script neither signs nor runs the generated EXE.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ZipPath,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9A-Fa-f]{64}\z')][string] $ZipSha256,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')][string] $Version,
    [Parameter(Mandatory)][string] $IsccPath,
    [Parameter(Mandatory)][string] $OutDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$payload = [ordered]@{
    ChatSha256         = 'Общий чат GPT.exe'
    BridgeSha256       = 'SharedGpt.Mcp.exe'
    ConnectRuSha256    = 'Подключить Codex.cmd'
    DisconnectRuSha256 = 'Отключить Codex.cmd'
    ConnectEnSha256    = 'Connect Codex.cmd'
    DisconnectEnSha256 = 'Disconnect Codex.cmd'
    GuideRuSha256      = 'Начать здесь.txt'
    GuideEnSha256      = 'Start here.txt'
}

$zip = Get-Item -LiteralPath $ZipPath
$compiler = Get-Item -LiteralPath $IsccPath
if ($zip -isnot [IO.FileInfo] -or $compiler -isnot [IO.FileInfo] -or $compiler.Extension -ine '.exe') {
    throw 'Expected a ZIP file and the Inno Setup compiler executable.'
}
$recipe = Join-Path $PSScriptRoot 'SharedGPT.iss'
$connections = Join-Path $PSScriptRoot '..' 'desktop' 'Connections.cs'
$bridge = [regex]::Matches([IO.File]::ReadAllText($connections),
    '(?m)^\s*private\s+const\s+string\s+BridgeHash\s*=\s*"([A-Fa-f0-9]{64})"\s*;')
if ($bridge.Count -ne 1) { throw 'Expected one BridgeHash constant in desktop/Connections.cs.' }

$out = [IO.Path]::GetFullPath($OutDir, $PWD.ProviderPath)
$setupName = "SharedGPT-Setup-$Version-x64.exe"
$destination = Join-Path $out $setupName
if (Test-Path -LiteralPath $destination) { throw "Output already exists at $destination" }

# Verify and read the same open file. Do not reopen an untrusted ZIP by name.
$stage = $null
$source = $null
$stream = [IO.File]::Open($zip.FullName, 'Open', 'Read', 'Read')
try {
    $digest = Get-FileHash -InputStream $stream -Algorithm SHA256
    if ($digest.Hash -ine $ZipSha256) { throw 'ZIP SHA-256 mismatch.' }
    $stream.Position = 0
    $archive = [IO.Compression.ZipArchive]::new($stream, 'Read', $true)
    try {
        if ($archive.Entries.Count -ne $payload.Count) { throw 'Expected exactly eight ZIP entries.' }
        $entries = [Collections.Generic.Dictionary[string,IO.Compression.ZipArchiveEntry]]::new([StringComparer]::Ordinal)
        foreach ($entry in $archive.Entries) {
            $kind = ($entry.ExternalAttributes -shr 16) -band 0xF000
            if ($kind -notin 0, 0x8000 -or ($entry.ExternalAttributes -band 0x410) -or $entry.Length -eq 0) {
                throw 'Expected nonempty regular files, without directories or links.'
            }
            if (-not $entries.TryAdd($entry.FullName, $entry)) { throw 'Duplicate ZIP entry.' }
        }
        foreach ($name in $payload.Values) {
            if (-not $entries.ContainsKey($name)) { throw "Missing exact root filename $name" }
        }

        # Stage on the destination volume so the final rename cannot overwrite
        # a concurrent build. All extraction paths come from the fixed list above.
        [void][IO.Directory]::CreateDirectory($out)
        $stage = New-Item -ItemType Directory -Path (Join-Path $out ('.sharedgpt-' + [guid]::NewGuid().ToString('N')))
        $source = (New-Item -ItemType Directory -Path (Join-Path $stage.FullName 'payload')).FullName
        $hashes = [ordered]@{}
        foreach ($key in $payload.Keys) {
            $name = $payload[$key]
            $entry = $entries[$name]
            $inputStream = $entry.Open()
            try { $hashes[$key] = (Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash }
            finally { $inputStream.Dispose() }
            $file = Join-Path $source $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $false)
            if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $hashes[$key]) {
                throw "Extracted bytes differ from ZIP for $name"
            }
        }
        if ($hashes.BridgeSha256 -ine $bridge[0].Groups[1].Value) {
            throw 'The packaged Codex bridge does not match desktop/Connections.cs.'
        }
    }
    finally { $archive.Dispose() }

    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $compiler.FullName
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $PSScriptRoot
    $start.ArgumentList.Add("/DPayloadDir=$source")
    $start.ArgumentList.Add("/DReleaseVersion=$Version")
    foreach ($key in $hashes.Keys) { $start.ArgumentList.Add("/D$key=$($hashes[$key])") }
    $start.ArgumentList.Add("/O$($stage.FullName)")
    $start.ArgumentList.Add($recipe)
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "ISCC exited with code $($process.ExitCode)" }
    }
    finally { $process.Dispose() }

    $built = Join-Path $stage.FullName $setupName
    if (-not [IO.File]::Exists($built) -or ([IO.FileInfo]::new($built)).Length -eq 0) {
        throw 'ISCC did not produce the expected installer.'
    }
    [IO.File]::Move($built, $destination, $false)
    Get-FileHash -LiteralPath $destination -Algorithm SHA256
}
finally {
    $stream.Dispose()
    # Never recursively remove a user-supplied path. Leave unexpected files in place.
    if ($null -ne $stage) {
        try {
            foreach ($dir in @($stage.FullName, $source)) {
                if ([IO.Directory]::Exists($dir) -and ([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint)) {
                    throw 'A temporary directory was replaced with a link.'
                }
            }
            if ([IO.Directory]::Exists($source)) {
                foreach ($name in $payload.Values) { [IO.File]::Delete((Join-Path $source $name)) }
                [IO.Directory]::Delete($source)
            }
            [IO.File]::Delete((Join-Path $stage.FullName $setupName))
            [IO.Directory]::Delete($stage.FullName)
        }
        catch { Write-Warning "Could not fully clean temporary directory $($stage.FullName). $($_.Exception.Message)" }
    }
}
