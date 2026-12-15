# Run against the actual single-file Windows release rather than a smoke-test stub.
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$Digest
)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Executable
if ($file.Name -ne 'Общий чат GPT.exe' -or (Get-FileHash -LiteralPath $file.FullName).Hash -ne $Digest) {
    throw 'Unexpected release executable'
}
# An incomplete command must exercise App.OnStartup, terminate cleanly with
# code 2 and never start the chat, inspect a cache folder or write any logs.
$child = Start-Process -FilePath $file.FullName -ArgumentList '--apply-update' -WindowStyle Hidden -PassThru
try {
    if (!$child.WaitForExit(20000)) { throw 'Helper did not exit' }
    if ($child.ExitCode -ne 2) { throw "Unexpected helper exit code $($child.ExitCode)" }
    "PASS WPF update entry $($file.VersionInfo.ProductVersion) $Digest, clean refusal (2)"
} finally { $child.Dispose() }
