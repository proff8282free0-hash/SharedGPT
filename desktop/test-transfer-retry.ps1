param(
    [Parameter(Mandatory=$true)][string]$Work,
    [ValidateRange(1,65535)][int]$Port = 38913
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Work)
[void][IO.Directory]::CreateDirectory($root)
$utf8 = [Text.UTF8Encoding]::new($false)
foreach ($file in 'Transfers.cs','TransferPipeline.cs') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $root $file) -Force
}
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ChatService.cs'))
$source = $source.Replace('ApiOrigin = Origin;', 'ApiOrigin = "http://127.0.0.1:' + $Port + '";')
if ($source -notmatch 'ApiOrigin = "http://127\.0\.0\.1:' -or $source -match 'ApiOrigin = Origin;') { throw 'Unexpected API endpoint' }
# The isolated fixture never imports SessionStorage or account credentials.
$source = $source.Substring(0, $source.IndexOf('internal static class SessionStorage'))
[IO.File]::WriteAllText((Join-Path $root 'ChatService.cs'),$source,$utf8)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'TransferRetryChecks.cs.txt') -Destination (Join-Path $root 'TransferRetryChecks.cs') -Force
$project = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <StartupObject>SharedChat.TransferRetryChecks</StartupObject>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
'@
[IO.File]::WriteAllText((Join-Path $root 'TransferRetryChecks.csproj'),$project,$utf8)
dotnet run --project (Join-Path $root 'TransferRetryChecks.csproj') -- $Port
if ($LASTEXITCODE -ne 0) { throw 'Isolated transfer retry checks failed.' }
