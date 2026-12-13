@echo off
setlocal
chcp 65001 >nul
set "SHARED_GPT_BIN=%~dp0SharedGpt.Mcp.exe"
if not exist "%SHARED_GPT_BIN%" (
    echo Рядом со сценарием нужен файл SharedGpt.Mcp.exe. Распакуйте архив целиком.
    pause
    exit /b 1
)
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command "$app = Get-AppxPackage -Name OpenAI.Codex -ErrorAction SilentlyContinue | Select-Object -First 1; if ($app) { $cli = Join-Path $app.InstallLocation 'app\resources\codex.exe' }; if (!$cli -or !(Test-Path -LiteralPath $cli)) { $cli = (Get-Command codex.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source }; if (!$cli) { Write-Host 'Не удалось найти Codex. Проверьте установку приложения.'; exit 1 }; & $env:SHARED_GPT_BIN --disconnect $cli; exit $LASTEXITCODE"
set "SHARED_GPT_RESULT=%errorlevel%"
pause
exit /b %SHARED_GPT_RESULT%
