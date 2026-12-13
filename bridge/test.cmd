@echo off
setlocal
pushd "%~dp0.."
if not exist "..\work" mkdir "..\work"
set "bridge=..\work\release14\SharedGpt.Mcp.exe"
if not exist "%bridge%" set "bridge=SharedGpt.Mcp.exe"
"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:anycpu /codepage:65001 /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:..\work\BridgeSmoke.exe bridge\Smoke.cs
if errorlevel 1 (popd & exit /b 1)
"..\work\BridgeSmoke.exe" "%~1" "%bridge%"
set "status=%errorlevel%"
popd
exit /b %status%
