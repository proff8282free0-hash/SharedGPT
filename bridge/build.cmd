@echo off
setlocal
pushd "%~dp0.."
if not exist "..\work\release14" mkdir "..\work\release14"
"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:anycpu /codepage:65001 /optimize+ /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /resource:shared-gpt\lib\mcp-tools.json,tools.json /resource:bridge\local.json,local.json /resource:bridge\tools.en.json,tools.en.json /out:..\work\release14\SharedGpt.Mcp.exe bridge\Bridge.cs bridge\LocalSend.cs bridge\Setup.cs bridge\Language.cs
set "status=%errorlevel%"
popd
exit /b %status%
